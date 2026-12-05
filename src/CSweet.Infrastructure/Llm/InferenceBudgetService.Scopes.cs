using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    private sealed record Limit(string Name, decimal? Amount, long Revision, bool Monthly, int Warning, Guid? Project = null, Guid? Employee = null, Guid? Provider = null);
    private static async Task<Limit?> ProviderTermsAsync(CSweetDbContext db, Guid org, Guid provider, CancellationToken ct)
    {
        var row = await db.ProviderInferenceLimits.FindAsync([org, provider], ct);
        return row?.MonthlyUsd is decimal amount ? new("Provider account", amount, row.Revision, true, 80, Provider: provider) : null;
    }
    // An approved change increments the revision, including an explicitly approved zero.
    private static decimal? Ceiling(decimal amount, long revision, DateTimeOffset? end) =>
        end <= DateTimeOffset.UtcNow ? 0m : amount == 0 && revision == 0 && end == null ? null : amount;
    private static Limit Terms(Organization org) => new(org.Name, Ceiling(org.InferenceBudgetUsd, org.InferenceBudgetRevision, org.InferenceBudgetEndsAt), org.InferenceBudgetRevision,
        org.InferenceBudgetMonthly, org.InferenceWarningPercent ?? 80);
    private static Limit Terms(Workstream project) => new(project.Name, Ceiling(project.InferenceBudgetUsd, project.InferenceBudgetRevision, project.InferenceBudgetEndsAt), project.InferenceBudgetRevision,
        project.InferenceBudgetMonthly, project.InferenceWarningPercent ?? 80, Project: project.Id);
    private static Limit Terms(OrganizationUser employee) => new(employee.DisplayName, employee.InferenceBudgetUsd, employee.InferenceBudgetRevision,
        employee.InferenceBudgetMonthly, employee.InferenceWarningPercent ?? 80, Employee: employee.Id);
    private static DateTimeOffset MonthStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);

    // A provider can be verified after the first business has already parked its welcome task.
    // Requeue the original assignment. The broker checks its current route again on dispatch.
    private static IQueryable<AgentWorkItem> EligibleProviderWaits(CSweetDbContext db, Guid? providerId) =>
            from work in db.AgentWorkItems
            join receipt in db.AgentRunLogs on work.BudgetWaitReceiptId equals (Guid?)receipt.Id
            where work.Status == AgentWorkStatus.WaitingForBudget && work.BudgetWaitStartedAt != null &&
                work.MemoryErasedAt == null && work.CompletedAt == null &&
                (!providerId.HasValue || receipt.ProviderProfileId == providerId) && receipt.MemoryErasedAt == null &&
                receipt.AgentWorkItemId == work.Id && receipt.AgentInstallationId == work.AgentInstallationId &&
                receipt.OrganizationId != null && receipt.OrganizationId.Value.ToString() == work.OrganizationId &&
                db.CoreOrganizationUsers.Any(e => e.OrganizationId == receipt.OrganizationId && e.Id == work.BudgetWaitEmployeeId &&
                    e.AgentInstallationId == work.AgentInstallationId && e.IsActive && e.ArchivedAt == null) &&
                (work.BudgetWaitProjectId == null || db.Workstreams.Any(p => p.OrganizationId == receipt.OrganizationId &&
                    p.Id == work.BudgetWaitProjectId && p.Status != WorkstreamStatus.Blocked && p.Status != WorkstreamStatus.Cancelled &&
                    p.Status != WorkstreamStatus.Completed))
            select work;

    public async Task RecoverProviderWaitsAsync(Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        await using var reader = Open();
        var businesses = await EligibleProviderWaits(reader, providerId).Select(w => w.OrganizationId).Distinct().ToListAsync(ct);
        foreach (var id in businesses)
        {
            var org = Guid.Parse(id);
            await ChangeAsync(org, async db =>
            {
                var current = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
                var business = await db.CoreOrganizations.SingleAsync(b => b.Id == org, ct);
                if (current == null || !current.IsEnabled || business.Status is not (OrganizationStatus.Active or OrganizationStatus.Draft)) return false;
                var local = LocalCandidate(configuration, current);
                if (!local && (Terms(business).Amount.HasValue || await ProviderTermsAsync(db, org, providerId, ct) != null)) return false;
                foreach (var work in await EligibleProviderWaits(db, providerId).Where(w => w.OrganizationId == id).ToListAsync(ct))
                {
                    if (!local && ((await EmployeeAsync(db, org, work.BudgetWaitEmployeeId, ct))?.InferenceBudgetUsd != null ||
                        await ProjectAsync(db, org, work.BudgetWaitProjectId, ct) is { } project && Terms(project).Amount.HasValue)) continue;
                    await WakeWorkAsync(db, org, work, now, ct);
                }
                return true;
            }, ct);
        }
    }

    public async Task RecoverMonthAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var reader = Open();
        var start = MonthStart(now);
        Guid? after = null;
        while (true)
        {
            var page = await reader.CoreOrganizations.AsNoTracking().Where(x => (after == null || x.Id.CompareTo(after.Value) > 0) &&
                (x.Status == OrganizationStatus.Active || x.Status == OrganizationStatus.Draft) && reader.AgentWorkItems.Any(w =>
                    w.OrganizationId == x.Id.ToString() && w.Status == AgentWorkStatus.WaitingForBudget && w.BudgetWaitStartedAt < start))
                .OrderBy(x => x.Id).Select(x => x.Id).Take(100).ToListAsync(ct);
            foreach (var org in page)
                await ChangeAsync(org, async db =>
                {
                    var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
                    if (business.Status is OrganizationStatus.Active or OrganizationStatus.Draft)
                        await ResumeAsync(db, org, null, business.InferenceBudgetUsd, now, ct);
                    return true;
                }, ct);
            if (page.Count < 100) return;
            after = page[^1];
        }
    }

    private static async Task<OrganizationUser?> EmployeeAsync(CSweetDbContext db, Guid org, Guid? id, CancellationToken ct) =>
        id is null ? null : await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct)
            ?? throw new InvalidOperationException("This employee is unavailable in this business.");

    private static Limit Terms(Organization org, Workstream? project, OrganizationUser? employee) =>
        employee != null ? Terms(employee) : project != null ? Terms(project) : Terms(org);

    private static IQueryable<InferenceSpend> Spending(CSweetDbContext db, Guid org, Limit limit, DateTimeOffset now)
    {
        var rows = db.InferenceSpends.Where(x => x.OrganizationId == org);
        if (limit.Project.HasValue) rows = rows.Where(x => x.ProjectId == limit.Project);
        if (limit.Employee.HasValue) rows = rows.Where(x => x.EmployeeId == limit.Employee);
        if (limit.Provider.HasValue) rows = rows.Where(x => db.AgentRunLogs.Any(r => r.Id == x.RunLogId && r.ProviderProfileId == limit.Provider));
        if (limit.Monthly)
        {
            var start = MonthStart(now);
            var end = start.AddMonths(1);
            rows = rows.Where(x => x.ReservedAt >= start && x.ReservedAt < end);
        }
        return rows;
    }

    private static Task<decimal> ExposureAsync(CSweetDbContext db, Guid org, Limit limit, DateTimeOffset now, CancellationToken ct) =>
        limit.Provider.HasValue ? Spending(db, org, limit, now).SumAsync(x => x.SettledUsd ?? x.MaximumUsd, ct) :
            BudgetExposureAsync(Spending(db, org, limit, now), ct);

    // One-off authority covers only this attempt. Any charge above its approved maximum still counts against ongoing limits.
    private static Task<decimal> BudgetExposureAsync(IQueryable<InferenceSpend> rows, CancellationToken ct) => rows.SumAsync(x =>
        x.OneTimeDecisionId == null ? x.SettledUsd ?? x.MaximumUsd : x.SettledUsd > x.MaximumUsd ? x.SettledUsd.Value - x.MaximumUsd : 0m, ct);

    private static async Task WarnAsync(CSweetDbContext db, Guid org, Limit limit, decimal before, decimal maximum, DateTimeOffset now, CancellationToken ct)
    {
        if (limit.Amount is not > 0 || before + maximum < limit.Amount * limit.Warning / 100 || before >= limit.Amount * limit.Warning / 100) return;
        var preference = await EffectiveRuleAsync(db, org, limit.Employee, ct);
        if (preference is { Mode: "Cfo" or "Local", NotifyOnSwitch: false }) return;
        var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
            ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
        if (recipient == null) return;
        var period = limit.Monthly ? now.ToString("yyyyMM") : "lifetime";
        await NotifyAsync(db, org, recipient.Id, $"threshold:{limit.Project}:{limit.Employee}:{period}:{limit.Revision}",
            $"{limit.Name} reached its {limit.Warning}% budget warning",
            $"Spent and reserved funds now total {before + maximum:G29} USD against a {limit.Amount:G29} USD limit.", now, ct);
    }
}
