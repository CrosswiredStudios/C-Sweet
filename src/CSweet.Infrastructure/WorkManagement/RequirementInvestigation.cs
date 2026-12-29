using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

// Resolve legacy decision actions from the decision and exact source attempt, never from a title.
internal sealed record RequirementInvestigation(Guid Decision, Guid Board, Guid Ticket, Guid? Sprint, W.WorkExecutionOutcomeV1 Stopped)
{
    private sealed record DecisionData(string Contract, SourceFacts? Facts);
    private sealed record SourceFacts(Guid BoardId, Guid WorkItemId, Guid StageId, W.WorkExecutionOutcomeV1? LatestOutcome);

    internal static async Task<RequirementInvestigation?> SourceAsync(CSweetDbContext db, WorkTask task,
        Guid? observer, CancellationToken ct)
    {
        if (task is not { ArchivedAt: null, Status: WorkTaskStatus.Blocked, CorrelationId: null,
            AssignedEmployeeId: Guid owner, AssignedAgentInstallationId: Guid installation, PersonalWorkContextJson: { } json,
            SourceMessageId: null, SourceConversationId: null, ParentWorkTaskId: null, WaitingDependencyJson: null,
            ClaimEventId: null, RequiresApproval: false } || task.CreatedByOrganizationUserId != owner ||
            task.CreationIdempotencyKey?.StartsWith("requirement-action:v1:", StringComparison.Ordinal) != true)
            return null;
        try
        {
            if (JsonSerializer.Deserialize<W.PersonalTodoWorkContext>(json, JsonSerializerOptions.Web) is not
                { WorkstreamId: Guid project, BoardId: Guid board, WorkItemId: Guid ticket, DecisionId: Guid decision,
                  GateId: null, CoordinationSessionId: null, IssueId: null, IssueCommissionId: null } context)
                return null;
            var org = task.OrganizationId;
            var record = await db.WorkstreamDecisions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == decision &&
                d.OrganizationId == org && d.WorkstreamId == project && d.Status == W.DecisionStatuses.Decided &&
                d.SupersededByDecisionId == null && d.RequestedByOrganizationUserId == owner &&
                d.RequestedByInstallationId == installation && d.UpdatedAt <= task.CreatedAt, ct);
            if (record?.TypeDataJson is not { } data || record.DecidedByOrganizationUserId is not Guid manager ||
                (observer != null && observer != manager && observer != owner) ||
                JsonSerializer.Deserialize<DecisionData>(data, JsonSerializerOptions.Web) is not
                    { Contract: RequirementDecisions.Contract, Facts: { LatestOutcome: { Disposition: "Blocked", OutcomeCode: "blocked",
                        Summary: not null } stopped } facts } ||
                facts.BoardId != board || facts.WorkItemId != ticket || facts.StageId != stopped.StageExecutionId) return null;

            // Older decision actions pinned the board and ticket without a sprint or team.
            if (!await db.WorkBoards.AnyAsync(b => b.Id == board && b.OrganizationId == org && b.WorkstreamId == project &&
                    (b.TeamId == context.TeamId || context.SprintId == null && context.TeamId == null) &&
                    b.ManagerOrganizationUserId == owner && b.ArchivedAt == null, ct) ||
                !await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == owner && u.IsActive &&
                    u.ArchivedAt == null && u.AgentInstallationId == installation && u.ReportsToOrganizationUserId == manager, ct) ||
                !await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == manager && u.IsActive &&
                    u.ArchivedAt == null && u.EmployeeType == EmployeeType.Agent, ct)) return null;
            return new(decision, board, ticket, context.SprintId, stopped);
        }
        catch (JsonException) { return null; }
    }

    internal async Task<Guid?> VerifiedRetestAsync(CSweetDbContext db, WorkTask task, CancellationToken ct)
    {
        var stage = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts)
            .Include(s => s.ItemExecution).ThenInclude(i => i!.WorkItem)
            .SingleOrDefaultAsync(s => s.Id == Stopped.StageExecutionId && s.StageKey == "quality" &&
                s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "passed" &&
                s.ItemExecution!.WorkItemId == Ticket && s.ItemExecution.Status == WorkItemExecutionStatus.Completed &&
                s.ItemExecution.SprintExecution!.OrganizationId == task.OrganizationId &&
                s.ItemExecution.SprintExecution.BoardId == Board && (Sprint == null || s.ItemExecution.SprintExecution.SprintId == Sprint), ct);
        if (stage?.ItemExecution?.WorkItem is not { Status: WorkTaskStatus.Completed, MergeCommitSha: { Length: 40 } commit } ticket ||
            !commit.All(Uri.IsHexDigit) || ticket.BoardId != Board || ticket.OrganizationId != task.OrganizationId || ticket.ArchivedAt != null ||
            stage.Attempts.SingleOrDefault(a => a.Id == Stopped.AttemptId) is not
                { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } json, CompletedAt: { } failedAt } original ||
            failedAt > task.CreatedAt || WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                { Disposition: "Completed", OutcomeCode: "passed" } success ||
            stage.Attempts.Single(a => a.Id == success.AttemptId) is not { CompletedAt: { } passedAt } later ||
            later.Attempt <= original.Attempt || passedAt <= task.UpdatedAt) return null;
        try
        {
            var failed = JsonSerializer.Deserialize<W.WorkExecutionOutcomeV1>(json, JsonSerializerOptions.Web);
            if (failed is not { Disposition: "Blocked", OutcomeCode: "blocked" } || failed.StageExecutionId != stage.Id ||
                failed.AttemptId != original.Id || failed.Summary != Stopped.Summary ||
                failed.Diagnostics?.Contains(AgentTicketFeedback.DecisionRequiredDiagnostic) != true ||
                failed.Evidence?.Any(e => e.Kind == "commit" && e.Value == commit) != true ||
                success.Evidence?.Any(e => e.Kind == "commit" && e.Value == commit) != true ||
                success.Output.ValueKind != JsonValueKind.Object ||
                success.Output.Deserialize<W.WorkDeliveryReviewResult>(JsonSerializerOptions.Web) is not { Approved: true } review ||
                review.CandidateDigest != commit) return null;
            return success.AttemptId;
        }
        catch (JsonException) { return null; }
    }
}
