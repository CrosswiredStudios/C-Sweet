using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    private static async Task<decimal?> ExactChargeAsync(CSweetDbContext db, InferenceSpend hold, string? model, AgentRunLog usage, CancellationToken ct)
    {
        var price = await db.ModelPrices.FindAsync([hold.PriceVersionId], ct);
        if (!hold.ContractMatchesTariff || price == null || price.Model != model) return null;
        var charge = ModelsDevTariff.Read(price.TariffJson)?.Estimate(usage);
        return charge?.Low is decimal exact && charge.Value.High == exact ? exact : null;
    }

    internal static async Task<bool> SettleRetainedAsync(CSweetDbContext db, InferenceSpend hold, AgentRunLog call, CancellationToken ct)
    {
        if (hold.SettledUsd.HasValue || call.MemoryErasedAt.HasValue || call.Id != hold.RunLogId || call.OrganizationId != hold.OrganizationId ||
            call.Status != "Completed" || call.CompletedAt == null || call.ProviderStartedAt == null ||
            call.ReportedInputTokens == null || call.ReportedOutputTokens == null ||
            await db.InferenceSpends.AnyAsync(x => x.RunLogId == call.Id && x.Attempt > hold.Attempt, ct)) return false;
        var usage = new AgentRunLog { ProviderStartedAt = hold.ReservedAt, ReportedInputTokens = call.ReportedInputTokens,
            ReportedOutputTokens = call.ReportedOutputTokens, TokenCachedInputCount = call.TokenCachedInputCount, TokenReasoningCount = call.TokenReasoningCount };
        var supplier = await db.InferenceSupplierReceipts.FindAsync([hold.Id], ct);
        if (supplier != null && (supplier.InputTokens != usage.ReportedInputTokens || supplier.OutputTokens != usage.ReportedOutputTokens ||
            supplier.CachedTokens != usage.TokenCachedInputCount || supplier.ReasoningTokens != usage.TokenReasoningCount)) return false;
        if (await ExactChargeAsync(db, hold, call.Model, usage, ct) is not decimal exact) return false;
        await SetChargeAsync(db, hold, exact, "Recorded usage", usage, ct);
        return true;
    }

    private static async Task SetChargeAsync(CSweetDbContext db, InferenceSpend hold, decimal actual, string source, AgentRunLog? usage, CancellationToken ct)
    {
        var previous = hold.SettledUsd ?? hold.MaximumUsd;
        var now = DateTimeOffset.UtcNow;
        hold.SettledUsd = actual;
        hold.SettledAt = now;
        hold.SettlementSource = source;
        if (usage != null)
        {
            hold.SettlementInputTokens = usage.ReportedInputTokens;
            hold.SettlementOutputTokens = usage.ReportedOutputTokens;
            hold.SettlementCachedTokens = usage.TokenCachedInputCount;
            hold.SettlementReasoningTokens = usage.TokenReasoningCount;
        }
        foreach (var pending in await db.InferenceChargeCorrections.Where(x => x.SpendId == hold.Id && x.Status == ProposalStatus.Pending).ToListAsync(ct))
        {
            if (pending.Status != ProposalStatus.Pending) continue;
            pending.Status = ProposalStatus.Cancelled;
            pending.DecidedAt = now;
        }
        if (actual >= previous || !await db.AgentWorkItems.AnyAsync(x => x.OrganizationId == hold.OrganizationId.ToString() &&
            x.Status == AgentWorkStatus.WaitingForBudget, ct)) return;
        var business = await db.CoreOrganizations.FindAsync([hold.OrganizationId], ct);
        if (business?.Status is OrganizationStatus.Active or OrganizationStatus.Draft)
            await ResumeAsync(db, business.Id, null, business.InferenceBudgetUsd, now, ct);
    }

    // The API authenticates the billing adapter for this organization and provider before calling this method.
    public Task<decimal?> AcceptSupplierReceiptAsync(Guid org, Guid provider, Guid holdId, SupplierUsageReceipt receipt, CancellationToken ct) =>
        ChangeAsync(org, async db =>
        {
            if (string.IsNullOrWhiteSpace(receipt.SupplierReference) || receipt.SupplierReference.Length > 200 ||
                string.IsNullOrWhiteSpace(receipt.Model) || receipt.InputTokens < 0 || receipt.OutputTokens < 0 ||
                receipt.CachedTokens < 0 || receipt.CachedTokens > receipt.InputTokens || receipt.ReasoningTokens < 0 ||
                receipt.ReasoningTokens > receipt.OutputTokens) throw new ArgumentException("Supply a final receipt with valid token counts and a supplier reference.");
            var hold = await FindHoldAsync(db, org, holdId, ct);
            if (!await db.AgentRunLogs.AnyAsync(x => x.Id == hold.RunLogId && x.OrganizationId == org && x.ProviderProfileId == provider, ct) ||
                !await db.ModelPrices.AnyAsync(x => x.Id == hold.PriceVersionId && x.Model == receipt.Model, ct))
                throw new ArgumentException("The receipt does not match this provider attempt.");
            var reference = receipt.SupplierReference.Trim();
            var existing = await db.InferenceSupplierReceipts.SingleOrDefaultAsync(x => x.OrganizationId == org && x.ProviderProfileId == provider &&
                x.SupplierReference == reference, ct);
            if (existing != null)
            {
                if (existing.Id != holdId || existing.InputTokens != receipt.InputTokens || existing.OutputTokens != receipt.OutputTokens ||
                    existing.CachedTokens != receipt.CachedTokens || existing.ReasoningTokens != receipt.ReasoningTokens)
                    throw new InvalidOperationException("This supplier reference already identifies different evidence.");
                return hold.SettledUsd;
            }
            if (await db.InferenceSupplierReceipts.AnyAsync(x => x.Id == holdId, ct))
                throw new InvalidOperationException("The attempt already has a different final supplier receipt.");
            var usage = new AgentRunLog { ProviderStartedAt = hold.ReservedAt, ReportedInputTokens = receipt.InputTokens,
                ReportedOutputTokens = receipt.OutputTokens, TokenCachedInputCount = receipt.CachedTokens, TokenReasoningCount = receipt.ReasoningTokens };
            var exact = await ExactChargeAsync(db, hold, receipt.Model, usage, ct);
            var now = DateTimeOffset.UtcNow;
            db.InferenceSupplierReceipts.Add(new() { Id = hold.Id, OrganizationId = org, ProviderProfileId = provider,
                SupplierReference = reference, ReceivedAt = now, InputTokens = receipt.InputTokens, OutputTokens = receipt.OutputTokens,
                CachedTokens = receipt.CachedTokens, ReasoningTokens = receipt.ReasoningTokens, ExactUsd = exact });
            if (exact.HasValue && hold.SettledUsd == null)
                await SetChargeAsync(db, hold, exact.Value, "Supplier receipt", usage, ct);
            else
            {
                // A decision must be reviewed against the latest evidence, even when the receipt is ambiguous.
                foreach (var pending in await db.InferenceChargeCorrections.Where(x => x.SpendId == hold.Id && x.Status == ProposalStatus.Pending).ToListAsync(ct))
                { pending.Status = ProposalStatus.Cancelled; pending.DecidedAt = now; }
                if (exact != null && exact != hold.SettledUsd)
                {
                    var cfo = await Officers(db, org, LeadershipPositionKeys.ChiefFinancialOfficer, now).FirstOrDefaultAsync(ct);
                    if (cfo != null) await NotifyAsync(db, org, cfo.Id, $"charge-dispute:{hold.Id:N}", "A supplier receipt differs from the recorded charge",
                        "Open reserved charges in Approvals to review the supplier evidence.", now, ct);
                }
            }
            return hold.SettledUsd;
        }, ct);

    private static async Task<InferenceSpend> FindHoldAsync(CSweetDbContext db, Guid org, Guid id, CancellationToken ct) =>
        await db.InferenceSpends.SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org, ct)
            ?? throw new ArgumentException("This charge is unavailable in this business.");
}
