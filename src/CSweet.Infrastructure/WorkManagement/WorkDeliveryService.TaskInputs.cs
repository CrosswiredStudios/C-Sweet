using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private async Task<WorkDeliveryEvidenceResponse> ReadTaskInputAsync(Guid org, Guid actor, ReadWorkDeliveryEvidenceRequest request, CancellationToken ct)
    {
        RetainedCorrection? retained = null;
        async Task<WorkExecutionAssignment> AuthorizeAsync()
        {
            var member = await MemberAsync(org, actor, ct);
            var additional = await db.WorkStageExecutions.AsNoTracking().Where(s => s.Id == request.ExecutionId &&
                s.StageKey == "quality" && s.OrganizationUserId == member.Id && s.AgentInstallationId == member.AgentInstallationId &&
                (s.Status == WorkStageExecutionStatus.Dispatching || s.Status == WorkStageExecutionStatus.Running))
                .Select(s => s.ItemExecutionId).SingleOrDefaultAsync(ct);
            var executionId = additional ?? request.ExecutionId;
            var execution = await db.WorkItemExecutions.AsNoTracking().Include(e => e.WorkItem).Include(e => e.SprintExecution)
                .Include(e => e.Stages).ThenInclude(s => s.Attempts).SingleOrDefaultAsync(e => e.Id == executionId && e.WorkItem!.OrganizationId == org, ct)
                ?? throw new UnauthorizedAccessException("The current task input assignment is unavailable.");
            var item = execution.WorkItem!;
            var stage = execution.Stages.SingleOrDefault(s => s.Traversal == execution.Traversal && s.StageKey == execution.CurrentStageKey);
            var attempt = stage?.Attempts.OrderByDescending(a => a.Attempt).FirstOrDefault();
            if (inbox is null || member.AgentInstallationId is null || stage?.StageKey is not ("specialist-execution" or "quality") ||
                stage.OrganizationUserId != member.Id || stage.AgentInstallationId != member.AgentInstallationId ||
                stage.Status is not (WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running) ||
                execution.SprintExecution?.Status != WorkSprintExecutionStatus.Active ||
                attempt?.Status is not (WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running) || attempt.AgentWorkItemId is null)
                throw new UnauthorizedAccessException("Repository inputs require a current authorized author or verification attempt.");
            var work = await db.AgentWorkItems.AsNoTracking().Include(w => w.Attempts).SingleAsync(w => w.Id == attempt.AgentWorkItemId, ct);
            if (work.OrganizationId != org.ToString() || work.AgentInstallationId != member.AgentInstallationId ||
                work.SourceType != "WorkStageExecution" || work.SourceId != stage.Id.ToString("D") ||
                work.Status != AgentWorkStatus.Leased || work.DeadlineAt <= clock.GetUtcNow() ||
                !work.Attempts.Any(a => a.FinishedAt == null && a.LeaseExpiresAt > clock.GetUtcNow()))
                throw new UnauthorizedAccessException("Repository input access requires a live assigned work lease.");
            var assignment = inbox.ReadPayload(work).Deserialize<WorkExecutionAssignment>(Json)
                ?? throw new UnauthorizedAccessException("The durable input assignment is missing.");
            if (assignment.OrganizationId != org || assignment.OrganizationUserId != member.Id || assignment.AgentInstallationId != member.AgentInstallationId ||
                assignment.ExecutionId != execution.Id || assignment.StageExecutionId != stage.Id || assignment.AttemptId != attempt.Id ||
                assignment.TaskItemId != item.Id || assignment.BoardId != item.BoardId || assignment.DeliveryPlanId != request.PlanId)
                throw new UnauthorizedAccessException("The saved repository input does not belong to this attempt.");
            if (stage.StageKey == "quality")
            {
                var current = await RetainedVerification.RequireAsync(db, item, stage, ct);
                if (assignment.StageKey != "quality" || assignment.Candidate?.Digest != current.Candidate.Digest ||
                    assignment.AssignmentRevision != item.AssignmentRevision || assignment.PlanningRevision != item.PlanningRevision)
                    throw new UnauthorizedAccessException("The retained check no longer matches this lease.");
                await WorkArtifactRepositoryInput.RepositoryAsync(db, org, assignment.BoardId, member.Id, current.Candidate.Repositories.Single().RepositoryId, ct);
                retained = current;
                if (additional.HasValue)
                {
                    if (request.ExecutionId != stage.Id || current.Earlier is not { } earlier ||
                        assignment.Evidence.Count(e => e.Kind == EarlierCheckout.Kind && e.Name == earlier.Source.Lock) != 1 ||
                        !await WorkOrchestrator.InputAccessAsync(authorization, await db.WorkBoards.AsNoTracking()
                            .SingleAsync(b => b.Id == assignment.BoardId && b.OrganizationId == org, ct), earlier.TaskId,
                            CSweet.Domain.Security.GrantSubjectKind.AgentInstallation, member.AgentInstallationId.Value,
                            CSweet.Contracts.WorkManagement.WorkItemActions.Read, ct))
                        throw new UnauthorizedAccessException("This lease does not cover the earlier repository input.");
                    retained = earlier.Source;
                    assignment = assignment with { Candidate = retained.Candidate };
                }
            }
            else if (additional.HasValue)
                throw new UnauthorizedAccessException("Only a current independent check can read a second input.");
            else
                await WorkArtifactRepositoryInput.AuthorizeAssignmentAsync(db, item, assignment, ct);
            if (!(await authorization.AuthorizeAsync(org, CSweet.Domain.Security.GrantSubjectKind.AgentInstallation,
                member.AgentInstallationId.Value, CSweet.Contracts.WorkManagement.WorkItemActions.Read,
                CSweet.Domain.Security.GrantScopeKind.WorkItem, item.Id, ct)).Allowed)
                throw new UnauthorizedAccessException("Current task read access is required for repository inputs.");
            return assignment;
        }
        var assignment = await AuthorizeAsync();
        var candidate = assignment.Candidate!;
        if (request.RepositoryId is not { } repositoryId) return new(candidate, []);
        var entry = candidate.Repositories.SingleOrDefault(r => r.RepositoryId == repositoryId)
            ?? throw new UnauthorizedAccessException("The requested repository is outside the saved input snapshot.");
        if (retained is not null)
            return new(candidate, [], retained.Archive, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(retained.Archive)), retained.Commit);
        var repository = await RepositoryAsync(org, repositoryId, ct);
        var branch = entry.SourceBranch;
        if (entry.SourceBranch != entry.TargetBranch)
        {
            var releaseId = await WorkArtifactRepositoryInput.ReleaseExecutionAsync(db, request.PlanId,
                assignment.BoardId, candidate.ScopeRevision, ct);
            branch = CandidateBranch(releaseId, entry);
        }
        var key = $"artifact-input:{assignment.AttemptId:N}:{candidate.Digest}";
        var snapshot = repository.Connection!.Provider == SourceControlProvider.InternalGit
            ? await sourceControl.PrepareInternalWorkspaceAsync(new(org, repositoryId, assignment.ExecutionId, entry.TargetBranch,
                branch, entry.CandidateCommitSha, key), ct)
            : await sourceControl.PrepareWorkspaceAsync(new(repository.Connection.SourceAccessInstallationId!.Value,
                long.Parse(repository.ExternalRepositoryId, System.Globalization.CultureInfo.InvariantCulture), repository.Owner, repository.Name,
                entry.TargetBranch, assignment.ExecutionId, branch, entry.CandidateCommitSha, key), ct);
        if (snapshot.BaseCommitSha != entry.CandidateCommitSha) throw new InvalidOperationException("The provider returned a different repository input commit.");
        if ((await AuthorizeAsync()).Candidate?.Digest != candidate.Digest)
            throw new UnauthorizedAccessException("Repository input authority changed during the snapshot read.");
        // GitHost's ArtifactSha256 identifies the normalized file manifest, not the ZIP bytes.
        return new(candidate, [], snapshot.Archive, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(snapshot.Archive)), snapshot.BaseCommitSha);
    }
}
