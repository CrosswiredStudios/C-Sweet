using CSweet.Domain.Setup;
using CSweet.Domain.Communications;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

public sealed partial class AgentRuntimeManager
{
    private const string OnDemandIdleTimeoutReason = "On-demand runtime idle timeout elapsed.";
    internal const string OnDemandCapacityReleaseReason = "Idle on-demand runtime released for waiting agent capacity.";
    private const string CapacityHandoffReason = CapacityWaitPrefix + ". An idle runtime is yielding its slot to this request.";
    private static readonly TimeSpan HandoffGrace = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan UpcomingWorkWindow = TimeSpan.FromSeconds(15);

    // The peer's VM may take longer to start than the short handoff grace. Only
    // the current, runnable or leased turn is evidence that a reply is pending.
    private IQueryable<Guid> AwaitingCoordinationReply(DateTimeOffset now) =>
        from session in dbContext.AgentCoordinationSessions.AsNoTracking()
        join turn in dbContext.AgentWorkItems on session.CurrentAgentWorkItemId equals turn.Id
        where (session.Status == AgentCoordinationStatus.Active || session.Status == AgentCoordinationStatus.Summarizing)
            && turn.DeadlineAt > now
            && (turn.Status == AgentWorkStatus.Leased ||
                (turn.Status == AgentWorkStatus.Pending && turn.AvailableAt <= now))
            && (turn.AgentInstallationId == session.InitiatorInstallationId ||
                turn.AgentInstallationId == session.TargetInstallationId)
        select turn.AgentInstallationId == session.InitiatorInstallationId
            ? session.TargetInstallationId : session.InitiatorInstallationId;

    // Called only after startup admission reports exhausted capacity. Keep ordinary warm
    // runtimes when there is room, and release at most one donor per blocked admission.
    private async Task<bool> ReleaseIdleCapacityAsync(AgentRuntimeInstance waiting, DateTimeOffset now,
        bool sameBusiness, bool samePool, CancellationToken token)
    {
        var installation = waiting.AgentInstallation!;
        if (installation.Schedule!.ActivationMode == ActivationMode.OnDemand &&
            !await dbContext.AgentWorkItems.AsNoTracking().AnyAsync(work =>
                work.AgentInstallationId == installation.Id &&
                ((work.Status == AgentWorkStatus.Pending && work.AvailableAt <= now && work.DeadlineAt > now) ||
                 work.Status == AgentWorkStatus.Leased), token))
            return false;

        var candidates = dbContext.AgentRuntimeInstances.Where(runtime =>
            runtime.Id != waiting.Id && runtime.DeliveryBuildId == null &&
            (runtime.Status == AgentRuntimeStatus.Running || runtime.Status == AgentRuntimeStatus.Stopping) &&
            runtime.AgentInstallation!.Schedule!.ActivationMode == ActivationMode.OnDemand);
        if (sameBusiness)
            candidates = candidates.Where(runtime => runtime.AgentInstallation!.BusinessId == installation.BusinessId);
        if (samePool)
        {
            var pool = installation.ExecutionPoolId ?? (await SettingsAsync(token)).DefaultRuntimeExecutionPoolId;
            if (pool is null) return false;
            // Use the donor's actual reservation, even if its installation/default pool changed.
            candidates = candidates.Where(runtime => runtime.ExecutionAssignments.Any(assignment =>
                assignment.ExecutionPoolId == pool &&
                (runtime.Status == AgentRuntimeStatus.Stopping || assignment.Status == ExecutionAssignmentStatus.Assigned || assignment.Status == ExecutionAssignmentStatus.Starting ||
                 assignment.Status == ExecutionAssignmentStatus.Running || assignment.Status == ExecutionAssignmentStatus.Stopping)));
        }
        // Do not drain more warm runtimes while the previous handoff still awaits teardown.
        if (await candidates.AnyAsync(runtime => runtime.Status == AgentRuntimeStatus.Stopping &&
                runtime.Reason == OnDemandCapacityReleaseReason, token)) return false;

        // Prefer unrelated idle VMs. Real work can still take the last slot.
        var awaitingReply = AwaitingCoordinationReply(now);
        var ids = await candidates.Where(r => r.Status == AgentRuntimeStatus.Running)
            .OrderBy(r => awaitingReply.Contains(r.AgentInstallationId))
            .ThenBy(r => r.IdleDeadlineAt).ThenBy(r => r.QueuedAt).ThenBy(r => r.Id)
            .Select(r => r.Id).ToListAsync(token);
        foreach (var id in ids)
        {
            var donor = await dbContext.AgentRuntimeInstances
                .Include(x => x.AgentInstallation)!.ThenInclude(x => x!.Schedule)
                .SingleAsync(x => x.Id == id, token);
            if (await ReleaseIdleRuntimeAsync(donor, token, waiting))
                return donor.Status == AgentRuntimeStatus.Cancelled;
        }
        return false;
    }

    /// <summary>Releases one idle OnDemand runtime through normal fenced, confirmed teardown.</summary>
    public async Task<bool> ReleaseIdleRuntimeAsync(Guid runtimeInstanceId, CancellationToken cancellationToken = default)
    {
        var instance = await dbContext.AgentRuntimeInstances
            .Include(x => x.AgentInstallation)!.ThenInclude(x => x!.Schedule)
            .SingleOrDefaultAsync(x => x.Id == runtimeInstanceId, cancellationToken);
        if (instance?.Status != AgentRuntimeStatus.Running ||
            instance.AgentInstallation?.Schedule?.ActivationMode != ActivationMode.OnDemand)
            return false;
        return await ReleaseIdleRuntimeAsync(instance, cancellationToken);
    }

