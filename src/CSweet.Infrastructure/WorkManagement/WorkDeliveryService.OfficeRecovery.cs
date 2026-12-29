using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    // Runs inside the active follow-up's serializable delivery pulse, after authority and
    // candidate checks. A paused plan alone is not evidence that its operation was replaced.
    internal static async Task<bool> TryReleaseReplacedOfficeCommandAsync(CSweetDbContext db,
        WorkDeliveryPlan plan, WorkDeliveryExecution execution, WorkStageExecution stage,
        WorkDeliveryComputePending wait, DateTimeOffset now, CancellationToken ct)
    {
        if (plan.Status != "Active" || execution.PlanId != plan.Id || execution.ScopeRevision != plan.ScopeRevision ||
            execution.Status != "WaitingForEvidence" || stage.DeliveryExecutionId != execution.Id ||
            stage.Status != WorkStageExecutionStatus.Completed || stage.LastOutcomeCode != "awaiting-compute" ||
            stage.AgentInstallationId is not Guid installation || wait.OperationIds.Count != 0 ||
            Candidate(execution) is not { Repositories: [var repo] } candidate || wait.CandidateDigest != candidate.Digest)
            return false;

        var workspace = $"project-test:{plan.WorkstreamId:N}";
        var row = await (from env in db.ComputeEnvironments.AsTracking()
            join op in db.ComputeOperations.AsTracking() on env.Id equals op.EnvironmentId
            join wake in db.ComputeProviderWakes.AsTracking() on op.Id equals wake.Id
            where env.OrganizationId == plan.OrganizationId && env.WorkstreamId == plan.WorkstreamId &&
                env.InstallationId == installation && env.DesiredEnvironmentKey == workspace &&
                env.State == ComputeLifecycleState.Busy && env.DesiredState == ComputeDesiredState.Running &&
                env.TeardownConfirmedAt == null && env.LeaseExpiresAt > now && env.ProviderResourceId != null &&
                env.LastFailureCode == op.FailureCode && OfficeComputePlacement.OfficeProviders.Contains(env.ProviderId) &&
                op.Generation == env.Generation && op.OrganizationId == env.OrganizationId && op.InstallationId == installation &&
                op.Action == InfrastructureActions.Execute && op.Status == "Blocked" &&
                (op.FailureCode == ComputeSoftware.Missing || op.FailureCode == ComputeSoftware.Pending) &&
                op.Attempts == 0 && op.DispatchLeaseId == null && op.DispatchLeaseExpiresAt == null &&
                op.CompletedAt == null && op.ResultJson == null && op.LastResultSequence == 0 && op.LastResultDigest == null &&
                wake.OperationId == op.Id && wake.OrganizationId == env.OrganizationId &&
                wake.NodeId == env.ProviderNodeId && wake.ProviderId == env.ProviderId
            select new { Environment = env, Operation = op, Wake = wake }).SingleOrDefaultAsync(ct);
        if (row == null || row.Operation.WorkloadJson == null ||
            Decode<ComputeWorkload>(row.Operation.WorkloadJson) is not { } workload ||
            OfficeTestSoftware.ParseCommand(row.Operation, workload) is not { } test) return false;

        var original = await db.WorkDeliveryExecutions.AsNoTracking().Include(e => e.Plan)
            .Include(e => e.Stages.Where(s => s.StageKey == stage.StageKey).OrderByDescending(s => s.Traversal).Take(2))
                .ThenInclude(s => s.Attempts)
            .SingleOrDefaultAsync(e => e.Id == test.ExecutionId && e.Plan!.OrganizationId == plan.OrganizationId &&
                e.Plan.WorkstreamId == plan.WorkstreamId && e.Plan.Status == "Paused" && e.ScopeRevision == e.Plan.ScopeRevision &&
                e.Status == "Blocked" && e.BoardId == execution.BoardId && e.Scope == execution.Scope &&
                e.WorkItemId == execution.WorkItemId && e.CurrentStageKey == stage.StageKey, ct);
        if (original == null || Candidate(original) is not { Repositories: [var oldRepo] } old ||
            oldRepo.RepositoryId != repo.RepositoryId || old.Digest == candidate.Digest ||
            !ComputeSoftware.ValidDigest("sha256:" + old.Digest) ||
            !Corrections(original.Plan!).Any(c => c.ExecutionId == original.Id && c.CandidateDigest == old.Digest &&
                c.BoardId == execution.BoardId && c.Status == "Assigned" && c.FollowUpPlanId == plan.Id)) return false;

        if (original.Stages.OrderByDescending(s => s.Traversal).ToArray() is not [var stopped, var prior] ||
            prior.Traversal != stopped.Traversal - 1 ||
            stopped.AgentInstallationId != installation || stopped.Status != WorkStageExecutionStatus.Completed ||
            stopped.LastOutcomeCode != "changes_requested" || prior.AgentInstallationId != installation ||
            prior.Status != WorkStageExecutionStatus.Completed || prior.LastOutcomeCode != "awaiting-compute" ||
            prior.Attempts.MaxBy(a => a.Attempt) is not { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } json } attempt ||
            Decode<WorkExecutionOutcomeV1>(json) is not { OutcomeCode: "awaiting-compute" } outcome ||
            outcome.StageExecutionId != prior.Id || outcome.AttemptId != attempt.Id ||
            outcome.Output.Deserialize<WorkDeliveryComputePending>(Json) is not { } pending ||
            pending.CandidateDigest != old.Digest) return false;

        var root = $"{OfficeTestSoftware.Work}/review-{repo.RepositoryId:N}-{old.Digest[..16]}";
        try
        {
            var archive = await OfficeTestArchive.ReadAsync(db, row.Environment, row.Operation, test, oldRepo.CandidateCommitSha, root, ct);
            if (workload.NodeDependencies == null)
            {
                if (row.Operation.FailureCode != ComputeSoftware.Missing ||
                    pending.OperationIds is not [var opId] || opId != row.Operation.Id ||
                    archive is not { Assembled: false } || !archive.MatchesAssembly(test.Script, root)) return false;
            }
            else
            {
                // The SDK retained no operation ID when the initial restore lacked download
                // authority. Bind that wait to the exact recorded request and assembled bytes.
                if (archive is not { Assembled: true, Restore: null } ||
                    !OfficeTestSoftware.MatchesRestore(workload, archive.Source,
                        Convert.ToHexStringLower(SHA256.HashData(archive.Source)), root)) return false;
                if (pending.OperationIds.Count == 0)
                {
                    if (!await db.Set<ProjectSoftware>().AnyAsync(x => x.OrganizationId == plan.OrganizationId &&
                        x.WorkstreamId == plan.WorkstreamId && x.Requester == installation &&
                        x.OperationId == row.Operation.Id, ct)) return false;
                }
                else if (pending.OperationIds is not [var restoreId] || restoreId != row.Operation.Id) return false;
            }
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or JsonException or FormatException)
        {
            return false;
        }

        // Keep the reserved generation, command and decisions. No provider effect
        // occurred after the last confirmed transfer or assembly.
        row.Operation.Status = "Superseded";
        row.Operation.CompletedAt = now;
        row.Operation.Revision++;
        row.Wake.NextAttemptAt = DateTimeOffset.MaxValue;
        row.Wake.Revision++;
        row.Environment.State = ComputeLifecycleState.Ready;
        row.Environment.LastFailureCode = null;
        row.Environment.NextAttemptAt = null;
        row.Environment.UpdatedAt = now;
        var id = Guid.NewGuid();
        var audit = new AuditEventWriteRequest("compute.lifecycle.v1", Category: "Infrastructure", Outcome: "Superseded",
            OrganizationId: plan.OrganizationId, EntityType: "ComputeEnvironment", EntityId: row.Environment.Id,
            Actor: new("Platform"), OccurredAt: now, UseAmbientOrganization: false, EventId: id,
            MetadataJson: Encode(new { operationId = row.Operation.Id, row.Operation.Generation, row.Operation.FailureCode,
                originalExecutionId = original.Id, followUpExecutionId = execution.Id }));
        db.AuditOutbox.Add(new() { Id = id, CreatedAt = now, RequestJson = JsonSerializer.Serialize(audit) });
        return true;
    }
}
