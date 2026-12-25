using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// A verification is scoped to a stopped repair and a read-only, already
// reviewed candidate. No publication, merge, finding resolution or release
// approval is inferred from a consultation.
internal sealed record RetainedVerification(Guid Decision, long Revision, Guid Inventory, Guid Session,
    Guid Attempt, Guid Reviewer, long Assignment, long Planning, string Digest)
{
    internal static async Task<RetainedCorrection> RequireAsync(CSweetDbContext db, WorkTask task,
        WorkStageExecution stage, CancellationToken ct)
    {
        var data = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == task.OrganizationId &&
            e.BoardId == task.BoardId && e.ItemExecutionId == stage.ItemExecutionId && e.StageExecutionId == stage.Id &&
            e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleOrDefaultAsync(ct);
        if (data == null || stage.StageKey != "quality" || task.MergeCommitSha != null)
            throw new UnauthorizedAccessException("A retained correction check must be explicitly requested.");
        var binding = WorkDeliveryService.Decode<RetainedVerification>(data);
        if (binding.Assignment != task.AssignmentRevision || binding.Planning != task.PlanningRevision ||
            binding.Reviewer != stage.AgentInstallationId ||
            await RetainedCorrection.ReadAsync(db, task, ct) is not { } source || source.Quality != binding.Reviewer ||
            binding.Digest != source.Candidate.Digest ||
            !await db.AgentCoordinationSessions.AnyAsync(s => s.Id == binding.Session && s.OrganizationId == task.OrganizationId &&
                s.TargetInstallationId == source.Reviewer && (s.Status == AgentCoordinationStatus.Completed ||
                    s.Status == AgentCoordinationStatus.Summarizing && s.IsFinalization), ct) ||
            !await db.WorkstreamDecisions.AnyAsync(d => d.Id == binding.Decision && d.OrganizationId == task.OrganizationId &&
                d.Revision == binding.Revision && d.Status == "Decided" && d.SupersededByDecisionId == null, ct) ||
            !await db.WorkItemComments.AnyAsync(c => c.Id == binding.Inventory && c.WorkItemId == task.Id &&
                c.Kind == RetainedCorrection.Kind && c.AuthorKind == GrantSubjectKind.AutomationIdentity &&
                c.Body == source.Record && c.CausationId == source.Key(binding.Attempt) && c.ArtifactDigest == source.Lock &&
                c.Revision == 1 && c.EditedAt == null && c.DeletedAt == null, ct))
            throw new UnauthorizedAccessException("The correction, permission record, instruction or QA owner changed.");
        return source;
    }

    internal static async Task<WorkExecutionAssignment> PinAsync(CSweetDbContext db, WorkTask task,
        WorkStageExecution stage, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var source = await RequireAsync(db, task, stage, ct);
        return assignment with { Candidate = source.Candidate, Evidence = [.. assignment.Evidence,
            new(RetainedCorrection.Kind, source.Lock, source.Report)] };
    }

    internal static async Task<string?> ValidateAsync(CSweetDbContext db, WorkTask task,
        WorkStageExecution stage, WorkExecutionOutcomeV1 result, CancellationToken ct)
    {
        var source = await RequireAsync(db, task, stage, ct);
        if (result.Evidence.Where(e => e.Kind == "commit").ToArray() is not [var commit] || commit.Value != source.Commit ||
            result.Evidence.Where(e => e.Kind == "retained-verification.v1").ToArray() is not [var binding] ||
            binding.Name != source.Lock || binding.Value != source.Candidate.Digest)
            return "This correction requires a fresh independent check of the retained candidate and lockfile.";
        if (result.OutcomeCode == "passed")
        {
            var expected = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!).AcceptanceCriteria;
            var report = result.Output.Deserialize<QualityResult>(JsonSerializerOptions.Web);
            if (report is not { Passed: true, Criteria: { Length: > 0 }, Findings.Length: 0 } ||
                report.SourceCommitSha != source.Commit || !report.Criteria.Select(c => c.Criterion).SequenceEqual(expected) ||
                report.Criteria.Any(c => !c.Satisfied || string.IsNullOrWhiteSpace(c.Evidence)))
                return "The independent result must account for every current criterion on the same source.";
        }
        return null;
    }
    private sealed record QualityResult(string SourceCommitSha, bool Passed, Check[] Criteria, string[] Findings);
    private sealed record Check(string Criterion, bool Satisfied, string Evidence);
}