    private async Task<bool> ReleaseIdleRuntimeAsync(
        AgentRuntimeInstance instance, CancellationToken token, AgentRuntimeInstance? waiting = null)
    {
        var reason = waiting is not null ? OnDemandCapacityReleaseReason : OnDemandIdleTimeoutReason;
        // Share claim admission's durable lock: either a claim wins and keeps this runtime
        // alive, or Stopping commits before the next claim may read an input payload.
        await using (var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(token) : null)
        {
            if (dbContext.Database.IsNpgsql())
            {
                var key = $"agent-work-claim:{instance.AgentInstallation!.BusinessId}:{instance.AgentInstallationId:D}";
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", token);
                await dbContext.Entry(instance).ReloadAsync(token);
            }
            if (instance.Status != AgentRuntimeStatus.Running || instance.MemoryResetRequestedAt is not null)
                return false;
            if (!await dbContext.AgentSchedules.AsNoTracking().AnyAsync(schedule =>
                    schedule.AgentInstallationId == instance.AgentInstallationId &&
                    schedule.ActivationMode == ActivationMode.OnDemand, token))
                return false;

            // Read time after acquiring the lock. A claim or completion may have won the race.
            var now = DateTimeOffset.UtcNow;
            var cutoff = now - HandoffGrace;
            var soon = now + UpcomingWorkWindow;
            var busy = await dbContext.AgentWorkItems.AsNoTracking().AnyAsync(work =>
                work.AgentInstallationId == instance.AgentInstallationId &&
                ((work.Status == AgentWorkStatus.Pending && work.DeadlineAt > now &&
                    (work.AvailableAt <= now ||
                     (work.AvailableAt <= soon && work.AvailableAt < work.DeadlineAt &&
                      !AgentWorkPriority.ReviewEvents.Contains(work.Name)))) ||
                 work.Status == AgentWorkStatus.Leased), token);
            var lastWork = await dbContext.AgentWorkAttempts.AsNoTracking()
                .Where(attempt => attempt.RuntimeInstanceId == instance.Id && attempt.FinishedAt != null &&
                    // Periodic reviews alone must not renew the handoff window.
                    !(attempt.AgentWorkItem!.Kind == AgentWorkKind.Event &&
                      AgentWorkPriority.ReviewEvents.Contains(attempt.AgentWorkItem.Name)))
                .MaxAsync(attempt => attempt.FinishedAt, token);
            var activityAt = instance.McpSessionEstablishedAt ?? instance.StartedAt ?? instance.QueuedAt;
            if (instance.LastInteractiveActivityAt is { } interactiveAt && interactiveAt > activityAt)
                activityAt = interactiveAt;
            if (lastWork is { } completedAt && completedAt > activityAt)
                activityAt = completedAt;
            var deadline = activityAt.AddSeconds(Math.Max(1, options.Value.InteractiveIdleTimeoutSeconds));
            if (instance.IdleDeadlineAt is null || instance.IdleDeadlineAt < deadline)
                instance.IdleDeadlineAt = deadline;
            // Recheck under the claim lock. A routine review can wait for the
            // normal idle deadline, but never extend it or block the peer itself.
            if (busy || (waiting is null && instance.IdleDeadlineAt > now) || lastWork >= cutoff ||
                (waiting?.AgentInstallation?.Schedule?.ActivationMode == ActivationMode.OnDemand &&
                 instance.IdleDeadlineAt > now &&
                 await AwaitingCoordinationReply(now).ContainsAsync(instance.AgentInstallationId, token) &&
                 !await RuntimeDemand(now).AnyAsync(w => w.AgentInstallationId == waiting.AgentInstallationId &&
                     (w.Kind != AgentWorkKind.Event || !AgentWorkPriority.ReviewEvents.Contains(w.Name)), token)) ||
                await dbContext.AgentCoordinationSessions.AsNoTracking().AnyAsync(s =>
                    (s.InitiatorInstallationId == instance.AgentInstallationId || s.TargetInstallationId == instance.AgentInstallationId) &&
                    (s.Status == AgentCoordinationStatus.Active || s.Status == AgentCoordinationStatus.Summarizing) &&
                    s.UpdatedAt >= cutoff, token))
            {
                await dbContext.SaveChangesAsync(token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return false;
            }

            // Save the queue preference with the stop fence. A slow Office acknowledgement
            // or a restart must not let an aging review overtake the waiting runtime.
            if (waiting is not null)
                Transition(waiting, AgentRuntimeStatus.Queued, now, CapacityHandoffReason);
            Transition(instance, AgentRuntimeStatus.Stopping, now, reason);
            await RevokeRuntimeSessionsAsync(instance.Id, now, token);
            await dbContext.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
        }
        // Provider teardown runs after admission is durably fenced. The runtime remains
        // Stopping until every remote attempt acknowledges shutdown.
        await FinishStopAsync(instance, AgentRuntimeStatus.Cancelled, reason, token);
        return true;
    }
}
