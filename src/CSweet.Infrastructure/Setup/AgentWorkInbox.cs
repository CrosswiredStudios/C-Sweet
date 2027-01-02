using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Application.Setup;
using CSweet.Contracts.Plugins;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.Setup;

public sealed record ClaimedAgentWork(
    Guid WorkId,
    int Attempt,
    AgentWorkKind Kind,
    string Name,
    JsonElement Payload,
    string LeaseToken,
    DateTimeOffset LeaseExpiresAt,
    DateTimeOffset Deadline,
    Guid? EventId,
    string CorrelationId)
{
    public CSweet.Agent.SDK.WorkloadResources? Resources { get; init; }
}

public sealed record AgentWorkCompletion(
    bool Succeeded,
    JsonElement? Value,
    string? Error,
    string? FailureCode = null,
    bool? Retryable = null);
public sealed record AgentWorkProgressValue(long Sequence, JsonElement Value, ChatTextCheckpoint? Checkpoint = null);
public sealed record AgentWorkState(AgentWorkStatus Status, AgentWorkCompletion? Completion, string? Error)
{
    public DateTimeOffset? BudgetAdjustedDeadline { get; init; }
}

public sealed class AgentWorkReportedFailureException(
    string message,
    string? failureCode,
    bool retryable) : Exception(message)
{
    public string? FailureCode { get; } = failureCode;
    public bool Retryable { get; } = retryable;
}

