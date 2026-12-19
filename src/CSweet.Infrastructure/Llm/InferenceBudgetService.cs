using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService(CSweetDbContext source, Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
    DeepSeekAgentPricing? agentPricing = null)
{
    internal const string MissingAttribution = "This request needs current work and billing attribution.";
    // PostgreSQL coordinates independent hosts. Non-relational test stores lack transactions.
    private static readonly SemaphoreSlim TestStoreLock = new(1);
    private CSweetDbContext Open() => new((DbContextOptions<CSweetDbContext>)source.GetService<IDbContextOptions>());

    private async Task<T> ChangeAsync<T>(Guid org, Func<CSweetDbContext, Task<T>> change, CancellationToken ct)
    {
        await using var db = Open();
        var testStore = !db.Database.IsRelational();
        if (testStore) await TestStoreLock.WaitAsync(ct);
        try
        {
            await using var tx = testStore ? null : await db.Database.BeginTransactionAsync(ct);
            await LockBusinessAsync(db, org, ct);
            var result = await change(db);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return result;
        }
        finally { if (testStore) TestStoreLock.Release(); }
    }

    internal static async Task LockBusinessAsync(CSweetDbContext db, Guid org, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        var key = $"inference-budget:{org:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
    }

    internal async Task ReserveAsync(Guid receiptId, LlmProviderProfile profile, string model, InferenceChargeRoute? route, CancellationToken ct, string? requestHash = null)
    {
        await using var reader = Open();
        var org = await reader.AgentRunLogs.AsNoTracking().Where(x => x.Id == receiptId && x.ProviderProfileId == profile.Id)
            .Select(x => x.OrganizationId).SingleOrDefaultAsync(ct)
            ?? throw new InferenceBudgetException("Paid inference needs a business usage receipt.");
        var denied = await ChangeAsync<string?>(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var call = await db.AgentRunLogs.AsNoTracking().SingleAsync(x => x.Id == receiptId && x.OrganizationId == org, ct);
            if (call.CompletedAt.HasValue || call.MemoryErasedAt.HasValue || call.AttributionKind == "Unknown" && call.AgentWorkItemId.HasValue && call.WorkstreamId is null ||
                call.Model is not null && call.Model != model)
                throw new InferenceBudgetException(MissingAttribution);
            if (call.TaskRunId.HasValue && !call.WorkItemId.HasValue ||
                call.AgentWorkItemId is null && call.AgentInstallationId.HasValue && call.WorkstreamId is null &&
                await db.AgentWorkItems.AnyAsync(x => x.OrganizationId == org.ToString() &&
                    x.AgentInstallationId == call.AgentInstallationId && x.Status == AgentWorkStatus.Leased, ct))
                throw new InferenceBudgetException("Paid work needs its project or an identified business-only activity.");
            var organization = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
            var project = await ProjectAsync(db, org, call.WorkstreamId, ct);
            if (organization.Status is not (OrganizationStatus.Active or OrganizationStatus.Draft) ||
                project?.Status is WorkstreamStatus.Cancelled or WorkstreamStatus.Completed or WorkstreamStatus.Blocked)
                throw new InferenceBudgetException("This business or project is closed to new spend.");
            var provider = ModelsDevCatalog.Resolve(profile.BaseUrl);
            var price = await db.ModelPrices.AsNoTracking().Where(x => x.Provider == provider && x.Model == model && x.ObservedAt <= now)
                .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct);
            if (call.AgentWorkItemId.HasValue &&
                !await db.AgentWorkAttempts.AnyAsync(x => x.Id == call.AgentWorkAttemptId && x.AgentWorkItemId == call.AgentWorkItemId &&
                    x.FinishedAt == null && x.LeaseExpiresAt > now && x.AgentWorkItem!.Status == AgentWorkStatus.Leased &&
                    x.AgentWorkItem.DeadlineAt > now && x.AgentWorkItem.OrganizationId == org.ToString() &&
                    x.AgentWorkItem.AgentInstallationId == call.AgentInstallationId, ct))
                throw new InferenceBudgetException("The work needs a current lease before spending.");
            var attempt = await db.InferenceSpends.CountAsync(x => x.RunLogId == receiptId, ct) + 1;
            var employee = await EmployeeAsync(db, org, call.EmployeeId, ct);
            if (call.AgentInstallationId.HasValue)
            {
                employee ??= await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org &&
                    x.AgentInstallationId == call.AgentInstallationId && x.IsActive && x.ArchivedAt == null, ct);
                if (employee != null && (employee.AgentInstallationId != call.AgentInstallationId || !employee.IsActive || employee.ArchivedAt.HasValue))
                    throw new InferenceBudgetException("The work needs a current employee assignment.");
                call.EmployeeId = employee?.Id;
            }
            if (route?.AgentTextOnly == true)
            {
                var current = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profile.Id, ct);
                if (price?.Id != route.VerifiedTariff || employee?.EmployeeType != EmployeeType.Agent || !call.AgentInstallationId.HasValue ||
                    current == null || ProviderDispatchConfiguration.Fingerprint(current) != ProviderDispatchConfiguration.Fingerprint(profile))
                    route = null;
            }
            var fallback = BudgetFallbackAttempt.Current;
            // A resumed assignment gets first use of its employee's approved headroom.
            // Background enrichment has no lease on the assignment it would otherwise displace.
            if (route?.AgentTextOnly == true && call.InvocationKind == "memory-enrichment" && call.AgentWorkItemId == null &&
                await db.AgentWorkItems.AnyAsync(w => w.OrganizationId == org.ToString() &&
                    w.AgentInstallationId == call.AgentInstallationId && w.BudgetInterruptionCount > 0 && w.DeadlineAt > now &&
                    (w.Status == AgentWorkStatus.Pending || w.Status == AgentWorkStatus.Leased), ct))
                return "The employee's approved funding is being used to resume interrupted work.";
            var needs = fallback?.Receipt == receiptId ? fallback.Requirements : (FallbackModelRequirements?)null;
            if (needs.HasValue) fallback!.PaidRequestHash = requestHash;
            var decision = call.AgentWorkItemId == null ? null : await db.InferenceRequestDecisions.SingleOrDefaultAsync(x =>
                x.OrganizationId == org && x.WorkId == call.AgentWorkItemId && (x.Mode == "Once" || x.Mode == "Local") &&
                db.AgentWorkItems.Any(w => w.Id == x.WorkId && w.BudgetInterruptionCount == x.Interruption), ct);
            var matches = decision != null && decision.ExpiresAt > now && decision.EmployeeId == employee?.Id &&
                decision.InstallationId == call.AgentInstallationId && decision.ProjectId == project?.Id && decision.ProviderId == profile.Id && decision.Model == model;
            if (route?.RequireCurrentTariff == true)
            {
                var current = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profile.Id, ct);
                if (current == null || price == null || call.EmployeeId == null || project == null || route.VerifiedTariff != price.Id ||
                    ProviderDispatchConfiguration.Fingerprint(current) != ProviderDispatchConfiguration.Fingerprint(profile))
                    throw new InferenceBudgetException("Provider terms changed. Review the new maximum before sending.");
                var review = await ReadTestQuoteAsync(db, org, call.EmployeeId.Value, project.Id, current, price, route.MaximumUsd, ct);
                if (review.ReviewKey != call.ConfigurationDigest)
                    throw new InferenceBudgetException("The budget or local route changed. Review the request again.");
            }
            var qualified = route != null && route.ValidUntil > now && route.MaximumUsd > 0 && ModelsDevTariff.Read(price?.TariffJson) != null;
            if (decision?.Mode == "Local" && attempt == 1)
            {
                if (matches && needs.HasValue && decision.AccountIdentity == LocalRouteIdentity(profile) &&
                    await ScopedLocalAsync(db, configuration, decision, call, needs.Value, ct) is { } selected)
                {
                    fallback!.Route = selected;
                    return "Continuing this job on the selected local model.";
                }
                return await ParkChangedDecisionAsync("The selected local route changed.");
            }
            var once = decision?.Mode == "Once" && decision.ClaimedByReceiptId == null;
            if (decision?.ClaimedByReceiptId == receiptId)
                return "The one-time approval was already used for this provider attempt.";
            if (once && !(matches && qualified && attempt == 1 && requestHash != null && decision!.RequestHash == requestHash &&
                decision.AccountIdentity == Digest(new { Account = BillingIdentity(profile, model, route, price?.Id),
                    Business = organization.InferenceBudgetRevision, Project = project?.InferenceBudgetRevision, Employee = employee!.InferenceBudgetRevision })))
            {
                return await ParkChangedDecisionAsync("The request or its spending terms changed.");
            }
            async Task<string> ParkChangedDecisionAsync(string reason)
            {
                if (attempt == 1)
                {
                    await ParkAsync(db, call, qualified ? route!.MaximumUsd : null, now, ct, (int?)needs, requestHash);
                    var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
                        ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
                    if (recipient != null) await NotifyAsync(db, org, recipient.Id, $"changed:{decision!.Id:N}", "Work needs a new spending decision", reason + " Review this job in Approvals.", now, ct);
                }
                return reason + " Review this job again in Approvals.";
            }
            var companyLimit = Terms(organization);
            var projectLimit = project == null ? null : Terms(project);
            var providerLimit = await ProviderTermsAsync(db, org, profile.Id, ct);
            if (!qualified || route == null)
            {
                // Ordinary usage still has its dated usage receipt when no scope requires a reservation.
                // The separately approved, capped provider test must always have verified terms.
                if (decision == null && call.InvocationKind != ProviderRequestTestService.Invocation &&
                    companyLimit.Amount == null && projectLimit?.Amount == null && employee?.InferenceBudgetUsd == null && providerLimit == null) return null;
                // Standing fallback instructions cover known budget exhaustion. Missing billing terms need a job-specific choice.
                if (attempt == 1)
                {
                    await ParkAsync(db, call, null, now, ct, (int?)needs, requestHash);
                    var recipient = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct)
                        ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
                    if (recipient != null && call.AgentWorkItemId != null)
                        await NotifyAsync(db, org, recipient.Id, $"terms:{profile.Id}:{model}:{now:yyyyMMdd}", "Paid work needs provider terms",
                            "Review the provider’s price and maximum charge, or choose a compatible local model in Approvals.", now, ct);
                }
                return "Paid work is paused until the account has a verified maximum charge and a listed token price.";
            }
            var businessExposure = await ExposureAsync(db, org, companyLimit, now, ct);
            var projectExposure = project is null ? 0 : await ExposureAsync(db, org, Terms(project), now, ct);
            var employeeExposure = employee?.InferenceBudgetUsd is null ? 0 : await ExposureAsync(db, org, Terms(employee), now, ct);
            var providerBlocked = providerLimit != null && providerLimit.Amount - await ExposureAsync(db, org, providerLimit, now, ct) < route.MaximumUsd;
            if (providerBlocked || !once && (companyLimit.Amount - businessExposure < route.MaximumUsd ||
                projectLimit?.Amount - projectExposure < route.MaximumUsd ||
                employee?.InferenceBudgetUsd - employeeExposure < route.MaximumUsd))
            {
                var local = attempt == 1 && fallback?.Receipt == receiptId
                    ? await SelectLocalAsync(db, configuration, call, fallback.Requirements, route.MaximumUsd, ct) : null;
                if (local == null && attempt == 1)
                    await ParkAsync(db, call, route.MaximumUsd, now, ct, (int?)needs, requestHash);
                var cfo = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct);
                if (cfo?.EmployeeType == EmployeeType.Agent && (local == null ||
                    await db.InferenceFallbackPreferences.AnyAsync(r => r.Id == local.Preference && r.NotifyOnSwitch, ct)))
                {
                    if (companyLimit.Amount is decimal companyCeiling) await RecommendAsync(db, org, cfo.Id, null, companyCeiling, organization.InferenceBudgetRevision,
                        businessExposure + route.MaximumUsd, now, ct);
                    if (project is not null && projectLimit?.Amount is decimal projectCeiling) await RecommendAsync(db, org, cfo.Id, project.Id, projectCeiling,
                        project.InferenceBudgetRevision, projectExposure + route.MaximumUsd, now, ct);
                    if (employee?.InferenceBudgetUsd is decimal ceiling)
                        await RecommendAsync(db, org, cfo.Id, null, ceiling, employee.InferenceBudgetRevision, employeeExposure + route.MaximumUsd, now, ct, employee.Id);
                }
                if (local != null)
                {
                    fallback!.Route = local;
                    return "The paid budget is exhausted. Continuing with the authorized local model.";
                }
                var blocked = new List<string>();
                if (providerBlocked) blocked.Add($"provider account {profile.Name}");
                if (companyLimit.Amount - businessExposure < route.MaximumUsd) blocked.Add($"business {organization.Name}");
                if (projectLimit is not null && projectLimit.Amount - projectExposure < route.MaximumUsd) blocked.Add($"project {projectLimit.Name}");
                if (employee is not null && employee.InferenceBudgetUsd - employeeExposure < route.MaximumUsd) blocked.Add($"employee {employee.DisplayName}");
                var reason = $"The next request needs up to {route.MaximumUsd:G29} USD. Insufficient funds in {string.Join(", ", blocked)}.";
                var recipient = cfo ?? await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).FirstOrDefaultAsync(ct);
                if (recipient is not null)
                    await NotifyAsync(db, org, recipient.Id, $"fund:{project?.Id}:{(employee?.InferenceBudgetUsd != null ? employee.Id : null)}:{organization.InferenceBudgetRevision}:{project?.InferenceBudgetRevision}:{employee?.InferenceBudgetRevision}:{now:yyyyMM}",
                        "Paid inference needs funding", reason + (cfo is null ? " Choose a local fallback or appoint a CFO to propose funding." :
                        " Choose a local fallback, delegate local selection to the CFO, or review an increase."), now, ct);
                return reason + (providerBlocked ? " Review the account limit in Finances." : " The CFO can propose an increase for CEO approval.");
            }
            if (once) decision!.ClaimedByReceiptId = receiptId;
            else await WarnAsync(db, org, Terms(organization), businessExposure, route.MaximumUsd, now, ct);
            if (!once && project != null) await WarnAsync(db, org, Terms(project), projectExposure, route.MaximumUsd, now, ct);
            if (!once && employee?.InferenceBudgetUsd != null) await WarnAsync(db, org, Terms(employee), employeeExposure, route.MaximumUsd, now, ct);
            db.InferenceSpends.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, ProjectId = project?.Id,
                RunLogId = receiptId, OneTimeDecisionId = once ? decision!.Id : null, EmployeeId = employee?.Id, Attempt = attempt, PriceVersionId = price!.Id, ReservedAt = now,
                MaximumUsd = route.MaximumUsd, ContractMatchesTariff = route.VerifiedTariff == price.Id });
            return null;
        }, ct);
        // Commit the wait and its notification even though the transport is denied.
        if (denied is not null) throw new InferenceBudgetException(denied);
    }


    private static async Task<Workstream?> ProjectAsync(CSweetDbContext db, Guid org, Guid? id, CancellationToken ct) =>
        id is null ? null : await db.Workstreams.SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct)
            ?? throw new InvalidOperationException("The project is unavailable in this business.");

    private static async Task ParkAsync(CSweetDbContext db, AgentRunLog call, decimal? maximum, DateTimeOffset now, CancellationToken ct, int? requirements = null, string? requestHash = null)
    {
        if (call.AgentWorkItemId is not { } workId || call.AgentWorkAttemptId is not { } attemptId) return;
        var attempt = await db.AgentWorkAttempts.Include(x => x.AgentWorkItem).SingleOrDefaultAsync(x => x.Id == attemptId &&
            x.AgentWorkItemId == workId && x.AgentWorkItem!.OrganizationId == call.OrganizationId!.Value.ToString() &&
            x.AgentWorkItem.AgentInstallationId == call.AgentInstallationId && x.AgentWorkItem.Status == AgentWorkStatus.Leased &&
            x.AgentWorkItem.DeadlineAt > now && x.LeaseExpiresAt > now && x.FinishedAt == null, ct);
        if (attempt is null) return;
        var work = attempt.AgentWorkItem!;
        work.Status = AgentWorkStatus.WaitingForBudget;
        work.BudgetWaitProjectId = call.WorkstreamId;
        work.BudgetWaitReceiptId = call.Id;
        work.BudgetWaitRequestHash = requestHash;
        work.BudgetWaitEmployeeId = call.EmployeeId;
        work.BudgetWaitModelRequirements = requirements;
        work.BudgetWaitMaximumUsd = maximum;
        work.BudgetWaitStartedAt = now;
        work.BudgetInterruptionCount++;
        work.LastError = "Waiting for inference budget approval.";
        attempt.FinishedAt = now;
        attempt.Error = "llm.budget_denied";
        await WorkManagement.ChiefWorkCards.SettleAsync(db, work, now, ct);
    }

    internal static async Task ResumeAsync(CSweetDbContext db, Guid org, Guid? projectId, decimal businessLimit, DateTimeOffset now, CancellationToken ct)
    {
        // A receipt can release exposure in this same SaveChanges transaction. Include its
        // tracked delta until EF writes the settled amount together with the queue and outbox.
        var settlements = db.ChangeTracker.Entries<InferenceSpend>().Where(e => e.Entity.OrganizationId == org &&
            e.State == EntityState.Modified && e.Property(x => x.SettledUsd).IsModified)
            .Select(e =>
            {
                var maximum = e.Entity.MaximumUsd;
                decimal Ongoing(decimal? charge) => e.Entity.OneTimeDecisionId == null ? charge ?? maximum : Math.Max(0, (charge ?? maximum) - maximum);
                var before = e.Property(x => x.SettledUsd).OriginalValue;
                return new { e.Entity.Id, Released = Ongoing(before) - Ongoing(e.Entity.SettledUsd),
                    ProviderReleased = (before ?? maximum) - (e.Entity.SettledUsd ?? maximum) };
            }).ToList();
        var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
        async Task<decimal> Headroom(Limit limit)
        {
            if (limit.Amount == null) return decimal.MaxValue;
            var spending = Spending(db, org, limit, now);
            var exposure = await ExposureAsync(db, org, limit, now, ct);
            var ids = settlements.Select(x => x.Id).ToArray();
            var affected = ids.Length == 0 ? [] : await spending.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
            return limit.Amount.Value - exposure + settlements.Where(x => affected.Contains(x.Id)).Sum(x => limit.Provider.HasValue ? x.ProviderReleased : x.Released);
        }
        var terms = Terms(business);
        var headroom = await Headroom(terms with { Amount = business.InferenceBudgetEndsAt <= now ? 0 : terms.Amount.HasValue || businessLimit != 0 ? businessLimit : null });
        var waits = await db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() &&
            x.Status == AgentWorkStatus.WaitingForBudget && x.MemoryErasedAt == null && x.CompletedAt == null &&
            (!projectId.HasValue || x.BudgetWaitProjectId == projectId) && x.BudgetWaitMaximumUsd <= headroom).ToListAsync(ct);
        foreach (var group in waits.GroupBy(x => x.BudgetWaitProjectId))
        {
            var project = await ProjectAsync(db, org, group.Key, ct);
            if (project?.Status is WorkstreamStatus.Blocked or WorkstreamStatus.Cancelled or WorkstreamStatus.Completed) continue;
            var available = project is null ? headroom : await Headroom(Terms(project));
            foreach (var employees in group.GroupBy(x => x.BudgetWaitEmployeeId))
            {
                var employee = await EmployeeAsync(db, org, employees.Key, ct);
                var allowed = employee?.InferenceBudgetUsd == null ? available : Math.Min(available, await Headroom(Terms(employee)));
                foreach (var work in employees.Where(x => x.Status == AgentWorkStatus.WaitingForBudget && x.BudgetWaitMaximumUsd <= allowed && x.BudgetWaitStartedAt.HasValue))
                {
                    var providerId = await db.AgentRunLogs.Where(x => x.Id == work.BudgetWaitReceiptId)
                        .Select(x => (Guid?)x.ProviderProfileId).SingleOrDefaultAsync(ct);
                    if (providerId is Guid id && await ProviderTermsAsync(db, org, id, ct) is { } limit &&
                        work.BudgetWaitMaximumUsd > await Headroom(limit)) continue;
                    await WakeWorkAsync(db, org, work, now, ct);
                }
            }
        }
    }

    private static async Task WakeWorkAsync(CSweetDbContext db, Guid org, AgentWorkItem work, DateTimeOffset now, CancellationToken ct)
    {
        var paused = now - (work.BudgetWaitStartedAt ?? now);
        if (paused > TimeSpan.Zero) work.DeadlineAt = paused < DateTimeOffset.MaxValue - work.DeadlineAt
            ? work.DeadlineAt + paused : DateTimeOffset.MaxValue;
        work.BudgetWaitStartedAt = null;
        work.BudgetWaitMaximumUsd = null;
        work.BudgetWaitProjectId = null;
        work.BudgetWaitReceiptId = null;
        work.BudgetWaitRequestHash = null;
        work.BudgetWaitEmployeeId = null;
        work.BudgetWaitModelRequirements = null;
        work.Status = AgentWorkStatus.Pending;
        work.AvailableAt = now;
        work.LastError = null;
        await WorkManagement.ChiefWorkCards.SettleAsync(db, work, now, ct);
        db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, TargetInstallationId = work.AgentInstallationId,
            EventType = "finance.inference-budget.changed", IdempotencyKey = $"inference-resume:{work.Id:N}:{work.BudgetInterruptionCount}",
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { workId = work.Id }), OccurredAt = now, NextAttemptAt = now });
    }
}
