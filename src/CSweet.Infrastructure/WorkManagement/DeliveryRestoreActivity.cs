using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CSweet.Infrastructure.WorkManagement;

internal sealed record DeliveryRestoreActivity(Guid Board, Guid Ticket, Guid Reviewer, DateTimeOffset ObservedAt, string Summary)
{
    // Bind the accepted wait receipt to the current delivery, reviewer, project and generation.
    // A workspace belonging to the same employee alone is insufficient.
    internal static async Task<List<DeliveryRestoreActivity>> ReadAsync(CSweetDbContext db, Guid organization,
        Guid[]? boards, CancellationToken token)
    {
        if (boards?.Length == 0) return [];
        var running = await (from op in db.ComputeOperations.AsNoTracking()
            join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
            where op.OrganizationId == organization && env.OrganizationId == organization &&
                op.InstallationId == env.InstallationId && op.Generation == env.Generation &&
                op.Status == "Dispatching" && op.Action == "compute.execute.v1" && op.WorkloadJson != null &&
                env.TeardownConfirmedAt == null && op.WorkloadJson.Contains("\"nodeDependencies\"")
            select new { op.Id, op.InstallationId, env.WorkstreamId, op.DependencyProgressAt,
                op.DependencyVerifiedBytes, op.DependencyBytesPerSecond, env.LastAttemptAt, op.CreatedAt,
                op.WorkloadJson }).ToListAsync(token);
        if (running.Count == 0) return [];
        var reviewers = running.Select(x => x.InstallationId).Distinct().ToArray();
        var waits = await (from s in db.WorkStageExecutions.AsNoTracking()
            let e = s.DeliveryExecution!
            let plan = e.Plan!
            where plan.OrganizationId == organization && (boards == null || boards.Contains(e.BoardId)) &&
                plan.ScopeRevision == e.ScopeRevision && plan.Status == "Active" &&
                (e.Status == "WaitingForEvidence" || e.Status == "Running") &&
                s.StageKey == e.CurrentStageKey && s.LastOutcomeCode == "awaiting-compute" &&
                s.AgentInstallationId.HasValue && reviewers.Contains(s.AgentInstallationId.Value) &&
                !e.Stages.Any(later => later.StageKey == s.StageKey && later.Traversal > s.Traversal &&
                    later.LastOutcomeCode != null)
            select new { e.BoardId, e.Scope, e.WorkItemId, e.CandidateJson, plan.ScopesJson, plan.WorkstreamId,
                s.AgentInstallationId, Receipt = s.Attempts.OrderByDescending(a => a.Attempt).Select(a => a.ResultJson).FirstOrDefault() }
            ).ToListAsync(token);
        var result = new List<DeliveryRestoreActivity>();
        foreach (var wait in waits)
        {
            if (wait.Receipt == null || wait.CandidateJson == null) continue;
            var outcome = WorkDeliveryService.Decode<WorkExecutionOutcomeV1>(wait.Receipt);
            if (outcome.OutcomeCode != "awaiting-compute" ||
                outcome.Output.Deserialize<WorkDeliveryComputePending>(JsonSerializerOptions.Web) is not { OperationIds.Count: 1 } pending ||
                pending.CandidateDigest != WorkDeliveryService.Decode<WorkDeliveryCandidate>(wait.CandidateJson).Digest) continue;
            var op = running.SingleOrDefault(o => o.Id == pending.OperationIds[0] &&
                o.InstallationId == wait.AgentInstallationId && o.WorkstreamId == wait.WorkstreamId);
            if (op == null || WorkDeliveryService.Decode<CSweet.Compute.Contracts.ComputeWorkload>(op.WorkloadJson!).NodeDependencies == null) continue;
            var scope = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(wait.ScopesJson).FirstOrDefault(s =>
                s.BoardId == wait.BoardId && s.Scope == wait.Scope && s.ItemId == wait.WorkItemId);
            if (scope?.TicketWorkflow is not { } flow) continue;
            var rate = op.DependencyBytesPerSecond is long bps ? $"{bps / 1024d:N1} KiB/s" : "measuring speed";
            var detail = op.DependencyProgressAt is { } at
                ? $"{op.DependencyVerifiedBytes:N0} bytes transferred, {rate}, last progress {at.UtcDateTime:HH:mm:ss} UTC"
                : "waiting for first progress report";
            result.Add(new(wait.BoardId, flow.TicketId, op.InstallationId, op.DependencyProgressAt ?? op.LastAttemptAt ?? op.CreatedAt,
                "Restoring dependencies - " + detail));
        }
        return result;
    }
}
