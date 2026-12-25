using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private sealed record VerifiedSource(RetainedCorrection Record, WorkDeliveryExecution Story, WorkTask Repair);

    // A measurement-only repair has no merge. Carry its immutable input through
    // mechanical preparation and run the successor's entire review workflow.
    private async Task<VerifiedSource?> VerifiedSourceAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        CancellationToken ct)
    {
        var scopes = Scopes(plan);
        if (plan.Status != "Active" || execution.Scope is not ("Story" or "Release") ||
            scopes.Where(s => s.Scope == "Release").ToArray() is not [var release] ||
            Branches(plan).Where(b => b.Scope == "Release").ToArray() is not [ { ReadinessMode: "compute-test" } target ] ||
            release.TicketWorkflow is not { } workflow) return null;
        var stories = scopes.Where(s => s.Scope == "Story" && s.ChildIds.Count == 1 &&
            s.TicketWorkflow is { PromoteOnCompletion: true, Steps: [{ Handler: "completion" }] } step &&
            release.ChildIds.Contains(step.TicketId) && (execution.Scope == "Release" || s.ItemId == execution.WorkItemId)).ToList();
        if (stories.Count == 0) return null;
        var tasks = stories.Select(s => s.ChildIds.Single()).ToArray();
        var matches = await (from item in db.WorkItemExecutions.AsNoTracking()
                             join e in db.WorkOrchestrationEvents on item.Id equals e.ItemExecutionId
                             where tasks.Contains(item.WorkItemId) && item.Status == WorkItemExecutionStatus.Completed &&
                                e.EventType == RetainedCorrection.Event && e.OrganizationId == plan.OrganizationId &&
                                e.BoardId == execution.BoardId
                             select new { item.WorkItemId, e.StageExecutionId }).ToListAsync(ct);
        if (matches.Count == 0) return null;
        if (matches is not [var check]) throw new InvalidOperationException("The retained repair requires one unambiguous independent measurement.");
        var story = stories.Single(s => s.ChildIds.Contains(check.WorkItemId));
        var task = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == check.WorkItemId, ct);
        var qa = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts)
            .SingleAsync(s => s.Id == check.StageExecutionId, ct);
        var source = await RetainedVerification.RequireAsync(db, task, qa, ct);
        const string changed = "The verified release or its prior promotion changed. Obtain a new independent check before continuing.";
        if (task.Status != WorkTaskStatus.Completed || qa.Status != WorkStageExecutionStatus.Completed ||
            WorkOrchestrationService.ReadCompletedOutcome(qa) is not { OutcomeCode: "passed" } pass ||
            await RetainedVerification.ValidateAsync(db, task, qa, pass, ct) != null ||
            source.Candidate.ScopeRevision != plan.ScopeRevision || source.Candidate.Documents.Count != 0 ||
            source.Candidate.Repositories is not [var entry] || entry.BuildId != null ||
            target.SourceBranch != entry.SourceBranch || target.TargetBranch != entry.TargetBranch ||
            target.RepositoryId != entry.RepositoryId || Candidate(execution) is {} current &&
                execution.Scope == "Release" && current.Digest != source.Candidate.Digest)
            throw new InvalidOperationException(changed);
        var parent = await db.WorkDeliveryPlans.AsNoTracking().Include(p => p.Executions).ThenInclude(e => e.Promotions)
            .SingleAsync(p => p.Id == source.Parent, ct);
        var stopped = parent.Executions.Single(e => e.Id == source.Execution);
        var original = ScopeFor(parent, stopped);
        if (stopped.Scope != "Release" || original.TicketWorkflow?.TicketId != workflow.TicketId ||
            !original.Planning.AcceptanceCriteria.SequenceEqual(release.Planning.AcceptanceCriteria) ||
            !original.Planning.Requirements.SequenceEqual(release.Planning.Requirements) ||
            !(original.Planning.Constraints ?? []).SequenceEqual(release.Planning.Constraints ?? []) ||
            Encode(original.Planning.Verifications) != Encode(release.Planning.Verifications) ||
            !original.TicketWorkflow.Steps.Select(s => (s.Key, s.Handler)).SequenceEqual(workflow.Steps.Select(s => (s.Key, s.Handler))) ||
            !Branches(parent).Contains(target) ||
            Branches(plan).Where(b => b.Scope == "Story" && b.ItemId == story.ItemId).ToArray() is not [var branch] ||
            !Branches(parent).Contains(branch) || branch.RepositoryId != entry.RepositoryId ||
            parent.Executions.SingleOrDefault(e => e.ScopeRevision == parent.ScopeRevision && e.Scope == "Story" &&
                e.WorkItemId == story.ItemId && e.Status == "Completed") is not { } prior ||
            Candidate(prior) is not { Repositories: [var integrated], Documents.Count: 0 } prepared ||
            prepared.Digest != Digest(prepared with { Digest = "" }) || prepared.ScopeRevision != plan.ScopeRevision ||
            integrated.RepositoryId != branch.RepositoryId || integrated.SourceBranch != branch.SourceBranch ||
            integrated.TargetBranch != branch.TargetBranch || integrated.TargetBranch != entry.SourceBranch ||
            integrated.CandidateCommitSha != entry.SourceCommitSha ||
            prior.Promotions.ToArray() is not [ { Status: "Completed" } promoted ] || promoted.RepositoryId != entry.RepositoryId ||
            promoted.SourceCommitSha != integrated.SourceCommitSha || promoted.TargetCommitSha != integrated.TargetCommitSha ||
            promoted.MergeCommitSha != integrated.CandidateCommitSha) throw new InvalidOperationException(changed);
        await RequireCandidateCurrentAsync(parent, prior, ct);
        var repository = await RepositoryAsync(plan.OrganizationId, entry.RepositoryId, ct);
        var receipt = await sourceControl.DeliveryBranchAsync(Operation(parent, repository, branch, "receipt",
            $"promote:{prior.Id:N}:{repository.Id:N}:{prepared.Digest}", integrated.SourceCommitSha,
            integrated.TargetCommitSha, integrated.CandidateCommitSha), ct);
        if (!receipt.Promoted || receipt.CandidateCommitSha != integrated.CandidateCommitSha)
            throw new InvalidOperationException(changed);
        return new(source, prior, task);
    }

    // A retained-source check never approves the rejected task change. Only
    // independent reviews of the exact measured release can finish this link.
    // A later correction can supersede a verification-only repair. Its approval
    // is for the later release only. Require the actual fresh earlier receipt
    // and its own technical consultation before closing that ancestor's findings.
    private async Task<bool> AcceptedSequenceAsync(WorkDeliveryPlan bound, WorkDeliveryPlan plan,
        WorkDeliveryExecution accepted, WorkDeliveryCorrection correction, Guid earlierId,
        DateTimeOffset since, CancellationToken ct)
    {
        if (bound.Status != "Cancelled" || bound.Id != correction.FollowUpPlanId ||
            Candidate(accepted) is not { Repositories: [_] } candidate || candidate.Digest == correction.CandidateDigest ||
            Corrections(bound).Where(c => c.Status == "Completed" && c.FollowUpPlanId == plan.Id &&
                c.CandidateDigest == candidate.Digest && c.SourceItemIds is [var source] && source == earlierId).ToArray()
                is not [{ RemediationTaskIds: [var repairId] } successor] ||
            !await AcceptedMeasurementAsync(plan, accepted, successor, repairId, since, ct)) return false;

        var repair = await db.WorkItemExecutions.AsNoTracking().Include(i => i.WorkItem)
            .Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .Where(i => i.WorkItemId == repairId).OrderByDescending(i => i.CreatedAt).FirstAsync(ct);
        var stage = repair.Stages.Single(s => s.Traversal == repair.Traversal && s.StageKey == "quality");
        var data = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == plan.OrganizationId &&
            e.BoardId == correction.BoardId && e.ItemExecutionId == repair.Id && e.StageExecutionId == stage.Id &&
            e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleAsync(ct);
        if (Decode<RetainedVerification>(data).Prior is not { } prior || stage.AgentInstallationId is not Guid qa ||
            WorkOrchestrationService.ReadCompletedOutcome(stage) is not { } pass ||
            pass.Evidence.Where(e => e.Kind == "retained-verification.v1").ToArray() is not [var proof]) return false;
        var review = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == prior.Session &&
            s.OrganizationId == plan.OrganizationId && s.SourceBoardId == correction.BoardId &&
            s.WorkstreamId == plan.WorkstreamId && s.InitiatorOrganizationUserId == plan.ManagerOrganizationUserId &&
            s.Status == CSweet.Domain.Communications.AgentCoordinationStatus.Completed, ct);
        if (review == null) return false;
        var earlier = await EarlierCheckout.RequireAsync(db, repair.WorkItem!, repair.SprintExecutionId, bound.Id,
            "Cancelled", candidate, qa, review.TargetInstallationId, prior.Inventory, ct);
        return earlier.TaskId == earlierId && earlier.Source.Candidate.Digest == correction.CandidateDigest &&
            earlier.Source.Execution == correction.ExecutionId && earlier.Matches(pass, candidate, proof.Name);
    }

    private async Task<bool> AcceptedMeasurementAsync(WorkDeliveryPlan plan, WorkDeliveryExecution accepted,
        WorkDeliveryCorrection correction, Guid taskId, DateTimeOffset since, CancellationToken ct)
    {
        if (accepted.Scope != "Release" || correction.FollowUpPlanId != plan.Id ||
            Candidate(accepted) is not { Repositories: [var entry] } candidate || candidate.Digest != correction.CandidateDigest ||
            accepted.Promotions.SingleOrDefault(p => p.RepositoryId == entry.RepositoryId && p.Status == "Completed")?.MergeCommitSha
                != entry.CandidateCommitSha || string.IsNullOrEmpty(accepted.AcceptanceJson)) return false;
        var task = await db.CoreWorkTasks.AsNoTracking().Include(t => t.StageAssignments).SingleAsync(t => t.Id == taskId, ct);
        var run = await db.WorkItemExecutions.AsNoTracking().Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .Where(i => i.WorkItemId == taskId).OrderByDescending(i => i.CreatedAt).FirstOrDefaultAsync(ct);
        if (task.MergeCommitSha != null || task.Status != WorkTaskStatus.Completed || run?.Status != WorkItemExecutionStatus.Completed ||
            run.Stages.SingleOrDefault(s => s.Traversal == run.Traversal && s.StageKey == "quality") is not
                { LastOutcomeCode: "passed", Status: WorkStageExecutionStatus.Completed, CompletedAt: {} verifiedAt } quality ||
            verifiedAt < since || WorkOrchestrationService.ReadCompletedOutcome(quality) is not {} result ||
            !result.Evidence.Any(e => e.Kind == "commit" && e.Value == entry.CandidateCommitSha) ||
            !result.Evidence.Any(e => e.Kind == "retained-verification.v1" && e.Value == candidate.Digest)) return false;
        var data = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == task.OrganizationId &&
            e.BoardId == task.BoardId && e.ItemExecutionId == run.Id && e.StageExecutionId == quality.Id &&
            e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleOrDefaultAsync(ct);
        if (data == null) return false;
        var binding = Decode<RetainedVerification>(data);
        if (binding.Digest != candidate.Digest || binding.Planning != task.PlanningRevision ||
            binding.Assignment != task.AssignmentRevision || binding.Reviewer != quality.AgentInstallationId) return false;
        var scope = ScopeFor(plan, accepted);
        foreach (var (handler, owner) in new[] { ("source-review","technical-review"), ("quality","quality"), ("acceptance","manager-review") })
        {
            var stage = accepted.Stages.Where(s => Handler(scope, s.StageKey) == handler).MaxBy(s => s.Traversal);
            if (stage is not { LastOutcomeCode: "approved", Status: WorkStageExecutionStatus.Completed } ||
                stage.CreatedAt < verifiedAt || stage.OrganizationUserId == task.AccountableOrganizationUserId ||
                (handler == "acceptance" ? stage.OrganizationUserId != plan.ManagerOrganizationUserId :
                    stage.AgentInstallationId == null || stage.AgentInstallationId != task.StageAssignments.SingleOrDefault(a => a.StageKey == owner)?.AgentInstallationId) ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not { OutcomeCode: "approved" } verdict ||
                Decode<WorkDeliveryReviewResult>(verdict.Output.GetRawText()) is not { Approved: true, Findings.Count: 0 } review ||
                review.CandidateDigest != candidate.Digest) return false;
        }
        return true;
    }

    private async Task<WorkDeliveryCandidate?> PrepareVerifiedSourceAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        CancellationToken ct)
    {
        if (await VerifiedSourceAsync(plan, execution, ct) is not { } verified) return null;
        if (execution.Scope == "Release") return verified.Record.Candidate;
        var prior = verified.Story.Promotions.Single();
        if (!execution.Promotions.Any())
        {
            var receipt = new WorkDeliveryPromotion { Id = Guid.NewGuid(), ExecutionId = execution.Id,
                RepositoryId = prior.RepositoryId, SourceCommitSha = prior.SourceCommitSha, TargetCommitSha = prior.TargetCommitSha,
                Status = "Completed", MergeCommitSha = prior.MergeCommitSha };
            execution.Promotions.Add(receipt);
            db.WorkDeliveryPromotions.Add(receipt);
        }
        return Candidate(verified.Story);
    }
}
