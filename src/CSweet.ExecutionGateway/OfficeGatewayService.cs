using CSweet.AgentBroker;
using CSweet.Office.Contracts.ControlPlane;
using CSweet.Office.Contracts.Security;
using CSweet.Application.Setup;
using CSweet.Compute.Contracts;
using CSweet.Infrastructure.Compute;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using CSweet.Office.Contracts.Workloads;
using System.Security.Cryptography;
using System.Text.Json;

namespace CSweet.ExecutionGateway;

public sealed partial class OfficeGatewayService(
    CSweetDbContext db,
    IExecutionWorkloadOrchestrator orchestrator,
    IExecutionBrokerSessionRunner brokerSessions,
    IAgentArtifactStore artifactStore,
    ExecutionArtifactGrantLeaseService artifactGrants,
    ExecutionAssignmentSigner signer,
    TimeProvider timeProvider,
    ILogger<OfficeGatewayService> logger,
    ComputeDispatchAuthorizer? computeDispatch = null,
    ComputeResultReconciler? computeResults = null,
    IOptions<OfficeComputeCatalogOptions>? computeCatalog = null,
    ComputeMaintenanceIngestor? computeMaintenance = null)
    : OfficeGateway.OfficeGatewayBase
{
    public override async Task Connect(
        IAsyncStreamReader<OfficeControlMessage> requestStream,
        IServerStreamWriter<HeadquartersControlMessage> responseStream,
        ServerCallContext context)
    {
        var delivered = new Dictionary<Guid, long>();
        var helloDelivered = false;
        bool? deliveredDrainState = null;
        Guid? authenticatedOfficeId = null;
        long sessionEpoch = 0;
        var stopDiscoveryOffset = 0;
        await foreach (var message in requestStream.ReadAllAsync(context.CancellationToken))
        {
            // A connection can outlive administrator changes and assignment retries.
            // Previous messages have saved their changes; reload authoritative state
            // instead of reusing tracked entities from an earlier heartbeat.
            db.ChangeTracker.Clear();
            if (!Guid.TryParse(message.OfficeId, out var nodeId) || message.ProtocolVersion != "1.0")
                throw new RpcException(new Status(StatusCode.InvalidArgument, "The node envelope is invalid."));
            if (authenticatedOfficeId is null)
            {
                authenticatedOfficeId = nodeId;
                sessionEpoch = message.SessionEpoch;
            }
            if (authenticatedOfficeId != nodeId || sessionEpoch != message.SessionEpoch)
                throw new RpcException(new Status(StatusCode.PermissionDenied, "The node session binding changed."));
            await AuthorizeAsync(nodeId, context, context.CancellationToken);
            if (message.BodyCase != OfficeControlMessage.BodyOneofCase.Heartbeat)
                await RequireCurrentSessionAsync(nodeId, sessionEpoch, context.CancellationToken);

            if (message.BodyCase == OfficeControlMessage.BodyOneofCase.Heartbeat)
            {
                ValidateHeartbeat(message.Heartbeat);
                await using var heartbeatTransaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(context.CancellationToken) : null;
                var node = await db.ExecutionNodes.Include(x => x.Providers)
                    .SingleAsync(x => x.Id == nodeId, context.CancellationToken);
                if (node.Status == ExecutionNodeStatus.Revoked)
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "The node is revoked."));
                if (sessionEpoch < node.SessionEpoch)
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "The node session was superseded."));
                node.SessionEpoch = sessionEpoch;
                node.LastHeartbeatAt = timeProvider.GetUtcNow();
                var assistedSession = await db.LocalOfficeSetupSessions.AsNoTracking()
                    .Where(x => x.ExecutionNodeId == node.Id &&
                        (x.Status == LocalOfficeSetupSessionStatus.Connected ||
                         x.Status == LocalOfficeSetupSessionStatus.Ready))
                    .OrderByDescending(x => x.UpdatedAt)
                    .FirstOrDefaultAsync(context.CancellationToken);
                if (assistedSession != null && message.Heartbeat.ComputeOffer is { } offeredBudget &&
                    (offeredBudget.CpuCount < 2 || offeredBudget.CpuCount >= assistedSession.AllocatableCpuCount ||
                     offeredBudget.MemoryMib < 2048 || offeredBudget.MemoryMib > assistedSession.AllocatableMemoryMb - 128 ||
                     offeredBudget.DiskMib < 20480 || offeredBudget.DiskMib > assistedSession.AllocatableDiskMb - 64))
                    message.Heartbeat.ComputeOffer = null;
                ApplyHeartbeatCapacity(node, message.Heartbeat, assistedSession);
                node.UpdatedAt = timeProvider.GetUtcNow();
                if (message.Heartbeat.Providers.Count > 0)
                    ReplaceProviderInventory(node, message.Heartbeat.Providers, timeProvider.GetUtcNow());
                ReplaceSecurityPosture(node, message.Heartbeat.SecurityPosture);
                if (node.ApprovedAt is not null && node.Status == ExecutionNodeStatus.Offline)
                    node.Status = ExecutionNodeStatus.Ready;
                await OfficeComputePlacement.ApplyOfferAsync(db, node,
                    message.Heartbeat.ComputeOffer, timeProvider.GetUtcNow(), context.CancellationToken, computeCatalog?.Value);
                if (node.ComputeTemplateId is not null && assistedSession?.ComputeReservationBusinessId is Guid destination &&
                    message.Heartbeat.ComputeOffer?.ImageDigest == assistedSession.ComputeReservationImageDigest)
                {
                    var recovery = await db.LocalOfficeSetupSessions.SingleOrDefaultAsync(s => s.UpgradeOfficeId == node.Id &&
                        s.Status == LocalOfficeSetupSessionStatus.Connected && s.RecoveryAction == "repair" &&
                        s.ComputeReservationBusinessId == destination && s.ComputeReservationImageDigest == assistedSession.ComputeReservationImageDigest,
                        context.CancellationToken);
                    if (recovery != null)
                    {
                        if (recovery.ResumeAfterUpdate && node.WorkPauseReason == OfficeWorkPauseReason.Maintenance)
                        {
                            node.DrainingAt = null;
                            node.WorkPauseReason = null;
                            node.Status = ExecutionNodeStatus.Ready;
                        }
                        recovery.Status = LocalOfficeSetupSessionStatus.Ready;
                        recovery.UpdatedAt = timeProvider.GetUtcNow();
                    }
                }
                if (node.ComputeTemplateId is { } offered && node.Status == ExecutionNodeStatus.Ready && node.DrainingAt is null)
                {
                    var waiters = await db.Set<CSweet.Domain.Compute.OfficeComputeCapacityRequest>().AsNoTracking()
                        .Select(x => x.OrganizationId).Distinct().ToListAsync(context.CancellationToken);
                    foreach (var business in waiters)
                    {
                        if (await OfficeComputePlacement.FindAsync(db, business, timeProvider.GetUtcNow(), context.CancellationToken, offered, node.Id) == null) continue;
                        await OfficeComputePlacement.WakeWaitingAsync(db, business, node.Id, sessionEpoch, offered, timeProvider.GetUtcNow(), context.CancellationToken);
                    }
                }
                if (node.ApprovedAt is not null)
                {
                    var enrollment = await db.ExecutionNodeEnrollments.SingleOrDefaultAsync(
                        x => x.ExecutionNodeId == node.Id && x.ReceiptHash != null,
                        context.CancellationToken);
                    if (enrollment is not null) enrollment.ReceiptHash = null;
                }
                await db.SaveChangesAsync(context.CancellationToken);
                if (node.ComputeTemplateId != null && node.Status == ExecutionNodeStatus.Ready && node.DrainingAt == null)
                    await ComputeSoftware.RecoverOfficeAsync(db, node.Id, timeProvider.GetUtcNow(), context.CancellationToken);
                if (heartbeatTransaction is not null) await heartbeatTransaction.CommitAsync(context.CancellationToken);

                if (!helloDelivered)
                {
                    await responseStream.WriteAsync(new HeadquartersControlMessage
                    {
                        ProtocolVersion = "1.0",
                        OfficeId = nodeId.ToString("D"),
                        SessionEpoch = sessionEpoch,
                        Hello = new GatewayHello
                        {
                            AssignmentSigningKeyId = signer.KeyId,
                            AssignmentVerificationPublicKey = ByteString.CopyFrom(
                                Convert.FromBase64String(signer.ExportPublicKeyBase64()))
                        }
                    }, context.CancellationToken);
                    helloDelivered = true;
                }

                var drain = node.Status == ExecutionNodeStatus.Draining;
                if (deliveredDrainState != drain)
                {
                    await responseStream.WriteAsync(new HeadquartersControlMessage
                    {
                        ProtocolVersion = "1.0",
                        OfficeId = nodeId.ToString("D"),
                        SessionEpoch = sessionEpoch,
                        Drain = new DrainOffice
                        {
                            Drain = drain,
                            Reason = drain
                                ? "An administrator placed this node in maintenance drain mode."
                                : "The node is accepting new assignments."
                        }
                    }, context.CancellationToken);
                    deliveredDrainState = drain;
                }

                if (computeDispatch is not null &&
                    await computeDispatch.ClaimOfficeWorkAsync(nodeId, signer, context.CancellationToken) is { } packet)
                    await responseStream.WriteAsync(new HeadquartersControlMessage { OfficeId = nodeId.ToString("D"),
                        ProtocolVersion = "1.0", SessionEpoch = sessionEpoch, ComputeDispatch = new OfficeComputeDispatch
                        { PacketJson = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(packet, ComputeProtocol.Json)) } },
                        context.CancellationToken);
                stopDiscoveryOffset = await ReconcileStopsAsync(nodeId, sessionEpoch, stopDiscoveryOffset,
                    responseStream, context.CancellationToken);
                var assignments = await orchestrator.GetNodeAssignmentsAsync(nodeId, sessionEpoch, context.CancellationToken);
                var activeEpochs = assignments.ToDictionary(x => x.AssignmentId, x => x.FencingEpoch);
                foreach (var stale in delivered.Where(x =>
                             !activeEpochs.TryGetValue(x.Key, out var currentEpoch) || currentEpoch != x.Value).ToArray())
                {
                    await WriteFenceAsync(responseStream, nodeId, sessionEpoch, stale.Key, stale.Value,
                        activeEpochs.ContainsKey(stale.Key)
                            ? "The control plane replaced this assignment with a newer fenced retry."
                            : "The control plane cancelled or replaced this assignment.",
                        context.CancellationToken);
                    delivered.Remove(stale.Key);
                }
                foreach (var assignment in assignments.Where(x =>
                             ShouldDeliver(delivered, x.AssignmentId, x.FencingEpoch)))
                {
                    Guid workloadId;
                    try
                    {
                        workloadId = ResolveAuthorizedWorkloadId(
                            assignment.WorkloadKind, assignment.SpecificationJson);
                    }
                    catch (InvalidDataException exception)
                    {
                        logger.LogError(exception,
                            "Refused to sign assignment {AssignmentId} because its workload specification is invalid.",
                            assignment.AssignmentId);
                        await orchestrator.ReportStatusAsync(
                            nodeId, assignment.AssignmentId, assignment.FencingEpoch,
                            ExecutionAssignmentStatus.Failed,
                            "invalid-workload-authorization",
                            "Headquarters could not bind the assignment to a valid workload specification.",
                            null,
                            context.CancellationToken);
                        continue;
                    }
                    var issuedAt = DateTimeOffset.UtcNow;
                    var artifactReadToken = assignment.ArtifactDigest is null ? null :
                        await orchestrator.IssueArtifactReadGrantAsync(
                            nodeId, assignment.AssignmentId, assignment.FencingEpoch, context.CancellationToken);
                    if (assignment.ArtifactDigest is not null && string.IsNullOrWhiteSpace(artifactReadToken))
                        continue;
                    await responseStream.WriteAsync(new HeadquartersControlMessage
                    {
                        ProtocolVersion = "1.0",
                        OfficeId = nodeId.ToString("D"),
                        SessionEpoch = sessionEpoch,
                        Assignment = new WorkloadAssignment
                        {
                            AssignmentId = assignment.AssignmentId.ToString("D"),
                            WorkloadId = workloadId.ToString("D"),
                            FencingEpoch = assignment.FencingEpoch,
                            ProviderId = assignment.ProviderId,
                            SpecificationJson = assignment.SpecificationJson,
                            SpecificationSha256 = assignment.SpecificationDigest,
                            SignatureKeyId = signer.KeyId,
                            Signature = ByteString.CopyFrom(signer.Sign(
                                nodeId, assignment.AssignmentId, workloadId,
                                assignment.FencingEpoch, assignment.ProviderId,
                                assignment.SpecificationDigest, issuedAt, assignment.LeaseExpiresAt)),
                            LeaseExpiresAtUnixSeconds = assignment.LeaseExpiresAt.ToUnixTimeSeconds(),
                            ArtifactReadToken = artifactReadToken ?? string.Empty,
                            IssuedAtUnixSeconds = issuedAt.ToUnixTimeSeconds(),
                            AuthorizationVersion = AssignmentEnvelope.CurrentAuthorizationVersion
                        }
                    }, context.CancellationToken);
                    logger.LogInformation(
                        "Dispatched assignment {AssignmentId} epoch {FencingEpoch} to Office {OfficeId} " +
                        "using provider {ProviderId}; lease expires at {LeaseExpiresAt}.",
                        assignment.AssignmentId,
                        assignment.FencingEpoch,
                        nodeId,
                        assignment.ProviderId,
                        assignment.LeaseExpiresAt);
                    delivered[assignment.AssignmentId] = assignment.FencingEpoch;
                }
            }
            else if (message.BodyCase == OfficeControlMessage.BodyOneofCase.ComputeMaintenance && computeMaintenance is not null)
            {
                var bytes = message.ComputeMaintenance.SignedDeliveryJson;
                if (bytes.Length is 0 or > ComputeMaintenanceTransport.MaximumRequestBytes)
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid maintenance evidence size."));
                var signed = JsonSerializer.Deserialize<SignedComputeMaintenanceDelivery>(bytes.Span, ComputeProtocol.Json)
                    ?? throw new InvalidDataException("Missing signed maintenance delivery.");
                var delivery = JsonSerializer.Deserialize<ComputeMaintenanceDelivery>(signed.PayloadJson, ComputeProtocol.Json)
                    ?? throw new InvalidDataException("Missing maintenance delivery.");
                var evidence = JsonSerializer.Deserialize<ComputeMaintenanceEvent>(delivery.EventJson, ComputeProtocol.Json);
                if (evidence?.NodeId != nodeId || !OfficeComputePlacement.IsOfficeProvider(evidence.ProviderId))
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "Invalid Office maintenance identity."));
                var eventId = await computeMaintenance.ApplyAsync(signed, context.CancellationToken);
                if (eventId == evidence.EventId)
                    await responseStream.WriteAsync(new HeadquartersControlMessage { OfficeId = nodeId.ToString("D"), ProtocolVersion = "1.0",
                        SessionEpoch = sessionEpoch, ComputeMaintenanceReceipt = new() { OperationId = eventId.ToString("D"), Sequence = 1,
                            PayloadDigest = delivery.EventDigest, Signature = ByteString.CopyFrom(signer.SignComputeMaintenanceReceipt(
                                nodeId, eventId, delivery.EventDigest)) } }, context.CancellationToken);
            }
            else if (message.BodyCase == OfficeControlMessage.BodyOneofCase.ComputeResult && computeResults is not null)
            {
                var payload = message.ComputeResult.SignedResultJson;
                if (payload.Length is 0 or > 4 * 1024 * 1024) throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid compute result size."));
                var signed = JsonSerializer.Deserialize<SignedComputeProviderResult>(payload.Span, ComputeProtocol.Json)
                    ?? throw new InvalidDataException("Missing signed compute result.");
                var result = JsonSerializer.Deserialize<ComputeProviderResult>(signed.PayloadJson, ComputeProtocol.Json);
                if (result?.NodeId != nodeId || !OfficeComputePlacement.IsOfficeProvider(result.ProviderId))
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "Invalid Office compute identity."));
                var digest = ComputeProtocol.Digest(signed.PayloadJson);
                // Recover the exact committed receipt even if the evidence expired while disconnected.
                async Task<bool> RecordedAsync() => await (from op in db.ComputeOperations.AsNoTracking()
                    join env in db.ComputeEnvironments.AsNoTracking() on op.EnvironmentId equals env.Id
                    where op.Id == result.OperationId && env.Id == result.EnvironmentId && env.ProviderNodeId == nodeId &&
                        env.ProviderId == result.ProviderId && env.OrganizationId == result.OrganizationId &&
                        op.LastResultSequence == result.Sequence && op.LastResultDigest == digest select op.Id).AnyAsync(context.CancellationToken);
                var recorded = await RecordedAsync();
                if (!recorded && result.ExpiresAt > timeProvider.GetUtcNow())
                {
                    await computeResults.ApplyAsync(signed, context.CancellationToken);
                    recorded = await RecordedAsync();
                }
                if (recorded)
                    await responseStream.WriteAsync(new HeadquartersControlMessage { ProtocolVersion = "1.0",
                        OfficeId = nodeId.ToString("D"), SessionEpoch = sessionEpoch, ComputeReceipt = new OfficeComputeReceipt {
                            OperationId = result.OperationId.ToString("D"), Sequence = result.Sequence, PayloadDigest = digest,
                            Signature = ByteString.CopyFrom(signer.SignComputeReceipt(nodeId, result.OperationId, result.Sequence, digest)) } },
                        context.CancellationToken);
            }
            else if (message.BodyCase == OfficeControlMessage.BodyOneofCase.LeaseRenewal &&
                Guid.TryParse(message.LeaseRenewal.AssignmentId, out var renewalId))
            {
                if (!await orchestrator.RenewLeaseAsync(nodeId, renewalId,
                        message.LeaseRenewal.FencingEpoch, context.CancellationToken))
                {
                    logger.LogWarning(
                        "Rejected lease renewal for assignment {AssignmentId} epoch {FencingEpoch} from Office {OfficeId}.",
                        renewalId, message.LeaseRenewal.FencingEpoch, nodeId);
                    await WriteFenceAsync(responseStream, nodeId, sessionEpoch, renewalId,
                        message.LeaseRenewal.FencingEpoch, "The assignment lease is no longer active.", context.CancellationToken);
                }
            }
            else if (message.BodyCase == OfficeControlMessage.BodyOneofCase.AssignmentStopped &&
                Guid.TryParse(message.AssignmentStopped.AssignmentId, out var stoppedId))
            {
                var report = message.AssignmentStopped;
                var accepted = await orchestrator.ReportStoppedAsync(nodeId, stoppedId, report.FencingEpoch,
                    report.ProviderId, report.ProviderInstanceId, report.NeverCreated, context.CancellationToken);
                await responseStream.WriteAsync(new HeadquartersControlMessage
                {
                    ProtocolVersion = "1.0", OfficeId = nodeId.ToString("D"), SessionEpoch = sessionEpoch,
                    AssignmentStopReceipt = new AssignmentStopReceipt
                    {
                        AssignmentId = stoppedId.ToString("D"), FencingEpoch = report.FencingEpoch,
                        Accepted = accepted
                    }
                }, context.CancellationToken);
            }
            else if (message.BodyCase == OfficeControlMessage.BodyOneofCase.AssignmentStatus &&
                Guid.TryParse(message.AssignmentStatus.AssignmentId, out var statusId) &&
                Enum.TryParse<ExecutionAssignmentStatus>(message.AssignmentStatus.Status, true, out var status))
            {
                var accepted = await orchestrator.ReportStatusAsync(nodeId, statusId,
                        message.AssignmentStatus.FencingEpoch, status,
                        message.AssignmentStatus.FailureCode,
                        message.AssignmentStatus.SanitizedFailure,
                        Result(message.AssignmentStatus), context.CancellationToken);
                if (accepted)
                    logger.LogInformation(
                        "Office {OfficeId} reported assignment {AssignmentId} epoch {FencingEpoch} " +
                        "as {AssignmentStatus}. Failure code: {FailureCode}",
                        nodeId, statusId, message.AssignmentStatus.FencingEpoch, status,
                        message.AssignmentStatus.FailureCode);
                else
                {
                    logger.LogWarning(
                        "Rejected status {AssignmentStatus} for assignment {AssignmentId} epoch {FencingEpoch} " +
                        "from Office {OfficeId}.",
                        status, statusId, message.AssignmentStatus.FencingEpoch, nodeId);
                    await WriteFenceAsync(responseStream, nodeId, sessionEpoch, statusId,
                        message.AssignmentStatus.FencingEpoch, "The status update was fenced.", context.CancellationToken);
                }
            }
        }
    }

    internal static bool ShouldDeliver(
        IReadOnlyDictionary<Guid, long> delivered,
        Guid assignmentId,
        long fencingEpoch) =>
        !delivered.TryGetValue(assignmentId, out var deliveredEpoch) || deliveredEpoch != fencingEpoch;

    internal void ReplaceProviderInventory(
        ExecutionNode node,
        IEnumerable<OfficeProviderInventory> inventory,
        DateTimeOffset now)
    {
        var providers = inventory.ToArray();
        if (providers.Length is < 1 or > 16 || providers.Any(provider =>
                string.IsNullOrWhiteSpace(provider.ProviderId) || provider.ProviderId.Length > 100 ||
                provider.ProviderVersion.Length > 64 || provider.BrokerProtocolVersion.Length > 32 ||
                provider.CertificationSuiteVersion.Length > 128 || provider.UnavailableReason.Length > 1024 ||
                !IsValidUnixSeconds(provider.CertifiedAtUnixSeconds) ||
                provider.CertificationExpiresAtUnixSeconds != 0 &&
                    !IsValidUnixSeconds(provider.CertificationExpiresAtUnixSeconds) ||
                provider.IsAvailable && (provider.BrokerProtocolVersion is not ("1.0" or "1.1") ||
                    !IsSha256(provider.GuestImageDigest) || !IsSha256(provider.CertificationEvidenceDigest) ||
                    string.IsNullOrWhiteSpace(provider.CertificationSuiteVersion))) ||
            providers.Select(provider => provider.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                providers.Length)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The provider inventory is invalid."));
        var reportedKeys = providers.Select(ProviderKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var obsolete in node.Providers.Where(provider =>
                     !reportedKeys.Contains(ProviderKey(provider))).ToArray())
        {
            db.ExecutionNodeProviders.Remove(obsolete);
            node.Providers.Remove(obsolete);
        }

        foreach (var reported in providers)
        {
            var existing = node.Providers.SingleOrDefault(provider =>
                string.Equals(ProviderKey(provider), ProviderKey(reported), StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new ExecutionNodeProvider
                {
                    Id = Guid.NewGuid(),
                    ExecutionNodeId = node.Id,
                    ProviderId = reported.ProviderId,
                    GuestImageDigest = reported.GuestImageDigest
                };
                node.Providers.Add(existing);
                db.ExecutionNodeProviders.Add(existing);
            }
            existing.ProviderVersion = reported.ProviderVersion;
            existing.BrokerProtocolVersion = reported.BrokerProtocolVersion;
            existing.CertificationSuiteVersion = reported.CertificationSuiteVersion;
            existing.CertificationEvidenceDigest = reported.CertificationEvidenceDigest;
            existing.CertifiedAt = DateTimeOffset.FromUnixTimeSeconds(reported.CertifiedAtUnixSeconds);
            existing.CertificationExpiresAt = reported.CertificationExpiresAtUnixSeconds == 0 ? null :
                DateTimeOffset.FromUnixTimeSeconds(reported.CertificationExpiresAtUnixSeconds);
            existing.SupportsBuilderWorkloads = reported.SupportsBuilderWorkloads;
            existing.SupportsRuntimeWorkloads = reported.SupportsRuntimeWorkloads;
            existing.SupportsToolchainBuildWorkloads = reported.SupportsToolchainBuildWorkloads;
            existing.SupportsPublicInternet = reported.SupportsPublicInternet && reported.BrokerProtocolVersion == "1.1" &&
                reported.CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v15-ipv4" or "csweet-hardware-vm-smoke-v16" or "csweet-hardware-vm-smoke-v16-ipv4";
            existing.IsAvailable = reported.IsAvailable;
            existing.UnavailableReason = string.IsNullOrWhiteSpace(reported.UnavailableReason) ? null : reported.UnavailableReason;
            existing.UpdatedAt = now;
        }
    }

    private static void ReplaceSecurityPosture(ExecutionNode node, OfficeSecurityPosture? posture)
    {
        if (posture is null) return;
        var profile = posture.Profile.Trim().ToLowerInvariant();
        if (profile is not ("baseline" or "hardened" or "development") ||
            posture.EnabledControls.Count > 64 || posture.MissingControls.Count > 64 ||
            profile == "development" && !posture.DevelopmentAssignmentsAllowed ||
            profile == "hardened" && posture.MissingControls.Count != 0 ||
            !IsValidUnixSeconds(posture.EvaluatedAtUnixSeconds))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The security posture report is invalid."));
        Dictionary<string, string> labels;
        try { labels = JsonSerializer.Deserialize<Dictionary<string, string>>(node.LabelsJson) ?? []; }
        catch (JsonException) { labels = []; }
        foreach (var key in labels.Keys.Where(key => key.StartsWith("csweet.security.", StringComparison.Ordinal)).ToArray())
            labels.Remove(key);
        labels["csweet.security.profile"] = profile;
        labels["csweet.security.mixed-use"] = posture.MixedUseHost ? "true" : "false";
        labels["csweet.security.development-assignments"] = posture.DevelopmentAssignmentsAllowed ? "true" : "false";
        labels["csweet.security.missing-controls"] = posture.MissingControls.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        node.LabelsJson = JsonSerializer.Serialize(labels);
    }

    private static string ProviderKey(ExecutionNodeProvider provider) =>
        $"{provider.ProviderId}\n{provider.GuestImageDigest}";

    private static string ProviderKey(OfficeProviderInventory provider) =>
        $"{provider.ProviderId}\n{provider.GuestImageDigest}";

    private static void ValidateHeartbeat(OfficeHeartbeat heartbeat)
    {
        if (heartbeat.OfficeVersion.Length > 64 || (heartbeat.OfficeVersion.Length > 0 && !Version.TryParse(heartbeat.OfficeVersion, out _)))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The Office version is invalid."));
        if (heartbeat.AllocatableCpuCount < 0 || heartbeat.AllocatableCpuCount > 4096 ||
            heartbeat.AllocatableMemoryMb < 0 || heartbeat.AllocatableMemoryMb > 16 * 1024 * 1024 ||
            heartbeat.AllocatableDiskMb < 0 || heartbeat.AllocatableDiskMb > 1024 * 1024 * 1024 ||
            heartbeat.MaximumConcurrentWorkloads < 0 || heartbeat.MaximumConcurrentWorkloads > 100_000)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The node capacity is invalid."));
    }

    internal static void ApplyHeartbeatCapacity(
        ExecutionNode node,
        OfficeHeartbeat heartbeat,
        LocalOfficeSetupSession? assistedSession)
    {
        if (!string.IsNullOrWhiteSpace(heartbeat.OfficeVersion)) node.NodeVersion = heartbeat.OfficeVersion;
        if (assistedSession != null && (assistedSession.ComputeReservationBusinessId.HasValue || assistedSession.ComputeReservationImageDigest != null))
        {
            var reservation = ExecutionFleetService.WorkspacePlan(assistedSession, assistedSession.ComputeReservationBusinessId ?? Guid.Empty);
            node.AllocatableCpuCount = assistedSession.AllocatableCpuCount - reservation.CpuCount;
            node.AllocatableMemoryMb = assistedSession.AllocatableMemoryMb - reservation.MemoryMiB;
            node.AllocatableDiskMb = assistedSession.AllocatableDiskMb - reservation.DiskMiB;
            node.MaximumConcurrentWorkloads = assistedSession.MaximumConcurrentWorkloads - reservation.MaximumEnvironments;
            if (Version.TryParse(node.NodeVersion, out var version) && version >= new Version(0, 18, 0))
            {
                // The local owner can repartition an enrolled Office during an identity-preserving upgrade.
                // Compute may be temporarily offline. The authenticated Node still reports its own partition.
                var offer = heartbeat.ComputeOffer;
                node.AllocatableCpuCount = Math.Clamp(heartbeat.AllocatableCpuCount, 0,
                    Math.Max(0, assistedSession.AllocatableCpuCount - (offer?.CpuCount ?? 0)));
                node.AllocatableMemoryMb = Math.Clamp(heartbeat.AllocatableMemoryMb, 0,
                    Math.Max(0, assistedSession.AllocatableMemoryMb - (offer?.MemoryMib ?? 0)));
                node.AllocatableDiskMb = Math.Clamp(heartbeat.AllocatableDiskMb, 0,
                    Math.Max(0, assistedSession.AllocatableDiskMb - (offer?.DiskMib ?? 0)));
                node.MaximumConcurrentWorkloads = Math.Clamp(heartbeat.MaximumConcurrentWorkloads, 0, node.AllocatableCpuCount);
            }
            return;
        }
        node.AllocatableCpuCount = assistedSession?.AllocatableCpuCount ?? heartbeat.AllocatableCpuCount;
        node.AllocatableMemoryMb = assistedSession?.AllocatableMemoryMb ?? heartbeat.AllocatableMemoryMb;
        node.AllocatableDiskMb = assistedSession?.AllocatableDiskMb ?? heartbeat.AllocatableDiskMb;
        node.MaximumConcurrentWorkloads = assistedSession?.MaximumConcurrentWorkloads ?? heartbeat.MaximumConcurrentWorkloads;
    }

    private static bool IsValidUnixSeconds(long value) =>
        value >= DateTimeOffset.MinValue.ToUnixTimeSeconds() &&
        value <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private async Task RequireCurrentSessionAsync(
        Guid nodeId,
        long sessionEpoch,
        CancellationToken cancellationToken)
    {
        var current = await db.ExecutionNodes.AsNoTracking()
            .Where(x => x.Id == nodeId && x.Status != ExecutionNodeStatus.Revoked)
            .Select(x => (long?)x.SessionEpoch)
            .SingleOrDefaultAsync(cancellationToken);
        if (current != sessionEpoch)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "The node session was superseded."));
    }

    public override async Task OpenWorkloadTunnel(
        IAsyncStreamReader<WorkloadTunnelFrame> requestStream,
        IServerStreamWriter<WorkloadTunnelFrame> responseStream,
        ServerCallContext context)
    {
        try
        {
            await RunWorkloadTunnelAsync(requestStream, responseStream, context);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            context.Status = new Status(StatusCode.Cancelled, "The workload tunnel call was cancelled.");
        }
    }

    private async Task RunWorkloadTunnelAsync(
        IAsyncStreamReader<WorkloadTunnelFrame> requestStream,
        IServerStreamWriter<WorkloadTunnelFrame> responseStream,
        ServerCallContext context)
    {
        if (!await requestStream.MoveNext(context.CancellationToken)) return;
        var first = requestStream.Current;
        var binding = await ValidateTunnelFrameAsync(first, context, opening: true);
        if (binding is null)
        {
            context.Status = FencedTunnel;
            logger.LogInformation("Rejected stale opening for assignment {AssignmentId} from Office {OfficeId} at epoch {FencingEpoch}.",
                first.AssignmentId, first.OfficeId, first.FencingEpoch);
            return;
        }
        var (nodeId, assignmentId) = binding.Value;
        await using var tunnel = new GrpcWorkloadTunnelStream(
            requestStream,
            responseStream,
            first,
            async frame => await ValidateTunnelFrameAsync(frame, context, opening: false) ?? throw new RpcException(FencedTunnel),
            nodeId,
            assignmentId,
            first.FencingEpoch,
            first.SessionEpoch,
            context.CancellationToken);
        logger.LogInformation(
            "Opened authenticated workload tunnel for assignment {AssignmentId} from Office {OfficeId} at epoch {FencingEpoch}.",
            assignmentId, nodeId, first.FencingEpoch);
        try
        {
            var outcome = await brokerSessions.RunAsync(assignmentId, tunnel, context.CancellationToken);
            if (outcome == ExecutionBrokerSessionOutcome.RuntimeNoLongerStarting)
            {
                context.Status = new Status(StatusCode.FailedPrecondition,
                    "The runtime no longer permits a new guest broker session. Replace it with a fresh runtime identity.");
                logger.LogInformation("Rejected a new tunnel for consumed runtime assignment {AssignmentId} from Office {OfficeId}.",
                    assignmentId, nodeId);
                return;
            }
            await tunnel.CompleteAsync();
            logger.LogInformation(
                "Completed authenticated workload tunnel for assignment {AssignmentId} from Office {OfficeId}.",
                assignmentId, nodeId);
        }
        catch (RpcException rpc)
        {
            context.Status = rpc.Status;
            foreach (var trailer in rpc.Trailers) context.ResponseTrailers.Add(trailer);
            if (rpc.Status.Equals(FencedTunnel) || rpc.StatusCode == StatusCode.Cancelled && context.CancellationToken.IsCancellationRequested)
                logger.LogInformation("Closed inactive tunnel for assignment {AssignmentId} from Office {OfficeId}.", assignmentId, nodeId);
            else
                logger.LogError(rpc, "Authenticated workload tunnel failed for assignment {AssignmentId} from Office {OfficeId} at epoch {FencingEpoch}.",
                    assignmentId, nodeId, first.FencingEpoch);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !context.CancellationToken.IsCancellationRequested)
        {
            if (exception is EndOfStreamException && !context.CancellationToken.IsCancellationRequested &&
                !await IsTunnelCurrentAsync(first, nodeId, assignmentId, opening: true, context.CancellationToken))
            {
                context.Status = FencedTunnel;
                logger.LogInformation("Office closed the tunnel during teardown for assignment {AssignmentId} at epoch {FencingEpoch}.",
                    assignmentId, first.FencingEpoch);
                return;
            }
            if (exception is GuestWorkloadExitedException exited)
            {
                // Guest-provided diagnostic text is persisted through the bounded diagnostic
                // stream. Do not duplicate it into infrastructure logs or gRPC status text.
                logger.LogWarning(
                    "Authenticated guest workload exited for assignment {AssignmentId} from Office {OfficeId} at epoch {FencingEpoch} with reason {ReasonCode} and exit code {ExitCode}.",
                    assignmentId, nodeId, first.FencingEpoch, SafeCode(exited.ReasonCode), exited.ExitCode);
            }
            else
            {
                logger.LogError(exception,
                    "Authenticated workload tunnel failed for assignment {AssignmentId} from Office {OfficeId} at epoch {FencingEpoch}.",
                    assignmentId, nodeId, first.FencingEpoch);
            }
            context.Status = BrokerTunnelFailure(exception);
        }
    }

    private static readonly Status FencedTunnel = new(StatusCode.PermissionDenied, "The workload tunnel was fenced.");

    internal static Status BrokerTunnelFailure(Exception exception)
    {
        var detail = exception switch
        {
            GuestWorkloadExitedException exited =>
                $"The isolated guest workload exited ({SafeCode(exited.ReasonCode)}, exit {exited.ExitCode}). " +
                "Review the bounded runtime diagnostic excerpt in C-Sweet for details.",
            InvalidDataException invalid =>
                $"The authenticated guest broker protocol was rejected: {SafeDetail(invalid.Message)}",
            _ => "The authenticated guest broker session failed. Check the C-Sweet server log using the assignment identifier."
        };
        return new Status(StatusCode.FailedPrecondition, detail);
    }

    private static string SafeCode(string value) => new(value
        .Where(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')
        .Take(128)
        .ToArray());

    private static string SafeDetail(string value) => new(value
        .Where(character => !char.IsControl(character) || character is '\r' or '\n' or '\t')
        .Take(1500)
        .ToArray());

    public override async Task DownloadArtifact(
        ArtifactDownloadRequest request,
        IServerStreamWriter<ArtifactChunk> responseStream,
        ServerCallContext context)
    {
        if (request.ProtocolVersion != "1.0" ||
            !Guid.TryParse(request.OfficeId, out var nodeId) ||
            !Guid.TryParse(request.AssignmentId, out var assignmentId) ||
            !Guid.TryParse(request.TransferId, out var transferId) || transferId == Guid.Empty ||
            !IsSha256(request.ArtifactDigest) || request.ArtifactReadToken.Length is < 32 or > 256)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The artifact request is invalid."));
        await AuthorizeAsync(nodeId, context, context.CancellationToken);
        var tokenHash = Convert.ToHexStringLower(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(request.ArtifactReadToken)));
        var transferHash = Convert.ToHexStringLower(SHA256.HashData(transferId.ToByteArray()));
        if (!await artifactGrants.ClaimAsync(
                nodeId, assignmentId, request.FencingEpoch, request.ArtifactDigest,
                tokenHash, transferHash, context.CancellationToken))
            throw new RpcException(new Status(StatusCode.PermissionDenied, "The artifact grant is expired or fenced."));

        var completed = false;
        try
        {
            await using var content = await artifactStore.OpenReadAsync(request.ArtifactDigest, context.CancellationToken);
            var totalSize = content.CanSeek ? content.Length : -1;
            if (totalSize > 2L * 1024 * 1024 * 1024)
                throw new RpcException(new Status(StatusCode.ResourceExhausted, "The artifact exceeds the transfer limit."));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long offset = 0;
            while (true)
            {
                var read = await content.ReadAsync(buffer, context.CancellationToken);
                if (read == 0) break;
                offset += read;
                if (offset > 2L * 1024 * 1024 * 1024)
                    throw new RpcException(new Status(StatusCode.ResourceExhausted, "The artifact exceeds the transfer limit."));
                hash.AppendData(buffer, 0, read);
                await responseStream.WriteAsync(new ArtifactChunk
                {
                    Offset = offset - read,
                    Content = ByteString.CopyFrom(buffer, 0, read),
                    TotalSize = totalSize
                }, context.CancellationToken);
            }
            var actual = $"sha256:{Convert.ToHexStringLower(hash.GetHashAndReset())}";
            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actual),
                    System.Text.Encoding.ASCII.GetBytes(request.ArtifactDigest)))
                throw new RpcException(new Status(StatusCode.DataLoss, "The artifact store returned the wrong digest."));
            await responseStream.WriteAsync(new ArtifactChunk
            {
                Offset = offset,
                Completed = true,
                TotalSize = offset,
                Sha256 = actual
            }, context.CancellationToken);
            completed = true;
        }
        finally
        {
            await artifactGrants.ReleaseAsync(assignmentId, transferHash, completed, CancellationToken.None);
        }
    }

    private async Task<(Guid NodeId, Guid AssignmentId)?> ValidateTunnelFrameAsync(
        WorkloadTunnelFrame frame,
        ServerCallContext context,
        bool opening)
    {
        var cancellationToken = context.CancellationToken;
        if (!Guid.TryParse(frame.OfficeId, out var nodeId) ||
            !Guid.TryParse(frame.AssignmentId, out var assignmentId) || frame.Content.Length > 1024 * 1024)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The workload tunnel frame is invalid."));
        await AuthorizeAsync(nodeId, context, cancellationToken);
        if (!await IsTunnelCurrentAsync(frame, nodeId, assignmentId, opening, cancellationToken)) return null;
        return (nodeId, assignmentId);
    }

    private Task<bool> IsTunnelCurrentAsync(WorkloadTunnelFrame frame, Guid nodeId, Guid assignmentId,
        bool opening, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return db.ExecutionWorkloadAssignments.AsNoTracking().AnyAsync(x =>
            x.Id == assignmentId && x.ExecutionNodeId == nodeId &&
            x.ExecutionNode!.SessionEpoch == frame.SessionEpoch && x.ExecutionNode.Status != ExecutionNodeStatus.Revoked &&
            x.FencingEpoch == frame.FencingEpoch && x.LeaseExpiresAt > now &&
            (x.Status == ExecutionAssignmentStatus.Assigned || x.Status == ExecutionAssignmentStatus.Starting ||
             x.Status == ExecutionAssignmentStatus.Running || !opening && x.Status == ExecutionAssignmentStatus.Stopping),
            cancellationToken);
    }

    private async Task AuthorizeAsync(Guid nodeId, ServerCallContext context, CancellationToken cancellationToken)
    {
        var node = await db.ExecutionNodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken)
            ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "The node is unknown."));
        if (node.Status == ExecutionNodeStatus.Revoked || node.CertificateExpiresAt <= timeProvider.GetUtcNow())
            throw new RpcException(new Status(StatusCode.PermissionDenied, "The node identity is inactive."));
        var http = context.GetHttpContext();
        var certificate = http.Connection.ClientCertificate;
        var connectionItems = http.Features.Get<Microsoft.AspNetCore.Connections.Features.IConnectionItemsFeature>()?.Items
            ?? http.Items;
        if (OfficeConnectionIdentity.Authorize(node, certificate, connectionItems, timeProvider.GetUtcNow()))
            return;
        logger.LogWarning("Rejected Office {OfficeId} because its client certificate did not match.", nodeId);
        throw new RpcException(new Status(StatusCode.Unauthenticated, "A matching Office client certificate is required."));
    }

    private static Task WriteFenceAsync(
        IServerStreamWriter<HeadquartersControlMessage> response,
        Guid nodeId,
        long sessionEpoch,
        Guid assignmentId,
        long epoch,
        string reason,
        CancellationToken cancellationToken) => response.WriteAsync(new HeadquartersControlMessage
    {
        ProtocolVersion = "1.0",
        OfficeId = nodeId.ToString("D"),
        SessionEpoch = sessionEpoch,
        Fence = new FenceAssignment
        {
            AssignmentId = assignmentId.ToString("D"),
            FencingEpoch = epoch,
            Reason = reason
        }
    }, cancellationToken);

    private static string Normalize(string value) =>
        new(value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());

    internal static Guid ResolveAuthorizedWorkloadId(
        ExecutionWorkloadKind workloadKind,
        string specificationJson)
    {
        if (string.IsNullOrWhiteSpace(specificationJson))
            throw new InvalidDataException("The workload specification is empty.");
        try
        {
            var workloadId = workloadKind switch
            {
                ExecutionWorkloadKind.Builder =>
                    JsonSerializer.Deserialize<BuilderWorkloadSpecification>(specificationJson)?.WorkloadId,
                ExecutionWorkloadKind.Runtime =>
                    JsonSerializer.Deserialize<RuntimeWorkloadSpecification>(specificationJson)?.WorkloadId,
                ExecutionWorkloadKind.ToolchainBuild =>
                    JsonSerializer.Deserialize<ToolchainBuildWorkloadSpecification>(specificationJson)?.WorkloadId,
                _ => null
            };
            if (workloadId is null || workloadId == Guid.Empty)
                throw new InvalidDataException("The workload specification has no valid workload identifier.");
            return workloadId.Value;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The workload specification is not valid JSON.", exception);
        }
    }

    private static bool IsSha256(string value) => value.Length == 71 &&
        value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static ExecutionWorkloadResult? Result(AssignmentStatusUpdate update)
    {
        if (string.IsNullOrWhiteSpace(update.ProviderInstanceId) &&
            string.IsNullOrWhiteSpace(update.LogExcerpt)) return null;
        return new ExecutionWorkloadResult(
            update.ProviderInstanceId,
            update.LogExcerpt);
    }
}
