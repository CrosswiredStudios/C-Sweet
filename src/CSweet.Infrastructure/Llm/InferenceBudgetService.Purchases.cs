using CSweet.Application.Infrastructure;
using CSweet.Domain.Core;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.Infrastructure.Llm;

public sealed partial class InferenceBudgetService
{
    // The checkout link needs separate supplier consent. Record its verified quote as a
    // commitment until the owner reconciles the actual receipt or releases the reservation.
    public Task<ActionProposal> SavePurchaseProposalAsync(ActionProposal proposal, InfrastructureChangeEnvelope envelope,
        decimal? verifiedUsd, CancellationToken ct) => ChangeAsync(proposal.OrganizationId, async db =>
    {
        var org = proposal.OrganizationId;
        var replay = await db.ActionProposals.SingleOrDefaultAsync(x => x.OrganizationId == org &&
            x.AgentInstallationId == proposal.AgentInstallationId && x.IdempotencyKey == proposal.IdempotencyKey, ct);
        if (replay != null) return replay;
        var now = DateTimeOffset.UtcNow;
        var month = MonthStart(now);
        var allowance = await db.Budgets.SingleOrDefaultAsync(x => x.OrganizationId == org && x.MonthlyPurchaseAllowance && x.IsActive, ct);
        if (allowance != null && verifiedUsd is > 0 && envelope.Change.ExpiresAt > now &&
            envelope.Change.FiscalImpact is { HasFiscalImpact: true, Recurring: false, Currency: "USD" } fiscal &&
            fiscal.MaximumAmount == verifiedUsd && fiscal.MinimumAmount == verifiedUsd)
        {
            var employee = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org &&
                x.AgentInstallationId == proposal.AgentInstallationId && x.EmployeeType == EmployeeType.Agent && x.IsActive && x.ArchivedAt == null, ct);
            var used = await db.BudgetReservations.Where(x => x.OrganizationId == org && x.BudgetId == allowance.Id &&
                x.CreatedAt >= month && x.CreatedAt < month.AddMonths(1) && (x.Status == BudgetReservationStatus.Committed ||
                x.Status == BudgetReservationStatus.Active && x.ExpiresAt > now)).SumAsync(x => x.Amount, ct);
            if (employee != null && used + verifiedUsd <= allowance.LimitAmount)
            {
                proposal.Status = ProposalStatus.Approved;
                proposal.DecidedAt = now;
                proposal.PayloadJson = JsonSerializer.Serialize(envelope with { ApprovalRoute = [], AlwaysRequiresApproval = false }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                db.BudgetReservations.Add(new() { Id = proposal.Id, OrganizationId = org, BudgetId = allowance.Id, EmployeeId = employee.Id,
                    Amount = verifiedUsd.Value, Currency = "USD", Purpose = PurchasePurpose(proposal), IdempotencyKey = $"purchase:{proposal.Id:N}",
                    CreatedAt = now, ExpiresAt = DateTimeOffset.MaxValue });
            }
        }
        db.ActionProposals.Add(proposal);
        return proposal;
    }, ct);

    private static string PurchasePurpose(ActionProposal proposal) => proposal.Summary.Length > 1024 ? proposal.Summary[..1024] : proposal.Summary;

    // Human-approved purchases have their own receipt ledger. They do not consume the
    // separate allowance for automatic approvals.
    public Task<bool> TrackApprovedPurchaseAsync(ActionProposal proposal, decimal maximum, CancellationToken ct) =>
        ChangeAsync(proposal.OrganizationId, async db =>
        {
            if (await db.BudgetReservations.AnyAsync(x => x.Id == proposal.Id, ct)) return false;
            var now = DateTimeOffset.UtcNow;
            var org = proposal.OrganizationId;
            var ledger = await db.Budgets.FirstOrDefaultAsync(x => x.OrganizationId == org && x.MonthlyPurchaseAllowance && !x.IsActive, ct);
            if (ledger == null) db.Budgets.Add(ledger = new() { Id = Guid.NewGuid(), OrganizationId = org,
                MonthlyPurchaseAllowance = true, IsActive = false, PeriodStart = now, PeriodEnd = DateTimeOffset.MaxValue });
            var employee = await db.CoreOrganizationUsers.Where(x => x.OrganizationId == org && x.AgentInstallationId == proposal.AgentInstallationId)
                .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            db.BudgetReservations.Add(new() { Id = proposal.Id, BudgetId = ledger.Id, OrganizationId = org, EmployeeId = employee,
                Amount = maximum, Currency = "USD", Purpose = PurchasePurpose(proposal), IdempotencyKey = $"purchase:{proposal.Id:N}",
                CreatedAt = now, ExpiresAt = DateTimeOffset.MaxValue });
            return true;
        }, ct);

    public Task<bool> ReconcilePurchaseAsync(Guid org, Guid actor, Guid id, PurchaseReceipt receipt, CancellationToken ct) => ChangeAsync(org, async db =>
    {
        await RequireTestCeoAsync(db, org, actor, ct);
        if (!BusinessFinance.ValidAmount(receipt.PaidUsd) || string.IsNullOrWhiteSpace(receipt.Reference) || receipt.Reference.Length > 200)
            throw new ArgumentException("Enter the supplier receipt reference or cancellation reason.");
        var hold = await db.BudgetReservations.SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org &&
            db.Budgets.Any(b => b.Id == x.BudgetId && b.MonthlyPurchaseAllowance), ct) ?? throw new ArgumentException("Unknown purchase.");
        var status = receipt.PaidUsd.HasValue ? BudgetReservationStatus.Committed : BudgetReservationStatus.Released;
        if (hold.Status != BudgetReservationStatus.Active)
        {
            if (hold.Status == status && (receipt.PaidUsd == null || hold.Amount == receipt.PaidUsd)) return true;
            throw new InvalidOperationException("This purchase has already been reconciled.");
        }
        // A late receipt still belongs to the original authorization month.
        hold.Status = status;
        hold.Amount = receipt.PaidUsd ?? hold.Amount;
        db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org, ActorOrganizationUserId = actor,
            CreatedAt = DateTimeOffset.UtcNow, EventType = "finance.purchase.reconciled", EntityType = nameof(BudgetReservation),
            EntityId = id, Summary = status.ToString(), MetadataJson = JsonSerializer.Serialize(receipt) });
        return true;
    }, ct);
}
