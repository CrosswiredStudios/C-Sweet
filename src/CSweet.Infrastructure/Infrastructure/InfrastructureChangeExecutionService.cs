using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.Core;
using CSweet.Application.Infrastructure;
using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Llm;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Infrastructure;

public sealed class InfrastructureChangeExecutionService(
    CSweetDbContext db,
    IInfrastructureProviderGateway gateway,
    IAuditEventWriter audit) : IInfrastructureChangeExecutionService, IManagedActionExecutor
{
    public const string ActionType = "infrastructure.change";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool CanExecute(string actionType) => actionType == ActionType;

    public async Task<ManagedActionExecutionResult> ExecuteAsync(ActionProposal proposal,
        OrganizationUser approvingActor, CancellationToken cancellationToken = default)
    {
        var receipts = await ExecuteAsync(proposal, cancellationToken);
        return new ManagedActionExecutionResult(proposal.Id, receipts.Count,
            $"Executed {receipts.Count} approved infrastructure operation(s).");
    }

    public async Task<IReadOnlyList<InfrastructureOperationReceipt>> ExecuteAsync(ActionProposal proposal,
        CancellationToken cancellationToken = default)
    {
        if (proposal.ActionType != ActionType)
            throw new InvalidOperationException("The proposal is not an infrastructure change.");
        var envelope = JsonSerializer.Deserialize<InfrastructureChangeEnvelope>(proposal.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The infrastructure proposal payload is invalid.");
        var canonical = JsonSerializer.SerializeToUtf8Bytes(envelope.Change, JsonOptions);
        var hash = Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
        if (!FixedEquals(hash, envelope.PayloadHash))
            throw new InvalidOperationException("The approved infrastructure payload hash does not match its operations.");
        if (envelope.Change.Operations.Any(x => string.IsNullOrWhiteSpace(x.IdempotencyKey)) ||
            envelope.Change.Operations.Select(x => x.IdempotencyKey).Distinct(StringComparer.Ordinal).Count() != envelope.Change.Operations.Count)
            throw new InvalidOperationException("Each approved operation needs a distinct identity.");

        if (proposal.RiskClass == "FiscalWrite")
        {
            if (proposal.Status != ProposalStatus.Approved) throw new InvalidOperationException("This purchase requires approval.");
            if (envelope.AlwaysRequiresApproval && envelope.Change.FiscalImpact is { Currency: "USD", MaximumAmount: >= 0 } fiscal)
                await new InferenceBudgetService(db).TrackApprovedPurchaseAsync(proposal, fiscal.MaximumAmount!.Value, cancellationToken);
        }
        var receipts = new List<InfrastructureOperationReceipt>();
        foreach (var operation in envelope.Change.Operations)
        {
            var externalKey = $"{proposal.Id:N}:{Hash(operation.IdempotencyKey)}";
            var provider = operation.Capability == InfrastructureCapabilityNames.FileTransfer ? null :
                gateway as IInfrastructureOperationReceipts;
            var identity = new ProviderOperation(proposal.OrganizationId, proposal.AgentInstallationId,
                proposal.Id, hash, operation.Capability, externalKey);
            if (provider != null && proposal.Status != ProposalStatus.Approved)
                throw new InvalidOperationException("The provider operation no longer has approval.");
            var record = await db.PluginOperationalStates.SingleOrDefaultAsync(x =>
                x.OrganizationId == proposal.OrganizationId && x.AgentInstallationId == proposal.AgentInstallationId &&
                x.Kind == "infrastructure-operation-receipt" && x.ExternalKey == externalKey, cancellationToken);
            if (record is not null)
            {
                var stored = JsonSerializer.Deserialize<InfrastructureOperationReceipt>(record.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The existing infrastructure receipt is invalid.");
                if (stored.ChangeSetId != proposal.Id || stored.Capability != operation.Capability ||
                    stored.CorrelationId != externalKey)
                    throw new InvalidOperationException("The retained receipt belongs to a different operation.");
                if (stored.Status == "Succeeded")
                {
                    using var payload = JsonDocument.Parse(record.PayloadJson);
                    if (payload.RootElement.TryGetProperty("providerOperation", out var bound) &&
                        bound.Deserialize<ProviderOperation>(JsonOptions) != identity)
                        throw Hold(identity);
                    receipts.Add(stored);
                    continue;
                }
                // Never submit from this branch. Older writes without a provider binding stay on hold.
                if (provider == null || stored.Status is not ("Started" or "ReconciliationRequired") ||
                    stored.SanitizedResult.ValueKind != JsonValueKind.Object ||
                    !stored.SanitizedResult.TryGetProperty("operation", out var original) ||
                    original.Deserialize<ProviderOperation>(JsonOptions) != identity)
                    throw Hold(identity);
                JsonElement confirmed;
                try
                {
                    confirmed = RequireCommit(identity, await provider.FindCommittedAsync(identity, cancellationToken));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (stored.Status == "Started")
                        await RecordHoldAsync(record, identity, stored.StartedAt, ex, cancellationToken);
                    throw Hold(identity);
                }
                receipts.Add(await CompleteAsync(record, identity, stored.StartedAt, confirmed, true, cancellationToken));
                continue;
            }

            var started = DateTimeOffset.UtcNow;
            var monthStart = new DateTimeOffset(started.Year, started.Month, 1, 0, 0, 0, TimeSpan.Zero);
            if (proposal.RiskClass == "FiscalWrite" && !envelope.AlwaysRequiresApproval &&
                (envelope.Change.ExpiresAt <= started || !await db.BudgetReservations.AnyAsync(x => x.Id == proposal.Id &&
                    x.OrganizationId == proposal.OrganizationId && x.Status == BudgetReservationStatus.Active && x.CreatedAt >= monthStart, cancellationToken)))
                throw new InvalidOperationException("This purchase authorization is no longer active. Request a new quote.");
            var receiptId = Guid.NewGuid();
            record = new PluginOperationalState
            {
                Id = receiptId, OrganizationId = proposal.OrganizationId,
                AgentInstallationId = proposal.AgentInstallationId, Kind = "infrastructure-operation-receipt",
                ExternalKey = externalKey, Revision = 1, CreatedAt = started, UpdatedAt = started,
                PayloadJson = JsonSerializer.Serialize(new InfrastructureOperationReceipt(
                    receiptId, proposal.Id, operation.Capability, "Started",
                    JsonSerializer.SerializeToElement(new { operation = provider == null ? null : identity }, JsonOptions),
                    null, null, externalKey, started, started), JsonOptions)
            };
            db.PluginOperationalStates.Add(record);
            await db.SaveChangesAsync(cancellationToken);

            JsonElement result;
            try
            {
                if (operation.Capability == InfrastructureCapabilityNames.FileTransfer)
                {
                    var transfer = operation.Input.Deserialize<InfrastructureFileTransferRequest>(JsonOptions)
                        ?? throw new InvalidOperationException("The approved file-transfer input is invalid.");
                    result = JsonSerializer.SerializeToElement(await gateway.TransferAsync(
                        proposal.OrganizationId, proposal.AgentInstallationId, transfer, cancellationToken), JsonOptions);
                }
                else if (provider != null)
                {
                    result = RequireCommit(identity, await provider.SubmitApprovedAsync(identity, operation.Input, cancellationToken));
                }
                else
                {
                    result = await gateway.InvokeApprovedAsync(proposal.OrganizationId,
                        proposal.AgentInstallationId, operation.Capability, operation.Input, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await RecordHoldAsync(record, identity, started, exception, cancellationToken);
                throw Hold(identity);
            }
            // An audit or response failure after the save must never demote a committed receipt.
            receipts.Add(await CompleteAsync(record, identity, started, result, false, cancellationToken));
        }
        return receipts;
    }

    private async Task RecordHoldAsync(PluginOperationalState record, ProviderOperation identity,
        DateTimeOffset started, Exception exception, CancellationToken token)
    {
        var failed = new InfrastructureOperationReceipt(record.Id, identity.ProposalId, identity.Capability,
            "ReconciliationRequired", JsonSerializer.SerializeToElement(new
            {
                error = "provider_result_ambiguous",
                operation = identity.Capability != InfrastructureCapabilityNames.FileTransfer &&
                    gateway is IInfrastructureOperationReceipts ? identity : null,
                responsibleInstallationId = identity.InstallationId,
                message = "Check the provider receipt for this operation. Do not resubmit."
            }, JsonOptions), null, null, identity.CorrelationId, started, DateTimeOffset.UtcNow);
        record.PayloadJson = JsonSerializer.Serialize(failed, JsonOptions);
        record.Revision++;
        record.UpdatedAt = failed.CompletedAt;
        await db.SaveChangesAsync(token);
        await audit.WriteAsync("infrastructure.operation.reconciliation-required", nameof(ActionProposal), identity.ProposalId,
            "An approved infrastructure operation requires state reconciliation.",
            JsonSerializer.Serialize(new { identity.OrganizationId, AgentInstallationId = identity.InstallationId,
                proposalId = identity.ProposalId, identity.Capability, identity.CorrelationId, errorType = exception.GetType().Name }), token);
    }

    private static InvalidOperationException Hold(ProviderOperation operation) =>
        new($"Provider result uncertain. Installation {operation.InstallationId:D} must reconcile operation {operation.CorrelationId}. Do not resubmit.");

    private static JsonElement RequireCommit(ProviderOperation operation, ProviderCommit? proof)
    {
        if (proof?.Operation != operation || string.IsNullOrWhiteSpace(proof.ReceiptId) ||
            proof.SanitizedResult.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw Hold(operation);
        return JsonSerializer.SerializeToElement(proof, JsonOptions);
    }

    private async Task<InfrastructureOperationReceipt> CompleteAsync(PluginOperationalState record, ProviderOperation identity,
        DateTimeOffset started, JsonElement result, bool reconciled, CancellationToken token)
    {
        var completed = DateTimeOffset.UtcNow;
        var receipt = new InfrastructureOperationReceipt(record.Id, identity.ProposalId, identity.Capability,
            "Succeeded", result, null, Hash(result.GetRawText()), identity.CorrelationId, started, completed);
        var payload = JsonSerializer.SerializeToNode(receipt, JsonOptions)!;
        payload["providerOperation"] = JsonSerializer.SerializeToNode(identity, JsonOptions);
        record.PayloadJson = payload.ToJsonString(JsonOptions);
        record.Revision++;
        record.UpdatedAt = completed;
        await db.SaveChangesAsync(token);
        await audit.WriteAsync("infrastructure.operation.succeeded", nameof(ActionProposal), identity.ProposalId,
            $"Confirmed approved infrastructure capability {identity.Capability}.",
            JsonSerializer.Serialize(new { identity.OrganizationId, AgentInstallationId = identity.InstallationId,
                proposalId = identity.ProposalId, identity.Capability, receipt.CorrelationId, reconciled }), token);
        return receipt;
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static bool FixedEquals(string left, string right)
    {
        var a = Encoding.ASCII.GetBytes(left.ToLowerInvariant());
        var b = Encoding.ASCII.GetBytes(right.ToLowerInvariant());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