public sealed partial class AgentWorkInbox(
    CSweetDbContext db,
    IDataProtectionProvider protectionProvider,
    TimeProvider timeProvider,
    IAuditEventWriter? audit = null,
    IEnumerable<IAgentWorkResultObserver>? resultObservers = null)
{
    // The in-process gate protects concurrent request scopes; PostgreSQL's advisory lock below
    // provides the same per-installation guarantee across AgentHost replicas.
    internal static readonly ConcurrentDictionary<Guid, SemaphoreSlim> ClaimLocks = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(3);
    internal const string DeadlineElapsedBeforeClaimReason = "The work deadline elapsed before the item could be claimed.";
    internal const string InterruptedTurnDeadline = "The collaboration lease expired and the deadline passed before another attempt.";
    internal const string PriorRuntimeLeaseExpired = "The prior runtime lease expired.";
    internal const string LeaseExpiredError = "lease_expired";
    private const int MaximumPayloadBytes = 256 * 1024;
    private const int MaximumProgressBytes = 64 * 1024;
    private const int MaximumResultBytes = 1024 * 1024;
    private const int MaximumQueuedWorkPerInstallation = 1000;
    // Bounded local tool start/result reports share this budget with SDK model progress.
    private const int MaximumProgressRecordsPerWork = 4096;
    private readonly IDataProtector _protector =
        protectionProvider.CreateProtector("CSweet.AgentWorkInbox.v1");

    public Task<AgentWorkItem> EnqueueAsync(
        string organizationId,
        Guid installationId,
        AgentWorkKind kind,
        string name,
        JsonElement payload,
        string idempotencyKey,
        DateTimeOffset deadline,
        string? correlationId = null,
        string? causationId = null,
        string? sourceType = null,
        string? sourceId = null,
        int maximumAttempts = 3,
        CancellationToken cancellationToken = default,
        string? memoryRecallReceiptJson = null)
        => EnqueueCoreAsync(organizationId, installationId, kind, name, payload, idempotencyKey, deadline,
            correlationId, causationId, sourceType, sourceId, maximumAttempts, cancellationToken, memoryRecallReceiptJson, null);

    // Only the trusted schedulers construct these envelopes from authorized stages.
    // Their evidence grows with the dependency graph. The public JSON entry point
    // cannot opt out of its size check by imitating an execution capability or source.
    internal Task<AgentWorkItem> EnqueueAssignmentAsync(Shared.WorkExecutionAssignment assignment,
        string idempotencyKey, CancellationToken ct)
    {
        var task = assignment.Scope == Shared.WorkExecutionScopes.Task;
        var correlation = task ? assignment.TaskSprintExecutionId :
            assignment.DeliveryPlanId ?? throw new InvalidOperationException("A delivery assignment needs a plan.");
        var installation = assignment.AgentInstallationId ??
            throw new InvalidOperationException("An inbox assignment requires an assigned installation.");
        return EnqueueCoreAsync(assignment.OrganizationId.ToString(), installation, AgentWorkKind.Capability,
            Shared.WorkManagementCapabilityNames.ExecutionRun, JsonSerializer.SerializeToElement(assignment, JsonOptions),
            idempotencyKey, assignment.Deadline, correlation.ToString("N"), assignment.StageExecutionId.ToString("N"),
            task ? "WorkStageExecution" : "WorkDeliveryStage", assignment.StageExecutionId.ToString("D"),
            1, ct, null, null, platformAssignment: true);
    }

    private async Task<AgentWorkItem> EnqueueCoreAsync(
        string organizationId, Guid installationId, AgentWorkKind kind, string name, JsonElement payload,
        string idempotencyKey, DateTimeOffset deadline, string? correlationId, string? causationId,
        string? sourceType, string? sourceId, int maximumAttempts, CancellationToken cancellationToken,
        string? memoryRecallReceiptJson, NativeWorkInputEvidence? nativeInputs, bool platformAssignment = false)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var payloadHash = Convert.ToHexString(SHA256.HashData(bytes));
        nativeInputs?.RequirePayload(payloadHash, organizationId, installationId, kind, name, correlationId, sourceType, sourceId);
        if (memoryRecallReceiptJson?.Length > 131072)
            throw new InvalidOperationException("Memory recall receipt is too large.");
        if (memoryRecallReceiptJson is not null)
        {
            CSweet.Infrastructure.Core.MemoryRecallDispatchEvidence.ValidatePromptPayload(memoryRecallReceiptJson, payload);
            memoryRecallReceiptJson = CSweet.Infrastructure.Core.MemoryRecallDispatchEvidence.BindPayload(
                memoryRecallReceiptJson, payloadHash, organizationId, installationId, sourceType, sourceId);
        }
        // Coordination carries the retained transcript as well as the current artifact.
        // Allow its larger reviewed planning handoff without widening unrelated events.
        var maximumPayloadBytes = sourceType == "agent-coordination" && name == CSweet.Agent.SDK.AgentCoordinationEvents.TurnRequested
            ? 4 * 1024 * 1024 : MaximumPayloadBytes;
        if (!platformAssignment && bytes.Length > maximumPayloadBytes)
            throw new InvalidOperationException($"Agent work payloads may not exceed {maximumPayloadBytes} bytes.");
        if (deadline <= timeProvider.GetUtcNow())
            throw new InvalidOperationException("Agent work must have a future deadline.");
        if (kind == AgentWorkKind.Event &&
            (!Guid.TryParse(sourceId, out var eventId) || eventId == Guid.Empty))
            throw new InvalidOperationException(
                "Event work requires the originating event ID.");

        var installation = await db.AgentInstallations.AsNoTracking().SingleAsync(
            x => x.Id == installationId && x.IsEnabled && x.BusinessId == organizationId &&
                x.RevisionStatus == PluginRevisionStatus.Active,
            cancellationToken);
        if (kind == AgentWorkKind.Capability && Guid.TryParse(organizationId, out var projectOrganization))
            await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, timeProvider).RequireCapabilityWorkAsync(projectOrganization, installationId, name, payload, cancellationToken);
        var existing = await db.AgentWorkItems.SingleOrDefaultAsync(
            x => x.AgentInstallationId == installationId &&
                 x.IdempotencyKey == idempotencyKey,
            cancellationToken);
        var erasedKey = ErasedIdempotencyKey(idempotencyKey);
        if (existing?.MemoryErasedAt is not null || await db.AgentWorkItems.AsNoTracking().AnyAsync(x =>
            x.AgentInstallationId == installationId && x.MemoryErasedAt != null && x.IdempotencyKey == erasedKey, cancellationToken))
            throw new InvalidOperationException("Erased work cannot be replayed. Create a new reviewed request.");
        if (existing is not null &&
            existing.OrganizationId == organizationId && existing.Kind == kind && existing.Name == name &&
            existing.PayloadHash == payloadHash && existing.MemoryRecallReceiptJson == memoryRecallReceiptJson &&
            existing.NativeWorkInputReceiptJson == nativeInputs?.Bind(existing) &&
            (kind != AgentWorkKind.Event ||
             string.Equals(existing.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)))
            return existing;
        if (existing is not null)
            throw new InvalidOperationException(
                "The idempotency key is already bound to different work content.");

        if (installation.SetupState != PluginSetupState.Ready)
        {
            var manifestJson = await db.AgentPackageVersions.AsNoTracking()
                .Where(x => x.Id == installation.PackageVersionId).Select(x => x.ManifestJson)
                .SingleOrDefaultAsync(cancellationToken);
            var manifest = JsonSerializer.Deserialize<PluginManifest>(manifestJson ?? "{}", JsonOptions)
                ?? throw new InvalidOperationException("The plugin manifest is unavailable during setup.");
            var isBootstrap = kind == AgentWorkKind.Capability && sourceType == "plugin-setup" &&
                manifest.Provides.Any(x => x.Name == name && x.RiskClass == "bootstrap");
            var isAssistance = PluginSetupAssistancePolicy.Enabled(manifest) &&
                await new PluginSetupAssistancePolicy(db).AllowsWorkAsync(organizationId, installationId,
                    kind, name, payload, sourceType, cancellationToken);
            if (!isBootstrap && !isAssistance)
                throw new InvalidOperationException("Only manifest-declared bootstrap callbacks may run before setup completes.");
        }
        var queueDepth = await db.AgentWorkItems.CountAsync(
            x => x.AgentInstallationId == installationId &&
                 (x.Status == AgentWorkStatus.Pending || x.Status == AgentWorkStatus.Leased || x.Status == AgentWorkStatus.WaitingForBudget),
            cancellationToken);
        if (queueDepth >= MaximumQueuedWorkPerInstallation)
            throw new InvalidOperationException(
                $"The installation queue limit of {MaximumQueuedWorkPerInstallation} work items was reached.");
        var now = timeProvider.GetUtcNow();
        var item = new AgentWorkItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = installation.BusinessId,
            AgentInstallationId = installation.Id,
            Kind = kind,
            Name = name,
            ProtectedPayload = _protector.Protect(bytes),
            PayloadHash = payloadHash,
            MemoryRecallReceiptJson = memoryRecallReceiptJson,
            CorrelationId = correlationId ?? Guid.NewGuid().ToString("N"),
            CausationId = causationId,
            SourceType = sourceType,
            SourceId = sourceId,
            IdempotencyKey = idempotencyKey,
            AvailableAt = now,
            DeadlineAt = deadline,
            MaximumAttempts = Math.Clamp(maximumAttempts, 1, 10),
            CreatedAt = now
        };
        item.NativeWorkInputReceiptJson = nativeInputs?.Bind(item);
        db.AgentWorkItems.Add(item);
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.PrepareAsync(db, item, timeProvider, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        AgentRuntimeMetrics.Work("enqueued", kind);
        return item;
    }

    public async Task<ClaimedAgentWork?> ClaimAsync(
        McpAgentSession session,
        CancellationToken cancellationToken)
    {
        var claimLock = ClaimLocks.GetOrAdd(
            session.AgentInstallationId,
            static _ => new SemaphoreSlim(1, 1));
        await claimLock.WaitAsync(cancellationToken);
        try
        {
            return await WorkExecutionConflictRetry.RunAsync(db,
                () => ClaimCoreAsync(session, cancellationToken), cancellationToken);
        }
        finally
        {
            claimLock.Release();
        }
    }

    private async Task<ClaimedAgentWork?> ClaimCoreAsync(
        McpAgentSession session,
        CancellationToken cancellationToken)
    {
        var now = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        var installation = await db.AgentInstallations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == session.AgentInstallationId && x.BusinessId == session.OrganizationId &&
                x.IsEnabled && x.RevisionStatus == PluginRevisionStatus.Active, cancellationToken);
        if (installation is null) return null;
        if (Guid.TryParse(session.OrganizationId, out var benchmarkOrganization))
        {
            var trial = await db.BenchmarkTrials.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == benchmarkOrganization, cancellationToken);
            if (trial is not null && (trial.Status is not ("Running" or "Blocked") ||
                await db.WorkLifecycleEvents.AnyAsync(x => x.OrganizationId == benchmarkOrganization &&
                    x.ResourceId == trial.WorkstreamId && x.ResourceKind == "Project" && x.Status == "Completed" &&
                    x.OccurredAt >= trial.StartedAt, cancellationToken))) return null;
        }
        var isolationLevel = db.Database.IsNpgsql()
            ? IsolationLevel.ReadCommitted
            : IsolationLevel.Serializable;
        await using var transaction = await db.Database.BeginTransactionAsync(
            isolationLevel,
            cancellationToken);

        if (db.Database.IsNpgsql())
        {
            var lockKey = $"agent-work-claim:{session.OrganizationId}:{session.AgentInstallationId:D}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
                cancellationToken);
            now = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        }

        if (await db.AgentRuntimeInstances.AsNoTracking().AnyAsync(x => x.Id == session.RuntimeInstanceId &&
                (x.MemoryResetRequestedAt != null || x.Status == AgentRuntimeStatus.Stopping ||
                 x.CompletedAt != null), cancellationToken)) return null;

        // The Chief's tool audit context must identify exactly one active callback.
        if (Guid.TryParse(session.OrganizationId, out var chiefOrg) &&
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.ChiefAsync(db, chiefOrg, session.AgentInstallationId, cancellationToken) is not null &&
            await db.AgentWorkAttempts.AnyAsync(x => x.AgentWorkItem!.AgentInstallationId == session.AgentInstallationId &&
                x.FinishedAt == null && x.LeaseExpiresAt > now && x.AgentWorkItem.Status == AgentWorkStatus.Leased &&
                x.AgentWorkItem.DeadlineAt > now, cancellationToken))
            return null;

        // Delivered work may already have committed business effects. If its retained context
        // outlives the execution lease/deadline, fence it before ordinary expiry can requeue it.
        // The reset settles it nonretryably; an incompatible pending item still has no lease.
        var expiredRetainedWork = await db.AgentWorkAttempts.AsNoTracking().Where(x =>
                x.RuntimeInstanceId == session.RuntimeInstanceId && x.FinishedAt == null &&
                (x.LeaseExpiresAt <= now || x.AgentWorkItem!.DeadlineAt <= now) &&
                x.AgentWorkItem!.Status == AgentWorkStatus.Leased &&
                x.AgentWorkItem.AgentInstallationId == session.AgentInstallationId &&
                x.AgentWorkItem.OrganizationId == session.OrganizationId &&
                db.AgentMemoryReadReceipts.Any(receipt => receipt.RuntimeId == session.RuntimeInstanceId &&
                    receipt.WorkId == x.AgentWorkItemId && receipt.Attempt == x.Attempt))
            .OrderBy(x => x.Id).Select(x => (Guid?)x.AgentWorkItemId).FirstOrDefaultAsync(cancellationToken);
        if (expiredRetainedWork is { } expiredWorkId)
        {
            await new AgentMemoryRuntimeReset(db).StageAsync(session.RuntimeInstanceId, session.TickId,
                session.AgentInstallationId, session.OrganizationId, session.GrantRevision,
                CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException.RetainedEvidence, cancellationToken,
                $"validation=claim.consumer-lease-expired;work={expiredWorkId:D}");
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var expiredPending = await db.AgentWorkItems
            .Where(x =>
                x.OrganizationId == session.OrganizationId &&
                x.AgentInstallationId == session.AgentInstallationId &&
                x.Status == AgentWorkStatus.Pending &&
                x.DeadlineAt <= now)
            .ToListAsync(cancellationToken);
        foreach (var expiredItem in expiredPending)
        {
            expiredItem.Status = AgentWorkStatus.DeadLetter;
            expiredItem.LastError = expiredItem.SourceType == "agent-coordination" && expiredItem.AttemptCount > 0 &&
                expiredItem.LastError == PriorRuntimeLeaseExpired ? InterruptedTurnDeadline : DeadlineElapsedBeforeClaimReason;
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, expiredItem, now, cancellationToken);
            await RecordTicketFailureAsync(expiredItem, expiredItem.AttemptCount, expiredItem.LastError, now, cancellationToken);
            await FailCoordinationForWorkAsync(expiredItem, expiredItem.LastError, now, cancellationToken);
            AgentRuntimeMetrics.Work("dead_lettered", expiredItem.Kind);
        }

        // An attempt also ends when the runtime that held it is gone (terminal). Its heartbeat can never
        // resume, so waiting out the rest of the work lease only delays the retry: on 2026-11-13 a runtime
        // retired by an Office lease failure left its ticket idle for three minutes and then blocked.
        var expired = await db.AgentWorkAttempts
            .Include(x => x.AgentWorkItem)
            .Where(x => x.FinishedAt == null &&
                        (x.LeaseExpiresAt <= now ||
                         (x.RuntimeInstanceId != session.RuntimeInstanceId && x.RuntimeInstance != null &&
                             x.RuntimeInstance.Status != AgentRuntimeStatus.Queued && x.RuntimeInstance.Status != AgentRuntimeStatus.Starting &&
                             x.RuntimeInstance.Status != AgentRuntimeStatus.WaitingForMcpSession && x.RuntimeInstance.Status != AgentRuntimeStatus.Running &&
                             x.RuntimeInstance.Status != AgentRuntimeStatus.CompletionReported && x.RuntimeInstance.Status != AgentRuntimeStatus.Stopping)) &&
                        x.AgentWorkItem!.OrganizationId == session.OrganizationId &&
                        x.AgentWorkItem.AgentInstallationId == session.AgentInstallationId &&
                        x.AgentWorkItem!.Status == AgentWorkStatus.Leased)
            .ToListAsync(cancellationToken);
        foreach (var expiredAttempt in expired)
        {
            expiredAttempt.FinishedAt = now;
            expiredAttempt.Error = LeaseExpiredError;
            var work = expiredAttempt.AgentWorkItem!;
            // Settle an already expired collaboration with the lease. It cannot
            // be claimed again, even if the installation never polls a second time.
            var interrupted = work.SourceType == "agent-coordination" && work.DeadlineAt <= now;
            work.Status = interrupted || work.AttemptCount - work.ResourceReplacementCount - work.MaintenanceInterruptionCount - work.BudgetInterruptionCount >= work.MaximumAttempts
                ? AgentWorkStatus.DeadLetter
                : AgentWorkStatus.Pending;
            work.AvailableAt = now;
            work.LastError = interrupted ? InterruptedTurnDeadline : PriorRuntimeLeaseExpired;
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, work, now, cancellationToken);
            await RecordTicketFailureAsync(work, expiredAttempt.Attempt, work.LastError, now, cancellationToken);
            if (work.Status == AgentWorkStatus.DeadLetter)
                await FailCoordinationForWorkAsync(work, work.LastError, now, cancellationToken);
            AgentRuntimeMetrics.Work(
                work.Status == AgentWorkStatus.DeadLetter ? "dead_lettered" : "requeued",
                work.Kind);
        }

        var item = await db.AgentWorkItems
            .Where(x => x.OrganizationId == session.OrganizationId &&
                        x.AgentInstallationId == session.AgentInstallationId &&
                        x.Status == AgentWorkStatus.Pending &&
                        x.AvailableAt <= now &&
                        x.DeadlineAt > now)
            .Rank(now)
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.Item.AvailableAt)
            .ThenBy(x => x.Item.CreatedAt)
            .ThenBy(x => x.Item.Id)
            .Select(x => x.Item)
            .FirstOrDefaultAsync(cancellationToken);
        // Requeued work becomes visible to the ranking query only after settlement.
        // Preserve the normal two-step recovery instead of leasing a review in that gap.
        if (item is null || (item.Kind == AgentWorkKind.Event && AgentWorkPriority.ReviewEvents.Contains(item.Name) &&
            expired.Any(a => a.AgentWorkItem!.Status == AgentWorkStatus.Pending && a.AgentWorkItem.DeadlineAt > now)))
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var recoveredOnboarding = item.Kind == AgentWorkKind.Event && item.Name == CSweet.Agent.SDK.AgentLifecycleEvents.Onboarded
            ? await OnboardingRecoveryBudget.FindAsync(db, item, cancellationToken) : null;
        if (recoveredOnboarding is not null)
        {
            var receipt = OnboardingRecoveryBudget.Read(recoveredOnboarding, item);
            var source = await db.AgentOnboardingEventOutbox.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == receipt.Receipt.EventId && x.OrganizationId.ToString() == item.OrganizationId, cancellationToken);
            var acknowledged = source?.Status is CSweet.Domain.Communications.AgentOnboardingEventOutboxStatus.Delivered or CSweet.Domain.Communications.AgentOnboardingEventOutboxStatus.Cancelled;
            if (acknowledged || source is null || item.AttemptCount >= receipt.Receipt.PermittedAttempt ||
                receipt.PackageVersionId != installation.PackageVersionId || item.DeadlineAt != receipt.Receipt.DeadlineAt || now >= receipt.Receipt.DeadlineAt)
            {
                item.Status = acknowledged ? AgentWorkStatus.Cancelled : AgentWorkStatus.DeadLetter;
                item.CompletedAt = now;
                item.LastError = acknowledged ? "Onboarding was already acknowledged or cancelled." : "The operator-authorized onboarding attempt budget is exhausted or changed.";
                await db.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
                return null;
            }
        }

        // Setup state can change after enqueue (for example on disconnection). Never release an
        // earlier ordinary-work payload into the restricted setup runtime.
        var payload = JsonDocument.Parse(_protector.Unprotect(item.ProtectedPayload)).RootElement.Clone();
        if (installation.SetupState != PluginSetupState.Ready)
        {
            var manifestJson = await db.AgentPackageVersions.AsNoTracking()
                .Where(x => x.Id == installation.PackageVersionId).Select(x => x.ManifestJson)
                .SingleOrDefaultAsync(cancellationToken);
            var manifest = JsonSerializer.Deserialize<PluginManifest>(manifestJson ?? "{}", JsonOptions);
            var bootstrap = item.Kind == AgentWorkKind.Capability && item.SourceType == "plugin-setup" &&
                manifest?.Provides.Any(x => x.Name == item.Name && x.RiskClass == "bootstrap") == true;
            var assistance = manifest is not null && PluginSetupAssistancePolicy.Enabled(manifest) &&
                await new PluginSetupAssistancePolicy(db).AllowsWorkAsync(session.OrganizationId, installation.Id,
                    item.Kind, item.Name, payload, item.SourceType, cancellationToken);
            if (!bootstrap && !assistance)
            {
                item.AvailableAt = now.AddMinutes(5);
                item.LastError = "Ordinary work is paused until setup is ready.";
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
        }

        if (item.Kind == AgentWorkKind.Capability && Guid.TryParse(session.OrganizationId, out var projectOrganization))
        {
            try { await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, timeProvider).RequireCapabilityWorkAsync(projectOrganization, installation.Id, item.Name, payload, cancellationToken); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                item.Status = AgentWorkStatus.DeadLetter; item.LastError = error.Message;
                await RecordTicketFailureAsync(item, item.AttemptCount, error.Message, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
                return null;
            }
        }

        try
        {
            var evidence = new CSweet.Infrastructure.Core.MemoryRecallDispatchEvidence(db);
            // Durable active leases hold new pickups while retained context serves running work.
            // Validate only each live attempt's context; completed callbacks do not taint the next task.
            if (!await evidence.RequireRetainedConsumerAsync(session, item, cancellationToken))
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
            await evidence.RecordDeliveryAsync(item, session, cancellationToken);
        }
        catch (CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException reset)
        {
            await new AgentMemoryRuntimeReset(db).StageAsync(session.RuntimeInstanceId, session.TickId,
                session.AgentInstallationId, session.OrganizationId, session.GrantRevision, reset.ReasonCode, cancellationToken,
                reset.ValidationDiagnostic);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        catch (CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException)
        {
            // A fresh runtime cannot repair the evidence bound to this immutable payload.
            // Persist a content-free terminal result so it cannot starve subsequent work.
            var completion = new AgentWorkCompletion(false, null,
                CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException.SafeMessage,
                CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException.Code, false);
            var result = JsonSerializer.SerializeToUtf8Bytes(completion);
            item.ProtectedResult = _protector.Protect(result);
            item.ResultHash = Convert.ToHexString(SHA256.HashData(result));
            item.Status = AgentWorkStatus.DeadLetter;
            item.CompletedAt = now;
            item.LastError = completion.Error;
            await RecordTicketFailureAsync(item, item.AttemptCount, completion.Error!, now, cancellationToken);
            await FailCoordinationForWorkAsync(item, completion.Error!, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            AgentRuntimeMetrics.Work("dead_lettered", item.Kind);
            return null;
        }
        var leaseToken = Base64Url(RandomNumberGenerator.GetBytes(32));
        item.Status = AgentWorkStatus.Leased;
        if (item.ResourceRecoveryState is not null) item.ResourceRecoveryState = "Running";
        item.AttemptCount++;
        var attempt = new AgentWorkAttempt
        {
            Id = Guid.NewGuid(),
            AgentWorkItemId = item.Id,
            RuntimeInstanceId = session.RuntimeInstanceId,
            Attempt = item.AttemptCount,
            LeaseTokenHash = Hash(leaseToken),
            ClaimedAt = now,
            LastConfirmedAt = now,
            LeaseExpiresAt = now.Add(LeaseDuration)
        };
        db.AgentWorkAttempts.Add(attempt);
        await CSweet.Infrastructure.WorkManagement.WorkOrchestrationBoardState.RecordClaimAsync(db, item, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.BindAsync(db, item, attempt, timeProvider, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        AgentRuntimeMetrics.WorkClaimed(item.Kind, now - item.CreatedAt);

        return new ClaimedAgentWork(
            item.Id,
            attempt.Attempt,
            item.Kind,
            item.Name,
            payload,
            leaseToken,
            attempt.LeaseExpiresAt,
            item.DeadlineAt,
            item.Kind == AgentWorkKind.Event
                ? Guid.Parse(item.SourceId!)
                : null,
            item.CorrelationId)
        {
            Resources = await ReadResourcesAsync(item, session.RuntimeInstanceId, cancellationToken)
        };
    }

    public async Task<DateTimeOffset> ReadDeadlineAsync(McpAgentSession session, Guid workId,
        int attempt, string leaseToken, CancellationToken token) =>
        (await GetActiveAttemptAsync(session, workId, attempt, leaseToken, token)).AgentWorkItem!.DeadlineAt;

    public Task<DateTimeOffset> RenewAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        CancellationToken cancellationToken) =>
        WorkExecutionConflictRetry.WriteAttemptAsync(db, workId, attemptNumber,
            () => RenewCoreAsync(session, workId, attemptNumber, leaseToken, cancellationToken), cancellationToken);

    private async Task<DateTimeOffset> RenewCoreAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        CancellationToken cancellationToken)
    {
        var attempt = await GetActiveAttemptAsync(
            session, workId, attemptNumber, leaseToken, cancellationToken);
        var now = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        attempt.LastConfirmedAt = now;
        attempt.LeaseExpiresAt = now.Add(LeaseDuration);
        await RenewPersonalTaskClaimAsync(attempt.AgentWorkItem!, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        AgentRuntimeMetrics.Work("lease_renewed", attempt.AgentWorkItem!.Kind);
        return attempt.LeaseExpiresAt;
    }

    private async Task RenewPersonalTaskClaimAsync(
        AgentWorkItem work, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (work.Kind != AgentWorkKind.Event || !Guid.TryParse(work.SourceId, out var eventId) ||
            !Guid.TryParse(work.OrganizationId, out var organizationId))
            return;

        // The authenticated delivery renews only a still-live claim held by this installation.
        // Never revive an expired, released, reassigned, or manager-blocked personal task.
        var claims = await db.CoreWorkTasks.Where(x =>
            x.OrganizationId == organizationId && x.Status == WorkTaskStatus.Running &&
            x.ArchivedAt == null && x.ClaimEventId == eventId && x.ClaimExpiresAt > now &&
            x.Board != null && (
                (x.Board.Kind == CSweet.Domain.WorkManagement.WorkBoardKind.Personal &&
                    db.CoreOrganizationUsers.Any(owner => owner.Id == x.Board.OwnerOrganizationUserId &&
                        owner.OrganizationId == organizationId && owner.IsActive && owner.AgentInstallationId == work.AgentInstallationId)) ||
                (x.Board.WorkstreamId != null && x.AssignedAgentInstallationId == work.AgentInstallationId &&
                    db.CoreOrganizationUsers.Any(owner => owner.Id == x.AssignedEmployeeId &&
                        owner.OrganizationId == organizationId && owner.IsActive && owner.AgentInstallationId == work.AgentInstallationId))))
            .ToListAsync(cancellationToken);
        foreach (var claim in claims)
            if (await CanRenewProjectClaimAsync(work, claim, cancellationToken))
                claim.ClaimExpiresAt = now.AddMinutes(5) < work.DeadlineAt ? now.AddMinutes(5) : work.DeadlineAt;
        // Inline claims can use their own event ID inside a chat/collaboration delivery.
        // Renew only the exact server-bound root, never another task owned by the employee.
        var contexts = await WorkContextsForRenewalAsync(work, now, cancellationToken);
        foreach (var (attempt, root) in contexts)
            if (await CSweet.Infrastructure.Analytics.PersonalWorkAttribution.MatchesClaimAsync(db, root, work, attempt.Id, cancellationToken) &&
                await CanRenewProjectClaimAsync(work, root, cancellationToken))
                root.ClaimExpiresAt = now.AddMinutes(5) < work.DeadlineAt ? now.AddMinutes(5) : work.DeadlineAt;
        // Lease bookkeeping does not change the task revision expected by the active callback.
    }

    private async Task<List<(AgentWorkAttempt Attempt, CSweet.Domain.Core.WorkTask Root)>> WorkContextsForRenewalAsync(
        AgentWorkItem work, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await (from attempt in db.AgentWorkAttempts
            join context in db.WorkExecutionContexts on attempt.Id equals context.Id
            join root in db.CoreWorkTasks on context.RootWorkItemId equals root.Id
            where attempt.AgentWorkItemId == work.Id && attempt.FinishedAt == null && attempt.LeaseExpiresAt > now &&
                root.OrganizationId.ToString() == work.OrganizationId && root.AssignedAgentInstallationId == work.AgentInstallationId &&
                root.Status == CSweet.Domain.Core.WorkTaskStatus.Running && root.ArchivedAt == null && root.ClaimExpiresAt > now &&
                context.OrganizationId.ToString() == work.OrganizationId && context.AgentInstallationId == work.AgentInstallationId &&
                context.AgentWorkItemId == work.Id && root.Board != null &&
                (root.Board.Kind == CSweet.Domain.WorkManagement.WorkBoardKind.Personal || root.Board.WorkstreamId != null)
            select new { Attempt = attempt, Root = root }).ToListAsync(ct);
        return rows.Select(x => (x.Attempt, x.Root)).ToList();
    }

    private async Task<bool> CanRenewProjectClaimAsync(AgentWorkItem work, WorkTask root, CancellationToken ct)
    {
        var board = root.Board ?? await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x => x.Id == root.BoardId, ct);
        if (board?.Kind == CSweet.Domain.WorkManagement.WorkBoardKind.Personal) return true;
        if (board?.WorkstreamId is null || board.ArchivedAt is not null || root.AssignedAgentInstallationId != work.AgentInstallationId ||
            board.OrganizationId != root.OrganizationId || root.SourceConversationId is null || root.SourceMessageId is null ||
            root.NextReviewAt is not null || root.WaitingReason is not null ||
            !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == root.AssignedEmployeeId && x.OrganizationId == root.OrganizationId &&
                x.AgentInstallationId == work.AgentInstallationId && x.IsActive && x.ArchivedAt == null, ct)) return false;
        var installation = await db.AgentInstallations.AsNoTracking().Include(x => x.Grant).SingleOrDefaultAsync(x =>
            x.Id == work.AgentInstallationId && x.BusinessId == work.OrganizationId && x.IsEnabled && x.RevisionStatus == PluginRevisionStatus.Active, ct);
        var capabilities = JsonSerializer.Deserialize<HashSet<string>>(installation?.Grant?.RequiredCapabilitiesJson ?? "[]") ?? [];
        if (!capabilities.Contains(CSweet.Contracts.WorkManagement.PersonalTodoActions.Claim)) return false;
        try
        {
            await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, timeProvider).RequireAsync(
                root.OrganizationId, root.AssignedEmployeeId!.Value, board.Id, ct);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException)
        {
            // Renewal cannot restore project membership, grants or a stopped/reassigned ticket.
            return false;
        }
    }

    public Task AppendProgressAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        long sequence,
        JsonElement value,
        CancellationToken cancellationToken) =>
        WorkExecutionConflictRetry.WriteAttemptAsync(db, workId, attemptNumber,
            () => AppendProgressCoreAsync(session, workId, attemptNumber, leaseToken, sequence, value, cancellationToken), cancellationToken);

    private async Task AppendProgressCoreAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        long sequence,
        JsonElement value,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > MaximumProgressBytes)
            throw new InvalidOperationException($"Progress values may not exceed {MaximumProgressBytes} bytes.");
        if (sequence < 1)
            throw new InvalidOperationException("Progress sequence numbers start at 1.");
        var attempt = await GetActiveAttemptAsync(
            session, workId, attemptNumber, leaseToken, cancellationToken);
        // Progress is telemetry and must never block work. A report at or below the last accepted
        // number was already recorded (the agent resent it after losing the reply), so it succeeds
        // without a second record. A higher number is accepted even after a gap: a report the agent
        // lost must not make every later report fail. QFN Games, 2026-11-11: one lost report made
        // the next model call fail on "strictly monotonic without gaps" and blocked the ticket.
        if (sequence <= attempt.LastProgressSequence)
            return;
        attempt.LastProgressSequence = sequence;
        attempt.LastConfirmedAt = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        attempt.LeaseExpiresAt = attempt.LastConfirmedAt.Value.Add(LeaseDuration);
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("kind", out var kind) && kind.GetString() == "workspace-tool" &&
            value.TryGetProperty("phase", out var phase) && phase.GetString() == "started" && value.TryGetProperty("commandDigest", out var digest) &&
            digest.ValueKind == JsonValueKind.String && digest.GetString() is { Length: 64 } operationDigest && operationDigest.All(Uri.IsHexDigit))
            attempt.LastOperationDigest = operationDigest;
        if (sequence > MaximumProgressRecordsPerWork)
        {
            // Past the retention bound the report still confirms the attempt is alive; only the
            // record is dropped, so a long attempt never fails on its own telemetry.
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        if (await CheckpointChatAsync(attempt, sequence, value, cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        db.AgentWorkProgress.Add(new AgentWorkProgress
        {
            Id = Guid.NewGuid(),
            AgentWorkItemId = workId,
            AgentWorkAttemptId = attempt.Id,
            Sequence = sequence,
            ProtectedValue = _protector.Protect(bytes),
            SizeBytes = bytes.Length,
            OccurredAt = timeProvider.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken);
        AgentRuntimeMetrics.Work("progressed", attempt.AgentWorkItem!.Kind);
    }

    public async Task CompleteAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        AgentWorkCompletion completion,
        CancellationToken cancellationToken)
    {
        var gate = ClaimLocks.GetOrAdd(session.AgentInstallationId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try { await WorkExecutionConflictRetry.RunAsync(db,
            () => CompleteCoreAsync(session, workId, attemptNumber, leaseToken, completion, cancellationToken), cancellationToken); }
        finally { gate.Release(); }
    }

    private async Task CompleteCoreAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        AgentWorkCompletion completion,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (db.Database.IsNpgsql())
        {
            var key = $"agent-work-claim:{session.OrganizationId}:{session.AgentInstallationId:D}";
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", cancellationToken);
        }
        await WorkExecutionConflictRetry.LockAttemptAsync(db, workId, attemptNumber, cancellationToken);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(completion);
        if (bytes.Length > MaximumResultBytes)
            throw new InvalidOperationException($"Agent work results may not exceed {MaximumResultBytes} bytes.");
        var completionHash = Convert.ToHexString(SHA256.HashData(bytes));
        var item = await db.AgentWorkItems.Include(x => x.Attempts)
            .SingleAsync(x => x.Id == workId, cancellationToken);
        var attempt = item.Attempts.SingleOrDefault(x => x.Attempt == attemptNumber)
            ?? throw new InvalidOperationException("The work attempt does not exist.");
        if (attempt.FinishedAt is not null)
        {
            // A lost response can arrive after expiry. Authenticate the original
            // holder before acknowledging its receipt without reopening the work.
            ValidateLeaseHolder(session, item, attempt, leaseToken);
            if (attempt.CompletionHash == completionHash)
                return;
            throw new InvalidOperationException("The work attempt was already completed with different content.");
        }
        var now = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        ValidateLease(session, item, attempt, leaseToken, now);
        if (completion.FailureCode == "runtime.media.wait")
        {
            if (item.SourceType != "WorkStageExecution" || item.Name != "work.execution.run" ||
                completion.Value is not { } value || !value.TryGetProperty("jobId", out var id) || !id.TryGetGuid(out var jobId))
                throw new InvalidOperationException("A media wait requires an assigned execution and job.");
            var job = await db.GenAiJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId &&
                x.AssignmentWorkId == item.Id && x.AgentInstallationId == item.AgentInstallationId, cancellationToken);
            if (job is null || job.OrganizationId.ToString() != item.OrganizationId ||
                item.Attempts.Any(x => x.Error == "runtime.media.wait"))
                throw new InvalidOperationException("Invalid or repeated media wait.");
            attempt.LastConfirmedAt = now;
            attempt.FinishedAt = now;
            attempt.CompletionHash = completionHash;
            attempt.Error = "runtime.media.wait";
            item.Status = AgentWorkStatus.Pending;
            item.AvailableAt = job.CompletedAt.HasValue ? now : item.DeadlineAt;
            item.LastError = job.CompletedAt.HasValue ? null : "runtime.media.wait";
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        if (completion.FailureCode == "runtime.resources.handoff")
        {
            await StageResourceHandoffAsync(session, item, attempt, completion, completionHash, now, cancellationToken);
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, item, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        attempt.LastConfirmedAt = now;
        attempt.FinishedAt = now;
        attempt.CompletionHash = completionHash;
        // Bind validation to the protected assignment. An old client may omit the local check.
        // Keep the original completion hash for idempotent redelivery even on rejection.
        if (completion.Succeeded && item.SourceType == "WorkStageExecution" &&
            item.Name == Shared.WorkManagementCapabilityNames.ExecutionRun)
        {
            using var payload = JsonDocument.Parse(_protector.Unprotect(item.ProtectedPayload));
            if (payload.RootElement.TryGetProperty("resultContract", out var contractJson) &&
                contractJson.ValueKind != JsonValueKind.Null &&
                payload.RootElement.Deserialize<Shared.WorkExecutionAssignment>(JsonSerializerOptions.Web) is { ResultContract: { } contract } task &&
                contract.CheckSubmission(task, completion.Value) is { } issue)
            {
                completion = new(false, null, issue.ToString(), Shared.WorkResultContract.RejectionCode, false);
                bytes = JsonSerializer.SerializeToUtf8Bytes(completion);
            }
        }
        item.ProtectedResult = _protector.Protect(bytes);
        item.ResultHash = Convert.ToHexString(SHA256.HashData(bytes));
        item.Status = AgentWorkStatus.Completed;
        attempt.WorkSucceeded = completion.Succeeded;
        item.CompletedAt = now;
        item.LastError = completion.Succeeded ? null : completion.Error;
        if (!completion.Succeeded && completion.FailureCode is { Length: > 0 and <= 200 } safeCode && safeCode.All(x => char.IsAsciiLetterOrDigit(x) || x is '.' or '_' or '-'))
            item.LastError = $"agent-failure:v1;code={safeCode};retryable={(completion.Retryable == true ? "true" : "false")}";
        if (AgentWorkFailure.IsWorkspaceCommandTimeout(item.LastError))
        {
            var runtime = await db.AgentRuntimeInstances.SingleAsync(x => x.Id == attempt.RuntimeInstanceId, cancellationToken);
            if (AgentRuntimeInstance.IsActive(runtime.Status) && runtime.Status != AgentRuntimeStatus.Stopping)
            {
                const string reason = "A workspace command timed out; replace the isolated runtime before retrying from its last completed checkpoint.";
                runtime.TransitionTo(AgentRuntimeStatus.Stopping, now, reason);
                db.AgentRuntimeEvents.Add(new() { Id = Guid.NewGuid(), AgentRuntimeInstanceId = runtime.Id, Status = AgentRuntimeStatus.Stopping, Reason = reason, OccurredAt = now });
            }
        }
        if (!completion.Succeeded)
            await RecordTicketFailureAsync(item, attemptNumber, item.LastError ?? "Agent returned no result.", now, cancellationToken);
        // The ticket may have stopped for repetition. Preserve the attempt's own diagnostic.
        if (!completion.Succeeded) attempt.Error ??= item.LastError;
        if (item.Kind == AgentWorkKind.ConfigurationUpdate)
            ApplyConfigurationAcknowledgement(item, completion, now);
        foreach (var observer in resultObservers ?? [])
            await observer.ObserveAsync(item, completion.Succeeded, completion.Value, cancellationToken);
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, item, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (item.SourceType == "WorkStageExecution") CSweet.Infrastructure.WorkManagement.WorkItemDiscussion.SignalOrchestration();
        if (item.Kind == AgentWorkKind.ConfigurationUpdate && audit is not null)
            await audit.WriteAsync(
                "agent-installation.configuration.refresh-acknowledged",
                nameof(AgentInstallation),
                item.AgentInstallationId,
                $"Configuration refresh work {item.Id:D} completed with status {item.Status}.",
                cancellationToken: cancellationToken);
        AgentRuntimeMetrics.Work("completed", item.Kind);
    }

    public Task FailAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        string error,
        CancellationToken cancellationToken) =>
        WorkExecutionConflictRetry.WriteAttemptAsync(db, workId, attemptNumber,
            () => FailCoreAsync(session, workId, attemptNumber, leaseToken, error, cancellationToken), cancellationToken);

    private async Task FailCoreAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        string error,
        CancellationToken cancellationToken)
    {
        var attempt = await GetActiveAttemptAsync(
            session, workId, attemptNumber, leaseToken, cancellationToken);
        var item = attempt.AgentWorkItem!;
        var now = await db.LeaseTimeAsync(timeProvider, cancellationToken);
        attempt.LastConfirmedAt = now;
        attempt.FinishedAt = now;
        attempt.Error = Truncate(error, 2048);
        item.LastError = attempt.Error;
        item.Status = AgentWorkFailure.IsNonRetryable(error) || item.AttemptCount - item.ResourceReplacementCount - item.MaintenanceInterruptionCount - item.BudgetInterruptionCount >= item.MaximumAttempts || item.DeadlineAt <= now
            ? AgentWorkStatus.DeadLetter
            : AgentWorkStatus.Pending;
        item.AvailableAt = now.AddSeconds(Math.Min(60, Math.Pow(2, attemptNumber)));
        if (AgentWorkFailure.IsWorkspaceCommandTimeout(error))
        {
            // A shell cancellation cannot prove that every descendant stopped. Fence the
            // entire isolated runtime before another callback or retry can touch its files.
            var runtime = await db.AgentRuntimeInstances.SingleOrDefaultAsync(x => x.Id == attempt.RuntimeInstanceId,
                cancellationToken);
            if (runtime is not null && AgentRuntimeInstance.IsActive(runtime.Status) && runtime.Status != AgentRuntimeStatus.Stopping)
            {
                const string reason = "A workspace command timed out; replace the isolated runtime before retrying from its last completed checkpoint.";
                runtime.TransitionTo(AgentRuntimeStatus.Stopping, now, reason);
                db.AgentRuntimeEvents.Add(new() { Id = Guid.NewGuid(), AgentRuntimeInstanceId = runtime.Id,
                    Status = AgentRuntimeStatus.Stopping, Reason = reason, OccurredAt = now });
            }
        }
        await RecordTicketFailureAsync(item, attemptNumber, error, now, cancellationToken);
        if (item.Kind == AgentWorkKind.ConfigurationUpdate)
        {
            var installation = await db.AgentInstallations.SingleAsync(x => x.Id == item.AgentInstallationId,
                cancellationToken);
            installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Restarting;
            installation.ConfigurationSyncLastError = Truncate(error, 2048);
            AgentRuntimeMetrics.ConfigurationRefreshFailed();
        }
        if (item.Status == AgentWorkStatus.DeadLetter)
            await FailCoordinationForWorkAsync(item, item.LastError, now, cancellationToken);
        if (item.Status == AgentWorkStatus.DeadLetter)
            foreach (var observer in resultObservers ?? [])
                await observer.ObserveAsync(item, false, null, cancellationToken);
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, item, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        AgentRuntimeMetrics.Work(
            item.Status == AgentWorkStatus.DeadLetter ? "dead_lettered" : "failed",
            item.Kind);
    }

    private async Task RecordTicketFailureAsync(AgentWorkItem work, int attemptNumber, string error,
        DateTimeOffset now, CancellationToken token)
    {
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, work, now, token);
        var ticket = await CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.ResolveAsync(db, work, token);
        if (ticket is null || ticket.Status is CSweet.Domain.Core.WorkTaskStatus.Completed or CSweet.Domain.Core.WorkTaskStatus.Cancelled ||
            (ticket.Board?.Kind == CSweet.Domain.WorkManagement.WorkBoardKind.Personal &&
             ticket.AssignedAgentInstallationId != work.AgentInstallationId)) return;
        var timedOut = AgentWorkFailure.IsWorkspaceCommandTimeout(error);
        var interrupted = error == "The prior runtime lease expired.";
        if (timedOut || interrupted)
        {
            var current = await db.AgentWorkAttempts.SingleOrDefaultAsync(x => x.AgentWorkItemId == work.Id && x.Attempt == attemptNumber, token);
            if (current?.LastOperationDigest is { } operation)
            {
                var command = timedOut ? await ReadRecoveryCommandAsync(current.Id, operation, token) : null;
                var checkpoint = timedOut && work.SourceType == "WorkStageExecution"
                    ? await db.SourceControlWorkspaces.AsNoTracking()
                        .Where(w => w.OrganizationId == ticket.OrganizationId && w.WorkItemId == ticket.Id &&
                            w.AgentInstallationId == work.AgentInstallationId && w.AssignmentRevision == ticket.AssignmentRevision &&
                            w.CheckpointAt <= now && w.CheckpointDigest != null)
                        .OrderByDescending(w => w.CheckpointAt).Select(w => w.CheckpointDigest).FirstOrDefaultAsync(token)
                    : null;
                if (await db.AgentWorkAttempts.AnyAsync(x => x.Id != current.Id &&
                    x.LastOperationDigest == operation && x.FinishedAt != null &&
                    (x.Error == "lease_expired" || x.Error != null && x.Error.Contains("workspace.command.timeout")) &&
                    x.AgentWorkItem!.AgentInstallationId == work.AgentInstallationId && x.AgentWorkItem.SourceType == work.SourceType &&
                    x.AgentWorkItem.SourceId == work.SourceId, token))
                {
                    error = "agent-failure:v1;code=runtime.repeated_operation;retryable=false";
                    if (timedOut && work.SourceType == "WorkStageExecution")
                    {
                        error += ";cause=workspace.command.timeout;operation=" + operation;
                        if (checkpoint?.Length is 40 or 64 && checkpoint.All(Uri.IsHexDigit))
                            error += ";checkpoint=" + checkpoint;
                        if (command is not null) error += ";command=" + command;
                    }
                    work.LastError = error;
                    work.ResourceRecoveryState = "DiagnosisRequired";
                    if (work.Status == AgentWorkStatus.Pending) work.Status = AgentWorkStatus.DeadLetter;
                }
                else if (command is not null)
                {
                    error += $";operation={operation};command={command}";
                    if (checkpoint?.Length is 40 or 64 && checkpoint.All(Uri.IsHexDigit)) error += ";checkpoint=" + checkpoint;
                    work.LastError = Truncate(error, 2048);
                }
            }
            // Ticket feedback can collapse a recurring issue to a generic stop reason.
            if (timedOut && current is not null) current.Error = Truncate(error, 2048);
        }
        var willRetry = work.Status == AgentWorkStatus.Pending;
        int? stageAttempt = null;
        if (!willRetry && work.SourceType == "WorkStageExecution" && Guid.TryParse(work.SourceId, out var stageId))
        {
            var stage = await db.WorkStageExecutions.Include(x => x.Attempts)
                .Include(x => x.ItemExecution)!.ThenInclude(x => x!.SprintExecution).SingleOrDefaultAsync(x => x.Id == stageId, token);
            stageAttempt = stage?.Attempts.SingleOrDefault(x => x.AgentWorkItemId == work.Id)?.Attempt;
            if (stage?.ItemExecution?.SprintExecution is { Status: CSweet.Domain.WorkManagement.WorkSprintExecutionStatus.Active } sprint)
            {
                var policy = await db.WorkOrchestrationPolicyRevisions.Include(x => x.Stages)
                    .SingleAsync(x => x.Id == sprint.PolicyRevisionId, token);
                willRetry = !AgentWorkFailure.IsNonRetryable(error) &&
                    error != AgentTicketFeedback.RepeatedIssueError &&
                    WorkOrchestrator.RetryAttemptCount(stage) <
                        policy.Stages.Single(x => x.Key == WorkOrchestrator.PolicyKey(stage)).MaximumAttempts;
            }
        }
        CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.FailureEvidence? evidence = null;
        if (interrupted || error.StartsWith("agent-failure:v1;code=runtime.resources.exhausted;", StringComparison.Ordinal))
        {
            var attempt = await db.AgentWorkAttempts.Include(x => x.RuntimeInstance)!.ThenInclude(x => x!.Events)
                .SingleOrDefaultAsync(x => x.AgentWorkItemId == work.Id && x.Attempt == attemptNumber, token);
            if (attempt is not null)
                evidence = CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.FailureEvidence.From(attempt, stageAttempt);
        }
        if (await CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.RecordFailureAsync(db, ticket,
            work.AgentInstallationId, $"{work.Id:N}:{attemptNumber}", error,
            willRetry, now, token, evidence: evidence, awaitingManager: AgentWorkFailure.IsNonRetryable(error)))
        {
            work.Status = AgentWorkStatus.DeadLetter;
            // Preserve a verified repeated operation for the manager's checkpoint repair path.
            work.LastError = timedOut && error.StartsWith("agent-failure:v1;code=runtime.repeated_operation;", StringComparison.Ordinal)
                ? error : CSweet.Infrastructure.WorkManagement.AgentTicketFeedback.RepeatedIssueError;
            work.CompletedAt = now;
        }
    }

    private async Task<string?> ReadRecoveryCommandAsync(Guid attemptId, string operation, CancellationToken token)
    {
        var progress = await db.AgentWorkProgress.AsNoTracking().Where(p => p.AgentWorkAttemptId == attemptId)
            .OrderByDescending(p => p.Sequence).Take(64).Select(p => p.ProtectedValue).ToListAsync(token);
        foreach (var entry in progress)
        {
            try
            {
                using var record = JsonDocument.Parse(_protector.Unprotect(entry));
                if (AgentWorkFailure.ReadRecoveryCommand(record.RootElement, operation) is { } command) return command;
            }
            catch (CryptographicException) { /* Optional expired telemetry. */ }
            catch (JsonException) { /* Older progress formats may not contain a command. */ }
        }
        return null;
    }

    private void ApplyConfigurationAcknowledgement(
        AgentWorkItem item,
        AgentWorkCompletion completion,
        DateTimeOffset now)
    {
        var installation = db.AgentInstallations.Local.FirstOrDefault(x => x.Id == item.AgentInstallationId)
            ?? db.AgentInstallations.Single(x => x.Id == item.AgentInstallationId);
        if (!completion.Succeeded || completion.Value is not { } value ||
            !value.TryGetProperty("appliedRevision", out var revisionElement) ||
            !revisionElement.TryGetInt64(out var revision))
        {
            installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Restarting;
            installation.ConfigurationSyncLastError = completion.Error ?? "The configuration refresh acknowledgment was invalid.";
            AgentRuntimeMetrics.ConfigurationRefreshFailed();
            return;
        }
        var restartRequired = value.TryGetProperty("result", out var resultElement) &&
            string.Equals(resultElement.GetString(), "RestartRequired", StringComparison.Ordinal);
        installation.AppliedConfigurationRevision = Math.Max(installation.AppliedConfigurationRevision, revision);
        if (revision < installation.DesiredConfigurationRevision)
        {
            installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Refreshing;
            installation.ConfigurationSyncLastError = null;
            AgentRuntimeMetrics.ConfigurationDriftDetected();
            return;
        }
        installation.ConfigurationSyncStatus = restartRequired
            ? AgentConfigurationSyncStatus.Restarting : AgentConfigurationSyncStatus.Current;
        installation.ConfigurationSyncLastError = null;
        if (restartRequired)
            AgentRuntimeMetrics.ConfigurationRestartFallback();
        else if (installation.ConfigurationSyncLastAttemptAt is { } attempted)
            AgentRuntimeMetrics.ConfigurationRefreshSucceeded(now - attempted);
    }

    public async Task<T> WaitForResultAsync<T>(
        Guid workId,
        TimeSpan pollInterval,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            db.ChangeTracker.Clear();
            var item = await db.AgentWorkItems.AsNoTracking()
                .SingleAsync(x => x.Id == workId, cancellationToken);
            if (item.Status == AgentWorkStatus.Completed && item.ProtectedResult is not null)
            {
                var completion = JsonSerializer.Deserialize<AgentWorkCompletion>(
                    _protector.Unprotect(item.ProtectedResult))
                    ?? throw new InvalidOperationException("The agent work result could not be decoded.");
                if (!completion.Succeeded)
                    throw new AgentWorkReportedFailureException(
                        completion.Error ?? "Agent work failed.",
                        completion.FailureCode,
                        completion.Retryable == true);
                if (completion.Value is not { } value)
                    throw new InvalidOperationException("The agent work result was empty.");
                var result = value.Deserialize<T>();
                return result is not null
                    ? result
                    : throw new InvalidOperationException("The agent work result was empty.");
            }
            if (item.Status is AgentWorkStatus.Cancelled or AgentWorkStatus.DeadLetter)
            {
                if (item.ProtectedResult is not null && JsonSerializer.Deserialize<AgentWorkCompletion>(
                        _protector.Unprotect(item.ProtectedResult)) is { Succeeded: false } failure)
                    throw new AgentWorkReportedFailureException(failure.Error ?? "Agent work failed.", failure.FailureCode, failure.Retryable == true);
                throw new InvalidOperationException(item.LastError ?? $"Agent work ended as {item.Status}.");
            }
            if (item.Status != AgentWorkStatus.WaitingForBudget && item.DeadlineAt <= timeProvider.GetUtcNow())
                throw new TimeoutException("The agent work deadline elapsed.");
            await Task.Delay(pollInterval, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<AgentWorkProgressValue>> ReadProgressAfterAsync(
        Guid workId,
        long sequence,
        CancellationToken cancellationToken,
        Guid? attemptId = null)
    {
        var records = await db.AgentWorkProgress.AsNoTracking()
            .Where(x => x.AgentWorkItemId == workId && x.Sequence > sequence &&
                (attemptId == null || x.AgentWorkAttemptId == attemptId))
            .OrderBy(x => x.Sequence)
            .Take(100)
            .ToListAsync(cancellationToken);
        return records.Select(x =>
        {
            var value = JsonSerializer.Deserialize<JsonElement>(_protector.Unprotect(x.ProtectedValue));
            return new AgentWorkProgressValue(x.Sequence, value, x.Id == ChatTextCheckpoint.Key(x.AgentWorkAttemptId)
                ? value.Deserialize<ChatTextCheckpoint>(JsonOptions) : null);
        }).ToList();
    }

    internal JsonElement ReadPayload(AgentWorkItem item)
    {
        using var payload = JsonDocument.Parse(_protector.Unprotect(item.ProtectedPayload));
        return payload.RootElement.Clone();
    }

    // After the absolute deadline no replacement runtime is admitted for this work.
    // Stage reconciliation owns the surrounding save, including the existing retry policy.
    internal async Task<AgentWorkState> ReconcileExecutionAsync(Guid workId, CancellationToken ct)
    {
        var item = await db.AgentWorkItems.AsNoTracking().SingleAsync(x => x.Id == workId, ct);
        if (item.Status is not (AgentWorkStatus.Pending or AgentWorkStatus.Leased) ||
            item.DeadlineAt > timeProvider.GetUtcNow()) return State(item);
        var now = await db.LeaseTimeAsync(timeProvider, ct);
        var expired = await db.AgentWorkItems.Include(x => x.Attempts).SingleAsync(x => x.Id == workId, ct);
        if (expired.Status is not (AgentWorkStatus.Pending or AgentWorkStatus.Leased) ||
            expired.DeadlineAt > now) return State(expired);
        var leased = expired.Status == AgentWorkStatus.Leased;
        foreach (var attempt in expired.Attempts.Where(a => a.FinishedAt == null))
        {
            attempt.FinishedAt = now;
            attempt.Error = LeaseExpiredError;
        }
        expired.Status = AgentWorkStatus.DeadLetter;
        expired.LastError = leased ? PriorRuntimeLeaseExpired : DeadlineElapsedBeforeClaimReason;
        await RecordTicketFailureAsync(expired, expired.AttemptCount, expired.LastError, now, ct);
        AgentRuntimeMetrics.Work("dead_lettered", expired.Kind);
        return State(expired);
    }

    public async Task<AgentWorkState> ReadStateAsync(
        Guid workId,
        CancellationToken cancellationToken)
    {
        var item = await db.AgentWorkItems.AsNoTracking()
            .SingleAsync(x => x.Id == workId, cancellationToken);
        return State(item);
    }

    private AgentWorkState State(AgentWorkItem item)
    {
        AgentWorkCompletion? completion = null;
        if (item.ProtectedResult is not null)
            completion = JsonSerializer.Deserialize<AgentWorkCompletion>(
                _protector.Unprotect(item.ProtectedResult));
        return new AgentWorkState(item.Status, completion, item.LastError)
            { BudgetAdjustedDeadline = item.BudgetInterruptionCount > 0 ? item.DeadlineAt : null };
    }

    public async Task<bool> CancelAsync(
        Guid workId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var item = await db.AgentWorkItems.SingleOrDefaultAsync(x => x.Id == workId, cancellationToken);
        if (item is null || item.Status is AgentWorkStatus.Completed or AgentWorkStatus.Cancelled or AgentWorkStatus.DeadLetter)
            return false;
        item.Status = AgentWorkStatus.Cancelled;
        item.CompletedAt = timeProvider.GetUtcNow();
        item.LastError = Truncate(reason, 2048);
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, item, item.CompletedAt.Value, cancellationToken);
        var activeAttempts = await db.AgentWorkAttempts.Where(x =>
            x.AgentWorkItemId == workId && x.FinishedAt == null).ToListAsync(cancellationToken);
        foreach (var attempt in activeAttempts)
        {
            attempt.FinishedAt = item.CompletedAt;
            attempt.Error = "cancelled";
        }
        await db.SaveChangesAsync(cancellationToken);
        AgentRuntimeMetrics.Work("cancelled", item.Kind);
        return true;
    }

    public async Task<int> CancelBySourceAsync(
        string sourceType,
        string sourceId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var items = await db.AgentWorkItems
            .Include(x => x.Attempts)
            .Where(x => x.SourceType == sourceType && x.SourceId == sourceId &&
                x.Status != AgentWorkStatus.Completed &&
                x.Status != AgentWorkStatus.Cancelled &&
                x.Status != AgentWorkStatus.DeadLetter)
            .ToListAsync(cancellationToken);
        if (items.Count == 0)
            return 0;

        var now = timeProvider.GetUtcNow();
        foreach (var item in items)
        {
            item.Status = AgentWorkStatus.Cancelled;
            item.CompletedAt = now;
            item.LastError = Truncate(reason, 2048);
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleAsync(db, item, now, cancellationToken);
            foreach (var attempt in item.Attempts.Where(x => x.FinishedAt == null))
            {
                attempt.LastConfirmedAt = now;
                attempt.FinishedAt = now;
                attempt.Error = "cancelled";
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var item in items)
            AgentRuntimeMetrics.Work("cancelled", item.Kind);
        return items.Count;
    }

    private async Task FailCoordinationForWorkAsync(
        AgentWorkItem item,
        string? error,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(item.SourceType, "agent-coordination", StringComparison.Ordinal) ||
            !Guid.TryParse(item.CorrelationId, out var sessionId))
            return;
        var session = await db.AgentCoordinationSessions.SingleOrDefaultAsync(x =>
            x.Id == sessionId &&
            (x.Status == AgentCoordinationStatus.Active ||
             x.Status == AgentCoordinationStatus.Summarizing), cancellationToken);
        if (session is null || session.CurrentAgentWorkItemId.HasValue && session.CurrentAgentWorkItemId != item.Id) return;

        var detail = string.IsNullOrWhiteSpace(error)
            ? "The assigned agent work could not be completed."
            : Truncate(error, 1000);
        session.Status = AgentCoordinationStatus.Failed;
        session.Revision++;
        session.CurrentOrganizationUserId = null;
        session.CurrentAgentWorkItemId = null;
        session.CompletedAt = session.UpdatedAt = now;
        session.FinalSummary = $"Collaboration failed because an agent turn could not continue: {detail}";
        if (session.SourceKind == "Board" && AgentWorkFailure.IsModelReplyFailure(detail) &&
            await db.AgentCoordinationTurns.AnyAsync(t => t.SessionId == session.Id && t.Ordinal == 0 &&
                t.SpeakerOrganizationUserId == session.InitiatorOrganizationUserId &&
                t.ArtifactType == CSweet.Agent.SDK.WorkContributions.RequestType, cancellationToken))
            return;
        // Notify human managers who can open the source chat and retry the failed session.
        // The notification and failed session are saved together; no agent-authored chat
        // message is invented for an execution failure.
        var recipients = session.SourceConversationId is { } sourceConversationId
            ? await db.CoreOrganizationUsers.AsNoTracking().Where(user =>
                user.OrganizationId == session.OrganizationId && user.IsActive &&
                user.EmployeeType == EmployeeType.Human &&
                user.PermissionLevel >= OrganizationPermissionLevel.Manager &&
                db.ConversationParticipants.Any(participant =>
                    participant.ConversationId == sourceConversationId &&
                    participant.OrganizationUserId == user.Id &&
                    participant.LeftAt == null))
                .Select(user => user.Id).ToListAsync(cancellationToken)
            : [];
        var chatId = session.SourceConversationId;
        if (recipients.Count == 0)
        {
            recipients = await db.CoreOrganizationUsers.AsNoTracking().Where(user =>
                user.OrganizationId == session.OrganizationId && user.IsActive &&
                user.EmployeeType == EmployeeType.Human &&
                user.PermissionLevel == OrganizationPermissionLevel.Owner)
                .Select(user => user.Id).ToListAsync(cancellationToken);
            chatId = null;
        }
        foreach (var recipientId in recipients)
            db.UserNotifications.Add(new UserNotification
            {
                Id = Guid.NewGuid(), OrganizationId = session.OrganizationId,
                RecipientOrganizationUserId = recipientId,
                Severity = NotificationSeverity.Important,
                Category = "CoordinationFailure",
                Title = "Agent collaboration needs attention",
                Body = $"The collaboration \"{session.Subject}\" stopped after an agent execution error. Review diagnostics and retry after correcting the cause.",
                ActionUri = chatId is { } id
                    ? $"/organizations/{session.OrganizationId:D}/communications/{id:D}"
                    : $"/organizations/{session.OrganizationId:D}/communications",
                DeduplicationKey = $"coordination-failed:{session.Id:N}:{session.Revision}:{recipientId:N}",
                CreatedAt = now
            });
    }

    private async Task<AgentWorkAttempt> GetActiveAttemptAsync(
        McpAgentSession session,
        Guid workId,
        int attemptNumber,
        string leaseToken,
        CancellationToken cancellationToken)
    {
        var attempt = await db.AgentWorkAttempts.Include(x => x.AgentWorkItem)
            .SingleOrDefaultAsync(
                x => x.AgentWorkItemId == workId && x.Attempt == attemptNumber,
                cancellationToken)
            ?? throw new InvalidOperationException("The work attempt does not exist.");
        ValidateLease(session, attempt.AgentWorkItem!, attempt, leaseToken,
            await db.LeaseTimeAsync(timeProvider, cancellationToken));
        return attempt;
    }

    private void ValidateLease(
        McpAgentSession session,
        AgentWorkItem item,
        AgentWorkAttempt attempt,
        string leaseToken,
        DateTimeOffset now)
    {
        ValidateLeaseHolder(session, item, attempt, leaseToken);
        if (item.Status != AgentWorkStatus.Leased ||
            attempt.FinishedAt is not null ||
            attempt.LeaseExpiresAt <= now ||
            item.DeadlineAt <= now)
            throw new UnauthorizedAccessException("The work lease is stale, expired, forged, or bound to another runtime.");
    }

    private static void ValidateLeaseHolder(
        McpAgentSession session, AgentWorkItem item, AgentWorkAttempt attempt, string leaseToken)
    {
        if (attempt.RuntimeInstanceId != session.RuntimeInstanceId ||
            item.AgentInstallationId != session.AgentInstallationId ||
            item.OrganizationId != session.OrganizationId ||
            !FixedHashEquals(attempt.LeaseTokenHash, Hash(leaseToken)))
            throw new UnauthorizedAccessException("The work lease is stale, expired, forged, or bound to another runtime.");
    }

    private static bool FixedHashEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(left),
            Convert.FromHexString(right));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Truncate(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum];
}
