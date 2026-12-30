using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

/// <summary>Moves durable platform lifecycle events into subscribed agent work inboxes.</summary>
public sealed class AgentPlatformEventDispatcher(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<AgentPlatformEventDispatcher> logger,
    AgentPlatformEventWake? wake = null) : BackgroundService
{
    private const int BatchSize = 50;
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        AgentDispatchLoop.RunAsync(DispatchPendingAsync, clock, logger, stoppingToken, wake: wake),
        AgentDispatchLoop.RunAsync(RecoverAsync, clock, logger, stoppingToken, TimeSpan.FromMinutes(5)));

    private async Task RecoverAsync(CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        await using var recovery = scopeFactory.CreateAsyncScope();
        var router = recovery.ServiceProvider.GetRequiredService<AgentWorkRouter>();
        var recipients = await router.RecoverStaffingDeliveriesAsync(budget.Token);
        foreach (var recipient in recipients)
            await recovery.ServiceProvider.GetRequiredService<IAgentRuntimeManager>().EnsureRuntimeQueuedAsync(
                recipient, "Recovered staffing notification after billing attribution repair.",
                interactive: true, cancellationToken: budget.Token);
    }

    internal async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        List<AgentPlatformEventOutboxItem> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            pending = await db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(x => x.Status == AgentPlatformEventOutboxStatus.Pending && x.NextAttemptAt <= now)
                .OrderBy(x => x.NextAttemptAt).ThenBy(x => x.OccurredAt).ThenBy(x => x.Id)
                .Take(BatchSize).ToListAsync(cancellationToken);
        }

        var published = false;
        foreach (var group in PendingHintGroups(pending))
        {
            var eventId = group[^1].Id;
            try
            {
                // Inbox.EnqueueAsync saves through this scope. A failed insert must never
                // leave tracked entities poisoning another event or its failure receipt.
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                var item = await db.AgentPlatformEventOutbox.SingleOrDefaultAsync(x => x.Id == eventId, cancellationToken);
                if (item is null || item.Status != AgentPlatformEventOutboxStatus.Pending || item.NextAttemptAt > now)
                    continue;
                var router = scope.ServiceProvider.GetRequiredService<AgentWorkRouter>();
                var runtimeManager = scope.ServiceProvider.GetRequiredService<IAgentRuntimeManager>();
                var audit = scope.ServiceProvider.GetService<IAuditEventWriter>();
                using var payload = JsonDocument.Parse(item.DataJson);
                var routing = await router.EnqueueEventWithRecipientsAsync(
                    item.OrganizationId.ToString("D"),
                    item.EventType,
                    payload.RootElement.Clone(),
                    item.Id,
                    item.IdempotencyKey,
                    item.TargetInstallationId,
                    requireSubscription: true,
                    deadline: item.EventType is WorkItemEvents.Assigned or
                        CSweet.WorkManagement.Contracts.PersonalTodoEvents.Available or CSweet.Infrastructure.WorkManagement.WorkItemDiscussion.Changed or
                        DelegationCapabilities.Received or DelegationCapabilities.Changed or DelegationCapabilities.Execution
                        ? new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)
                        : now.AddHours(1),
                    cancellationToken: cancellationToken);
                var deliveries = routing.DeliveryCount;
                foreach (var recipientInstallationId in routing.RecipientInstallationIds)
                {
                    try
                    {
                        await runtimeManager.EnsureRuntimeQueuedAsync(
                            recipientInstallationId,
                            $"Received platform event {item.EventType} ({item.Id:D}).",
                            interactive: true,
                            cancellationToken: cancellationToken);
                    }
                    catch (Exception exception) when (
                        exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        // Inbox persistence is the delivery boundary. Capacity and other temporary
                        // runtime-start conditions are reconciled independently from durable delivery.
                        logger.LogInformation(exception,
                            "Delivered platform event {EventId} to installation {InstallationId}; runtime activation remains pending.",
                            item.Id,
                            recipientInstallationId);
                    }
                }
                if (item.EventType is PersonalTodoEvents.Available or CSweet.Infrastructure.WorkManagement.WorkItemDiscussion.Changed or
                    DelegationCapabilities.Received or DelegationCapabilities.Changed or DelegationCapabilities.Execution && deliveries == 0)
                {
                    item.Attempts++;
                    item.NextAttemptAt = now.AddSeconds(30);
                    item.LastError = "The target installation is unavailable or has not granted the required event subscription.";
                    await db.SaveChangesAsync(cancellationToken);
                    continue;
                }
                if (item.EventType == ResourceChangeEvents.Requested &&
                    payload.RootElement.TryGetProperty("requestId", out var requestIdElement) &&
                    requestIdElement.TryGetGuid(out var requestId))
                {
                    var resourceChange = await db.ResourceChangeRequests
                        .SingleOrDefaultAsync(x => x.Id == requestId, cancellationToken);
                    if (resourceChange is not null)
                    {
                        resourceChange.DeliveryStatus = deliveries > 0 ? "Delivered" : "UnsupportedByManager";
                        resourceChange.UpdatedAt = now;
                        if (audit is not null)
                            await audit.WriteAsync(
                                deliveries > 0
                                    ? "management.resource-change.delivered"
                                    : "management.resource-change.unsupported-manager",
                                nameof(ResourceChangeRequestRecord),
                                resourceChange.Id,
                                deliveries > 0
                                    ? "Delivered the resource-change request to the manager installation."
                                    : "The manager installation does not subscribe to resource-change requests.",
                                cancellationToken: cancellationToken);
                    }
                }
                item.Status = AgentPlatformEventOutboxStatus.Published;
                item.PublishedAt = now;
                item.Attempts++;
                item.LastError = deliveries == 0 && item.EventType is CSweet.Agent.SDK.ProjectHealthEvents.ReviewDue or CSweet.Agent.SDK.ProjectHealthEvents.IncidentChanged or CSweet.Agent.SDK.ProjectHealthEvents.OwnerReportRequested
                    ? "Incident recipient is unavailable or has no approved event subscription; the platform handoff deadline remains active."
                    : null;
                // A delivered current-state hint covers the older hints in this bounded batch.
                // Keep every durable receipt, and never acknowledge siblings before delivery succeeds.
                var siblings = group.Take(group.Count - 1).Select(x => x.Id).ToArray();
                foreach (var older in await db.AgentPlatformEventOutbox.Where(x => siblings.Contains(x.Id) &&
                    x.Status == AgentPlatformEventOutboxStatus.Pending).ToListAsync(cancellationToken))
                {
                    older.Status = AgentPlatformEventOutboxStatus.Published; older.PublishedAt = now;
                    older.LastError = $"Current-state hint delivered by {item.Id:D}.";
                }
                await db.SaveChangesAsync(cancellationToken);
                published = true;
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not publish platform event {EventId}.", eventId);
                try
                {
                    await RecordFailureAsync(eventId, exception, cancellationToken);
                }
                catch (Exception receiptException) when (
                    receiptException is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // A receipt/database outage must not prevent trying the other selected events.
                    // The unchanged durable event remains eligible on the next pass.
                    logger.LogError(receiptException, "Could not record delivery failure for platform event {EventId}.", eventId);
                }
            }
        }
        // One commit can contain multiple pages. Drain them without a timer gap.
        if (published && pending.Count == BatchSize) wake?.Signal();
    }

    internal static IReadOnlyList<IReadOnlyList<AgentPlatformEventOutboxItem>> PendingHintGroups(IReadOnlyList<AgentPlatformEventOutboxItem> pending) =>
        pending.GroupBy(HintKey).Select(g => (IReadOnlyList<AgentPlatformEventOutboxItem>)g.OrderBy(x => x.NextAttemptAt).ThenBy(x => x.OccurredAt).ThenBy(x => x.Id).ToArray()).ToArray();

    private static string HintKey(AgentPlatformEventOutboxItem item)
    {
        // Only events whose consumers discover authorized current project state are coalescible.
        // Work assignments, decisions, messages and owner-report requests retain individual delivery.
        if (item.TargetInstallationId is not null && item.EventType is CSweet.Agent.SDK.ProjectHealthEvents.ReviewDue or CSweet.Agent.SDK.ProjectHealthEvents.IncidentChanged)
        {
            try
            {
                using var data = JsonDocument.Parse(item.DataJson);
                if (data.RootElement.TryGetProperty("workstreamId", out var project) && project.TryGetGuid(out var id))
                    return $"{item.OrganizationId}:{item.TargetInstallationId}:{item.EventType}:{id}";
            }
            catch (JsonException) { } // Malformed events retain their own failure receipt.
        }
        return item.Id.ToString("D");
    }

    private async Task RecordFailureAsync(Guid eventId, Exception exception, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var item = await db.AgentPlatformEventOutbox.SingleOrDefaultAsync(x => x.Id == eventId, cancellationToken);
        if (item is null || item.Status != AgentPlatformEventOutboxStatus.Pending) return;
        item.Attempts++;
        item.NextAttemptAt = clock.GetUtcNow().AddSeconds(Math.Min(60, Math.Pow(2, item.Attempts)));
        item.LastError = exception.Message.Length <= 2048 ? exception.Message : exception.Message[..2048];
        if (item.Attempts >= 12) item.Status = AgentPlatformEventOutboxStatus.Failed;
        await db.SaveChangesAsync(cancellationToken);
        if (item.EventType == ResourceChangeEvents.Requested &&
            scope.ServiceProvider.GetService<IAuditEventWriter>() is { } audit)
            await audit.WriteAsync("management.resource-change.delivery-retry", nameof(AgentPlatformEventOutboxItem),
                item.Id, $"Resource-change delivery attempt {item.Attempts} failed.", cancellationToken: cancellationToken);
    }
}
