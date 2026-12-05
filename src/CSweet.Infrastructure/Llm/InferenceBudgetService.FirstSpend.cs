using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    private static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string BillingIdentity(LlmProviderProfile p, string model, InferenceChargeRoute? terms, Guid? price) =>
        Digest(new { Account = LocalRouteIdentity(p), model, terms, price });

    internal static async Task<(int Pending, BusinessInferenceBudget? Budget)> ReadDashboardBudgetAsync(CSweetDbContext db, Guid org, Guid actor, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var ceo = await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now)
            .AnyAsync(x => x.Id == actor && x.EmployeeType == EmployeeType.Human, ct);
        if (!ceo && !await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == actor, ct))
            return (0, null);
        var business = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var budget = new BusinessInferenceBudget(Terms(business).Amount);
        if (!ceo) return (0, budget);
        var jobs = await db.AgentWorkItems.CountAsync(x => x.OrganizationId == org.ToString() && x.Status == AgentWorkStatus.WaitingForBudget &&
            x.BudgetWaitReceiptId != null && x.MemoryErasedAt == null && x.CompletedAt == null, ct);
        var budgets = await db.InferenceBudgetProposals.CountAsync(x => x.OrganizationId == org && x.Status == ProposalStatus.Pending, ct);
        var charges = await db.InferenceChargeCorrections.CountAsync(x => x.OrganizationId == org && x.Status == ProposalStatus.Pending, ct);
        return (jobs + budgets + charges, budget);
    }

    public async Task<SpendingRequestPage> WaitingRequestsAsync(Guid org, Guid actor, int offset, Guid? task, CancellationToken ct)
    {
        await using var db = Open();
        await RequireFinanceAsync(db, org, actor, ct);
        if (offset < 0) throw new ArgumentException("Choose a valid page.");
        var business = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var waits = await db.AgentWorkItems.AsNoTracking().Where(x => x.OrganizationId == org.ToString() &&
            x.Status == AgentWorkStatus.WaitingForBudget && x.BudgetWaitReceiptId != null && x.CompletedAt == null && x.MemoryErasedAt == null &&
            (task == null || x.Id == task || db.AgentRunLogs.Any(r => r.Id == x.BudgetWaitReceiptId && r.WorkItemId == task && r.OrganizationId == org)))
            .OrderBy(x => x.BudgetWaitStartedAt).ThenBy(x => x.Id).Skip(offset).Take(26).ToListAsync(ct);
        var items = new List<SpendingRequest>();
        foreach (var work in waits.Take(25))
            if (await LoadRequestAsync(db, business, work, ct) is { } request) items.Add(request.Card);
        return new(items, waits.Count > 25);
    }

    private sealed record RequestContext(SpendingRequest Card, AgentRunLog Call, LlmProviderProfile Profile, OrganizationUser Employee,
        Workstream? Project, InferenceChargeRoute? Terms, Guid? Price);

    private async Task<RequestContext?> LoadRequestAsync(CSweetDbContext db, Organization business, AgentWorkItem work, CancellationToken ct)
    {
        var org = business.Id;
        var call = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == work.BudgetWaitReceiptId && x.OrganizationId == org &&
            x.AgentWorkItemId == work.Id && x.AgentInstallationId == work.AgentInstallationId && x.MemoryErasedAt == null, ct);
        if (call == null) return null;
        var employee = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == work.BudgetWaitEmployeeId &&
            x.AgentInstallationId == work.AgentInstallationId && x.IsActive && x.ArchivedAt == null, ct);
        var profile = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == call.ProviderProfileId, ct);
        if (employee == null || profile == null) return null;
        var project = await ProjectAsync(db, org, work.BudgetWaitProjectId, ct);
        var now = DateTimeOffset.UtcNow;
        var model = call.Model ?? profile.DefaultChatModel;
        var terms = InferenceChargeRoute.Find(configuration, profile, model);
        if (terms == null && work.BudgetWaitMaximumUsd.HasValue && agentPricing != null)
            terms = await agentPricing.QuoteAsync(db, profile, model, ct);
        var biller = ModelsDevCatalog.Resolve(profile.BaseUrl);
        var price = await db.ModelPrices.AsNoTracking().Where(x => x.Provider == biller && x.Model == model && x.ObservedAt <= now)
            .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct);
        var open = profile.IsEnabled && business.Status is (OrganizationStatus.Active or OrganizationStatus.Draft) &&
            project?.Status is not (WorkstreamStatus.Cancelled or WorkstreamStatus.Blocked or WorkstreamStatus.Completed);
        var issue = !open ? "The business, project, or provider is paused." :
            terms == null ? "This provider account has no verified maximum charge for this model." :
            ModelsDevTariff.Read(price?.TariffJson) == null ? "A supported token price is unavailable for this model." : null;
        var choices = new List<LocalModelChoice>();
        if (open && work.BudgetWaitModelRequirements is int needs && call.BenchmarkTrialId == null)
        {
            var locals = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.IsEnabled && x.Id != profile.Id).OrderBy(x => x.Name).ToListAsync(ct);
            choices.AddRange(locals.Where(x => LocalCandidate(configuration, x) && Compatible(x, (FallbackModelRequirements)needs))
                .Select(x => new LocalModelChoice(x.Id, $"{x.Name} · {x.DefaultChatModel}", LocalRouteIdentity(x))));
        }
        async Task<SpendingLimitView> View(Limit scope) => new(scope.Name, scope.Amount ?? 0,
            (scope.Amount ?? 0) - await ExposureAsync(db, org, scope, now, ct), scope.Revision, scope.Monthly, scope.Amount.HasValue);
        var company = await View(Terms(business));
        var allocation = project == null ? null : await View(Terms(project));
        var personal = employee.InferenceBudgetUsd == null ? null : await View(Terms(employee));
        var providerLimit = await ProviderTermsAsync(db, org, profile.Id, ct);
        if (issue == null && providerLimit != null && providerLimit.Amount - await ExposureAsync(db, org, providerLimit, now, ct) < terms?.MaximumUsd)
            issue = "The provider account limit cannot cover this request. Review the account limit in Finances.";
        var expires = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        if (terms?.ValidUntil < expires) expires = terms.ValidUntil;
        var planEnds = MonthStart(now).AddMonths(1);
        var key = Digest(new { Receipt = call.Id, model, identity = BillingIdentity(profile, model, terms, price?.Id), Employee = employee.Id,
            Project = project?.Id, company, allocation, personal, expires, planEnds, work.BudgetWaitRequestHash });
        var title = await db.CoreWorkTasks.Where(x => x.OrganizationId == org && x.Id == call.WorkItemId).Select(x => x.Title).SingleOrDefaultAsync(ct);
        return new(new(call.Id, work.Id, call.WorkItemId, title ?? work.Name, employee.DisplayName, profile.Name, model,
            company, allocation, personal, terms?.MaximumUsd, issue, expires, planEnds, key, choices)
            { CanFundOnce = issue == null && work.BudgetWaitRequestHash != null, CanPlan = issue == null &&
                (business.InferenceBudgetUsd == 0 || business.InferenceBudgetEndsAt <= planEnds) &&
                (project == null || project.InferenceBudgetUsd == 0 || project.InferenceBudgetEndsAt <= planEnds) }, call, profile, employee, project, terms, price?.Id);
    }

    private static async Task ApplyFirstPlanAsync(CSweetDbContext db, Organization business, Workstream? selectedProject,
        decimal? businessUsd, decimal? projectUsd, DateTimeOffset endsAt, DateTimeOffset now, CancellationToken ct)
    {
        static bool Valid(decimal? value) => value is > 0 and <= 1_000_000_000m && decimal.Round(value.Value, 2) == value;
        if (!Valid(businessUsd) || businessUsd < Terms(business).Amount || (selectedProject != null) != projectUsd.HasValue ||
            selectedProject != null && (!Valid(projectUsd) || projectUsd < Terms(selectedProject!).Amount || projectUsd > businessUsd))
            throw new ArgumentException("Enter business and project ceilings in whole cents. The project must fit inside the business.");
        // First-spend plans cannot shorten an existing ongoing budget. Those changes go through the CFO amendment workflow.
        if (business.InferenceBudgetUsd > 0 && (business.InferenceBudgetEndsAt == null || business.InferenceBudgetEndsAt > endsAt) ||
            selectedProject is { InferenceBudgetUsd: > 0 } active && (active.InferenceBudgetEndsAt == null || active.InferenceBudgetEndsAt > endsAt))
            throw new InvalidOperationException("An ongoing limit is already in place. Review its amendment in Budgets.");
        var projectId = selectedProject?.Id;
        var stale = await db.InferenceBudgetProposals.Where(x => x.OrganizationId == business.Id && x.Status == ProposalStatus.Pending && x.EmployeeId == null &&
            (x.ProjectId == null || x.ProjectId == projectId)).ToListAsync(ct);
        foreach (var proposal in stale)
        {
            proposal.Status = ProposalStatus.Cancelled;
            proposal.DecidedAt = now;
        }
        business.InferenceBudgetUsd = businessUsd!.Value; business.InferenceBudgetRevision++;
        business.InferenceBudgetMonthly = true; business.InferenceBudgetEndsAt = endsAt;
        if (selectedProject is { } project)
        {
            project.InferenceBudgetUsd = projectUsd!.Value; project.InferenceBudgetRevision++;
            project.InferenceBudgetMonthly = true; project.InferenceBudgetEndsAt = endsAt;
        }
    }

    public Task<SpendingOutcome> DecideRequestAsync(Guid org, Guid actor, Guid receipt, SpendingChoice choice, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now)
                .AnyAsync(x => x.Id == actor && x.EmployeeType == EmployeeType.Human, ct)) throw new UnauthorizedAccessException();
            if (choice.Mode is not ("Once" or "Local" or "Plan") || (choice.Mode == "Local") != choice.LocalProviderId.HasValue ||
                (choice.Mode == "Local") != (choice.LocalIdentity != null) || (choice.Mode == "Plan") != choice.BusinessUsd.HasValue ||
                choice.Mode != "Plan" && choice.ProjectUsd.HasValue) throw new ArgumentException("Choose one spending option.");
            var id = choice.Mode == "Plan" ? new Guid(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { receipt, choice.ReviewKey }))[..16]) : receipt;
            var existing = await db.InferenceRequestDecisions.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct);
            if (existing != null)
            {
                if (existing.ApprovedBy != actor || existing.Mode != choice.Mode || existing.ReviewKey != choice.ReviewKey ||
                    existing.LocalProviderId != choice.LocalProviderId || existing.LocalIdentity != choice.LocalIdentity ||
                    existing.BusinessUsd != choice.BusinessUsd || existing.ProjectUsd != choice.ProjectUsd)
                    throw new InvalidOperationException("A different decision was already recorded.");
                var status = await db.AgentWorkItems.Where(x => x.Id == existing.WorkId && x.OrganizationId == org.ToString()).Select(x => x.Status).SingleAsync(ct);
                return new SpendingOutcome(receipt, status.ToString(), choice.Mode);
            }
            var work = await db.AgentWorkItems.SingleOrDefaultAsync(x => x.OrganizationId == org.ToString() &&
                x.BudgetWaitReceiptId == receipt && x.Status == AgentWorkStatus.WaitingForBudget && x.MemoryErasedAt == null && x.CompletedAt == null, ct)
                ?? throw new InvalidOperationException("This task is no longer waiting for this decision.");
            var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
            var review = await LoadRequestAsync(db, business, work, ct);
            if (review == null || review.Card.ReviewKey != choice.ReviewKey || review.Card.ExpiresAt <= now)
                throw new InvalidOperationException("The account, price, or available budget changed. Review the current amounts.");
            var card = review.Card;
            if (choice.Mode == "Local")
            {
                if (!card.LocalModels.Any(x => x.Id == choice.LocalProviderId && x.Identity == choice.LocalIdentity))
                    throw new InvalidOperationException("This local model is no longer available for the work.");
            }
            else if (card.Issue != null || choice.Mode == "Once" && !card.CanFundOnce)
                throw new InvalidOperationException(card.Issue ?? "The original request must be identified before funding it once.");
            var decision = new InferenceRequestDecision { Id = id, OriginalReceiptId = receipt, OrganizationId = org, WorkId = work.Id,
                Interruption = work.BudgetInterruptionCount, ProjectId = review.Project?.Id, EmployeeId = review.Employee.Id,
                InstallationId = work.AgentInstallationId, ProviderId = review.Profile.Id, Model = card.Model,
                AccountIdentity = choice.Mode == "Local" ? LocalRouteIdentity(review.Profile) : Digest(new { Account = BillingIdentity(review.Profile, card.Model, review.Terms, review.Price), Business = card.Business.Revision, Project = card.Project?.Revision, Employee = review.Employee.InferenceBudgetRevision }),
                RequestHash = work.BudgetWaitRequestHash, ReviewKey = card.ReviewKey, Mode = choice.Mode, MaximumUsd = card.MaximumUsd,
                PriceVersionId = review.Price, LocalProviderId = choice.LocalProviderId, LocalIdentity = choice.LocalIdentity,
                ApprovedBy = actor, ApprovedAt = now, ExpiresAt = choice.Mode == "Plan" ? card.PlanEndsAt : card.ExpiresAt,
                BusinessUsd = choice.BusinessUsd, ProjectUsd = choice.ProjectUsd, ReviewedTermsJson = JsonSerializer.Serialize(card) };
            if (choice.Mode == "Plan")
            {
                await ApplyFirstPlanAsync(db, business, review.Project, choice.BusinessUsd, choice.ProjectUsd, card.PlanEndsAt, now, ct);
                // Resume only work which the approved limits actually cover. Further reviews remain possible for a smaller plan.
                work.BudgetWaitMaximumUsd = card.MaximumUsd;
                await db.SaveChangesAsync(ct);
                await ResumeAsync(db, org, null, business.InferenceBudgetUsd, now, ct);
            }
            else await WakeWorkAsync(db, org, work, now, ct);
            db.InferenceRequestDecisions.Add(decision);
            return new SpendingOutcome(receipt, work.Status.ToString(), choice.Mode);
        }, ct);
}
