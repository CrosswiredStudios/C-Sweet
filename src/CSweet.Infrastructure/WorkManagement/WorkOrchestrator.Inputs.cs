using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private sealed record InputWait(Guid Stage, Guid Attempt, Guid Worker, long Assignment, long Plan,
        WorkInputRequest Request, Guid? Recipient, Guid? Question);
    private sealed record InputState(Wire.WorkExecutionEvidence? Evidence = null, string? Error = null);

    private static InputWait? ReadInput(WorkTask ticket) => ticket.WaitingDependencyJson is { } json
        ? JsonSerializer.Deserialize<InputWait>(json, JsonOptions) : null;

    internal static void ClearCancelledInput(WorkItemExecution item)
    {
        if (item.WorkItem is { } ticket && ReadInput(ticket) is { } wait &&
            item.Stages.Any(s => s.Id == wait.Stage && s.Attempts.Any(a => a.Id == wait.Attempt)))
            ClearInput(ticket);
    }

    private static void ClearInput(WorkTask ticket)
    {
        ticket.WaitingDependencyJson = null;
        ticket.WaitingReason = null;
        ticket.WaitingOnOrganizationUserId = null;
    }

    // Only unfinished edges participate. Include both the approved plan and waits discovered at runtime.
    internal static bool WouldCycle(WorkSprintExecution run, Guid consumer, Guid source)
    {
        var items = run.Items.ToDictionary(i => i.WorkItemId);
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(source);
        while (pending.TryPop(out var id))
        {
            if (id == consumer) return true;
            if (!visited.Add(id) || !items.TryGetValue(id, out var item) ||
                item.Status is WorkItemExecutionStatus.Completed or WorkItemExecutionStatus.Cancelled) continue;
            foreach (var edge in item.WorkItem!.Dependencies) pending.Push(edge.DependsOnWorkItemId);
            if (item.Stages.Any(s => s.StageKey == item.CurrentStageKey && s.Traversal == item.Traversal &&
                    s.LastOutcomeCode == WorkInputRequest.OutcomeCode) &&
                ReadInput(item.WorkItem) is { Request: { WaitForCompletion: true, SourceItemId: { } next } })
                pending.Push(next);
        }
        return false;
    }

    private Task<bool> InputAccessAsync(WorkBoard board, Guid ticket, GrantSubjectKind kind, Guid subject,
        string action, CancellationToken ct) =>
        InputAccessAsync(new ScopedActionAuthorizationService(db), board, ticket, kind, subject, action, ct);

    internal static async Task<bool> InputAccessAsync(CSweet.Application.Security.IScopedActionAuthorizationService auth,
        WorkBoard board, Guid ticket, GrantSubjectKind kind, Guid subject, string action, CancellationToken ct)
    {
        return (await auth.AuthorizeAsync(board.OrganizationId, kind, subject, action, GrantScopeKind.WorkItem, ticket, ct)).Allowed ||
            (await auth.AuthorizeAsync(board.OrganizationId, kind, subject, action, GrantScopeKind.Board, board.Id, ct)).Allowed ||
            board.TeamId is { } team && (await auth.AuthorizeAsync(board.OrganizationId, kind, subject, action, GrantScopeKind.Team, team, ct)).Allowed;
    }

    private async Task<string?> RegisterInputAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt attempt, Wire.WorkExecutionOutcomeV1 outcome, DateTimeOffset now, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        if (outcome.StageExecutionId != stage.Id || outcome.AttemptId != attempt.Id ||
            outcome.Disposition != Wire.WorkExecutionDispositions.Blocked || stage.AgentInstallationId is not { } worker ||
            item.CurrentStageKey != stage.StageKey || item.Traversal != stage.Traversal ||
            outcome.Output.ValueKind != JsonValueKind.Object)
            return "The input request does not belong to this task attempt.";
        WorkInputRequest? request;
        try { request = outcome.Output.Deserialize<WorkInputRequest>(JsonOptions); }
        catch (JsonException) { return "Invalid work input request."; }
        if (request is null || string.IsNullOrWhiteSpace(request.Need) || request.SourceItemId == ticket.Id ||
            request.WaitForCompletion && !request.SourceItemId.HasValue)
            return "Choose a different prerequisite or describe the missing input.";
        var board = await db.WorkBoards.SingleAsync(b => b.Id == run.BoardId && b.OrganizationId == run.OrganizationId, ct);
        if (board.ArchivedAt.HasValue || board.Kind == WorkBoardKind.Personal || board.OwnerOrganizationUserId.HasValue)
            return "Work inputs require an active shared board.";
        var source = run.Items.SingleOrDefault(i => i.WorkItemId == request.SourceItemId);
        if (request.SourceItemId.HasValue && (source?.WorkItem is not { } task || task.BoardId != board.Id || task.SprintId != run.SprintId || task.ArchivedAt != null ||
            task.OrganizationId != run.OrganizationId || !await InputAccessAsync(board, task.Id, GrantSubjectKind.AgentInstallation,
                worker, WorkItemActions.Read, ct))) return "Choose an accessible task in the current sprint.";
        foreach (var previous in stage.Attempts.Where(a => a.Status == WorkExecutionAttemptStatus.Completed && a.ResultJson != null))
        {
            if (!previous.ResultJson!.Contains(WorkInputRequest.OutcomeCode, StringComparison.Ordinal)) continue;
            var prior = JsonSerializer.Deserialize<Wire.WorkExecutionOutcomeV1>(previous.ResultJson, JsonOptions);
            if (prior?.OutcomeCode != WorkInputRequest.OutcomeCode ||
                prior.Output.Deserialize<WorkInputRequest>(JsonOptions) is not { } answered) continue;
            if (answered.SourceItemId == request.SourceItemId && answered.WaitForCompletion == request.WaitForCompletion &&
                (request.WaitForCompletion || string.Equals(request.Need.Trim(), answered.Need.Trim(), StringComparison.OrdinalIgnoreCase)))
                return "This input was already supplied. Review the evidence or ask a more specific follow-up.";
        }
        var wait = new InputWait(stage.Id, attempt.Id, worker, ticket.AssignmentRevision,
            ticket.PlanningRevision, request, null, null);
        string reason;
        if (request.WaitForCompletion)
        {
            if (WouldCycle(run, ticket.Id, source!.WorkItemId)) return "This would create a circular wait. Request clarification or revise the plan.";
            reason = $"Waiting for {source.ItemIdentifier} — {source.WorkItem!.Title}. {request.Need}";
        }
        else
        {
            if (!await InputAccessAsync(board, ticket.Id, GrantSubjectKind.AgentInstallation, worker, WorkItemActions.Comment, ct) ||
                !await InputAccessAsync(board, ticket.Id, GrantSubjectKind.AgentInstallation, worker, WorkItemActions.ReadComments, ct))
                return "This assignment cannot participate in the ticket discussion.";
            var sender = await db.CoreOrganizationUsers.SingleOrDefaultAsync(u => u.OrganizationId == run.OrganizationId &&
                u.IsActive && u.AgentInstallationId == worker, ct);
            if (sender is null) return "The requester is no longer active.";
            OrganizationUser? owner = null;
            // A source may have a specialist with the relevant evidence even when its accountable owner is unavailable.
            var contributors = source is null ? Array.Empty<Guid>() : await db.CoreOrganizationUsers.AsNoTracking()
                .Where(u => u.OrganizationId == run.OrganizationId && u.AgentInstallationId != null &&
                    db.WorkStageExecutions.Any(s => s.ItemExecutionId == source.Id && s.Traversal == source.Traversal &&
                        s.AgentInstallationId == u.AgentInstallationId && s.Status == WorkStageExecutionStatus.Completed))
                .OrderBy(u => u.Id).Select(u => u.Id).ToArrayAsync(ct);
            foreach (var id in new[] { source?.WorkItem?.AccountableOrganizationUserId, source?.WorkItem?.AssignedEmployeeId }
                         .OfType<Guid>().Concat(contributors).Concat(new[] { ticket.AccountableOrganizationUserId,
                             board.ManagerOrganizationUserId, sender.ReportsToOrganizationUserId }.OfType<Guid>()).Distinct())
            {
                if (id == sender.Id) continue;
                var person = await db.CoreOrganizationUsers.SingleOrDefaultAsync(u => u.OrganizationId == run.OrganizationId && u.IsActive && u.ArchivedAt == null && u.Id == id, ct);
                if (person is null || person.AgentInstallationId == worker) continue;
                var kind = person.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser;
                var subject = person.AgentInstallationId ?? person.Id;
                if (!await InputAccessAsync(board, ticket.Id, kind, subject, WorkItemActions.Read, ct) ||
                    !await InputAccessAsync(board, ticket.Id, kind, subject, WorkItemActions.Comment, ct)) continue;
                if (person.AgentInstallationId.HasValue &&
                    !await InputAccessAsync(board, ticket.Id, kind, subject, WorkItemActions.ReadComments, ct)) continue;
                owner = person;
                break;
            }
            if (owner is null) return "No authorized owner can answer on this task. Ask the board manager to review the assignment.";
            var body = $"@{owner.DisplayName}: {request.Need.Trim()}";
            var question = new WorkItemComment
            {
                Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, WorkItemId = ticket.Id,
                AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = worker, AuthorDisplayName = sender.DisplayName,
                Body = body, Kind = "discussion.request", CausationId = $"work-input:{attempt.Id:N}",
                IdempotencyKey = $"work-input:{attempt.Id:N}", CreatedAt = now
            };
            db.WorkItemComments.Add(question);
            await WorkItemDiscussion.QueueAsync(db, board.Id, question, "comment.created", ct, owner.Id);
            if (owner.EmployeeType == EmployeeType.Human)
                db.UserNotifications.Add(new UserNotification
                {
                    Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, RecipientOrganizationUserId = owner.Id,
                    OriginatingAgentOrganizationUserId = sender.Id, Severity = NotificationSeverity.Important,
                    Category = "WorkInput", Title = "A task needs your input", Body = $"{sender.DisplayName} has a question on {item.ItemIdentifier}. Reply on the ticket to continue.",
                    ActionUri = $"/organizations/{run.OrganizationId:D}/work/boards/{board.Id:D}?item={ticket.Id:D}",
                    DeduplicationKey = $"work-input:{attempt.Id:N}", CreatedAt = now
                });
            wait = wait with { Recipient = owner.Id, Question = question.Id };
            reason = $"Waiting for {owner.DisplayName}. {request.Need}";
        }

        // No lease is held. A null retry time prevents the timer from granting execution.
        attempt.Status = WorkExecutionAttemptStatus.Completed;
        attempt.CompletedAt = now;
        attempt.ResultJson = JsonSerializer.Serialize(outcome, JsonOptions);
        stage.Status = WorkStageExecutionStatus.Backoff;
        stage.LastOutcomeCode = WorkInputRequest.OutcomeCode;
        stage.LastError = null;
        stage.RetryAt = null;
        stage.LastSummary = ticket.WaitingReason = reason;
        ticket.WaitingDependencyJson = JsonSerializer.Serialize(wait, JsonOptions);
        ticket.WaitingOnOrganizationUserId = wait.Recipient;
        item.Status = WorkItemExecutionStatus.Pending;
        ticket.Revision++;
        stage.UpdatedAt = item.UpdatedAt = ticket.UpdatedAt = now;
        run.Revision++;
        InputEvent(run, stage, wait, "requested", now);
        return null;
    }

    private async Task<InputState> InspectInputAsync(WorkSprintExecution run, WorkStageExecution stage, InputWait wait, CancellationToken ct)
    {
        var ticket = stage.ItemExecution!.WorkItem!;
        var board = await db.WorkBoards.SingleAsync(b => b.Id == run.BoardId && b.OrganizationId == run.OrganizationId, ct);
        if (stage.Id != wait.Stage || stage.AgentInstallationId != wait.Worker ||
            ticket.AssignmentRevision != wait.Assignment || ticket.PlanningRevision != wait.Plan ||
            stage.Attempts.MaxBy(a => a.Attempt)?.Id != wait.Attempt)
            return new(Error: "The assignment changed. Recheck the missing input before continuing.");
        if (board.ArchivedAt.HasValue || board.Kind == WorkBoardKind.Personal || board.OwnerOrganizationUserId.HasValue ||
            ticket.BoardId != board.Id || ticket.OrganizationId != run.OrganizationId || ticket.SprintId != run.SprintId ||
            ticket.ArchivedAt.HasValue ||
            !await InputAccessAsync(board, ticket.Id, GrantSubjectKind.AgentInstallation, wait.Worker, WorkItemActions.Read, ct))
            return new(Error: "This assignment is no longer accessible on the active board.");
        if (wait.Request.SourceItemId.HasValue)
        {
            var source = run.Items.SingleOrDefault(i => i.WorkItemId == wait.Request.SourceItemId);
            if (source?.WorkItem is not { } task || task.BoardId != board.Id || task.SprintId != run.SprintId || task.ArchivedAt != null || task.OrganizationId != run.OrganizationId ||
                !await InputAccessAsync(board, task.Id, GrantSubjectKind.AgentInstallation, wait.Worker, WorkItemActions.Read, ct))
                return new(Error: "The prerequisite is no longer available to this worker.");
            if (!wait.Request.WaitForCompletion) return await InspectReplyAsync(run, board, ticket, wait, ct);
            if (source.Status is WorkItemExecutionStatus.Cancelled or WorkItemExecutionStatus.Failed ||
                task.Status is WorkTaskStatus.Cancelled or WorkTaskStatus.Failed)
                return new(Error: $"The prerequisite {source.ItemIdentifier} stopped. Review the dependency.");
            if (source.Status != WorkItemExecutionStatus.Completed || task.Status != WorkTaskStatus.Completed) return new();
            return new(new(WorkInputRequest.EvidenceKind, source.ItemIdentifier,
                JsonSerializer.Serialize(new { wait.Request.Need, task.Id, task.Identifier, task.Title, task.Revision,
                    task.PlanningRevision, task.MergeCommitSha, status = "Completed" }, JsonOptions), "application/json"));
        }

        return await InspectReplyAsync(run, board, ticket, wait, ct);
    }

    private async Task<InputState> InspectReplyAsync(WorkSprintExecution run, WorkBoard board, WorkTask ticket, InputWait wait, CancellationToken ct)
    {
        var person = await db.CoreOrganizationUsers.SingleOrDefaultAsync(u => u.Id == wait.Recipient &&
            u.OrganizationId == run.OrganizationId && u.IsActive && u.ArchivedAt == null, ct);
        var question = db.WorkItemComments.Local.FirstOrDefault(c => c.Id == wait.Question && db.Entry(c).State == EntityState.Added)
            ?? await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == wait.Question && c.OrganizationId == run.OrganizationId, ct);
        if (person is null || question is not { Revision: 1, DeletedAt: null, Kind: "discussion.request" } ||
            question.WorkItemId != ticket.Id || question.AuthorSubjectId != wait.Worker ||
            !await InputAccessAsync(board, ticket.Id, GrantSubjectKind.AgentInstallation, wait.Worker, WorkItemActions.ReadComments, ct))
            return new(Error: "The question, recipient or access changed. Review the request.");
        var key = $"{question.Id:D}:{question.Revision}";
        var kind = person.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser;
        var subject = person.AgentInstallationId ?? person.Id;
        if (!await InputAccessAsync(board, ticket.Id, kind, subject, WorkItemActions.Comment, ct) ||
            !await InputAccessAsync(board, ticket.Id, kind, subject, WorkItemActions.Read, ct))
            return new(Error: "The selected recipient can no longer participate on this ticket.");
        var response = await db.WorkItemComments.AsNoTracking().Where(c => c.OrganizationId == run.OrganizationId &&
            c.WorkItemId == ticket.Id && c.Kind == "discussion.reply" && c.CausationId == key && c.DeletedAt == null &&
            c.AuthorKind == kind && c.AuthorSubjectId == subject && c.CreatedAt >= question.CreatedAt)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync(ct);
        if (response is null) return new();
        return new(new(WorkInputRequest.EvidenceKind, "Reply on this ticket", JsonSerializer.Serialize(new
            { wait.Request.Need, response.Id, response.Revision, response.Body }, JsonOptions), "application/json"));
    }

    private async Task ReconcileInputsAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy, DateTimeOffset now, CancellationToken ct, Guid onlyItem)
    {
        foreach (var item in run.Items.Where(i => i.Id == onlyItem && i.Status == WorkItemExecutionStatus.Pending && i.WorkItem!.WaitingDependencyJson != null))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage.Status != WorkStageExecutionStatus.Backoff || stage.LastOutcomeCode != WorkInputRequest.OutcomeCode ||
                ReadInput(item.WorkItem!) is not { } wait) continue;
            var state = await InspectInputAsync(run, stage, wait, ct);
            if (state.Error is { } error) { StopInput(run, stage, wait, error, now); continue; }
            if (state.Evidence is null)
            {
                var timeout = policy.Stages.Single(s => s.Key == PolicyKey(stage)).TimeoutSeconds;
                if (stage.UpdatedAt.AddSeconds(timeout) <= now)
                    await NotifyOwnerAsync(run, stage, "overdue", now, ct);
                continue;
            }
            stage.Status = WorkStageExecutionStatus.Pending;
            stage.LastSummary = item.WorkItem!.WaitingReason = "Input received. Ready to continue.";
            stage.UpdatedAt = item.UpdatedAt = item.WorkItem.UpdatedAt = now;
            item.WorkItem.Revision++;
            run.Revision++;
            InputEvent(run, stage, wait, "available", now);
        }
    }

    private void StopInput(WorkSprintExecution run, WorkStageExecution stage, InputWait wait, string error, DateTimeOffset now)
    {
        ClearInput(stage.ItemExecution!.WorkItem!);
        stage.ItemExecution.WorkItem!.Revision++;
        stage.ItemExecution.WorkItem.UpdatedAt = now;
        stage.LastOutcomeCode = "blocked";
        Block(stage, error, now);
        run.Revision++;
        InputEvent(run, stage, wait, "stopped", now);
    }

    private void InputEvent(WorkSprintExecution run, WorkStageExecution stage, InputWait wait, string status, DateTimeOffset now)
    {
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        var kind = "work.input." + status;
        var detail = new { wait.Request.SourceItemId, wait.Question, wait.Recipient, wait.Attempt };
        AddEvent(run, item.Id, stage.Id, wait.Attempt, kind, detail);
        var board = db.WorkBoards.Local.Single(b => b.Id == run.BoardId);
        if (board.WorkstreamId is not { } projectId) return;
        var hint = new Wire.GenericResourceEvent(Guid.NewGuid(), now,
            new(run.OrganizationId, projectId, board.TeamId, run.BoardId, ticket.Id, null, null, run.Id, null, null),
            "WorkItem", ticket.Id, ticket.Revision, ticket.TypeKey, kind, JsonSerializer.SerializeToElement(detail, JsonOptions));
        db.AgentPlatformEventOutbox.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, EventType = Wire.WorkstreamEventNames.WorkItemChangedV1,
            IdempotencyKey = $"{kind}:{wait.Attempt:N}", DataJson = JsonSerializer.Serialize(hint, JsonOptions),
            OccurredAt = now, NextAttemptAt = now
        });
    }
}
