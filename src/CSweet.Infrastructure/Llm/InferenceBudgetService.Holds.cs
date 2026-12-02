using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    private const string ReviewedSupplier = "CEO review with supplier receipt";

    private static async Task RequireFinanceAsync(CSweetDbContext db, Guid org, Guid actor, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (!await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == actor, ct) &&
            !await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct))
            throw new UnauthorizedAccessException("A current finance leadership assignment is required.");
    }

    public async Task<InferenceHoldPage> HoldsAsync(Guid org, Guid actor, Guid? project, Guid? employee, bool history, int offset, CancellationToken ct, bool allPeriods = false)
    {
        await using var db = Open();
        await RequireFinanceAsync(db, org, actor, ct);
        if (offset < 0 || project.HasValue && employee.HasValue) throw new ArgumentException("Select one budget and a valid page.");
        var business = await db.CoreOrganizations.AsNoTracking().SingleAsync(x => x.Id == org, ct);
        var limit = Terms(business, await ProjectAsync(db, org, project, ct), await EmployeeAsync(db, org, employee, ct));
        var rows = allPeriods ? db.InferenceSpends.Where(x => x.OrganizationId == org &&
            (!project.HasValue || x.ProjectId == project) && (!employee.HasValue || x.EmployeeId == employee)) : Spending(db, org, limit, DateTimeOffset.UtcNow);
        return await ReadHoldsAsync(db, org, rows, history, offset, 25, ct);
    }

    private static IQueryable<InferenceSpend> OpenHolds(CSweetDbContext db, IQueryable<InferenceSpend> rows) =>
        rows.Where(h => h.SettledUsd == null || h.SettlementSource != ReviewedSupplier &&
            db.InferenceSupplierReceipts.Any(s => s.Id == h.Id && s.ExactUsd != null && s.ExactUsd != h.SettledUsd));

    private static async Task<InferenceHoldPage> ReadHoldsAsync(CSweetDbContext db, Guid org, IQueryable<InferenceSpend> rows,
        bool history, int offset, int take, CancellationToken ct)
    {
        rows = history ? rows.Where(h => h.SettledUsd.HasValue) : OpenHolds(db, rows);
        var query = from h in rows
            join call in db.AgentRunLogs.Where(x => x.OrganizationId == org) on h.RunLogId equals call.Id into calls
            from call in calls.DefaultIfEmpty()
            join price in db.ModelPrices on h.PriceVersionId equals price.Id into prices
            from price in prices.DefaultIfEmpty()
            join receipt in db.InferenceSupplierReceipts on h.Id equals receipt.Id into receipts
            from receipt in receipts.DefaultIfEmpty()
            select new { Hold = h, Supplier = receipt, Price = price, Biller = price == null ? null : price.Provider,
                Model = price == null ? null : price.Model, Employee = db.CoreOrganizationUsers.Where(x => x.Id == h.EmployeeId && x.OrganizationId == org)
                    .Select(x => x.DisplayName).FirstOrDefault(), Project = db.Workstreams.Where(x => x.Id == h.ProjectId && x.OrganizationId == org)
                    .Select(x => x.Name).FirstOrDefault(), Work = call == null ? null : db.CoreWorkTasks.Where(x => x.OrganizationId == org && x.Id == call.WorkItemId)
                    .Select(x => x.Title).FirstOrDefault() ?? db.AgentWorkItems.Where(x => x.OrganizationId == org.ToString() &&
                        x.Id == call.AgentWorkItemId && x.MemoryErasedAt == null).Select(x => x.Name).FirstOrDefault(),
                WorkId = call == null ? null : call.WorkItemId ?? call.AgentWorkItemId,
                Completed = call == null || call.CompletedAt != null, Status = call == null ? null : call.Status,
                Input = call == null || call.MemoryErasedAt != null ? null : call.ReportedInputTokens,
                Output = call == null || call.MemoryErasedAt != null ? null : call.ReportedOutputTokens,
                Cached = call == null || call.MemoryErasedAt != null ? null : call.TokenCachedInputCount,
                Reasoning = call == null || call.MemoryErasedAt != null ? null : call.TokenReasoningCount,
                Superseded = db.InferenceSpends.Any(x => x.RunLogId == h.RunLogId && x.Attempt > h.Attempt),
                LeaseEnded = call != null && db.AgentWorkAttempts.Any(x => x.Id == call.AgentWorkAttemptId && x.FinishedAt != null) };
        var ordered = history ? query.OrderByDescending(x => x.Hold.SettledAt ?? x.Hold.ReservedAt) : query.OrderBy(x => x.Hold.ReservedAt);
        var page = await ordered.ThenBy(x => x.Hold.Id).Skip(offset).Take(take + 1).AsNoTracking().ToListAsync(ct);
        var ids = page.Take(take).Select(x => x.Hold.Id).ToArray();
        var pending = await db.InferenceChargeCorrections.AsNoTracking().Where(x => x.OrganizationId == org && ids.Contains(x.SpendId) &&
            x.Status == ProposalStatus.Pending).ToDictionaryAsync(x => x.SpendId, ct);
        var result = page.Take(take).Select(x =>
        {
            var h = x.Hold;
            var disputed = x.Supplier?.ExactUsd is decimal exact && h.SettledUsd.HasValue && h.SettledUsd != exact && h.SettlementSource != ReviewedSupplier;
            var final = x.Completed || x.Superseded || x.LeaseEnded || x.Supplier != null;
            var hasFinalUsage = !x.Superseded && x.Status == "Completed" && x.Completed && x.Input.HasValue && x.Output.HasValue;
            var reason = disputed ? "The supplier receipt disagrees with the recorded charge."
                : h.SettledUsd.HasValue ? h.SettlementSource ?? "Previously settled"
                : !final ? "Waiting for the provider to finish."
                : !h.ContractMatchesTariff ? "The account’s billing terms do not verify the recorded list price."
                : x.Supplier != null ? "The supplier receipt does not establish an exact charge at the recorded rate."
                : x.Superseded ? "An earlier attempt may have been billed. The final response belongs to a later attempt."
                : !hasFinalUsage ? "The provider’s final usage is missing."
                : "The recorded usage and rate need review.";
            return new InferenceHold(h.Id, h.RunLogId, h.Attempt, x.Biller ?? "Unknown provider", x.Model ?? "Unknown model",
                x.Employee, x.Project, x.Work, x.WorkId, h.MaximumUsd, h.SettledUsd, h.ReservedAt, reason,
                final && (!h.SettledUsd.HasValue || disputed), h.SettlementSource, h.SettledAt, h.PriceVersionId,
                x.Supplier?.SupplierReference, x.Supplier?.ExactUsd, pending.TryGetValue(h.Id, out var proposal) ? CorrectionView(proposal) : null,
                x.Supplier?.InputTokens ?? h.SettlementInputTokens ?? (hasFinalUsage ? x.Input : null),
                x.Supplier?.OutputTokens ?? h.SettlementOutputTokens ?? (hasFinalUsage ? x.Output : null),
                x.Supplier != null ? x.Supplier.CachedTokens : h.SettlementCachedTokens ?? (hasFinalUsage ? x.Cached : null),
                x.Supplier != null ? x.Supplier.ReasoningTokens : h.SettlementReasoningTokens ?? (hasFinalUsage ? x.Reasoning : null),
                x.Price == null ? null : ModelsDevTariff.Read(x.Price.TariffJson)?.Preview(x.Price.ObservedAt), x.Price?.TariffJson);
        }).ToList();
        return new(result, page.Count > take);
    }

    private static ChargeCorrectionView CorrectionView(InferenceChargeCorrection x) =>
        new(x.Id, x.ChargeUsd, x.Evidence, x.Status.ToString(), x.ProposedBy, x.ProposedAt, x.DecidedBy, x.DecidedAt, x.PreviousSettledUsd);

    public async Task<IReadOnlyList<ChargeCorrectionView>> CorrectionHistoryAsync(Guid org, Guid actor, Guid holdId, CancellationToken ct)
    {
        await using var db = Open();
        await RequireFinanceAsync(db, org, actor, ct);
        await FindHoldAsync(db, org, holdId, ct);
        var records = await db.InferenceChargeCorrections.AsNoTracking().Where(x => x.OrganizationId == org && x.SpendId == holdId)
            .OrderByDescending(x => x.ProposedAt).Take(100).ToListAsync(ct);
        return records.Select(CorrectionView).ToList();
    }

    public Task<decimal?> RecheckHoldAsync(Guid org, Guid actor, Guid id, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            await RequireFinanceAsync(db, org, actor, ct);
            var hold = await FindHoldAsync(db, org, id, ct);
            var call = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == hold.RunLogId && x.OrganizationId == org, ct);
            if (call != null) await SettleRetainedAsync(db, hold, call, ct);
            return hold.SettledUsd;
        }, ct);

    public Task<ChargeCorrectionView> ProposeCorrectionAsync(Guid org, Guid actor, Guid id, ProposeChargeCorrection change, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == actor, ct))
                throw new UnauthorizedAccessException("Only the current CFO can propose a correction.");
            if (change.RequestId == Guid.Empty || change.ChargeUsd < 0 || change.ChargeUsd > 1_000_000_000m ||
                string.IsNullOrWhiteSpace(change.Evidence) || change.Evidence.Length > 1000)
                throw new ArgumentException("Enter the final charge in USD and explain the supplier evidence.");
            var evidence = change.Evidence.Trim();
            var prior = await db.InferenceChargeCorrections.FindAsync([change.RequestId], ct);
            if (prior != null)
            {
                if (prior.OrganizationId != org || prior.SpendId != id || prior.ProposedBy != actor ||
                    prior.ChargeUsd != change.ChargeUsd || prior.Evidence != evidence) throw new InvalidOperationException("The request identifier belongs to different terms.");
                return CorrectionView(prior);
            }
            var hold = await FindHoldAsync(db, org, id, ct);
            var supplier = await db.InferenceSupplierReceipts.FindAsync([id], ct);
            if (hold.SettledUsd != null && (supplier?.ExactUsd == null || supplier.ExactUsd == hold.SettledUsd || hold.SettlementSource == ReviewedSupplier))
                throw new InvalidOperationException("This charge is settled.");
            if (supplier == null && await db.AgentRunLogs.AnyAsync(x => x.Id == hold.RunLogId && x.OrganizationId == org && x.CompletedAt == null &&
                !db.AgentWorkAttempts.Any(a => a.Id == x.AgentWorkAttemptId && a.FinishedAt != null), ct) &&
                !await db.InferenceSpends.AnyAsync(x => x.RunLogId == hold.RunLogId && x.Attempt > hold.Attempt, ct))
                throw new InvalidOperationException("The provider attempt is still in progress.");
            if (await db.InferenceChargeCorrections.AnyAsync(x => x.SpendId == id && x.Status == ProposalStatus.Pending, ct))
                throw new InvalidOperationException("A correction is already awaiting a decision.");
            var proposal = new InferenceChargeCorrection { Id = change.RequestId, OrganizationId = org, SpendId = id, PreviousSettledUsd = hold.SettledUsd,
                ChargeUsd = change.ChargeUsd, Evidence = evidence, ProposedBy = actor, ProposedAt = now };
            db.Add(proposal);
            foreach (var ceo in await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).Select(x => x.Id).ToListAsync(ct))
                await NotifyAsync(db, org, ceo, $"charge-review:{proposal.Id:N}", "Review the CFO’s proposed charge",
                    $"The CFO proposes recording {change.ChargeUsd:G29} USD for a provider attempt reserved at {hold.MaximumUsd:G29} USD. Review the evidence in Approvals.", now, ct);
            return CorrectionView(proposal);
        }, ct);

    public Task<ChargeCorrectionView> DecideCorrectionAsync(Guid org, Guid actor, Guid id, bool approve, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!await Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, now).AnyAsync(x => x.Id == actor, ct))
                throw new UnauthorizedAccessException("Only the current CEO can decide a correction.");
            var proposal = await db.InferenceChargeCorrections.SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org, ct)
                ?? throw new ArgumentException("This correction is unavailable.");
            if (actor == proposal.ProposedBy) throw new UnauthorizedAccessException("A separate CEO must decide the proposal.");
            var decision = approve ? ProposalStatus.Approved : ProposalStatus.Rejected;
            if (proposal.Status == decision && proposal.DecidedBy == actor) return CorrectionView(proposal);
            if (proposal.Status != ProposalStatus.Pending) throw new InvalidOperationException("This proposal has already closed.");
            var hold = await FindHoldAsync(db, org, proposal.SpendId, ct);
            if (approve && (hold.SettledUsd != proposal.PreviousSettledUsd ||
                !await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).AnyAsync(x => x.Id == proposal.ProposedBy, ct)))
                throw new InvalidOperationException("The evidence or CFO assignment changed. A fresh review is required.");
            proposal.Status = decision;
            proposal.DecidedBy = actor;
            proposal.DecidedAt = now;
            if (approve)
                await SetChargeAsync(db, hold, proposal.ChargeUsd, await db.InferenceSupplierReceipts.AnyAsync(x => x.Id == hold.Id, ct)
                    ? ReviewedSupplier : "CEO-approved correction", null, ct);
            return CorrectionView(proposal);
        }, ct);
}