public sealed partial class WorkDeliveryService
{
    internal async Task RequestCorrectionCheckAsync(WorkDeliveryPlan plan, WorkDeliveryExecution stopped,
        OrganizationUser manager, RecoverWorkDeliveryRequest request, CancellationToken ct)
    {
        var org = plan.OrganizationId;
        if (plan.Status != "Paused" || manager.Id != plan.ManagerOrganizationUserId || stopped.Status != "Blocked" ||
            request.ExpectedRevision != stopped.Revision || stopped.AcceptanceJson != null ||
            request.Resolutions.Select(r => r.Evidence).Distinct().ToArray() is not [var key] ||
            key.Split(':') is not ["verify", var id, var revision, var receipt, var session] ||
            !Guid.TryParseExact(id, "N", out var decisionId) || !long.TryParse(revision, out var decisionRevision) ||
            !Guid.TryParseExact(receipt, "N", out var recordId) || !Guid.TryParseExact(session, "N", out var sessionId) ||
            Corrections(plan).Where(c => c.Status == "Assigned" && c.ExecutionId == stopped.Id).ToArray() is not
                [{ FollowUpPlanId: Guid nextId, RemediationTaskIds: [var repairId] } link] ||
            request.Resolutions.Any(r => r.RemediationTaskIds is not [var taskId] || taskId != repairId) ||
            !link.FindingIds.Order().SequenceEqual(request.Resolutions.Select(r => r.FindingId).Order()) ||
            !link.FindingIds.Order().SequenceEqual(plan.Findings.Where(f => f.ExecutionId == stopped.Id && f.Status == "Open")
                .Select(f => f.Id).Order()))
            throw new InvalidOperationException("Verification requires the current rejected candidate and every open finding.");
        await AuthorizeProjectAsync(org, manager.Id, plan.WorkstreamId, WorkDeliveryCapabilities.Correct, ct);
        var next = await GetAuthorizedAsync(org, manager.Id, nextId, WorkDeliveryCapabilities.Control, ct);
        await ValidateCurrentScopeAsync(next, ct);
        await RequireCandidateCurrentAsync(plan, stopped, ct);
        var run = await db.WorkItemExecutions.Include(i => i.SprintExecution).Include(i => i.WorkItem)
            .Include(i => i.Stages).ThenInclude(s => s.Attempts).SingleAsync(i => i.WorkItemId == repairId &&
                i.SprintExecution!.OrganizationId == org && i.SprintExecution.BoardId == link.BoardId &&
                i.SprintExecution.Status == WorkSprintExecutionStatus.Active, ct);
        var sprint = run.SprintExecution!;
        var task = run.WorkItem!;
        var author = WorkOrchestrationBoardState.CurrentStage(run);
        if (sprint.SprintId != task.SprintId || run.Status != WorkItemExecutionStatus.Blocked || run.Traversal != 0 ||
            task.Status != WorkTaskStatus.Blocked || author.Status != WorkStageExecutionStatus.Blocked ||
            author.StageKey != "specialist-execution" || run.Stages.Any(s => s.StageKey is "quality" or "task-integration" or "technical-review") ||
            author.Attempts.MaxBy(a => a.Attempt) is not { Status: WorkExecutionAttemptStatus.Completed } attempt ||
            WorkOrchestrationService.ReadCompletedOutcome(author) is not { Disposition: "Blocked" } result ||
            result.AttemptId != attempt.Id || result.Diagnostics?.Contains(WorkExecutionDiagnostics.DecisionRequired) != true ||
            await (from w in db.SourceControlWorkspaces join p in db.SourceControlPublications on w.Id equals p.WorkspaceId
                   where w.WorkItemId == repairId select p.Id).AnyAsync(ct) ||
            await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.WorkItemId == repairId, ct) ||
            await RetainedCorrection.ReadAsync(db, task, ct) is not { } source || source.Parent != plan.Id ||
            source.Execution != stopped.Id || source.Candidate.Digest != link.CandidateDigest)
            throw new InvalidOperationException("The unchanged repair is no longer eligible for independent verification.");
        var decision = await db.WorkstreamDecisions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == decisionId &&
            d.OrganizationId == org && d.WorkstreamId == plan.WorkstreamId && d.RequestedByOrganizationUserId == manager.Id &&
            d.Revision == decisionRevision && d.Status == "Decided" && d.SelectedOptionId != null &&
            d.SupersededByDecisionId == null && d.DecidedByOrganizationUserId != null, ct);
        var correlation = source.Key(attempt.Id);
        var record = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == recordId &&
            c.WorkItemId == repairId && c.OrganizationId == org && c.AuthorKind == GrantSubjectKind.AutomationIdentity &&
            c.AuthorSubjectId == author.Id && c.Kind == RetainedCorrection.Kind && c.Revision == 1 &&
            c.DeletedAt == null && c.EditedAt == null && c.CausationId == correlation && c.ArtifactDigest == source.Lock, ct);
        var investigationKey = $"retained:{recordId:N}:{decisionId:N}:{decisionRevision}:{task.AssignmentRevision}:{task.PlanningRevision}";
        if (record?.Body != source.Record || decision?.TypeDataJson is not { } data || !Decode<JsonElement>(data).TryGetProperty("facts", out var facts) ||
            facts.Deserialize<StoppedRepairFacts>(Json) is not { } target || target.WorkItemId != repairId ||
            target.BoardId != link.BoardId || target.StageId != author.Id || target.LatestOutcome?.AttemptId != attempt.Id ||
            !await db.AgentCoordinationSessions.AnyAsync(s => s.Id == sessionId && s.OrganizationId == org &&
                s.SourceBoardId == link.BoardId && s.InitiatorOrganizationUserId == manager.Id &&
                s.InitiatorInstallationId == manager.AgentInstallationId && s.TargetInstallationId == source.Reviewer &&
                s.CreatedAt >= record.CreatedAt && s.WorkstreamId == plan.WorkstreamId && s.SourceKind == "Board" &&
                s.IdempotencyKey == investigationKey && (s.Status == AgentCoordinationStatus.Completed ||
                    s.Status == AgentCoordinationStatus.Summarizing && s.IsFinalization && s.CurrentOrganizationUserId == manager.Id) &&
                s.Turns.Any(t => t.Ordinal == 0 && t.SpeakerOrganizationUserId == manager.Id &&
                    t.ArtifactKey == investigationKey && t.ArtifactType == WorkContributions.RequestType) &&
                s.Turns.Any(t => t.SpeakerOrganizationUserId == s.TargetOrganizationUserId && t.Disposition == "Completed" &&
                    t.ArtifactIsFinalPage == true && t.ArtifactKey == investigationKey && t.ArtifactType == WorkContributions.AnswerType), ct))
            throw new InvalidOperationException("The directed technical investigation is missing or stale.");
        var policy = await db.WorkOrchestrationPolicyRevisions.Include(p => p.Stages).Include(p => p.Transitions)
            .SingleAsync(p => p.Id == sprint.PolicyRevisionId, ct);
        var qa = policy.Stages.Single(s => s.Key == "quality" && s.Type == WorkOrchestrationStageType.AgentExecution);
        var assignments = Decode<WorkOrchestrationService.AssignmentSnapshot[]>(sprint.AssignmentSnapshotJson)
            .Where(a => a.WorkItemId == repairId).Select(a => new WorkItemStageAssignment {
                StageKey = a.StageKey, PrincipalKind = a.PrincipalKind, OrganizationUserId = a.OrganizationUserId,
                AgentInstallationId = a.AgentInstallationId, RequirementsJson = a.RequirementsJson, SelectionEvidenceJson = a.SelectionEvidenceJson
            }).ToArray();
        if (author.Attempts.Count >= policy.Stages.Single(s => s.Key == author.StageKey).MaximumAttempts ||
            assignments.Single(a => a.StageKey == "specialist-execution").AgentInstallationId != author.AgentInstallationId ||
            assignments.Single(a => a.StageKey == qa.Key).AgentInstallationId != source.Quality ||
            assignments.Single(a => a.StageKey == "technical-review").AgentInstallationId != source.Reviewer ||
            !policy.Transitions.Any(t => t.FromStageKey == "task-integration" && t.OutcomeCode == "merged" && t.ToStageKey == qa.Key))
            throw new InvalidOperationException("The approved independent review assignment changed.");
        var now = clock.GetUtcNow();
        author.Status = WorkStageExecutionStatus.Cancelled;
        author.CompletedAt = author.UpdatedAt = now;
        var stage = WorkOrchestrationService.CreateStageExecution(run, qa, assignments, manager.Id, now);
        db.WorkStageExecutions.Add(stage);
        db.WorkOrchestrationEvents.Add(new() {
            Id = Guid.NewGuid(), OrganizationId = org, BoardId = link.BoardId, SprintExecutionId = sprint.Id,
            ItemExecutionId = run.Id, StageExecutionId = stage.Id, EventType = RetainedCorrection.Event,
            IdempotencyKey = request.IdempotencyKey, OccurredAt = now,
            DataJson = Encode(new RetainedVerification(decisionId, decisionRevision, recordId, sessionId, attempt.Id,
                source.Quality, task.AssignmentRevision, task.PlanningRevision, link.CandidateDigest))
        });
        task.Status = WorkTaskStatus.Assigned;
        task.BlockReason = task.WaitingReason = run.BlockedReason = null;
        if (qa.ColumnId.HasValue) task.BoardColumnId = qa.ColumnId;
        task.Revision++;
        task.UpdatedAt = run.UpdatedAt = sprint.UpdatedAt = next.UpdatedAt = now;
        sprint.Revision++;
        next.Revision++;
        WorkOrchestrationBoardState.SynchronizeAgentCard(policy, stage, now);
        Queue(next, RetainedCorrection.Event);
    }
}
