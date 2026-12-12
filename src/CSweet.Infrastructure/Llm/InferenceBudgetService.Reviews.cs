using CSweet.Contracts.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    internal static IQueryable<OrganizationUser> Officers(CSweetDbContext db, Guid org, string role, DateTimeOffset now) =>
        db.CoreOrganizationUsers.Where(x => x.OrganizationId == org && x.IsActive && x.ArchivedAt == null &&
            db.LeadershipAssignments.Any(a => a.OrganizationId == org && a.OrganizationUserId == x.Id &&
                a.PositionKey == role && a.StartsAt <= now && (a.EndsAt == null || a.EndsAt > now)));

    internal static async Task NotifyAsync(CSweetDbContext db, Guid org, Guid recipient, string key, string title,
        string body, DateTimeOffset now, CancellationToken ct)
    {
        if (db.UserNotifications.Local.Any(x => x.OrganizationId == org && x.RecipientOrganizationUserId == recipient &&
            x.Category == "InferenceBudget" && x.DeduplicationKey == key) ||
            await db.UserNotifications.AnyAsync(x => x.OrganizationId == org && x.RecipientOrganizationUserId == recipient &&
            x.Category == "InferenceBudget" && x.DeduplicationKey == key, ct)) return;
        var notificationId = Guid.NewGuid();
        var installation = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now)
            .Where(x => x.Id == recipient && x.EmployeeType == EmployeeType.Agent)
            .Select(x => x.AgentInstallationId).SingleOrDefaultAsync(ct);
        if (installation.HasValue && !key.StartsWith("appointed:", StringComparison.Ordinal))
            db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, TargetInstallationId = installation,
                EventType = AttentionEvent, IdempotencyKey = $"finance-alert:{notificationId:N}", OccurredAt = now, NextAttemptAt = now,
                DataJson = System.Text.Json.JsonSerializer.Serialize(new { alertId = notificationId }) });
        db.UserNotifications.Add(new() { Id = notificationId, OrganizationId = org, RecipientOrganizationUserId = recipient,
            DeduplicationKey = key, Severity = NotificationSeverity.Important, Category = "InferenceBudget", Title = title,
            Body = body, ActionUri = $"/organizations/{org:D}/approvals", CreatedAt = now });
    }

    public async Task<InferenceBudgetOverview> ReadAsync(Guid org, Guid actor, CancellationToken ct)
    {
        await using var db = Open();
        var now = DateTimeOffset.UtcNow;
        var cfos = Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now);
        var cfo = await cfos.AnyAsync(x => x.Id == actor, ct);
        var ceo = await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct);
        if (!cfo && !ceo) throw new UnauthorizedAccessException("A current financial leadership assignment is required.");
        var business = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var projects = await db.Workstreams.AsNoTracking().Where(x => x.OrganizationId == org).OrderBy(x => x.Name).ToListAsync(ct);
        var employees = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org &&
            (x.InferenceBudgetUsd != null || x.AgentInstallationId != null && x.IsActive && x.ArchivedAt == null)).OrderBy(x => x.DisplayName).ToListAsync(ct);
        var start = MonthStart(now);
        var end = start.AddMonths(1);
        var sums = await (from s in db.InferenceSpends where s.OrganizationId == org
            group s by new { s.ProjectId, Employee = s.EmployeeId, CurrentMonth = s.ReservedAt >= start && s.ReservedAt < end } into g
            select new { g.Key, Held = g.Sum(x => x.SettledUsd == null ? x.MaximumUsd : 0), Settled = g.Sum(x => x.SettledUsd ?? 0),
                Once = g.Sum(x => x.OneTimeDecisionId == null ? 0m : x.SettledUsd < x.MaximumUsd ? x.SettledUsd.Value : x.MaximumUsd) }).ToListAsync(ct);
        var waits = await db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() && x.Status == AgentWorkStatus.WaitingForBudget)
            .GroupBy(x => new { x.BudgetWaitProjectId, x.BudgetWaitEmployeeId }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var limits = new[] { Terms(business) }.Concat(projects.Select(Terms)).Concat(employees.Select(Terms));
        var scopes = limits.Select(limit =>
        {
            var matching = sums.Where(x => (!limit.Monthly || x.Key.CurrentMonth) &&
                (limit.Project == null || x.Key.ProjectId == limit.Project) && (limit.Employee == null || x.Key.Employee == limit.Employee)).ToList();
            var waiting = waits.Where(x => (limit.Project == null || x.Key.BudgetWaitProjectId == limit.Project) &&
                (limit.Employee == null || x.Key.BudgetWaitEmployeeId == limit.Employee)).Sum(x => x.Count);
            return new InferenceBudgetPosition(limit.Project, limit.Name, limit.Amount ?? 0, limit.Revision, matching.Sum(x => x.Held),
                matching.Sum(x => x.Settled), waiting, limit.Employee, limit.Monthly, limit.Warning, limit.Amount.HasValue, matching.Sum(x => x.Once),
                limit.Employee.HasValue ? null : limit.Project.HasValue ? projects.First(x => x.Id == limit.Project).InferenceBudgetEndsAt : business.InferenceBudgetEndsAt);
        }).ToList();
        var proposals = await db.InferenceBudgetProposals.AsNoTracking().Where(x => x.OrganizationId == org && x.Status == ProposalStatus.Pending)
            .OrderBy(x => x.ProposedAt).ToListAsync(ct);
        var hasCfo = await cfos.AnyAsync(ct);
        var candidates = ceo && !hasCfo ? await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.IsActive && x.ArchivedAt == null && x.Id != actor && (x.EmployeeType == EmployeeType.Agent || x.ApplicationUserId != null))
            .OrderBy(x => x.DisplayName).Select(x => new InferenceCfoCandidate(x.Id, x.DisplayName)).ToListAsync(ct) : [];
        return new(cfo, ceo, hasCfo, scopes, proposals.Select(Review).ToList(), candidates);
    }

    public Task<Guid> AppointCfoAsync(Guid org, Guid ceo, Guid nominee, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == ceo, ct) || ceo == nominee)
                throw new UnauthorizedAccessException("A CEO must appoint a separate CFO.");
            var employee = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.Id == nominee && x.OrganizationId == org &&
                x.IsActive && x.ArchivedAt == null && (x.EmployeeType == EmployeeType.Agent || x.ApplicationUserId != null), ct)
                ?? throw new ArgumentException("Select an active employee in this business.");
            var cfos = Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now);
            if (await cfos.AnyAsync(x => x.Id == nominee, ct)) return nominee;
            if (await cfos.AnyAsync(ct)) throw new InvalidOperationException("This business already has a CFO.");
            db.LeadershipAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = nominee,
                PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer, StartsAt = now });
            await NotifyAsync(db, org, nominee, $"appointed:{nominee:N}", "You are the CFO", "Review funding for paid inference.", now, ct);
            if (employee.EmployeeType == EmployeeType.Agent)
            {
                var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
                var waits = await db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() &&
                    x.Status == AgentWorkStatus.WaitingForBudget).GroupBy(x => x.BudgetWaitProjectId)
                    .Select(g => new { Project = g.Key, Maximum = g.Max(w => w.BudgetWaitMaximumUsd) ?? 0 }).ToListAsync(ct);
                if (waits.Count != 0 && Terms(business).Amount is decimal businessCeiling) await RecommendAsync(db, org, nominee, null, businessCeiling, business.InferenceBudgetRevision,
                    await ExposureAsync(db, org, Terms(business), now, ct) + waits.Max(x => x.Maximum), now, ct);
                var employeeWaits = await db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() &&
                    x.Status == AgentWorkStatus.WaitingForBudget && x.BudgetWaitEmployeeId != null)
                    .GroupBy(x => x.BudgetWaitEmployeeId).Select(g => new { Employee = g.Key, Maximum = g.Max(x => x.BudgetWaitMaximumUsd) ?? 0 }).ToListAsync(ct);
                foreach (var wait in employeeWaits)
                {
                    var worker = await EmployeeAsync(db, org, wait.Employee, ct);
                    if (worker?.InferenceBudgetUsd is decimal ceiling)
                        await RecommendAsync(db, org, nominee, null, ceiling, worker.InferenceBudgetRevision,
                            await ExposureAsync(db, org, Terms(worker), now, ct) + wait.Maximum, now, ct, worker.Id);
                }
                foreach (var wait in waits.Where(x => x.Project.HasValue))
                {
                    var project = (await ProjectAsync(db, org, wait.Project, ct))!;
                    if (Terms(project).Amount is decimal projectCeiling) await RecommendAsync(db, org, nominee, project.Id, projectCeiling, project.InferenceBudgetRevision,
                        await ExposureAsync(db, org, Terms(project), now, ct) + wait.Maximum, now, ct);
                }
            }
            return nominee;
        }, ct);

    private static InferenceBudgetReview Review(InferenceBudgetProposal p) =>
        new(p.Id, p.ProjectId, p.PreviousUsd, p.ProposedUsd, p.Reason, p.Status.ToString(), p.EmployeeId, p.Monthly, p.WarningPercent);

    public Task<InferenceBudgetReview> ProposeAsync(Guid org, Guid actor, InferenceBudgetChange change, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == actor, ct))
                throw new UnauthorizedAccessException("Only the current CFO can propose an inference budget.");
            if (change.ProjectId.HasValue && change.EmployeeId.HasValue || change.WarningPercent is < 1 or > 100 ||
                change.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(change.Reason) || change.Reason.Length > 1000 ||
                change.CeilingUsd < 0 || change.CeilingUsd > 1_000_000_000m || decimal.Round(change.CeilingUsd, 2) != change.CeilingUsd)
                throw new ArgumentException("Enter a USD ceiling in whole cents and a reason of up to 1,000 characters.");
            var existing = await db.InferenceBudgetProposals.SingleOrDefaultAsync(x => x.Id == change.RequestId, ct);
            if (existing is not null)
            {
                if (existing.OrganizationId != org || existing.ProposedBy != actor || existing.ProjectId != change.ProjectId ||
                    existing.EmployeeId != change.EmployeeId || existing.Monthly != change.Monthly || existing.WarningPercent != change.WarningPercent ||
                    existing.ProposedUsd != change.CeilingUsd || existing.Reason != change.Reason.Trim() || existing.ExpectedRevision != change.ExpectedRevision)
                    throw new InvalidOperationException("The request identifier already belongs to different terms.");
                return Review(existing);
            }
            var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
            var project = await ProjectAsync(db, org, change.ProjectId, ct);
            var employee = await EmployeeAsync(db, org, change.EmployeeId, ct);
            var terms = Terms(business, project, employee);
            var before = terms.Amount ?? 0;
            if (terms.Revision != change.ExpectedRevision || terms.Amount == change.CeilingUsd &&
                (change.Monthly ?? terms.Monthly) == terms.Monthly && (change.WarningPercent ?? terms.Warning) == terms.Warning)
                throw new InvalidOperationException("The current budget differs from this proposal. Refresh the budget.");
            return Review(await StageProposalAsync(db, org, actor, change, before, now, ct));
        }, ct);

    private static async Task<InferenceBudgetProposal> StageProposalAsync(CSweetDbContext db, Guid org, Guid actor,
        InferenceBudgetChange change, decimal before, DateTimeOffset now, CancellationToken ct)
    {
        var p = new InferenceBudgetProposal { Id = change.RequestId, OrganizationId = org, ProjectId = change.ProjectId,
            PreviousUsd = before, ProposedUsd = change.CeilingUsd, ExpectedRevision = change.ExpectedRevision, ProposedBy = actor,
            EmployeeId = change.EmployeeId, Monthly = change.Monthly, WarningPercent = change.WarningPercent,
            ProposedAt = now, Reason = change.Reason.Trim() };
        db.InferenceBudgetProposals.Add(p);
        foreach (var ceo in await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).ToListAsync(ct))
            await NotifyAsync(db, org, ceo.Id, $"proposal:{p.Id:N}", "Review the CFO’s inference budget",
                $"The proposed {(p.EmployeeId.HasValue ? "employee" : p.ProjectId.HasValue ? "project" : "business")} ceiling is {p.ProposedUsd:F2} USD.", now, ct);
        return p;
    }

    // A native first-spend recommendation lets an assigned agent CFO help even at $0.
    // Its standing rule can propose only the minimum whole-cent ceiling for one request.
    private static async Task RecommendAsync(CSweetDbContext db, Guid org, Guid cfo, Guid? project,
        decimal ceiling, long revision, decimal needed, DateTimeOffset now, CancellationToken ct, Guid? employee = null)
    {
        var amount = decimal.Ceiling(needed * 100) / 100;
        if (amount <= ceiling || amount > 1_000_000_000m || await db.InferenceBudgetProposals.AnyAsync(x =>
            x.OrganizationId == org && x.ProjectId == project && x.EmployeeId == employee && x.ExpectedRevision == revision &&
            x.Status == ProposalStatus.Pending && x.ProposedUsd >= amount, ct)) return;
        await StageProposalAsync(db, org, cfo, new(Guid.NewGuid(), project, amount, revision,
            "Automatic CFO recommendation to cover one request at its verified maximum charge.", EmployeeId: employee), ceiling, now, ct);
    }

    public Task<InferenceBudgetReview> DecideAsync(Guid org, Guid actor, Guid id, bool approve, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct))
                throw new UnauthorizedAccessException("Only the current CEO can decide this proposal.");
            var p = await db.InferenceBudgetProposals.SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org, ct)
                ?? throw new InvalidOperationException("This proposal is unavailable.");
            if (p.ProposedBy == actor) throw new UnauthorizedAccessException("The CEO decision requires a different person from the proposer.");
            var status = approve ? ProposalStatus.Approved : ProposalStatus.Rejected;
            if (p.Status == status && p.DecidedBy == actor) return Review(p);
            if (p.Status != ProposalStatus.Pending) throw new InvalidOperationException("This proposal is already closed.");
            if (approve)
            {
                if (!await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == p.ProposedBy, ct))
                    throw new InvalidOperationException("The proposal needs review by the current CFO.");
                var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
                var project = await ProjectAsync(db, org, p.ProjectId, ct);
                var employee = await EmployeeAsync(db, org, p.EmployeeId, ct);
                var terms = Terms(business, project, employee);
                var monthly = p.Monthly ?? terms.Monthly;
                var warning = p.WarningPercent ?? terms.Warning;
                if (terms.Revision != p.ExpectedRevision || p.ProposedUsd < await ExposureAsync(db, org, terms with { Monthly = monthly }, now, ct))
                    throw new InvalidOperationException("The approved budget or committed spend changed. Review a new proposal.");
                if (employee != null)
                {
                    employee.InferenceBudgetUsd = p.ProposedUsd; employee.InferenceBudgetRevision++;
                    employee.InferenceBudgetMonthly = monthly; employee.InferenceWarningPercent = warning;
                }
                else if (project != null)
                {
                    project.InferenceBudgetEndsAt = null;
                    project.InferenceBudgetUsd = p.ProposedUsd; project.InferenceBudgetRevision++;
                    project.InferenceBudgetMonthly = monthly; project.InferenceWarningPercent = warning;
                }
                else
                {
                    business.InferenceBudgetEndsAt = null;
                    business.InferenceBudgetUsd = p.ProposedUsd; business.InferenceBudgetRevision++;
                    business.InferenceBudgetMonthly = monthly; business.InferenceWarningPercent = warning;
                }
                foreach (var stale in await db.InferenceBudgetProposals.Where(x => x.Id != p.Id && x.OrganizationId == org &&
                    x.ProjectId == p.ProjectId && x.EmployeeId == p.EmployeeId && x.Status == ProposalStatus.Pending && x.ExpectedRevision == p.ExpectedRevision).ToListAsync(ct))
                { stale.Status = ProposalStatus.Cancelled; stale.DecidedAt = now; }
                if (business.Status is OrganizationStatus.Draft or OrganizationStatus.Active)
                    await ResumeAsync(db, org, p.ProjectId, business.InferenceBudgetUsd, now, ct);
            }
            p.Status = status; p.DecidedBy = actor; p.DecidedAt = now;
            return Review(p);
        }, ct);
}
