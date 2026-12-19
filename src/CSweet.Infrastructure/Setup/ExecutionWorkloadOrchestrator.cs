using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Data;
using CSweet.Application.Setup;
using CSweet.Office.Contracts.Security;
using CSweet.Office.Contracts.Workloads;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;
using CSweet.Infrastructure.Compute;

namespace CSweet.Infrastructure.Setup;

public sealed partial class ExecutionWorkloadOrchestrator(
    CSweetDbContext dbContext,
    TimeProvider timeProvider,
    Application.SourceControl.ITrustedSourceControlHostClient? sourceControl = null) : IExecutionWorkloadOrchestrator
{
    private static readonly TimeSpan AssignmentLease = TimeSpan.FromSeconds(60);
    private const int MaximumAssignmentAttempts = 3;
    private static readonly TimeSpan HeartbeatFreshness = TimeSpan.FromSeconds(30);
    private static readonly ExecutionAssignmentStatus[] ActiveStatuses =
    [
        ExecutionAssignmentStatus.Assigned,
        ExecutionAssignmentStatus.Starting,
        ExecutionAssignmentStatus.Running,
        ExecutionAssignmentStatus.Stopping
    ];

    public async Task<bool> HasCapacityAsync(
        ExecutionWorkloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        var poolId = request.ExecutionPoolId ?? await DefaultPoolIdAsync(request.WorkloadKind, cancellationToken);
        var specificationJson = BindSecurityPolicy(request.SpecificationJson, request.AllowDevelopmentSecurityPosture);
        var candidate = new ExecutionWorkloadAssignment
        {
            Id = Guid.NewGuid(),
            ExecutionPoolId = poolId,
            BusinessId = Bound(request.BusinessId, 128),
            WorkloadKind = request.WorkloadKind,
            Status = ExecutionAssignmentStatus.Pending,
            ProviderId = request.PreferredProviderId ?? string.Empty,
            GuestImageDigest = request.GuestImageDigest,
            ArtifactDigest = request.ArtifactDigest,
            SpecificationJson = specificationJson,
            SpecificationDigest = AssignmentEnvelope.Digest(specificationJson),
            ReservedCpuCount = request.CpuCount,
            ReservedMemoryMb = request.MemoryMb,
            ReservedDiskMb = request.DiskMb,
            QueuedAt = timeProvider.GetUtcNow()
        };
        return await SelectNodeAsync(candidate, timeProvider.GetUtcNow(), cancellationToken) is not null;
    }

    public async Task<ExecutionWorkloadReference> SubmitAsync(
        ExecutionWorkloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        if (request.WorkloadKind != ExecutionWorkloadKind.Runtime)
            return await SubmitCoreAsync(request, cancellationToken);

        // Serialize runtime assignment admission with the manager's Stopping transition.
        // If submission wins, cleanup must see its durable assignment. If stopping wins,
        // a delayed launch may not create an assignment after cleanup saw an empty set.
        await using var transaction = dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        var runtime = dbContext.Database.IsNpgsql()
            ? await dbContext.AgentRuntimeInstances.FromSqlInterpolated(
                $"SELECT * FROM \"AgentRuntimeInstances\" WHERE \"Id\" = {request.AgentRuntimeInstanceId!.Value} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            : await dbContext.AgentRuntimeInstances.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == request.AgentRuntimeInstanceId, cancellationToken);
        if (runtime is null || runtime.Status != AgentRuntimeStatus.Starting || runtime.MemoryResetRequestedAt is not null ||
            !await dbContext.AgentInstallations.AsNoTracking().AnyAsync(x => x.Id == runtime.AgentInstallationId &&
                x.BusinessId == request.BusinessId && x.IsEnabled && !dbContext.ResourceCleanupRequests.Any(r =>
                    r.Kind == ResourceCleanupQueue.Runtime && r.ResourceId == x.Id && r.CompletedAt == null), cancellationToken))
            throw new AgentWorkloadException("The runtime no longer permits a startup assignment.");
        if (!await RuntimeInternetGrant.IsCurrentAsync(dbContext, request.SpecificationJson, cancellationToken))
            throw new AgentWorkloadException("The runtime internet grant changed before assignment admission.");
        var result = await SubmitCoreAsync(request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<ExecutionWorkloadReference> SubmitCoreAsync(
        ExecutionWorkloadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        var poolId = request.ExecutionPoolId ?? await DefaultPoolIdAsync(request.WorkloadKind, cancellationToken);
        var existing = request.WorkloadKind switch
        {
            ExecutionWorkloadKind.Builder => await dbContext.ExecutionWorkloadAssignments.FirstOrDefaultAsync(
                x => x.AgentBuildJobId == request.AgentBuildJobId &&
                    (x.Status == ExecutionAssignmentStatus.Pending || ActiveStatuses.Contains(x.Status)), cancellationToken)
            ,
            ExecutionWorkloadKind.Runtime => await dbContext.ExecutionWorkloadAssignments.FirstOrDefaultAsync(
                x => x.AgentRuntimeInstanceId == request.AgentRuntimeInstanceId && x.WorkloadKind == ExecutionWorkloadKind.Runtime &&
                    (x.Status == ExecutionAssignmentStatus.Pending || ActiveStatuses.Contains(x.Status)), cancellationToken),
            ExecutionWorkloadKind.ToolchainBuild => await dbContext.ExecutionWorkloadAssignments.FirstOrDefaultAsync(
                x => x.DeliveryBuildId == request.DeliveryBuildId &&
                    (x.Status == ExecutionAssignmentStatus.Pending || ActiveStatuses.Contains(x.Status)), cancellationToken),
            _ => null
        };
        if (existing is not null)
            return new ExecutionWorkloadReference(existing.Id, existing.FencingEpoch);

        var now = timeProvider.GetUtcNow();
        var specificationJson = BindSecurityPolicy(request.SpecificationJson, request.AllowDevelopmentSecurityPosture);
        var assignment = new ExecutionWorkloadAssignment
        {
            StopEvidenceVersion = 1,
            Id = Guid.NewGuid(),
            ExecutionPoolId = poolId,
            AgentBuildJobId = request.AgentBuildJobId,
            AgentRuntimeInstanceId = request.AgentRuntimeInstanceId,
            DeliveryBuildId = request.DeliveryBuildId,
            BusinessId = Bound(request.BusinessId, 128),
            WorkloadKind = request.WorkloadKind,
            Status = ExecutionAssignmentStatus.Pending,
            ProviderId = request.PreferredProviderId ?? string.Empty,
            GuestImageDigest = request.GuestImageDigest,
            ArtifactDigest = request.ArtifactDigest,
            SpecificationJson = specificationJson,
            SpecificationDigest = AssignmentEnvelope.Digest(specificationJson),
            AssignmentTokenHash = HashToken(),
            ReservedCpuCount = request.CpuCount,
            ReservedMemoryMb = request.MemoryMb,
            ReservedDiskMb = request.DiskMb,
            QueuedAt = now
        };
        dbContext.ExecutionWorkloadAssignments.Add(assignment);
        await dbContext.SaveChangesAsync(cancellationToken);
        return new ExecutionWorkloadReference(assignment.Id, assignment.FencingEpoch);
    }

    public async Task<int> AssignPendingAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var pending = await dbContext.ExecutionWorkloadAssignments.AsNoTracking()
            .Where(x => x.Status == ExecutionAssignmentStatus.Pending)
            // Park disconnected pipeline assignments before applying the page limit.
            // Recheck live authority after locking the assignment below.
            .Where(x => x.DeliveryBuildId == null || dbContext.DeliveryBuilds.Any(b =>
                b.Id == x.DeliveryBuildId && b.FailureCode != ComputeSoftware.Pending &&
                b.FailureCode != ComputeSoftware.Missing && (!b.IdempotencyKey.StartsWith("pipeline:") ||
                    b.Status == "Queued" && b.CancelRequestedAt == null &&
                    dbContext.Set<PipelineRun>().Any(r => r.BuildId == b.Id && r.Status == "Building"))))
            .OrderBy(x => x.QueuedAt)
            .Take(1000)
            .Select(x => new { x.Id, x.DeliveryBuildId, x.QueuedAt })
            .ToListAsync(cancellationToken);
        var deliveryIds = pending.Where(x => x.DeliveryBuildId.HasValue).Select(x => x.DeliveryBuildId!.Value).ToArray();
        var workstreams = await dbContext.DeliveryBuilds.AsNoTracking()
            .Where(x => deliveryIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.WorkstreamId, cancellationToken);
        var queues = pending.GroupBy(x => x.DeliveryBuildId.HasValue && workstreams.TryGetValue(x.DeliveryBuildId.Value, out var workstreamId)
                ? $"workstream:{workstreamId:D}"
                : $"unscoped:{x.Id:D}", StringComparer.Ordinal)
            .Select(group => new Queue<(Guid Id, DateTimeOffset QueuedAt)>(group
                .OrderBy(x => x.QueuedAt).Select(x => (x.Id, x.QueuedAt))))
            .OrderBy(queue => queue.Peek().QueuedAt)
            .ToList();
        var pendingIds = new List<Guid>(Math.Min(100, pending.Count));
        while (pendingIds.Count < 100 && queues.Count > 0)
        {
            foreach (var queue in queues.ToArray())
            {
                pendingIds.Add(queue.Dequeue().Id);
                if (queue.Count == 0) queues.Remove(queue);
                if (pendingIds.Count == 100) break;
            }
        }
        var pendingById = pending.ToDictionary(x => x.Id);
        var assigned = 0;
        var postgres = string.Equals(
            dbContext.Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
        foreach (var assignmentId in pendingIds)
        {
            // Resolve private registry inputs outside the assignment lock. No source bytes reach an Office here.
            if (pendingById[assignmentId].DeliveryBuildId is Guid pendingBuild &&
                !await PrepareInventoryAsync(assignmentId, pendingBuild, now, cancellationToken)) continue;
            now = timeProvider.GetUtcNow();
            await using var transaction = postgres
                ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;
            try
            {
                var assignment = postgres
                    ? await dbContext.ExecutionWorkloadAssignments
                        .FromSqlInterpolated($"SELECT * FROM \"ExecutionWorkloadAssignments\" WHERE \"Id\" = {assignmentId} FOR UPDATE")
                        .SingleOrDefaultAsync(cancellationToken)
                    : await dbContext.ExecutionWorkloadAssignments
                        .SingleOrDefaultAsync(x => x.Id == assignmentId, cancellationToken);
                if (assignment?.Status != ExecutionAssignmentStatus.Pending)
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    continue;
                }
                if (assignment.DeliveryBuildId is Guid buildId &&
                    (await dbContext.DeliveryBuilds.AsNoTracking().SingleOrDefaultAsync(b => b.Id == buildId, cancellationToken) is not { } build ||
                     !await PipelineBuildDispatch.CanStartAsync(dbContext, build, now, cancellationToken)))
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    continue;
                }
                if (assignment.DeliveryBuildId is Guid deliveryId)
                {
                    var queued = await dbContext.DeliveryBuilds.AsTracking().SingleAsync(x => x.Id == deliveryId, cancellationToken);
                    if (await ComputeSoftware.LegacyAsync(dbContext, queued, assignment.GuestImageDigest,
                        assignment.ArtifactDigest, now, true, cancellationToken) is string hold)
                    {
                        queued.FailureCode = hold;
                        queued.FailureSummary = hold == ComputeSoftware.Missing
                            ? "Register the immutable build image inventory in host administration."
                            : "Review project tools and libraries before assigning the build.";
                        queued.Revision++;
                        await dbContext.SaveChangesAsync(cancellationToken);
                        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                        continue;
                    }
                    // Software holds advance the build revision without consuming an execution attempt.
                    RefreshBuildRevision(assignment, queued);
                }
                if (postgres)
                    _ = await dbContext.ExecutionPools
                        .FromSqlInterpolated($"SELECT * FROM \"ExecutionPools\" WHERE \"Id\" = {assignment.ExecutionPoolId} FOR UPDATE")
                        .SingleAsync(cancellationToken);
                var node = await SelectNodeAsync(assignment, now, cancellationToken);
                if (node is null)
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    continue;
                }
                assignment.ExecutionNodeId = node.Node.Id;
                assignment.ProviderId = node.Provider.ProviderId;
                assignment.Status = ExecutionAssignmentStatus.Assigned;
                assignment.AssignedAt = now;
                if (!await RuntimeInternetGrant.IsCurrentAsync(dbContext, assignment.SpecificationJson, cancellationToken))
                {
                    assignment.Status = ExecutionAssignmentStatus.Fenced;
                    assignment.CompletedAt = now;
                    assignment.FailureCode = "runtime-internet-grant-changed";
                    assignment.LeaseExpiresAt = null;
                    await dbContext.SaveChangesAsync(cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    continue;
                }
                assignment.LeaseExpiresAt = now.Add(AssignmentLease);
                assignment.FencingEpoch++;
                assignment.AssignmentTokenHash = HashToken();
                assignment.ProviderInstanceId = null;
                dbContext.ExecutionAssignmentAttempts.Add(new ExecutionAssignmentAttempt
                {
                    AssignmentId = assignment.Id,
                    FencingEpoch = assignment.FencingEpoch,
                    ExecutionNodeId = node.Node.Id,
                    ProviderId = assignment.ProviderId,
                    AssignedAt = now
                });
                node.Node.LastAssignedAt = now;
                node.Node.UpdatedAt = now;
                await dbContext.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                assigned++;
            }
            catch (DbUpdateConcurrencyException)
            {
                if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
            }
        }
        return assigned;
    }

    private async Task<bool> PrepareInventoryAsync(Guid assignmentId, Guid buildId, DateTimeOffset now, CancellationToken ct)
    {
        var build = await dbContext.DeliveryBuilds.AsTracking().SingleOrDefaultAsync(x => x.Id == buildId, ct);
        if (build == null || !await PipelineBuildDispatch.CanStartAsync(dbContext, build, now, ct)) return false;
        if (build.SoftwareInventoryJson != null || build.CertificationRunId.HasValue ||
            build.RepositoryId == Guid.Empty) return true;
        var repository = await dbContext.SourceControlRepositories.AsNoTracking().Include(x => x.Connection)
            .SingleOrDefaultAsync(x => x.Id == build.RepositoryId && x.OrganizationId == build.OrganizationId, ct);
        if (repository?.IsPrivate == false) return true; // Public source has no managed registry restore.
        try
        {
            if (sourceControl == null || repository == null) throw new InvalidOperationException("Build source unavailable.");
            var snapshot = await ToolchainTrustedSource.PrepareAsync(sourceControl, repository, build, 512L * 1024 * 1024, ct);
            build.SoftwareInventoryJson = BuildPackageRestore.Inventory(snapshot.Archive);
            build.Revision++;
            await dbContext.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.ChangeTracker.Clear();
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException
            or KeyNotFoundException or JsonException or HttpRequestException or IOException)
        {
            // Never assign an unresolved lockfile or prevent unrelated queues from making progress.
            var job = await dbContext.ExecutionWorkloadAssignments.AsTracking().SingleOrDefaultAsync(x =>
                x.Id == assignmentId && x.DeliveryBuildId == buildId && x.Status == ExecutionAssignmentStatus.Pending, ct);
            if (job == null) return false;
            job.Status = ExecutionAssignmentStatus.Failed;
            job.FailureCode = build.FailureCode = "software-source-unavailable";
            job.SanitizedFailure = build.FailureSummary = "Cannot verify the pinned source and its package lock. Check repository access and exact registry pins.";
            job.CompletedAt = build.UpdatedAt = now;
            build.Status = W.DeliveryBuildStatuses.Failed;
            build.Revision++;
            try { await dbContext.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { dbContext.ChangeTracker.Clear(); }
            return false;
        }
    }

    public async Task<IReadOnlyList<ExecutionAssignmentLease>> GetNodeAssignmentsAsync(
        Guid nodeId,
        long sessionEpoch,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var node = await dbContext.ExecutionNodes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == nodeId, cancellationToken);
        if (node is null || node.Status != ExecutionNodeStatus.Ready ||
            node.ApprovedAt is null || node.DrainingAt is not null || node.RevokedAt is not null ||
            node.SessionEpoch != sessionEpoch || node.LastHeartbeatAt < now.Subtract(HeartbeatFreshness))
            return [];
        var assignments = await dbContext.ExecutionWorkloadAssignments.AsNoTracking()
            .Where(x => x.ExecutionNodeId == nodeId && ActiveStatuses.Contains(x.Status) && x.LeaseExpiresAt > now)
            .OrderBy(x => x.AssignedAt)
            .ToListAsync(cancellationToken);
        var allowed = new List<ExecutionWorkloadAssignment>();
        foreach (var assignment in assignments)
            if (await ComputeSoftware.LeaseAllowedAsync(dbContext, assignment, now, cancellationToken))
                allowed.Add(assignment);
        return allowed.Select(x => new ExecutionAssignmentLease(
                x.Id, nodeId, x.FencingEpoch, x.WorkloadKind, x.ProviderId,
                x.GuestImageDigest, x.ArtifactDigest, x.SpecificationJson,
                AssignmentEnvelope.Digest(x.SpecificationJson), x.LeaseExpiresAt!.Value))
            .ToList();
    }

    public async Task<string?> IssueArtifactReadGrantAsync(
        Guid nodeId,
        Guid assignmentId,
        long fencingEpoch,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var assignment = await dbContext.ExecutionWorkloadAssignments.SingleOrDefaultAsync(x =>
            x.Id == assignmentId && x.ExecutionNodeId == nodeId &&
            x.FencingEpoch == fencingEpoch && x.ArtifactDigest != null &&
            ActiveStatuses.Contains(x.Status) && x.LeaseExpiresAt > now,
            cancellationToken);
        if (assignment is null || !await ComputeSoftware.LeaseAllowedAsync(dbContext, assignment, now, cancellationToken))
            return null;
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        assignment.AssignmentTokenHash = Hash(token);
        assignment.ArtifactGrantTransferHash = null;
        assignment.ArtifactGrantInUseUntil = null;
        assignment.ArtifactGrantConsumedAt = null;
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return token;
        }
        catch (DbUpdateConcurrencyException)
        {
            await dbContext.Entry(assignment).ReloadAsync(cancellationToken);
            return null;
        }
    }

    public async Task<bool> RenewLeaseAsync(
        Guid nodeId,
        Guid assignmentId,
        long fencingEpoch,
        CancellationToken cancellationToken = default)
    {
        for (var retry = 0; retry < 3; retry++)
        {
            var now = timeProvider.GetUtcNow();
            var assignment = await dbContext.ExecutionWorkloadAssignments
                .Include(x => x.ExecutionNode)
                .SingleOrDefaultAsync(x => x.Id == assignmentId && x.ExecutionNodeId == nodeId, cancellationToken);
            if (assignment is null || assignment.FencingEpoch != fencingEpoch ||
                !ActiveStatuses.Contains(assignment.Status) || assignment.LeaseExpiresAt <= now ||
                assignment.ExecutionNode?.Status != ExecutionNodeStatus.Ready ||
                assignment.ExecutionNode.ApprovedAt is null || assignment.ExecutionNode.DrainingAt is not null ||
                assignment.ExecutionNode.RevokedAt is not null ||
                assignment.ExecutionNode.LastHeartbeatAt < now.Subtract(HeartbeatFreshness))
                return false;
            if (!await ComputeSoftware.LeaseAllowedAsync(dbContext, assignment, now, cancellationToken) ||
                !await RuntimeInternetGrant.IsCurrentAsync(dbContext, assignment.SpecificationJson, cancellationToken)) return false;
            assignment.LeaseExpiresAt = now.Add(AssignmentLease);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Security-token rotations and fencing can race renewal. Re-read all authority
                // before retrying; a conflict on one assignment must not break the Office stream.
                dbContext.ChangeTracker.Clear();
            }
        }
        return false;
    }

    public async Task<bool> ReportStatusAsync(
        Guid nodeId,
        Guid assignmentId,
        long fencingEpoch,
        ExecutionAssignmentStatus status,
        string? failureCode,
        string? sanitizedFailure,
        ExecutionWorkloadResult? result,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var assignment = await dbContext.ExecutionWorkloadAssignments
                .SingleOrDefaultAsync(x => x.Id == assignmentId && x.ExecutionNodeId == nodeId, cancellationToken);
            if (assignment is null || assignment.FencingEpoch != fencingEpoch ||
                assignment.LeaseExpiresAt <= timeProvider.GetUtcNow() || !CanTransition(assignment.Status, status))
                return false;
            var now = timeProvider.GetUtcNow();
            if (status == ExecutionAssignmentStatus.Running &&
                !await ComputeSoftware.LeaseAllowedAsync(dbContext, assignment, now, cancellationToken)) return false;
            assignment.Status = status;
            if (status == ExecutionAssignmentStatus.Running) assignment.StartedAt ??= now;
            if (status is ExecutionAssignmentStatus.Completed or ExecutionAssignmentStatus.Failed or ExecutionAssignmentStatus.Cancelled)
            {
                assignment.CompletedAt = now;
                assignment.LeaseExpiresAt = null;
            }
            assignment.FailureCode = Bound(failureCode, 128);
            assignment.SanitizedFailure = Bound(sanitizedFailure, 2048);
            if (result is not null)
            {
                assignment.ProviderInstanceId = Bound(result.ProviderInstanceId, 256);
                var execution = await dbContext.ExecutionAssignmentAttempts.SingleOrDefaultAsync(
                    x => x.AssignmentId == assignmentId && x.FencingEpoch == fencingEpoch, cancellationToken);
                if (execution is not null && !string.IsNullOrWhiteSpace(result.ProviderInstanceId))
                {
                    if (result.ProviderInstanceId.Length > 256 || execution.StoppedAt is not null ||
                        execution.ProviderInstanceId is not null && execution.ProviderInstanceId != result.ProviderInstanceId)
                    {
                        dbContext.ChangeTracker.Clear();
                        return false;
                    }
                    execution.ProviderInstanceId = result.ProviderInstanceId;
                }
                if (!string.IsNullOrWhiteSpace(result.LogExcerpt))
                    assignment.ResultLogExcerpt = Bound(result.LogExcerpt, 64 * 1024);
            }
            if (status is ExecutionAssignmentStatus.Completed or ExecutionAssignmentStatus.Failed or ExecutionAssignmentStatus.Cancelled)
                await ReconcileToolchainBuildTerminationAsync(assignment, status, now, cancellationToken);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Artifact-grant consumption deliberately rotates concurrency-protected token fields
                // in another request scope. Reload once so an otherwise valid Node status cannot tear
                // down the long-lived control stream merely because that security state changed.
                dbContext.ChangeTracker.Clear();
            }
        }
        return false;
    }

    public async Task<bool> CancelAsync(
        Guid assignmentId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var assignment = await dbContext.ExecutionWorkloadAssignments
            .SingleOrDefaultAsync(x => x.Id == assignmentId, cancellationToken);
        if (assignment is null || !assignment.IsActive) return false;
        if (assignment.WorkloadKind == ExecutionWorkloadKind.Runtime && dbContext.Database.IsRelational())
        {
            // Office can record teardown between startup inspection and cancellation.
            // Let the first terminal transition keep its reason, epoch and stop receipt.
            var now = timeProvider.GetUtcNow();
            var detail = Bound(reason, 2048);
            var updated = await dbContext.ExecutionWorkloadAssignments.Where(x => x.Id == assignmentId &&
                x.WorkloadKind == ExecutionWorkloadKind.Runtime &&
                (x.Status == ExecutionAssignmentStatus.Pending || ActiveStatuses.Contains(x.Status)))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, ExecutionAssignmentStatus.Cancelled)
                    .SetProperty(x => x.CompletedAt, now)
                    .SetProperty(x => x.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(x => x.FencingEpoch, x => x.FencingEpoch + 1)
                    .SetProperty(x => x.FailureCode, "control-plane-cancelled")
                    .SetProperty(x => x.SanitizedFailure, detail), cancellationToken);
            await dbContext.Entry(assignment).ReloadAsync(cancellationToken);
            return updated == 1;
        }
        assignment.Status = ExecutionAssignmentStatus.Cancelled;
        assignment.CompletedAt = timeProvider.GetUtcNow();
        assignment.LeaseExpiresAt = null;
        assignment.FencingEpoch++;
        assignment.FailureCode = "control-plane-cancelled";
        assignment.SanitizedFailure = Bound(reason, 2048);
        await ReconcileToolchainBuildTerminationAsync(
            assignment, ExecutionAssignmentStatus.Cancelled, timeProvider.GetUtcNow(), cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> FenceExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        // A durable terminal provider report ends the managed workload even if its
        // generic connected-service process remains alive. The stop journal still
        // requires authoritative Office teardown before releasing VM capacity.
        var completedBuildAssignments = await dbContext.ExecutionWorkloadAssignments.AsNoTracking().Where(x =>
            x.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild && x.DeliveryBuildId != null &&
            ActiveStatuses.Contains(x.Status) && dbContext.DeliveryBuilds.Any(build => build.Id == x.DeliveryBuildId &&
                (build.Status == W.DeliveryBuildStatuses.Succeeded || build.Status == W.DeliveryBuildStatuses.Failed ||
                 build.Status == W.DeliveryBuildStatuses.Blocked || build.Status == W.DeliveryBuildStatuses.Cancelled ||
                 build.Status == W.DeliveryBuildStatuses.Exhausted && build.Attempt > 0)))
            .OrderBy(x => x.QueuedAt).Select(x => x.Id).Take(100).ToArrayAsync(cancellationToken);
        foreach (var id in completedBuildAssignments)
            await CancelAsync(id, "The provider recorded a terminal build result; stop its managed VM.", cancellationToken);
        var expired = await dbContext.ExecutionWorkloadAssignments
            .Include(x => x.ExecutionNode)
            .Where(x => ActiveStatuses.Contains(x.Status) && x.LeaseExpiresAt <= now)
            .ToListAsync(cancellationToken);
        foreach (var assignment in expired)
        {
            var deliveryBuild = assignment.DeliveryBuildId.HasValue
                ? await dbContext.DeliveryBuilds.SingleOrDefaultAsync(
                    x => x.Id == assignment.DeliveryBuildId.Value, cancellationToken)
                : null;
            // Runtime boot credentials and MCP identity belong to one VM lifetime. Requeueing
            // this assignment would create another VM under an already-running runtime record.
            // Retire it instead; the runtime manager and durable work recovery create a fresh
            // runtime/boot grant after confirmed teardown. Builders retain their bounded retry.
            var runtimeLost = assignment.WorkloadKind == ExecutionWorkloadKind.Runtime;
            var exhausted = runtimeLost || assignment.Attempt >= MaximumAssignmentAttempts ||
                deliveryBuild is not null && deliveryBuild.Attempt - deliveryBuild.MaintenanceInterruptionCount >= deliveryBuild.MaximumAttempts;
            if (exhausted)
            {
                var expiredStatus = assignment.Status;
                var node = assignment.ExecutionNode;
                var nodeDescription = node is null
                    ? assignment.ExecutionNodeId?.ToString("D") ?? "unknown"
                    : $"{node.MachineName} ({node.Id:D}, version {node.NodeVersion}, session {node.SessionEpoch})";
                assignment.Status = ExecutionAssignmentStatus.Failed;
                assignment.CompletedAt = now;
                assignment.LeaseExpiresAt = null;
                assignment.FencingEpoch++;
                assignment.FailureCode = runtimeLost ? "runtime-assignment-lease-expired" : expiredStatus == ExecutionAssignmentStatus.Assigned
                    ? "assignment-not-acknowledged"
                    : "assignment-recovery-exhausted";
                assignment.SanitizedFailure = runtimeLost
                    ? "The runtime assignment lease expired. The runtime must be replaced with a fresh identity before durable work can resume."
                    : $"Office {nodeDescription} did not complete signed assignment {assignment.Id:D} " +
                      $"after {assignment.Attempt} execution attempts. Check the CSweet.Office.Node and guest logs.";
                ExhaustToolchainBuild(deliveryBuild, now, assignment.FailureCode, assignment.SanitizedFailure);
                continue;
            }
            assignment.ExecutionNodeId = null;
            assignment.Status = ExecutionAssignmentStatus.Pending;
            assignment.FencingEpoch++;
            assignment.Attempt++;
            assignment.LeaseExpiresAt = null;
            assignment.AssignedAt = null;
            assignment.StartedAt = null;
            assignment.FailureCode = "assignment-lease-expired";
            assignment.SanitizedFailure = "The execution node did not renew its assignment lease; the prior epoch was fenced.";
            RequeueToolchainBuild(deliveryBuild, now, assignment.FailureCode, assignment.SanitizedFailure);
            RefreshBuildRevision(assignment, deliveryBuild);
        }
        if (expired.Count > 0) await dbContext.SaveChangesAsync(cancellationToken);
        return expired.Count + completedBuildAssignments.Length;
    }

    private async Task ReconcileToolchainBuildTerminationAsync(
        ExecutionWorkloadAssignment assignment,
        ExecutionAssignmentStatus reportedStatus,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (assignment.WorkloadKind != ExecutionWorkloadKind.ToolchainBuild || !assignment.DeliveryBuildId.HasValue)
            return;
        var build = await dbContext.DeliveryBuilds.SingleOrDefaultAsync(
            x => x.Id == assignment.DeliveryBuildId.Value, cancellationToken);
        if (build is null || IsTerminalBuild(build.Status)) return;

        if (reportedStatus == ExecutionAssignmentStatus.Cancelled ||
            build.Status == W.DeliveryBuildStatuses.CancelRequested)
        {
            build.Status = W.DeliveryBuildStatuses.Cancelled;
            build.FailureCode = assignment.FailureCode ?? "execution-cancelled";
            build.FailureSummary = assignment.SanitizedFailure ?? build.CancellationReason;
            ClearBuildLease(build, now);
            return;
        }

        if (reportedStatus == ExecutionAssignmentStatus.Failed &&
            assignment.Attempt < MaximumAssignmentAttempts && build.Attempt - build.MaintenanceInterruptionCount < build.MaximumAttempts)
        {
            ResetAssignmentForRetry(assignment, now);
            RequeueToolchainBuild(build, now,
                assignment.FailureCode ?? "execution-infrastructure-failure",
                assignment.SanitizedFailure ?? "The isolated Office workload failed before it could report a durable build result.");
            RefreshBuildRevision(assignment, build);
            return;
        }

        if (reportedStatus == ExecutionAssignmentStatus.Completed)
        {
            build.Status = W.DeliveryBuildStatuses.Failed;
            build.FailureCode = "build-final-report-missing";
            build.FailureSummary = "The toolchain workload exited without a durable final build report.";
            ClearBuildLease(build, now);
            return;
        }

        ExhaustToolchainBuild(build, now,
            assignment.FailureCode ?? "assignment-recovery-exhausted",
            assignment.SanitizedFailure ?? "The isolated Office workload exhausted its recovery attempts.");
    }

    private static void RefreshBuildRevision(ExecutionWorkloadAssignment assignment, CSweet.Domain.Core.DeliveryBuildRecord? build)
    {
        if (build is null || assignment.WorkloadKind != ExecutionWorkloadKind.ToolchainBuild) return;
        var specification = System.Text.Json.Nodes.JsonNode.Parse(assignment.SpecificationJson) as System.Text.Json.Nodes.JsonObject;
        var revisionKey = specification?.Select(x => x.Key).FirstOrDefault(x => x.Equals("ExpectedBuildRevision", StringComparison.OrdinalIgnoreCase));
        if (revisionKey is null) return;
        specification![revisionKey] = build.Revision;
        assignment.SpecificationJson = specification.ToJsonString();
        assignment.SpecificationDigest = AssignmentEnvelope.Digest(assignment.SpecificationJson);
    }

    private static void ResetAssignmentForRetry(ExecutionWorkloadAssignment assignment, DateTimeOffset now)
    {
        assignment.ExecutionNodeId = null;
        assignment.Status = ExecutionAssignmentStatus.Pending;
        assignment.FencingEpoch++;
        assignment.Attempt++;
        assignment.LeaseExpiresAt = null;
        assignment.AssignedAt = null;
        assignment.StartedAt = null;
        assignment.CompletedAt = null;
        assignment.QueuedAt = now;
        assignment.ProviderInstanceId = null;
        assignment.ResultArtifactLocator = null;
        assignment.ResultArtifactDigest = null;
        assignment.ResultArtifactSignature = null;
        assignment.ResultArtifactFormatVersion = null;
        assignment.ResultArtifactOperatingSystem = null;
        assignment.ResultArtifactArchitecture = null;
    }

    private static void RequeueToolchainBuild(
        CSweet.Domain.Core.DeliveryBuildRecord? build,
        DateTimeOffset now,
        string failureCode,
        string failureSummary)
    {
        if (build is null || IsTerminalBuild(build.Status) || build.Status == W.DeliveryBuildStatuses.CancelRequested)
            return;
        build.Status = W.DeliveryBuildStatuses.Queued;
        build.ClaimId = null;
        build.ExecutionNodeId = null;
        build.LeaseExpiresAt = null;
        build.LastHeartbeatAt = null;
        build.FailureCode = failureCode;
        build.FailureSummary = failureSummary;
        build.Revision++;
        build.UpdatedAt = now;
    }

    private static void ExhaustToolchainBuild(
        CSweet.Domain.Core.DeliveryBuildRecord? build,
        DateTimeOffset now,
        string failureCode,
        string failureSummary)
    {
        if (build is null || IsTerminalBuild(build.Status)) return;
        build.Status = build.Status == W.DeliveryBuildStatuses.CancelRequested
            ? W.DeliveryBuildStatuses.Cancelled
            : W.DeliveryBuildStatuses.Exhausted;
        build.FailureCode = failureCode;
        build.FailureSummary = failureSummary;
        ClearBuildLease(build, now);
    }

    private static void ClearBuildLease(CSweet.Domain.Core.DeliveryBuildRecord build, DateTimeOffset now)
    {
        build.ClaimId = null;
        build.ExecutionNodeId = null;
        build.LeaseExpiresAt = null;
        build.LastHeartbeatAt = null;
        build.Revision++;
        build.UpdatedAt = now;
    }

    private static bool IsTerminalBuild(string status) => status is
        W.DeliveryBuildStatuses.Succeeded or W.DeliveryBuildStatuses.Failed or
        W.DeliveryBuildStatuses.Blocked or W.DeliveryBuildStatuses.Cancelled or
        W.DeliveryBuildStatuses.Exhausted;

    private async Task<NodeSelection?> SelectNodeAsync(
        ExecutionWorkloadAssignment assignment,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var staleAt = now.Subtract(HeartbeatFreshness);
        var pool = await dbContext.ExecutionPools.AsNoTracking()
            .SingleAsync(x => x.Id == assignment.ExecutionPoolId, cancellationToken);
        // Cancellation fences the assignment immediately. A donor still occupies its
        // Office slot until the runtime manager confirms remote shutdown. Count that
        // reservation at both limits so a later candidate cannot take it mid-handoff.
        var occupied = dbContext.ExecutionWorkloadAssignments.AsNoTracking()
            .Where(x => ActiveStatuses.Contains(x.Status) ||
                (x.Status == ExecutionAssignmentStatus.Cancelled &&
                 x.WorkloadKind == ExecutionWorkloadKind.Runtime &&
                 x.AgentRuntimeInstance!.Status == AgentRuntimeStatus.Stopping &&
                 x.AgentRuntimeInstance.Reason == AgentRuntimeManager.OnDemandCapacityReleaseReason));
        var activeInPool = await occupied.CountAsync(x => x.ExecutionPoolId == assignment.ExecutionPoolId, cancellationToken);
        if (activeInPool >= pool.MaximumActiveWorkloads || !PoolAllows(pool, assignment.BusinessId)) return null;
        var nodes = await dbContext.OfficesForPlacement(now)
            .Include(x => x.ExecutionPool)
            .Include(x => x.Providers)
            .Where(x => x.ExecutionPoolId == assignment.ExecutionPoolId &&
                x.ExecutionPool!.IsEnabled && x.Status == ExecutionNodeStatus.Ready &&
                x.ApprovedAt != null && x.DrainingAt == null && x.RevokedAt == null &&
                x.LastHeartbeatAt >= staleAt && x.CertificateExpiresAt > now &&
                x.AllocatableCpuCount >= assignment.ReservedCpuCount &&
                x.AllocatableMemoryMb >= assignment.ReservedMemoryMb &&
                x.AllocatableDiskMb >= assignment.ReservedDiskMb)
            .ToListAsync(cancellationToken);
        nodes = nodes.Where(node =>
                string.Equals(node.ProtocolVersion, "1.0", StringComparison.Ordinal) &&
                Version.TryParse(node.NodeVersion, out var version) &&
                version >= ExecutionFleetService.MinimumNodeVersion &&
                LabelsMatch(pool.RequiredLabelsJson, node.LabelsJson) &&
                SecurityPostureAllows(node.LabelsJson, assignment.SpecificationJson))
            .ToList();
        if (nodes.Count == 0) return null;
        var nodeIds = nodes.Select(x => x.Id).ToArray();
        var reservations = await occupied
            .Where(x => x.ExecutionNodeId != null && nodeIds.Contains(x.ExecutionNodeId.Value))
            .GroupBy(x => x.ExecutionNodeId!.Value)
            .Select(group => new NodeReservation(
                group.Key,
                group.Sum(x => x.ReservedCpuCount),
                group.Sum(x => x.ReservedMemoryMb),
                group.Sum(x => x.ReservedDiskMb),
                group.Count()))
            .ToDictionaryAsync(x => x.NodeId, cancellationToken);

        return nodes.SelectMany(node => node.Providers
                .Where(provider => provider.IsAvailable &&
                    (!dbContext.CombinedOfficeEnrollmentId.HasValue || provider.ProviderId == "hyperv-gen2") &&
                    provider.BrokerProtocolVersion is "1.0" or "1.1" &&
                    NetworkPlacementAllows(provider, assignment.SpecificationJson) &&
                    IsSha256(provider.CertificationEvidenceDigest) &&
                    provider.CertifiedAt <= now &&
                    (provider.CertificationExpiresAt == null || provider.CertificationExpiresAt > now) &&
                    string.Equals(provider.GuestImageDigest, assignment.GuestImageDigest, StringComparison.Ordinal) &&
                    (string.IsNullOrWhiteSpace(assignment.ProviderId) || string.Equals(provider.ProviderId, assignment.ProviderId, StringComparison.Ordinal)) &&
                    Supports(provider, assignment.WorkloadKind))
                .Select(provider => Score(node, provider, reservations.GetValueOrDefault(node.Id), assignment)))
            .Where(selection => selection.Fits)
            .OrderBy(selection => selection.DominantUtilization)
            .ThenBy(selection => selection.Node.LastAssignedAt ?? DateTimeOffset.MinValue)
            .ThenBy(selection => selection.Node.Id)
            .FirstOrDefault();
    }

    private static NodeSelection Score(
        ExecutionNode node,
        ExecutionNodeProvider provider,
        NodeReservation? reservation,
        ExecutionWorkloadAssignment assignment)
    {
        var cpu = reservation?.Cpu ?? 0;
        var memory = reservation?.Memory ?? 0;
        var disk = reservation?.Disk ?? 0;
        var count = reservation?.Count ?? 0;
        var score = ExecutionPlacementPolicy.Score(new ExecutionPlacementResources(
            node.AllocatableCpuCount, node.AllocatableMemoryMb, node.AllocatableDiskMb,
            node.MaximumConcurrentWorkloads, cpu, memory, disk, count,
            assignment.ReservedCpuCount, assignment.ReservedMemoryMb, assignment.ReservedDiskMb));
        return new NodeSelection(node, provider, score.Fits, score.DominantUtilization);
    }

    private async Task<Guid> DefaultPoolIdAsync(ExecutionWorkloadKind kind, CancellationToken cancellationToken)
    {
        var settings = await dbContext.AgentRuntimeGlobalSettings.AsNoTracking()
            .OrderBy(x => x.UpdatedAt).FirstAsync(cancellationToken);
        return kind is ExecutionWorkloadKind.Builder or ExecutionWorkloadKind.ToolchainBuild
            ? settings.DefaultBuildExecutionPoolId ?? throw new InvalidOperationException("The default build execution pool is not configured.")
            : settings.DefaultRuntimeExecutionPoolId ?? throw new InvalidOperationException("The default runtime execution pool is not configured.");
    }

    private static void Validate(ExecutionWorkloadRequest request)
    {
        var bindingIsValid = request.WorkloadKind switch
        {
            ExecutionWorkloadKind.Builder => request.AgentBuildJobId.HasValue &&
                !request.AgentRuntimeInstanceId.HasValue && !request.DeliveryBuildId.HasValue,
            ExecutionWorkloadKind.Runtime => !request.AgentBuildJobId.HasValue &&
                request.AgentRuntimeInstanceId.HasValue && !request.DeliveryBuildId.HasValue,
            ExecutionWorkloadKind.ToolchainBuild => !request.AgentBuildJobId.HasValue &&
                request.AgentRuntimeInstanceId.HasValue && request.DeliveryBuildId.HasValue,
            _ => false
        };
        if (!bindingIsValid ||
            !IsSha256(request.GuestImageDigest) ||
            request.ArtifactDigest is not null && !IsSha256(request.ArtifactDigest) ||
            request.CpuCount < 1 || request.MemoryMb < 128 || request.DiskMb < 64 ||
            request.SpecificationJson.Length is < 2 or > 1024 * 1024)
            throw new ArgumentException("The execution workload request is invalid.", nameof(request));
        using var _ = JsonDocument.Parse(request.SpecificationJson);
    }

    internal static bool NetworkPlacementAllows(ExecutionNodeProvider provider, string specificationJson)
    {
        using var json = JsonDocument.Parse(specificationJson);
        var root = json.RootElement;
        if ((root.TryGetProperty("BrokerLease", out var lease) || root.TryGetProperty("brokerLease", out lease)) &&
            (lease.TryGetProperty("ProtocolVersion", out var version) || lease.TryGetProperty("protocolVersion", out version)) &&
            version.GetString() != provider.BrokerProtocolVersion && !(version.GetString() == "1.0" && provider.BrokerProtocolVersion == "1.1")) return false;
        if (root.TryGetProperty("NetworkPolicy", out var network) && network.ValueKind != JsonValueKind.Null ||
            root.TryGetProperty("networkPolicy", out network) && network.ValueKind != JsonValueKind.Null)
        {
            var mode = network.TryGetProperty("Mode", out var value) || network.TryGetProperty("mode", out value) ? value.GetString() : null;
            return provider.SupportsPublicInternet && provider.BrokerProtocolVersion == "1.1" &&
                (mode == RuntimeNetworkPolicy.PublicInternetIpv4 && provider.CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v15-ipv4" or "csweet-hardware-vm-smoke-v16" or "csweet-hardware-vm-smoke-v16-ipv4" || mode == RuntimeNetworkPolicy.PublicInternet &&
                    provider.CertificationSuiteVersion is "csweet-hardware-vm-smoke-v15" or "csweet-hardware-vm-smoke-v16");
        }
        return true;
    }

    private static bool Supports(ExecutionNodeProvider provider, ExecutionWorkloadKind kind) => kind switch
    {
        ExecutionWorkloadKind.Builder => provider.SupportsBuilderWorkloads,
        ExecutionWorkloadKind.Runtime => provider.SupportsRuntimeWorkloads,
        ExecutionWorkloadKind.ToolchainBuild => provider.SupportsToolchainBuildWorkloads,
        _ => false
    };

    private static bool CanTransition(ExecutionAssignmentStatus current, ExecutionAssignmentStatus next) =>
        (current, next) switch
        {
            (ExecutionAssignmentStatus.Assigned, ExecutionAssignmentStatus.Starting or ExecutionAssignmentStatus.Cancelled or ExecutionAssignmentStatus.Failed) => true,
            (ExecutionAssignmentStatus.Starting, ExecutionAssignmentStatus.Running or ExecutionAssignmentStatus.Cancelled or ExecutionAssignmentStatus.Failed) => true,
            (ExecutionAssignmentStatus.Running, ExecutionAssignmentStatus.Stopping or ExecutionAssignmentStatus.Completed or ExecutionAssignmentStatus.Cancelled or ExecutionAssignmentStatus.Failed) => true,
            (ExecutionAssignmentStatus.Stopping, ExecutionAssignmentStatus.Completed or ExecutionAssignmentStatus.Cancelled or ExecutionAssignmentStatus.Failed) => true,
            _ => false
        };

    private static string HashToken() => Convert.ToHexStringLower(SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
    private static string Hash(string value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Base64Url(byte[] value) => Convert.ToBase64String(value)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string? Bound(string? value, int maximum) => string.IsNullOrWhiteSpace(value)
        ? null : new string(value.Where(character => !char.IsControl(character)).Take(maximum).ToArray());

    private static bool PoolAllows(ExecutionPool pool, string? businessId)
    {
        try
        {
            var allowed = JsonSerializer.Deserialize<string[]>(pool.AllowedBusinessIdsJson) ?? [];
            return allowed.Length == 0 || businessId is not null &&
                allowed.Contains(businessId, StringComparer.Ordinal);
        }
        catch (JsonException) { return false; }
    }

    private static bool LabelsMatch(string requiredJson, string labelsJson)
    {
        try
        {
            var required = JsonSerializer.Deserialize<Dictionary<string, string>>(requiredJson) ?? [];
            var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(labelsJson) ?? [];
            return required.All(item => labels.TryGetValue(item.Key, out var value) &&
                string.Equals(value, item.Value, StringComparison.Ordinal));
        }
        catch (JsonException) { return false; }
    }

    private static bool SecurityPostureAllows(string labelsJson, string specificationJson)
    {
        try
        {
            var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(labelsJson) ?? [];
            var profile = labels.GetValueOrDefault("csweet.security.profile") ?? "baseline";
            if (!string.Equals(profile, "development", StringComparison.Ordinal)) return true;
            if (!string.Equals(labels.GetValueOrDefault("csweet.security.development-assignments"), "true", StringComparison.Ordinal))
                return false;
            using var specification = JsonDocument.Parse(specificationJson);
            return specification.RootElement.TryGetProperty("allowDevelopmentSecurityPosture", out var allowed) &&
                allowed.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static string BindSecurityPolicy(string specificationJson, bool allowDevelopmentSecurityPosture)
    {
        using var document = JsonDocument.Parse(specificationJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The workload specification must be a JSON object.", nameof(specificationJson));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "allowDevelopmentSecurityPosture", StringComparison.Ordinal)) continue;
                property.WriteTo(writer);
            }
            writer.WriteBoolean("allowDevelopmentSecurityPosture", allowDevelopmentSecurityPosture);
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
    private static bool IsSha256(string value) => value.Length == 71 && value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private sealed record NodeSelection(
        ExecutionNode Node,
        ExecutionNodeProvider Provider,
        bool Fits,
        double DominantUtilization);

    private sealed record NodeReservation(Guid NodeId, int Cpu, int Memory, int Disk, int Count);
}
