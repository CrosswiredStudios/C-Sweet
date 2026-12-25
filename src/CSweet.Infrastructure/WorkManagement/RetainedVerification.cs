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
    public EarlierCheckout.Reference? Prior { get; init; }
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
        if (await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.WorkItemId == task.Id, ct))
            throw new UnauthorizedAccessException("The correction was integrated after the verification request.");
        if (stage.Traversal > 0)
        {
            var author = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts)
                .SingleAsync(s => s.ItemExecutionId == stage.ItemExecutionId && s.Traversal == stage.Traversal &&
                    s.StageKey == "specialist-execution" && s.Status == WorkStageExecutionStatus.Cancelled, ct);
            var decision = await db.WorkstreamDecisions.AsNoTracking().SingleAsync(d => d.Id == binding.Decision, ct);
            if (decision.SelectedOptionId != "choice-0" || decision.TypeDataJson == null ||
                !WorkDeliveryService.Decode<JsonElement>(decision.TypeDataJson).TryGetProperty("facts", out var facts) ||
                WorkOrchestrationService.ReadCompletedOutcome(author) is not { } stop || stop.AttemptId != binding.Attempt ||
                !await ClarifiedRepair.MatchesAsync(db, task, author, stop, source.Reviewer, facts, binding.Inventory, ct))
                throw new UnauthorizedAccessException("The clarification or rejected publication changed. Review it again.");
        }
        if (binding.Prior is { } prior)
        {
            if (stage.Traversal == 0 || !await db.AgentCoordinationSessions.AnyAsync(s => s.Id == prior.Session &&
                s.OrganizationId == task.OrganizationId && s.TargetInstallationId == source.Reviewer &&
                (s.Status == AgentCoordinationStatus.Completed || s.Status == AgentCoordinationStatus.Summarizing && s.IsFinalization), ct))
                throw new UnauthorizedAccessException("The earlier technical review is no longer available.");
            var sprint = await db.WorkItemExecutions.AsNoTracking().Where(i => i.Id == stage.ItemExecutionId)
                .Select(i => i.SprintExecutionId).SingleAsync(ct);
            return source with { Earlier = await EarlierCheckout.RequireAsync(db, task, sprint, source, prior.Inventory, ct) };
        }
        return source;
    }

    internal static async Task<WorkExecutionAssignment> PinAsync(CSweetDbContext db, WorkTask task,
        WorkStageExecution stage, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var source = await RequireAsync(db, task, stage, ct);
        if (source.Earlier is { } earlier)
        {
            // The task execution addresses the current input. Its live quality stage
            // addresses the second snapshot under exactly the same work lease.
            var extra = JsonSerializer.Serialize(new { executionId = stage.Id, earlier.Source.Candidate,
                earlier.Source.Report }, JsonSerializerOptions.Web);
            return assignment with { Candidate = source.Candidate, Evidence = [.. assignment.Evidence,
                new(RetainedCorrection.Kind, source.Lock, source.Report), new(EarlierCheckout.Kind, earlier.Source.Lock, extra)] };
        }
        var history = new List<WorkExecutionEvidence>();
        var delivery = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!);
        // Only completed, declared dependencies of this correction may provide
        // historical measurements. Never relabel their commit as the current one.
        var previous = await db.WorkItemExecutions.AsNoTracking().Include(i => i.WorkItem)
            .Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .Where(i => delivery.DependencyItemIds.Contains(i.WorkItemId) && i.Status == WorkItemExecutionStatus.Completed &&
                i.WorkItem!.OrganizationId == task.OrganizationId && i.WorkItem.BoardId == task.BoardId &&
                i.WorkItem.Status == WorkTaskStatus.Completed && i.WorkItem.ArchivedAt == null &&
                i.SprintExecution!.BoardId == assignment.BoardId)
            .OrderByDescending(i => i.CompletedAt).Take(8).ToListAsync(ct);
        foreach (var item in previous)
        {
            var quality = item.Stages.SingleOrDefault(s => s.StageKey == "quality" && s.Traversal == item.Traversal &&
                s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "passed");
            if (quality == null || WorkOrchestrationService.ReadCompletedOutcome(quality) is not { OutcomeCode: "passed" } pass ||
                pass.Evidence.Where(e => e.Kind == "retained-verification.v1").ToArray() is not [var proof] ||
                pass.Evidence.Where(e => e.Kind == "qa-development-launch").ToArray() is not [var run] ||
                pass.Evidence.Where(e => e.Kind == "commit").ToArray() is not [var tested] ||
                item.WorkItem!.DeliverySpecificationJson is not { } spec ||
                WorkDeliveryService.Decode<WorkItemDeliverySpecification>(spec).RepositoryId != delivery.RepositoryId) continue;
            var record = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == task.OrganizationId &&
                e.BoardId == task.BoardId && e.ItemExecutionId == item.Id && e.StageExecutionId == quality.Id &&
                e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleOrDefaultAsync(ct);
            if (record == null) continue;
            var bound = WorkDeliveryService.Decode<RetainedVerification>(record);
            if (bound.Digest != proof.Value || bound.Reviewer != quality.AgentInstallationId ||
                bound.Planning != item.WorkItem.PlanningRevision || bound.Assignment != item.WorkItem.AssignmentRevision ||
                pass.StageExecutionId != quality.Id || tested.Value == source.Commit || proof.Value == source.Candidate.Digest) continue;
            history.Add(new("correction.prior-verification.v1", proof.Value, JsonSerializer.Serialize(new {
                item.WorkItemId, pass.AttemptId, commit = tested.Value, digest = proof.Value, pass.Summary, measurement = run.Value,
                validations = pass.Output.TryGetProperty("validations", out var commands) ? commands : (JsonElement?)null
            }, JsonSerializerOptions.Web)));
        }
        return assignment with { Candidate = source.Candidate, Evidence = [.. assignment.Evidence,
            new(RetainedCorrection.Kind, source.Lock, source.Report), .. history] };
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
            if (source.Earlier is { } earlier && !earlier.Matches(result, source.Candidate, source.Lock))
                return "Two distinct new checkout receipts and ordered command results are required for the named originals.";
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
            key.Split(':') is not ["verify", var id, var revision, var receipt, var session, .. var extra] || extra.Length is not (0 or 2) ||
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
        if (sprint.SprintId != task.SprintId || run.Status != WorkItemExecutionStatus.Blocked || run.Traversal != author.Traversal ||
            task.Status != WorkTaskStatus.Blocked || author.Status != WorkStageExecutionStatus.Blocked ||
            author.StageKey != "specialist-execution" || run.Stages.Any(s => s.StageKey is "quality" or "task-integration" || s.Traversal == run.Traversal && s.StageKey == "technical-review") ||
            author.Attempts.MaxBy(a => a.Attempt) is not { Status: WorkExecutionAttemptStatus.Completed } attempt ||
            WorkOrchestrationService.ReadCompletedOutcome(author) is not { Disposition: "Blocked" } result ||
            result.AttemptId != attempt.Id || run.Traversal == 0 && (result.Diagnostics?.Contains(WorkExecutionDiagnostics.DecisionRequired) != true ||
            await (from w in db.SourceControlWorkspaces join p in db.SourceControlPublications on w.Id equals p.WorkspaceId
                   where w.WorkItemId == repairId select p.Id).AnyAsync(ct)) ||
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
            run.Traversal > 0 && (decision.SelectedOptionId != "choice-0" || !await ClarifiedRepair.MatchesAsync(db, task, author, result, source.Reviewer, facts, recordId, ct)) ||
            !await ReviewedAsync(sessionId, investigationKey, record.CreatedAt))
            throw new InvalidOperationException("The directed technical investigation is missing or stale.");
        Task<bool> ReviewedAsync(Guid consultation, string identity, DateTimeOffset created) =>
            db.AgentCoordinationSessions.AnyAsync(s => s.Id == consultation && s.OrganizationId == org &&
                s.SourceBoardId == link.BoardId && s.InitiatorOrganizationUserId == manager.Id &&
                s.InitiatorInstallationId == manager.AgentInstallationId && s.TargetInstallationId == source.Reviewer &&
                s.CreatedAt >= created && s.WorkstreamId == plan.WorkstreamId && s.SourceKind == "Board" &&
                s.IdempotencyKey == identity && (s.Status == AgentCoordinationStatus.Completed ||
                    s.Status == AgentCoordinationStatus.Summarizing && s.IsFinalization && s.CurrentOrganizationUserId == manager.Id) &&
                s.Turns.Any(t => t.Ordinal == 0 && t.SpeakerOrganizationUserId == manager.Id &&
                    t.ArtifactKey == identity && t.ArtifactType == WorkContributions.RequestType) &&
                s.Turns.Any(t => t.SpeakerOrganizationUserId == s.TargetOrganizationUserId && t.Disposition == "Completed" &&
                    t.ArtifactIsFinalPage == true && t.ArtifactKey == identity && t.ArtifactType == WorkContributions.AnswerType), ct);
        EarlierCheckout.Reference? previous = null;
        if (extra is [var earlier, var review])
        {
            if (run.Traversal == 0 || !Guid.TryParseExact(earlier, "N", out var inventoryId) ||
                !Guid.TryParseExact(review, "N", out var reviewId) || reviewId == sessionId ||
                !await ReviewedAsync(reviewId, $"{investigationKey}:{inventoryId:N}", record.CreatedAt))
                throw new InvalidOperationException("A separate technical review of this earlier inventory is required.");
            await EarlierCheckout.RequireAsync(db, task, sprint.Id, source, inventoryId, ct);
            previous = new(inventoryId, reviewId);
        }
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
                source.Quality, task.AssignmentRevision, task.PlanningRevision, link.CandidateDigest) { Prior = previous })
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
