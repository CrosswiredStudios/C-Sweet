using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    public async Task<BusinessFinance> BusinessFinanceAsync(Guid org, Guid actor, CancellationToken ct)
    {
        await using var db = Open();
        await RequireFinanceAsync(db, org, actor, ct);
        var now = DateTimeOffset.UtcNow;
        var month = MonthStart(now);
        var next = month.AddMonths(1);
        var business = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var employees = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org)
            .Select(x => new { x.Id, x.DisplayName, x.IsActive, x.ArchivedAt, x.EmployeeType, x.InferenceBudgetUsd, x.InferenceBudgetMonthly, x.InferenceBudgetRevision }).ToListAsync(ct);
        var providers = await db.LlmProviderProfiles.AsNoTracking().Select(x => new { x.Id, x.Name, x.IsEnabled }).ToListAsync(ct);
        var limits = await db.ProviderInferenceLimits.AsNoTracking().Where(x => x.OrganizationId == org).ToDictionaryAsync(x => x.ProviderId, ct);
        var names = employees.ToDictionary(x => x.Id, x => x.DisplayName);
        string AgentName(Guid? id) => id.HasValue ? names.GetValueOrDefault(id.Value, "Archived agent") : "Business-wide";
        var providerNames = providers.ToDictionary(x => x.Id, x => x.Name);
        var inference = await (from s in db.InferenceSpends where s.OrganizationId == org && s.ReservedAt >= month && s.ReservedAt < next
            join log in db.AgentRunLogs on s.RunLogId equals log.Id into logs from log in logs.DefaultIfEmpty()
            group s by new { s.EmployeeId, Provider = (Guid?)log.ProviderProfileId } into g
            select new { g.Key, Spent = g.Sum(x => x.SettledUsd ?? 0), Held = g.Sum(x => x.SettledUsd == null ? x.MaximumUsd : 0) }).ToListAsync(ct);
        var spending = inference.Select(x => new FinanceSpend("Paid inference", AgentName(x.Key.EmployeeId),
            providerNames.GetValueOrDefault(x.Key.Provider ?? Guid.Empty, "Archived provider"), x.Spent, x.Held, x.Key.EmployeeId, ProviderId: x.Key.Provider)).ToList();
        var purchases = await (from r in db.BudgetReservations where r.OrganizationId == org && r.Currency == "USD" && r.CreatedAt >= month && r.CreatedAt < next
            && db.Budgets.Any(b => b.Id == r.BudgetId && b.MonthlyPurchaseAllowance)
            && (r.Status == BudgetReservationStatus.Committed || r.Status == BudgetReservationStatus.Active && r.ExpiresAt > now)
            group r by new { r.BudgetId, r.EmployeeId } into g select new { g.Key,
                Spent = g.Sum(x => x.Status == BudgetReservationStatus.Committed ? x.Amount : 0),
                Held = g.Sum(x => x.Status == BudgetReservationStatus.Active ? x.Amount : 0) }).ToListAsync(ct);
        spending.AddRange(purchases.Select(x => new FinanceSpend("Purchases", AgentName(x.Key.EmployeeId), null, x.Spent, x.Held, x.Key.EmployeeId)));
        var allowance = await db.Budgets.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org && x.MonthlyPurchaseAllowance && x.IsActive, ct);
        var scopes = employees.Where(x => x.EmployeeType == EmployeeType.Agent && x.IsActive && x.ArchivedAt == null)
            .Select(x => new FinanceScope("Agent", x.Id, x.DisplayName, x.InferenceBudgetUsd, x.InferenceBudgetMonthly, x.InferenceBudgetRevision)).ToList();
        foreach (var provider in providers.Where(x => x.IsEnabled || limits.ContainsKey(x.Id)))
        {
            var row = limits.GetValueOrDefault(provider.Id);
            scopes.Add(new("Provider", provider.Id, provider.Name, row?.MonthlyUsd, true, row?.Revision ?? 0));
        }
        var company = Terms(business);
        var available = company.Amount - (company.Amount.HasValue ? await ExposureAsync(db, org, company, now, ct) : 0);
        var unrated = await db.AgentRunLogs.Where(x => x.OrganizationId == org && x.StartedAt >= month && x.StartedAt < next &&
            x.ProviderStartedAt != null && x.EstimatedCostHighUsd != 0 && !db.InferenceSpends.Any(s => s.RunLogId == x.Id))
            .GroupBy(x => new { x.EmployeeId, x.ProviderProfileId }).Select(g => new { g.Key,
                Count = g.Count(), Low = g.Sum(x => x.EstimatedCostLowUsd ?? 0), High = g.Sum(x => x.EstimatedCostHighUsd ?? 0) }).ToListAsync(ct);
        foreach (var usage in unrated.Where(x => x.High > 0))
            spending.Add(new("Paid inference", AgentName(usage.Key.EmployeeId), providerNames.GetValueOrDefault(usage.Key.ProviderProfileId, "Archived provider"),
                0, 0, usage.Key.EmployeeId, usage.Low, usage.High, usage.Key.ProviderProfileId));
        return new(month, company.Amount, company.Monthly, available, allowance?.LimitAmount,
            allowance == null ? null : allowance.LimitAmount - purchases.Where(x => x.Key.BudgetId == allowance.Id).Sum(x => x.Spent + x.Held),
            await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor && x.EmployeeType == EmployeeType.Human, ct),
            spending, scopes.OrderBy(x => x.Kind).ThenBy(x => x.Name).ToList(), unrated.Sum(x => x.Count))
        {
            OpenPurchases = await db.BudgetReservations.AsNoTracking()
                .Where(x => x.OrganizationId == org && x.Status == BudgetReservationStatus.Active && db.Budgets.Any(b => b.Id == x.BudgetId && b.MonthlyPurchaseAllowance))
                .OrderBy(x => x.CreatedAt).Take(50).Select(x => new OpenPurchase(x.Id, x.Purpose, x.Amount)).ToListAsync(ct)
        };
    }

    public Task<bool> SetFinanceScopeAsync(Guid org, Guid actor, FinanceScopeUpdate request, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            await RequireTestCeoAsync(db, org, actor, ct);
            if (!BusinessFinance.ValidAmount(request.MonthlyUsd)) throw new ArgumentException("Enter a nonnegative USD amount to the nearest cent.");
            if (request.Kind == "Agent")
            {
                var employee = await EmployeeAsync(db, org, request.Id, ct);
                if (employee is not { EmployeeType: EmployeeType.Agent, IsActive: true, ArchivedAt: null })
                    throw new ArgumentException("Choose a current agent in this business.");
                if (employee.InferenceBudgetRevision != request.ExpectedRevision) throw new InvalidOperationException("The agent limit changed. Refresh and try again.");
                employee.InferenceBudgetUsd = request.MonthlyUsd;
                employee.InferenceBudgetMonthly = true;
                employee.InferenceBudgetRevision++;
            }
            else if (request.Kind == "Provider")
            {
                var row = await db.ProviderInferenceLimits.FindAsync([org, request.Id], ct);
                if (!await db.LlmProviderProfiles.AnyAsync(x => x.Id == request.Id && (x.IsEnabled || row != null), ct))
                    throw new ArgumentException("Choose a configured provider account.");
                if ((row?.Revision ?? 0) != request.ExpectedRevision) throw new InvalidOperationException("The account limit changed. Refresh and try again.");
                if (row == null) db.ProviderInferenceLimits.Add(row = new() { OrganizationId = org, ProviderId = request.Id });
                row.MonthlyUsd = request.MonthlyUsd;
                row.Revision++;
            }
            else throw new ArgumentException("Choose an agent or provider account.");
            var now = DateTimeOffset.UtcNow;
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org, ActorOrganizationUserId = actor,
                EventType = "finance.scope-limit.changed", EntityType = request.Kind, EntityId = request.Id, CreatedAt = now,
                Summary = "Updated monthly inference limit.", MetadataJson = JsonSerializer.Serialize(request) });
            await db.SaveChangesAsync(ct);
            var business = await db.CoreOrganizations.SingleAsync(x => x.Id == org, ct);
            await ResumeAsync(db, org, null, business.InferenceBudgetUsd, now, ct);
            // An unpriced request has no maximum to compare against headroom. Removing its
            // last cap makes it eligible for the ordinary unlimited route on a new lease.
            if (request.MonthlyUsd == null && Terms(business).Amount == null && business.Status is OrganizationStatus.Active or OrganizationStatus.Draft)
            {
                var unpriced = from work in EligibleProviderWaits(db, request.Kind == "Provider" ? request.Id : null)
                    join log in db.AgentRunLogs on work.BudgetWaitReceiptId equals (Guid?)log.Id
                    where work.OrganizationId == org.ToString() && work.BudgetWaitMaximumUsd == null &&
                        (request.Kind != "Agent" || work.BudgetWaitEmployeeId == request.Id) &&
                        db.LlmProviderProfiles.Any(p => p.Id == log.ProviderProfileId && p.IsEnabled)
                    select new { Work = work, log.ProviderProfileId };
                foreach (var wait in await unpriced.ToListAsync(ct))
                {
                    if (await ProviderTermsAsync(db, org, wait.ProviderProfileId, ct) != null ||
                        (await EmployeeAsync(db, org, wait.Work.BudgetWaitEmployeeId, ct))?.InferenceBudgetUsd != null ||
                        await ProjectAsync(db, org, wait.Work.BudgetWaitProjectId, ct) is { } project && Terms(project).Amount.HasValue) continue;
                    await WakeWorkAsync(db, org, wait.Work, now, ct);
                }
            }
            return true;
        }, ct);
}
