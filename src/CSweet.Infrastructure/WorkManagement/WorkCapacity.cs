using System.Text.Json;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

// Dispatching and Running stages are the durable permits. Both writers use
// serializable transactions, including the reads below. If another writer
// invalidates an earlier snapshot PostgreSQL aborts the losing transaction,
// including its inbox, grant and outbox changes.
internal sealed class WorkCapacity(CSweetDbContext db)
{
    internal static bool ConcurrentWriter(Exception ex) =>
        ex.GetBaseException() is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.SerializationFailure or Npgsql.PostgresErrorCodes.DeadlockDetected };

    internal async Task<bool> AvailableAsync(Guid organizationId, Guid boardId, WorkStageExecution stage,
        WorkOrchestrationPolicyRevision? policy, CancellationToken ct)
    {
        policy ??= new WorkOrchestrationPolicyRevision();
        var key = WorkOrchestrator.PolicyKey(stage);
        var definition = policy.Stages.SingleOrDefault(x => x.Key == key);
        var active = db.WorkStageExecutions.AsNoTracking().Where(x => x.Id != stage.Id &&
            (x.Status == WorkStageExecutionStatus.Dispatching || x.Status == WorkStageExecutionStatus.Running));
        if (await active.CountAsync(ct) >= policy.GlobalConcurrencyLimit) return false;
        if (await active.CountAsync(x => x.ItemExecution!.SprintExecution!.OrganizationId == organizationId ||
            x.DeliveryExecution!.Plan!.OrganizationId == organizationId, ct) >= policy.OrganizationConcurrencyLimit) return false;
        var board = active.Where(x => x.ItemExecution!.SprintExecution!.BoardId == boardId ||
            x.DeliveryExecution!.BoardId == boardId);
        if (await board.CountAsync(ct) >= policy.BoardConcurrencyLimit) return false;
        if (await board.CountAsync(x => x.StageKey == key || key == "quality" && x.StageKey == Shared.ReviewVerification.Stage, ct)
            >= (definition?.ConcurrencyLimit ?? policy.DefaultStageConcurrencyLimit)) return false;

        if (definition?.ColumnId is Guid columnId)
        {
            var column = await db.WorkBoardColumns.AsNoTracking().SingleAsync(x => x.Id == columnId, ct);
            if (column.WipPolicy == WorkBoardWipPolicy.HardLimit && column.WipLimit is int limit)
            {
                var keys = policy.Stages.Where(s => s.ColumnId == columnId).Select(s => s.Key).ToList();
                if (keys.Contains("quality")) keys.Add(Shared.ReviewVerification.Stage);
                var used = await db.WorkItemExecutions.CountAsync(x =>
                    x.SprintExecution!.BoardId == boardId && x.Id != stage.ItemExecutionId &&
                    x.Status != WorkItemExecutionStatus.Completed && x.Status != WorkItemExecutionStatus.Cancelled &&
                    (x.WorkItem!.BoardColumnId == columnId || x.Stages.Any(s => keys.Contains(s.StageKey) &&
                        (s.Status == WorkStageExecutionStatus.Dispatching || s.Status == WorkStageExecutionStatus.Running))), ct);
                used += await board.CountAsync(x => x.DeliveryExecutionId != null && keys.Contains(x.StageKey), ct);
                if (used >= limit) return false;
            }
        }

        if (stage.AgentInstallationId is not Guid worker) return true;
        var assigneeLimit = Math.Min(policy.DefaultAssigneeConcurrencyLimit, await InstallationLimitAsync(worker, ct));
        return await db.WorkStageExecutions.CountAsync(x => x.Id != stage.Id && x.AgentInstallationId == worker &&
            (x.Status == WorkStageExecutionStatus.Dispatching || x.Status == WorkStageExecutionStatus.Running ||
             x.LastOutcomeCode == "awaiting-compute" &&
                (x.Status == WorkStageExecutionStatus.Backoff || x.Status == WorkStageExecutionStatus.Pending)), ct) < assigneeLimit;
    }

    private async Task<int> InstallationLimitAsync(Guid installationId, CancellationToken ct)
    {
        var manifest = await db.AgentInstallations.AsNoTracking()
            .Where(x => x.Id == installationId).Select(x => x.PackageVersion!.ManifestJson).SingleOrDefaultAsync(ct);
        if (manifest == null) return 1;
        try
        {
            using var document = JsonDocument.Parse(manifest);
            if (document.RootElement.TryGetProperty("runtime", out var runtime) &&
                runtime.TryGetProperty("maximumConcurrentJobs", out var maximum) &&
                maximum.TryGetInt32(out var value) && value > 0) return value;
        }
        catch (JsonException) { /* Admission validates the grant. Never increase a damaged manifest's limit. */ }
        return 1;
    }
}
