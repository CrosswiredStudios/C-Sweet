using System.Data;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    private static string QaDefectKey(Guid itemId) => $"qa-defect:{itemId:N}";

    internal static async Task RequireIntegratedRetestAsync(CSweetDbContext db,
        Shared.WorkExecutionAssignment assignment, CancellationToken ct)
    {
        if (assignment.Traversal == 0) return;
        var key = QaDefectKey(assignment.TaskItemId);
        var link = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == assignment.OrganizationId && e.BoardId == assignment.BoardId &&
            e.SprintExecutionId == assignment.SprintExecutionId && e.EventType == "item.defect.created" &&
            e.IdempotencyKey == key, ct);
        if (link is null) return;
        using var data = JsonDocument.Parse(link.DataJson);
        if (data.RootElement.GetProperty("qaStageId").GetGuid() != assignment.StageExecutionId) return;
        var bug = data.RootElement.GetProperty("bugId").GetGuid();
        if (assignment.Candidate?.Repositories is not [var repo] ||
            repo.CandidateCommitSha == data.RootElement.GetProperty("testedCommit").GetString() ||
            !await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.OrganizationId == assignment.OrganizationId &&
                r.WorkItemId == bug && r.ItemExecutionId == link.ItemExecutionId && r.RepositoryId == repo.RepositoryId &&
                r.PlanId == assignment.DeliveryPlanId && r.Status == "Completed" && r.CandidateCommitSha == repo.CandidateCommitSha, ct) ||
            !await db.WorkItemExecutions.AnyAsync(i => i.Id == link.ItemExecutionId && i.WorkItemId == bug &&
                i.Status == WorkItemExecutionStatus.Completed && i.WorkItem!.MergeCommitSha == repo.CandidateCommitSha &&
                i.Stages.Any(s => s.Traversal == i.Traversal && s.StageKey == "quality" &&
                    s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "passed"), ct))
            throw new InvalidOperationException("Waiting for the reviewed Bug integration to match the repository snapshot for retesting.");
    }

    // The report is evidence. Its author cannot select a board, assignee, sprint,
    // branch, or source task. Those come from the protected assignment and receipt.
    private sealed record Check(string Criterion, bool? Satisfied, string Evidence, bool Unverifiable);
    private sealed record Report(bool? Passed, string SourceCommitSha, string[] Findings, Check[] Criteria);

    private sealed record QaDefect(Shared.WorkExecutionAssignment Assignment, Guid RepositoryId, string Commit,
        string[] Findings, Check[] Failed)
    {
        public string Description => $"Reproduce the reported failure on the integrated build {Commit} and add regression coverage.\n\n" +
            string.Join("\n", Findings) + "\n\n" +
            string.Join("\n\n", Failed.Select(c => $"Expected: {c.Criterion}\nObserved: {c.Evidence}"));

        public (Shared.WorkItemPlanningSpecification, Shared.WorkItemDeliverySpecification) RepairScope(
            Shared.WorkItemPlanningSpecification code, Shared.WorkItemDeliverySpecification delivery,
            Shared.WorkItemPlanningSpecification qa)
        {
            var criteria = Failed.Select(c => c.Criterion).ToArray();
            var checks = qa.Verifications?.Select(v => v.CriterionIndexes is null ? v : v with
            {
                CriterionIndexes = v.CriterionIndexes.Select(i => Array.IndexOf(criteria, qa.AcceptanceCriteria[i]))
                    .Where(i => i >= 0).ToArray()
            }).Where(v => v.CriterionIndexes is not { Count: 0 }).ToArray();
            var planning = code with { AcceptanceCriteria = criteria, Constraints = qa.Constraints, Verifications = checks };
            if (Shared.WorkItemVerifications.ValidatePlanning(planning).Count != 0)
                throw new InvalidOperationException("The QA verification requirements need review before scheduling a repair.");
            return (planning, delivery with { AcceptanceCriteria = criteria, Constraints = qa.Constraints });
        }
    }

    private static Report? ProductFailure(WorkStageExecution stage, WorkExecutionAttempt attempt)
    {
        if (stage is not { StageKey: "specialist-execution", Status: WorkStageExecutionStatus.Blocked,
                LastOutcomeCode: "blocked", PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation,
                OrganizationUserId: not null, AgentInstallationId: not null } ||
            attempt is not { Status: WorkExecutionAttemptStatus.Completed, ResultJson: not null, AgentWorkItemId: not null })
            return null;
        try
        {
            var outcome = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(attempt.ResultJson, JsonOptions);
            if (outcome is not { Disposition: Shared.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
                    Evidence: [{ Kind: "commit" } commit], Output.ValueKind: JsonValueKind.Object } ||
                outcome.AttemptId != attempt.Id || outcome.StageExecutionId != stage.Id ||
                outcome.Diagnostics?.Any(d => d is Shared.WorkExecutionDiagnostics.AgentDefect or Shared.WorkExecutionDiagnostics.DecisionRequired) == true ||
                outcome.Output.Deserialize<Report>(JsonOptions) is not { Passed: false, Findings.Length: > 0,
                    Criteria.Length: > 0, SourceCommitSha.Length: 40 } report ||
                report.SourceCommitSha != commit.Value || report.Findings.Any(string.IsNullOrWhiteSpace) ||
                report.Criteria.Any(c => c is null || c.Satisfied is null || c.Unverifiable ||
                    string.IsNullOrWhiteSpace(c.Criterion) || string.IsNullOrWhiteSpace(c.Evidence)) ||
                !report.Criteria.Any(c => c.Satisfied == false)) return null;
            return report;
        }
        catch (JsonException) { return null; } // Other authors have different output contracts.
    }

    internal async Task<Guid?> RecoverQaDefectAsync(WorkSprintExecution run, WorkItemExecution item,
        AgentWorkInbox inbox, CancellationToken ct)
    {
        var stage = WorkOrchestrationBoardState.CurrentStage(item);
        var qa = item.WorkItem!;
        if (run.Status != WorkSprintExecutionStatus.Active || item.Status != WorkItemExecutionStatus.Blocked ||
            qa.Status != WorkTaskStatus.Blocked || qa.ArchivedAt.HasValue || qa.SprintId != run.SprintId ||
            stage.Attempts.MaxBy(a => a.Attempt) is not { } attempt || ProductFailure(stage, attempt) is not { } report)
            return null;

        // One automatic correction per report ticket. A failed retest needs a fresh
        // management decision, even when a second attempt words the defect differently.
        var key = QaDefectKey(qa.Id);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId &&
                e.EventType == "item.defect.created" && e.IdempotencyKey == key, ct) ||
            !await db.WorkOrchestrationEvents.AnyAsync(e => e.SprintExecutionId == run.Id && e.ItemExecutionId == item.Id &&
                e.StageExecutionId == stage.Id && e.AttemptId == attempt.Id && e.EventType == "attempt.result.accepted", ct) ||
            !await db.WorkSprints.AnyAsync(s => s.Id == run.SprintId && s.BoardId == run.BoardId &&
                s.OrganizationId == run.OrganizationId && s.Status == WorkSprintStatus.Active, ct)) return null;

        var org = run.OrganizationId;
        var work = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == attempt.AgentWorkItemId &&
            w.OrganizationId == org.ToString() && w.AgentInstallationId == stage.AgentInstallationId &&
            w.SourceType == "WorkStageExecution" && w.SourceId == stage.Id.ToString() &&
            w.Name == Shared.WorkManagementCapabilityNames.ExecutionRun && w.Status == AgentWorkStatus.Completed, ct);
        if (work is null || inbox.ReadPayload(work).Deserialize<Shared.WorkExecutionAssignment>(JsonOptions) is not { } assignment ||
            assignment.AttemptId != attempt.Id || assignment.StageExecutionId != stage.Id || assignment.ExecutionId != item.Id ||
            assignment.Traversal != stage.Traversal || assignment.StageKey != stage.StageKey ||
            assignment.TaskSprintExecutionId != run.Id || assignment.TaskSprintId != run.SprintId ||
            assignment.TaskPolicyRevisionId != run.PolicyRevisionId || assignment.OrganizationUserId != stage.OrganizationUserId ||
            assignment.AgentInstallationId != work.AgentInstallationId ||
            assignment.Input.Deserialize<Shared.WorkExecutionInputV1>(JsonOptions) is not { Planning: { } planning } input ||
            !DeliveryReviewIndependence.IsQaEvidenceArtifact(planning.DeliveryKind, input.AssignmentRequirements?.RequiredRoleKey) ||
            !planning.AcceptanceCriteria.SequenceEqual(report.Criteria.Select(c => c.Criterion), StringComparer.Ordinal) ||
            Shared.WorkItemVerifications.ValidatePlanning(planning).Count != 0) return null;

        var board = await db.WorkBoards.SingleAsync(b => b.Id == run.BoardId && b.OrganizationId == org, ct);
        if (board.ArchivedAt.HasValue || board.ManagerOrganizationUserId == assignment.OrganizationUserId ||
            await db.CoreOrganizationUsers.SingleOrDefaultAsync(u => u.Id == board.ManagerOrganizationUserId &&
                u.OrganizationId == org && u.IsActive && u.ArchivedAt == null, ct) is not { } manager ||
            authorization is null || !(await authorization.AuthorizeAsync(org, GrantSubjectKind.AgentInstallation,
                work.AgentInstallationId, WorkItemActions.Create, GrantScopeKind.Board, board.Id, ct)).Allowed) return null;

        var candidate = await WorkArtifactRepositoryInput.AuthorizeAssignmentAsync(db, qa, assignment, ct);
        if (candidate.Repositories is not [var repo] || repo.CandidateCommitSha != report.SourceCommitSha ||
            repo.SourceCommitSha != repo.CandidateCommitSha || repo.TargetBranch != repo.SourceBranch) return null;
        var sources = await (from edge in db.WorkItemDependencies
            join source in db.CoreWorkTasks on edge.DependsOnWorkItemId equals source.Id
            join receipt in db.WorkTaskIntegrationReceipts on source.Id equals receipt.WorkItemId
            where edge.WorkItemId == qa.Id && source.BoardId == board.Id && source.OrganizationId == org &&
                source.SprintId == run.SprintId && source.ParentWorkTaskId == qa.ParentWorkTaskId &&
                source.MergeCommitSha == report.SourceCommitSha && receipt.CandidateCommitSha == report.SourceCommitSha &&
                receipt.OrganizationId == org && receipt.PlanId == assignment.DeliveryPlanId &&
                receipt.RepositoryId == repo.RepositoryId && receipt.Status == "Completed"
            select new { source.Id, source.Revision }).Distinct().Take(2).ToListAsync(ct);
        if (sources is not [var baseline]) return null;

        var defect = new QaDefect(assignment, repo.RepositoryId, report.SourceCommitSha, report.Findings,
            report.Criteria.Where(c => c.Satisfied == false).ToArray());
        var request = new CreateLinkedDefectRequest(baseline.Revision, qa.Id, qa.Revision, key,
            $"Correct failed checks for {qa.Identifier} — {qa.Title}", defect.Description);
        var id = await FileLinkedDefectAsync(board, manager, baseline.Id, request, defect, ct);
        await tx.CommitAsync(ct);
        return id;
    }
}
