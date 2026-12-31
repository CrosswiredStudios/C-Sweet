using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Application.Core;
using CSweet.Infrastructure.Core;
using CSweet.Contracts.Core;
using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Agent.SDK;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

public sealed class PluginOperationsCapabilityHandler(
    CSweetDbContext db,
    IAuditEventWriter audit,
    IEnumerable<IManagedActionExecutor>? executors = null,
    ConnectorPlanService? connectorPlans = null,
    CSweet.Infrastructure.Marketing.CampaignStudioService? studio = null) : IPlatformCapabilityHandler
{
    public const string ManagedAction = "platform.managed-action.execute.v1";
    public const string ManagedActionDecide = "platform.managed-action.decide.v1";
    public const string ManagedActionApprovalRequestedEvent = "com.csweet.managed-action.approval-requested.v1";
    public const string EngagementInbox = "platform.engagement-inbox.upsert.v1";
    public const string MetricSnapshot = "platform.metric-snapshot.write.v1";
    public const string SyncCheckpoint = "platform.synchronization-checkpoint.v1";
    public const string AgentOperatingStateRead = "platform.agent-operating-state.read.v1";
    public const string AgentOperatingStateWrite = "platform.agent-operating-state.write.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlySet<string> Capabilities = new HashSet<string>(StringComparer.Ordinal)
        { ProjectApprovalGovernance.ReadCapability, ProjectApprovalGovernance.DecideCapability, ManagedAction, ManagedActionDecide, EngagementInbox, MetricSnapshot, SyncCheckpoint,
            AgentOperatingStateRead, AgentOperatingStateWrite, PublicationQueue.Capability };

    public bool CanHandle(string capability) => Capabilities.Contains(capability);

    public async IAsyncEnumerable<CapabilityResult> HandleAsync(AgentSession session, RequestCapability request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(session.BusinessId, out var organizationId) ||
            !Guid.TryParse(session.InstallationId, out var installationId))
        {
            yield return Failure(request.RequestId, "The installation identity is invalid.");
            yield break;
        }
        CapabilityResult result;
        if (request.Capability is ProjectApprovalGovernance.ReadCapability or ProjectApprovalGovernance.DecideCapability &&
            session.Grant.RequestedCapabilities?.Contains(request.Capability, StringComparer.Ordinal) != true)
        {
            yield return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, "The installation is not granted this project review capability.");
            yield break;
        }
        if (!CanHandle(request.Capability))
        {
            yield return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                "The requested operation is not supported by this handler.");
            yield break;
        }
        try
        {
            result = request.Capability == PublicationQueue.Capability
                ? studio != null && session.Grant.RequestedCapabilities?.Contains(request.Capability) == true
                    ? Success(request.RequestId, await studio.Broker(organizationId, installationId,
                        JsonSerializer.Deserialize<PublicationRequest>(request.Payload.Span, JsonOptions)
                            ?? throw new ArgumentException("A publication request is required."), cancellationToken))
                    : Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, "Publication access is not granted.")
                : request.Capability is ProjectApprovalGovernance.ReadCapability or ProjectApprovalGovernance.DecideCapability
                ? await HandleProjectApprovalAsync(request, organizationId, installationId, cancellationToken)
                : request.Capability == AgentOperatingStateRead
                ? await ReadOperatingStateAsync(request, organizationId, installationId, cancellationToken)
                : request.Capability == AgentOperatingStateWrite
                    ? await WriteOperatingStateAsync(request, organizationId, installationId, session.RuntimeInstanceId, cancellationToken)
                : request.Capability == ManagedAction
                    ? Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                        "Caller-defined action authorization is unavailable. Use a declared connector operation and an exact approved action.")
                : request.Capability == ManagedActionDecide
                    ? await HandleManagedActionDecisionAsync(request, organizationId, installationId, cancellationToken)
                : request.Capability == EngagementInbox
                    ? await HandleEngagementAsync(request, organizationId, installationId, cancellationToken)
                    : await HandleStateAsync(request, organizationId, installationId, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or DbUpdateConcurrencyException)
        {
            result = Failure(request.RequestId, exception.Message);
        }
        yield return result;
    }

    private async Task<CapabilityResult> ReadOperatingStateAsync(
        RequestCapability request,
        Guid organizationId,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Deserialize<AgentOperatingStateReadRequest>(request.Payload.Span, JsonOptions)
            ?? throw new JsonException("The operating-state read payload is empty.");
        AgentOperatingStateValidation.Validate(input);
        var state = await db.PluginOperationalStates.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == installationId &&
            x.Kind == "agent-operating-state" && x.ExternalKey == input.StateKey, cancellationToken);
        var runtime = await db.ExecutionWorkloadAssignments.AsNoTracking()
            .Where(x => x.AgentRuntimeInstance != null && x.AgentRuntimeInstance.AgentInstallationId == installationId &&
                x.Status == CSweet.Domain.Setup.ExecutionAssignmentStatus.Running)
            .OrderByDescending(x => x.QueuedAt).Select(x => x.SpecificationJson).FirstOrDefaultAsync(cancellationToken);
        var spec = runtime is null ? null : JsonSerializer.Deserialize<CSweet.Office.Contracts.Workloads.RuntimeWorkloadSpecification>(runtime);
        return Success(request.RequestId, new AgentOperatingStateReadResponse(
            state is null ? null : ToOperatingStateResponse(state))
        {
            RuntimeNetworkMode = spec?.NetworkPolicy?.Mode ?? "restricted",
            ExpectedRuntimeTools = spec?.EnvironmentProfile == "software-development-polyglot-v1"
                ? ["node", "npm", "npx", "dotnet", "python3", "git", "curl"] : []
        });
    }

    private async Task<CapabilityResult> WriteOperatingStateAsync(
        RequestCapability request,
        Guid organizationId,
        Guid installationId,
        string runtimeId,
        CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Deserialize<AgentOperatingStateWriteRequest>(request.Payload.Span, JsonOptions)
            ?? throw new JsonException("The operating-state write payload is empty.");
        AgentOperatingStateValidation.Validate(input);
        if (input.StateKey == RuntimeChecks.StateKey &&
            (!Guid.TryParse(runtimeId, out var instance) || input.SchemaId != RuntimeChecks.Schema ||
             input.SchemaVersion != 1 || input.Status != "Active" ||
             input.Payload.Deserialize<RuntimeChecks>(JsonOptions)?.Matches(instance) != true ||
             !await db.AgentRuntimeInstances.AsNoTracking().AnyAsync(x => x.Id == instance &&
                 x.AgentInstallationId == installationId && x.DeliveryBuildId == null &&
                 x.Status == AgentRuntimeStatus.Running, cancellationToken)))
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied,
                "Worker checks must describe the connected installation's running instance.");
        var content = MutationContent.Digest(new { input.SchemaId, input.SchemaVersion, input.Status,
            input.SourceRevisions, input.ConditionCodes, input.DecisionFingerprint, input.OpenCommitmentCorrelations, input.Payload });
        var resource = "agent-state:" + MutationContent.Digest(input.StateKey);
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var receipt = await db.DurableMutationReceipts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.PrincipalId == installationId && x.ResourceKey == resource &&
            x.MutationKey == input.IdempotencyKey, cancellationToken);
        if (receipt is not null)
            return receipt.ContentDigest == content
                ? Success(request.RequestId, JsonSerializer.Deserialize<AgentOperatingStateResponse>(receipt.ResultJson, JsonOptions)!)
                : Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, "idempotency.content_mismatch: This mutation identity already binds different state content.");
        var state = await db.PluginOperationalStates.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == installationId &&
            x.Kind == "agent-operating-state" && x.ExternalKey == input.StateKey, cancellationToken);
        if (state is not null)
        {
            var stored = JsonSerializer.Deserialize<StoredAgentOperatingState>(state.PayloadJson, JsonOptions);
            if (stored is not null && string.Equals(stored.IdempotencyKey, input.IdempotencyKey, StringComparison.Ordinal))
            {
                var previousContent = MutationContent.Digest(new { stored.SchemaId, stored.SchemaVersion, stored.Status,
                    stored.SourceRevisions, stored.ConditionCodes, stored.DecisionFingerprint, stored.OpenCommitmentCorrelations, stored.Payload });
                if (previousContent != content)
                    return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, "idempotency.content_mismatch: The retained mutation binds different state content.");
                return Success(request.RequestId, ToOperatingStateResponse(state));
            }
            if (input.ExpectedRevision != state.Revision)
                return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict,
                    $"Expected operating-state revision {input.ExpectedRevision?.ToString() ?? "none"}; current revision is {state.Revision}.");
        }
        else if (input.ExpectedRevision is not null and not 0)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict,
                "The operating-state record does not exist at the expected revision.");
        }

        var now = DateTimeOffset.UtcNow;
        if (state is null)
        {
            state = new PluginOperationalState
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, AgentInstallationId = installationId,
                Kind = "agent-operating-state", ExternalKey = input.StateKey, CreatedAt = now
            };
            db.PluginOperationalStates.Add(state);
        }
        state.Revision++;
        state.PayloadJson = JsonSerializer.Serialize(new StoredAgentOperatingState(
            input.SchemaId, input.SchemaVersion, input.Status, input.SourceRevisions,
            input.ConditionCodes, input.DecisionFingerprint, input.OpenCommitmentCorrelations,
            input.AttentionReviewId, input.Payload.Clone(), input.IdempotencyKey), JsonOptions);
        state.UpdatedAt = now;
        try
        {
            db.DurableMutationReceipts.Add(new() { Id = Guid.NewGuid(), OrganizationId = organizationId, PrincipalId = installationId,
                ResourceKey = resource, MutationKey = input.IdempotencyKey, ContentDigest = content,
                ResultJson = JsonSerializer.Serialize(ToOperatingStateResponse(state), JsonOptions), CreatedAt = now });
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict,
                "The operating-state record changed during this review. Reread authoritative state and reassess.");
        }
        catch (DbUpdateException)
        {
            // Concurrent first writers can race on the scoped unique key. Treat that
            // the same as a compare-and-swap conflict instead of leaking persistence details.
            return Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict,
                "The operating-state record was created by another review. Reread authoritative state and reassess.");
        }
        await audit.WriteAsync("agent.operating-state.updated", nameof(PluginOperationalState), state.Id,
            $"Updated operating state '{state.ExternalKey}' to revision {state.Revision}.", cancellationToken: cancellationToken);
        return Success(request.RequestId, ToOperatingStateResponse(state));
    }

    internal static AgentOperatingStateResponse ToOperatingStateResponse(PluginOperationalState state)
    {
        var stored = JsonSerializer.Deserialize<StoredAgentOperatingState>(state.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The persisted operating state is invalid.");
        return new AgentOperatingStateResponse(
            state.Id, state.ExternalKey, stored.SchemaId, stored.SchemaVersion, stored.Status,
            stored.SourceRevisions, stored.ConditionCodes, stored.DecisionFingerprint,
            stored.OpenCommitmentCorrelations, stored.AttentionReviewId, stored.Payload,
            state.Revision, state.CreatedAt, state.UpdatedAt);
    }

    private async Task<CapabilityResult> HandleManagedActionDecisionAsync(RequestCapability request,
        Guid organizationId, Guid approverInstallationId, CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Deserialize<ManagedActionDecisionInput>(request.Payload.Span, JsonOptions)
            ?? throw new JsonException("The managed action decision payload is empty.");
        if (input.ProposalId == Guid.Empty || string.IsNullOrWhiteSpace(input.DecisionIdempotencyKey) ||
            input.DecisionIdempotencyKey.Length > 160 || input.ResourceId?.Length > 512 ||
            input.Decision is not ("Approve" or "Request revision" or "Reject"))
            throw new InvalidOperationException("The managed action decision is invalid.");
        var approver = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == approverInstallationId && x.IsActive,
            cancellationToken) ?? throw new InvalidOperationException("The approver agent employee was not found.");
        var proposal = await db.ActionProposals.SingleOrDefaultAsync(x =>
            x.Id == input.ProposalId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new InvalidOperationException("The managed action proposal was not found.");
        if (proposal.ActionType == ConnectorActionApprovalService.ActionType)
        {
            var service = new ConnectorActionApprovalService(db, connectorPlans ?? new ConnectorPlanService(db), audit);
            var status = await service.DecideAsync(organizationId, approver.Id,
                new DecideManagedAgentActionRequest(input.ProposalId,
                    input.Decision == "Request revision" ? "RequestRevision" : input.Decision,
                    input.Comment, input.PayloadHash, input.ExpectedRevision, input.ActionIdempotencyKey,
                    input.DecisionIdempotencyKey, input.ResourceId), cancellationToken);
            return Success(request.RequestId, new { proposal.Id, status, executionPending = status == "Approved" });
        }
        if (proposal.ActionType == ProjectApprovalReader.ActionType)
        {
            if (input.ExpectedRevision.HasValue || input.ResourceId is not null)
                throw new InvalidOperationException("The project creation binding changed after review.");
            await new ProjectApprovalGovernance(db).DecideAsync(approver, new(input.ProposalId,
                input.Decision == "Request revision" ? "RequestRevision" : input.Decision, input.Comment ?? "",
                input.PayloadHash, input.ActionIdempotencyKey, input.DecisionIdempotencyKey), executors ?? [], cancellationToken);
            return Success(request.RequestId, new { proposal.Id, status = proposal.Status.ToString() });
        }
        var requestingAgent = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.AgentInstallationId == proposal.AgentInstallationId && x.IsActive,
            cancellationToken);
        var configurationJson = await db.AgentInstallationConfigurations.AsNoTracking()
            .Where(x => x.AgentInstallationId == proposal.AgentInstallationId).Select(x => x.SettingsJson)
            .SingleOrDefaultAsync(cancellationToken);
        var approvalMode = ReadApprovalMode(configurationJson);
        var authorized = approvalMode == "Manager Approval"
            ? requestingAgent?.ReportsToOrganizationUserId == approver.Id
            : approver.PermissionLevel == OrganizationPermissionLevel.Owner;
        if (!authorized) throw new InvalidOperationException("This agent is not the proposal's assigned approver.");
        using var storedPayload = JsonDocument.Parse(proposal.PayloadJson);
        var root = storedPayload.RootElement;
        var payloadHash = root.GetProperty("payloadHash").GetString();
        var actionKey = root.GetProperty("idempotencyKey").GetString();
        var resourceId = root.TryGetProperty("resourceId", out var resourceNode) &&
            resourceNode.ValueKind == JsonValueKind.String ? resourceNode.GetString() : null;
        var revision = root.TryGetProperty("expectedRevision", out var revisionNode) &&
            revisionNode.ValueKind == JsonValueKind.Number ? revisionNode.GetInt64() : (long?)null;
        if (!string.Equals(payloadHash, input.PayloadHash, StringComparison.Ordinal) ||
            !string.Equals(actionKey, input.ActionIdempotencyKey, StringComparison.Ordinal) ||
            !string.Equals(resourceId, input.ResourceId, StringComparison.Ordinal) || revision != input.ExpectedRevision)
            throw new InvalidOperationException("The managed action changed after it was reviewed.");
        var receipt = await db.PluginOperationalStates.SingleOrDefaultAsync(x =>
            x.AgentInstallationId == proposal.AgentInstallationId && x.Kind == "managed-action-decision" &&
            x.ExternalKey == input.DecisionIdempotencyKey, cancellationToken);
        var receiptJson = JsonSerializer.Serialize(new { input.ProposalId, input.Decision, input.PayloadHash,
            input.ResourceId, input.ExpectedRevision, input.ActionIdempotencyKey }, JsonOptions);
        if (receipt is not null)
        {
            if (!string.Equals(receipt.PayloadJson, receiptJson, StringComparison.Ordinal))
                throw new InvalidOperationException("The decision idempotency key is bound to different content.");
            return Success(request.RequestId, new { proposal.Id, status = proposal.Status.ToString(), idempotent = true });
        }
        if (proposal.Status != ProposalStatus.Pending)
            throw new InvalidOperationException("The managed action proposal is no longer pending.");
        proposal.Status = input.Decision switch
        {
            "Approve" => ProposalStatus.Approved,
            "Reject" => ProposalStatus.Rejected,
            _ => ProposalStatus.Cancelled
        };
        proposal.DecidedAt = DateTimeOffset.UtcNow;
        db.PluginOperationalStates.Add(new PluginOperationalState
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = proposal.AgentInstallationId, Kind = "managed-action-decision",
            ExternalKey = input.DecisionIdempotencyKey, PayloadJson = receiptJson,
            CreatedAt = proposal.DecidedAt.Value, UpdatedAt = proposal.DecidedAt.Value
        });
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("managed-action.agent-decided", nameof(ActionProposal), proposal.Id,
            $"Approver installation {approverInstallationId:D} recorded {input.Decision}.",
            JsonSerializer.Serialize(new { organizationId, approverInstallationId, input.PayloadHash,
                input.ResourceId, input.ExpectedRevision, input.ActionIdempotencyKey,
                input.DecisionIdempotencyKey }, JsonOptions), cancellationToken);
        return Success(request.RequestId, new { proposal.Id, status = proposal.Status.ToString(), idempotent = false });
    }

    private static string ReadApprovalMode(string? configurationJson)
    {
        try
        {
            using var configuration = JsonDocument.Parse(configurationJson ?? "{}");
            return configuration.RootElement.TryGetProperty("approvalMode", out var value)
                ? value.GetString() ?? "Manager Approval" : "Manager Approval";
        }
        catch (JsonException) { return "Manager Approval"; }
    }

    private async Task<CapabilityResult> HandleStateAsync(RequestCapability request, Guid organizationId,
        Guid installationId, CancellationToken cancellationToken)
    {
        var payload = request.Payload.ToElement();
        var kind = request.Capability switch
        {
            EngagementInbox => "engagement",
            MetricSnapshot => "metric",
            _ => "checkpoint"
        };
        var externalKey = kind == "checkpoint" && payload.TryGetProperty("source", out var source)
            ? source.GetString() ?? "default"
            : Convert.ToHexString(SHA256.HashData(request.Payload.Span)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        var state = await db.PluginOperationalStates.SingleOrDefaultAsync(x =>
            x.AgentInstallationId == installationId && x.Kind == kind && x.ExternalKey == externalKey,
            cancellationToken);
        if (state is null)
        {
            state = new PluginOperationalState { Id = Guid.NewGuid(), OrganizationId = organizationId,
                AgentInstallationId = installationId, Kind = kind, ExternalKey = externalKey, CreatedAt = now };
            db.PluginOperationalStates.Add(state);
        }
        state.PayloadJson = payload.GetRawText();
        state.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return Success(request.RequestId, new { persisted = true, stateId = state.Id, externalKey, updatedAt = now });
    }

    private async Task<CapabilityResult> HandleEngagementAsync(RequestCapability request, Guid organizationId,
        Guid installationId, CancellationToken cancellationToken)
    {
        var payload = request.Payload.ToElement();
        var channelId = payload.TryGetProperty("channelId", out var channel) ? channel.GetString() : null;
        if (string.IsNullOrWhiteSpace(channelId) || !payload.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Engagement records require a channel and items array.");
        if (!await db.PluginConnections.AsNoTracking().AnyAsync(x =>
                x.AgentInstallationId == installationId && x.Status == PluginConnectionStatus.Connected &&
                x.BoundResourceId == channelId, cancellationToken))
            throw new InvalidOperationException("Engagement records are not bound to the confirmed channel.");
        var count = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var item in items.EnumerateArray())
        {
            var externalId = item.TryGetProperty("externalId", out var external) ? external.GetString() : null;
            if (string.IsNullOrWhiteSpace(externalId) || externalId.Length > 160)
                throw new InvalidOperationException("Each engagement record requires a bounded external ID.");
            var externalKey = $"{channelId}:{externalId}";
            var state = await db.PluginOperationalStates.SingleOrDefaultAsync(x =>
                x.AgentInstallationId == installationId && x.Kind == "engagement" && x.ExternalKey == externalKey,
                cancellationToken);
            if (state is null)
            {
                state = new PluginOperationalState
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, AgentInstallationId = installationId,
                    Kind = "engagement", ExternalKey = externalKey, CreatedAt = now
                };
                db.PluginOperationalStates.Add(state);
            }
            state.PayloadJson = item.GetRawText();
            state.UpdatedAt = now;
            count++;
        }
        await db.SaveChangesAsync(cancellationToken);
        // Ingestion grants permit storage only. Interpreting urgency, scheduling a digest,
        // and sending messages belong to the consumer's separately granted workflow.
        return Success(request.RequestId, new { persisted = true, count, updatedAt = now });
    }

    private async Task<CapabilityResult> HandleProjectApprovalAsync(RequestCapability request, Guid organizationId, Guid installationId, CancellationToken ct)
    {
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.AgentInstallationId == installationId && x.IsActive && x.ArchivedAt == null, ct)
            ?? throw new UnauthorizedAccessException("The agent employee is unavailable.");
        var service = new ProjectApprovalGovernance(db);
        using var payload = JsonDocument.Parse(request.Payload.Span.ToArray());
        if (request.Capability == ProjectApprovalGovernance.ReadCapability)
        {
            Guid? id = payload.RootElement.TryGetProperty("proposalId", out var node) && node.ValueKind == JsonValueKind.String && node.TryGetGuid(out var value) ? value : null;
            return Success(request.RequestId, await service.ReadAsync(actor, id, ct));
        }
        var decision = payload.RootElement.Deserialize<ProjectApprovalGovernance.Decision>(JsonOptions)!;
        await service.DecideAsync(actor, decision, executors ?? [], ct);
        await audit.WriteAsync("project-approval.agent-decided", nameof(ActionProposal), decision.ProposalId,
            decision.Comment, JsonSerializer.Serialize(new { actorId = actor.Id, decision.DecisionKind, decision.DecisionIdempotencyKey }, JsonOptions), ct);
        return Success(request.RequestId, await service.ReadAsync(actor, decision.ProposalId, ct));
    }

    private static CapabilityResult Success<T>(string requestId, T value) => new()
    {
        RequestId = requestId, Succeeded = true, ContentType = "application/json",
        Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions))
    };
    private static CapabilityResult Failure(string requestId, string error) => new()
    {
        RequestId = requestId, Succeeded = false, ContentType = "application/json", Error = error,
        Payload = JsonPayload.FromUtf8("{\"isError\":true}")
    };
    private static CapabilityResult Failure(string requestId, PlatformCapabilityErrorCode code, string error) => new()
    {
        RequestId = requestId, Succeeded = false, ContentType = "application/json", Error = error,
        FailureCode = code.ToString(), Payload = JsonPayload.FromUtf8("{\"isError\":true}")
    };
    private sealed record StoredAgentOperatingState(
        string SchemaId,
        int SchemaVersion,
        string Status,
        IReadOnlyDictionary<string, string> SourceRevisions,
        IReadOnlyList<string> ConditionCodes,
        string DecisionFingerprint,
        IReadOnlyList<string> OpenCommitmentCorrelations,
        Guid AttentionReviewId,
        JsonElement Payload,
        string IdempotencyKey);
    private sealed record ManagedActionDecisionInput(Guid ProposalId, string Decision, string? Comment,
        string PayloadHash, long? ExpectedRevision, string ActionIdempotencyKey,
        string DecisionIdempotencyKey, string? ResourceId = null);
}
