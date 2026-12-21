using System.Text.Json;
using CSweet.Application.Security;
using CSweet.Application.Setup;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Core;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed class WorkItemCollaborationService(
    CSweetDbContext db,
    IScopedActionAuthorizationService authorization,
    IAuditEventWriter audit) : IWorkItemCollaborationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkItemCollaborationResponse?> GetAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid applicationUserId,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == boardId && x.OrganizationId == organizationId, cancellationToken);
        if (board is null) return null;
        // Personal boards authorize with the personal-todo family; team boards use item read.
        await RequireAsync(
            organizationId, boardId, member, ReadActionFor(board), cancellationToken);
        if (!await db.CoreWorkTasks.AnyAsync(x =>
                x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
                cancellationToken))
            return null;
        var permissions = await ResolveCommentPermissionsAsync(
            organizationId, boardId, member.Id, cancellationToken);
        // Archived boards stay readable but accept no new discussion.
        var canComment = permissions.CanComment && board.ArchivedAt is null;
        var canReadInstructions = (await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.OrganizationUser,
            member.Id, WorkItemActions.ReadComments, GrantScopeKind.WorkItem, itemId, cancellationToken)).Allowed ||
            (await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.OrganizationUser, member.Id,
                WorkItemActions.ReadComments, GrantScopeKind.Board, boardId, cancellationToken)).Allowed ||
            board.TeamId is { } team && (await authorization.AuthorizeAsync(organizationId, GrantSubjectKind.OrganizationUser,
                member.Id, WorkItemActions.ReadComments, GrantScopeKind.Team, team, cancellationToken)).Allowed;
        var comments = await db.WorkItemComments.AsNoTracking()
            .Where(x => x.WorkItemId == itemId && x.DeletedAt == null &&
                (x.Kind != WorkInstructionPublicationService.CommentKind || canReadInstructions))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        var authorNames = await WorkItemCommentAuthors.ResolveAsync(
            db, organizationId, comments, cancellationToken);
        var explanations = await AgentTicketFeedback.LegacyExplanationsAsync(
            db, organizationId, itemId, comments, cancellationToken);
        var reviewFailures = await ReadReviewFailuresAsync(organizationId, itemId, comments, cancellationToken);
        var commentResponses = comments
            .Select(x => ToComment(x, member.Id, permissions) with
            {
                Body = explanations.GetValueOrDefault(x.Id, TicketFailureLanguage.Display(x)),
                ReviewFailureSummary = reviewFailures.GetValueOrDefault(x.Id),
                AuthorDisplayName = WorkItemCommentAuthors.DisplayName(x, authorNames)
            })
            .ToList();
        var activity = await db.WorkItemActivities.AsNoTracking()
            .Where(x => x.WorkItemId == itemId)
            .OrderByDescending(x => x.OccurredAt)
            .Take(200)
            .Select(x => new WorkItemActivityResponse(
                x.Id, x.BoardId, x.WorkItemId, x.EventType, x.Action,
                x.ActorKind.ToString(), x.ActorSubjectId, x.ActorDisplayName,
                x.DataJson, x.OccurredAt))
            .ToListAsync(cancellationToken);
        return new WorkItemCollaborationResponse(
            commentResponses, activity, canComment, member.Id);
    }

    // The original report is still available to the reviewer and manager. Only a
    // matching structured processing failure can stand in for it in the discussion.
    private async Task<Dictionary<Guid, string>> ReadReviewFailuresAsync(Guid organizationId, Guid itemId,
        IReadOnlyList<WorkItemComment> comments, CancellationToken token)
    {
        var candidates = new Dictionary<Guid, WorkItemComment>();
        foreach (var comment in comments)
        {
            if (comment.OrganizationId == organizationId && comment.Kind == "agent.failure" &&
                comment.AuthorKind == GrantSubjectKind.AgentInstallation && comment.EditedAt is null &&
                comment.IdempotencyKey.Split(':') is ["ticket-failure", "outcome", var id, var ticket] &&
                ticket == itemId.ToString("N") && Guid.TryParseExact(id, "N", out var attemptId))
                candidates[attemptId] = comment;
        }
        var summaries = new Dictionary<Guid, string>();
        if (candidates.Count == 0) return summaries;
        var ids = candidates.Keys.ToArray();
        var attempts = await db.WorkExecutionAttempts.AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.StageExecution!.ItemExecution!.WorkItemId == itemId &&
                a.AgentWorkItem!.OrganizationId == organizationId.ToString() && a.ResultJson != null)
            .Select(a => new { a.Id, a.ResultJson, a.AgentWorkItem!.AgentInstallationId }).ToListAsync(token);
        foreach (var attempt in attempts)
        {
            var comment = candidates[attempt.Id];
            if (comment.AuthorSubjectId != attempt.AgentInstallationId) continue;
            try
            {
                var result = JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.WorkExecutionOutcomeV1>(attempt.ResultJson!, JsonOptions);
                if (result is { Disposition: "Blocked", Output: { ValueKind: JsonValueKind.Object } output } &&
                    result.AttemptId == attempt.Id && output.TryGetProperty("reviewProcessingError", out var reason) &&
                    reason.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reason.GetString()))
                    summaries[comment.Id] = "C-Sweet couldn’t process the review. No decision was recorded. A manager needs to decide how to proceed.";
            }
            catch (JsonException) { /* Keep the original report for unreadable historical results. */ }
        }
        return summaries;
    }

    public async Task<WorkItemCommentResponse?> AddCommentAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid applicationUserId,
        AddWorkItemCommentRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, boardId, member, WorkItemActions.Comment, cancellationToken);
        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
            cancellationToken);
        if (item is null) return null;
        var body = request.Body?.Trim();
        ValidateMutation(body, request.IdempotencyKey, "Comment body");
        if (request.ReplyToCommentId.HasValue != request.ReplyToCommentRevision.HasValue || request.ReplyToCommentRevision is < 1)
            throw new ArgumentException("A reply requires the exact question and its positive revision.");
        var correlation = request.ReplyToCommentId is { } replyId ? $"{replyId:D}:{request.ReplyToCommentRevision}" : null;
        var existing = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(x =>
            x.WorkItemId == itemId &&
            x.AuthorKind == GrantSubjectKind.OrganizationUser &&
            x.AuthorSubjectId == member.Id &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            if (existing.CausationId != correlation)
                throw new InvalidOperationException("This comment key was already used for a different reply.");
            return await ToCommentResponseAsync(
                existing, organizationId, boardId, member.Id, cancellationToken);
        }
        if (request.ReplyToCommentId is { } questionId)
        {
            if (await db.WorkBoards.AnyAsync(x => x.Id == boardId && x.ArchivedAt != null, cancellationToken))
                throw new InvalidOperationException("Archived boards do not accept question replies.");
            var question = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == questionId &&
                x.OrganizationId == organizationId && x.WorkItemId == itemId && x.DeletedAt == null, cancellationToken);
            if (question is null || question.Kind != "discussion.request" || question.AuthorKind != GrantSubjectKind.AgentInstallation)
                throw new InvalidOperationException("The agent question is no longer available on this ticket.");
            RequireExpectedRevision(question.Revision, request.ReplyToCommentRevision!.Value, "question");
        }

        var now = DateTimeOffset.UtcNow;
        var comment = new WorkItemComment
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkItemId = itemId,
            AuthorKind = GrantSubjectKind.OrganizationUser,
            AuthorSubjectId = member.Id,
            AuthorDisplayName = member.DisplayName,
            Body = body!,
            Kind = correlation is null ? null : "discussion.reply",
            CausationId = correlation,
            IdempotencyKey = request.IdempotencyKey.Trim(),
            CreatedAt = now
        };
        db.WorkItemComments.Add(comment);
        await WorkItemDiscussion.QueueAsync(db, boardId, comment, "comment.created", cancellationToken);
        AddActivity(
            organizationId, boardId, itemId, member, WorkItemActions.Comment,
            "comment.created", decision, new { commentId = comment.Id }, now);
        await QueueRealtimeAsync(
            organizationId, boardId, itemId, "comment.created", item.Revision,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (comment.Kind == "discussion.reply") WorkItemDiscussion.SignalOrchestration();
        await WriteAuditAsync(
            organizationId, boardId, itemId, member, WorkItemActions.Comment,
            decision, new { commentId = comment.Id }, cancellationToken);
        return await ToCommentResponseAsync(
            comment, organizationId, boardId, member.Id, cancellationToken);
    }

    public async Task<WorkItemCommentResponse?> UpdateCommentAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid commentId,
        Guid applicationUserId,
        UpdateWorkItemCommentRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, boardId, member, WorkItemActions.UpdateComment, cancellationToken);
        if (!await db.CoreWorkTasks.AnyAsync(x =>
                x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
                cancellationToken))
            return null;
        var body = request.Body?.Trim();
        ValidateMutation(body, request.IdempotencyKey, "Comment body");
        var comment = await db.WorkItemComments.SingleOrDefaultAsync(x =>
            x.Id == commentId && x.WorkItemId == itemId, cancellationToken);
        if (comment is null) return null;
        RequireCommentAuthor(comment, member);
        var replay = await db.WorkItemActivities.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ActorKind == GrantSubjectKind.OrganizationUser &&
            x.ActorSubjectId == member.Id &&
            x.Action == WorkItemActions.UpdateComment &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (replay is not null && replay.WorkItemId != itemId)
            throw new InvalidOperationException(
                "The idempotency key was already used for a different work item comment update.");
        if (replay is not null)
            return await ToCommentResponseAsync(
                comment, organizationId, boardId, member.Id, cancellationToken);
        if (comment.DeletedAt is not null)
            throw new InvalidOperationException("A deleted comment cannot be edited.");
        RequireExpectedRevision(comment.Revision, request.ExpectedRevision, "comment");

        await using var instructionTransaction = comment.Kind == WorkInstructionPublicationService.CommentKind
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var now = DateTimeOffset.UtcNow;
        comment.Body = body!;
        comment.EditedAt = now;
        comment.Revision++;
        AddActivity(
            organizationId, boardId, itemId, member, WorkItemActions.UpdateComment,
            "comment.updated", decision,
            new { commentId = comment.Id, comment.Revision }, now,
            request.IdempotencyKey.Trim());
        await QueueRealtimeAsync(
            organizationId, boardId, itemId, "comment.updated", comment.Revision,
            cancellationToken);
        await WorkItemDiscussion.QueueAsync(db, boardId, comment, "comment.updated", cancellationToken);
        if (instructionTransaction is not null)
            QueueInstructionMutationAudit(organizationId, boardId, itemId, member, decision, comment, "updated");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (instructionTransaction is not null)
            {
                await WorkInstructionMemorySource.CaptureAsync(db, comment.Id, cancellationToken);
                await instructionTransaction.CommitAsync(cancellationToken);
            }
        }
        catch { if (instructionTransaction is not null) db.ChangeTracker.Clear(); throw; }
        if (instructionTransaction is null)
            await WriteAuditAsync(organizationId, boardId, itemId, member, WorkItemActions.UpdateComment,
                decision, new { commentId = comment.Id }, cancellationToken);
        return await ToCommentResponseAsync(
            comment, organizationId, boardId, member.Id, cancellationToken);
    }

    public async Task<WorkItemCommentResponse?> DeleteCommentAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        Guid commentId,
        Guid applicationUserId,
        DeleteWorkItemCommentRequest request,
        CancellationToken cancellationToken = default)
    {
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var decision = await RequireAsync(
            organizationId, boardId, member, WorkItemActions.DeleteComment, cancellationToken);
        ValidateMutation("delete-comment", request.IdempotencyKey, "Delete comment");
        if (!await db.CoreWorkTasks.AnyAsync(x =>
                x.Id == itemId && x.OrganizationId == organizationId && x.BoardId == boardId,
                cancellationToken))
            return null;
        var comment = await db.WorkItemComments.SingleOrDefaultAsync(x =>
            x.Id == commentId && x.WorkItemId == itemId, cancellationToken);
        if (comment is null) return null;
        RequireCommentAuthor(comment, member);
        var replay = await db.WorkItemActivities.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ActorKind == GrantSubjectKind.OrganizationUser &&
            x.ActorSubjectId == member.Id &&
            x.Action == WorkItemActions.DeleteComment &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (replay is not null && replay.WorkItemId != itemId)
            throw new InvalidOperationException(
                "The idempotency key was already used for a different work item comment deletion.");
        if (replay is not null)
            return await ToCommentResponseAsync(
                comment, organizationId, boardId, member.Id, cancellationToken);
        if (comment.DeletedAt is not null)
            throw new InvalidOperationException("The comment is already deleted.");
        RequireExpectedRevision(comment.Revision, request.ExpectedRevision, "comment");

        var now = DateTimeOffset.UtcNow;
        comment.DeletedAt = now;
        comment.Revision++;
        AddActivity(
            organizationId, boardId, itemId, member, WorkItemActions.DeleteComment,
            "comment.deleted", decision,
            new { commentId = comment.Id, comment.Revision }, now,
            request.IdempotencyKey.Trim());
        await QueueRealtimeAsync(
            organizationId, boardId, itemId, "comment.deleted", comment.Revision,
            cancellationToken);
        await WorkItemDiscussion.QueueAsync(db, boardId, comment, "comment.deleted", cancellationToken);
        if (comment.Kind == WorkInstructionPublicationService.CommentKind)
            QueueInstructionMutationAudit(organizationId, boardId, itemId, member, decision, comment, "withdrawn");
        await db.SaveChangesAsync(cancellationToken);
        if (comment.Kind != WorkInstructionPublicationService.CommentKind)
            await WriteAuditAsync(organizationId, boardId, itemId, member, WorkItemActions.DeleteComment,
                decision, new { commentId = comment.Id }, cancellationToken);
        return await ToCommentResponseAsync(
            comment, organizationId, boardId, member.Id, cancellationToken);
    }

    public async Task<WorkBoardItemResponse?> TransferAsync(
        Guid organizationId,
        Guid sourceBoardId,
        Guid itemId,
        Guid applicationUserId,
        TransferWorkItemRequest request,
        CancellationToken cancellationToken = default)
    {
        if (sourceBoardId == request.TargetBoardId)
            throw new ArgumentException("Use a column move when the source and target board are the same.");
        var member = await ResolveMemberAsync(organizationId, applicationUserId, cancellationToken);
        var sourceDecision = await RequireAsync(
            organizationId, sourceBoardId, member, WorkItemActions.Transfer, cancellationToken);
        ValidateMutation("transfer", request.IdempotencyKey, "Transfer");
        var replay = await db.WorkItemActivities.AsNoTracking().SingleOrDefaultAsync(x =>
            x.ActorKind == GrantSubjectKind.OrganizationUser &&
            x.ActorSubjectId == member.Id &&
            x.Action == WorkItemActions.Transfer &&
            x.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (replay is not null && replay.WorkItemId != itemId)
            throw new InvalidOperationException(
                "The idempotency key was already used for a different work item transfer.");
        var item = await db.CoreWorkTasks.SingleOrDefaultAsync(x =>
            x.Id == itemId && x.OrganizationId == organizationId, cancellationToken);
        if (replay is not null)
            return item is null ? null : ToItem(item);
        if (item is null || item.BoardId != sourceBoardId) return null;
        if (item.Revision != request.ExpectedRevision)
            throw new DbUpdateConcurrencyException(
                $"Expected work item revision {request.ExpectedRevision}, current revision is {item.Revision}.");
        if (item.ParentWorkTaskId.HasValue ||
            await db.CoreWorkTasks.AnyAsync(x => x.ParentWorkTaskId == item.Id, cancellationToken))
            throw new InvalidOperationException(
                "A hierarchical work item must be detached or transferred with its hierarchy.");

        var targetBoard = await db.WorkBoards
            .Include(x => x.Columns)
            .SingleOrDefaultAsync(x =>
                x.Id == request.TargetBoardId &&
                x.OrganizationId == organizationId &&
                x.ArchivedAt == null, cancellationToken)
            ?? throw new KeyNotFoundException("Target board was not found.");
        var targetCreateAction = targetBoard.Kind == WorkBoardKind.Personal
            ? PersonalTodoActions.Add : WorkItemActions.Create;
        var targetReadAction = targetBoard.Kind == WorkBoardKind.Personal
            ? PersonalTodoActions.Read : WorkBoardActions.Read;
        var targetDecision = await RequireAsync(
            organizationId, request.TargetBoardId, member, targetCreateAction, cancellationToken);
        _ = await RequireAsync(
            organizationId, request.TargetBoardId, member, targetReadAction, cancellationToken);
        var targetColumn = request.TargetColumnId.HasValue
            ? targetBoard.Columns.SingleOrDefault(x => x.Id == request.TargetColumnId.Value)
            : targetBoard.Columns.OrderBy(x => x.Position)
                .FirstOrDefault(x => x.Category == WorkBoardColumnCategory.ToDo);
        if (targetColumn is null)
            throw new ArgumentException("The target column does not belong to the target board.");
        if (targetColumn.Category == WorkBoardColumnCategory.Done)
            await WorkDeliveryTaskAuthorization.PreventManualCompletionAsync(db, item, cancellationToken);
        await EnforceWipAsync(targetColumn, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var previousColumnId = item.BoardColumnId;
        var previousSprintId = item.SprintId;
        item.BoardId = targetBoard.Id;
        item.BoardColumnId = targetColumn.Id;
        item.SprintId = null;
        item.ClaimEventId = null;
        item.ClaimExpiresAt = null;
        item.BoardRank = (await db.CoreWorkTasks
            .Where(x => x.BoardColumnId == targetColumn.Id)
            .MaxAsync(x => (long?)x.BoardRank, cancellationToken) ?? 0) + 1024;
        item.Status = StatusFor(targetColumn.Category);
        item.IdentifierSequence = targetBoard.NextItemSequence;
        item.Identifier = $"{targetBoard.Key}-{targetBoard.NextItemSequence}";
        targetBoard.NextItemSequence++;
        item.Revision++;
        item.UpdatedAt = now;
        AddActivity(
            organizationId, targetBoard.Id, item.Id, member, WorkItemActions.Transfer,
            "item.transferred", targetDecision,
            new
            {
                sourceBoardId,
                sourceColumnId = previousColumnId,
                sourceSprintId = previousSprintId,
                targetBoardId = targetBoard.Id,
                targetColumnId = targetColumn.Id,
                sourceGrantId = sourceDecision.GrantId
            },
            now,
            request.IdempotencyKey.Trim());
        await QueueRealtimeAsync(
            organizationId, sourceBoardId, item.Id, "item.transferred.out", item.Revision,
            cancellationToken, targetBoard.Id);
        await QueueRealtimeAsync(
            organizationId, targetBoard.Id, item.Id, "item.transferred.in", item.Revision,
            cancellationToken, sourceBoardId);
        await WorkSprintMetricsRecorder.RecordAsync(
            db, previousSprintId, "item.transferred.out",
            now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(
            organizationId, targetBoard.Id, item.Id, member, WorkItemActions.Transfer,
            targetDecision,
            new { sourceBoardId, targetBoardId = targetBoard.Id, targetColumnId = targetColumn.Id },
            cancellationToken);
        return ToItem(item);
    }

    private async Task<OrganizationUser> ResolveMemberAsync(
        Guid organizationId,
        Guid applicationUserId,
        CancellationToken cancellationToken)
    {
        var member = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId &&
            x.ApplicationUserId == applicationUserId &&
            x.EmployeeType == EmployeeType.Human &&
            x.IsActive, cancellationToken)
            ?? throw new UnauthorizedAccessException("The current user is not an active organization member.");
        await WorkBoardProvisioning.EnsureLegacyGrantsAsync(
            db, organizationId, member, cancellationToken);
        return member;
    }

    private async Task<ScopedAuthorizationDecision> RequireAsync(
        Guid organizationId,
        Guid boardId,
        OrganizationUser member,
        string action,
        CancellationToken cancellationToken)
    {
        var decision = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.OrganizationUser, member.Id,
            action, GrantScopeKind.Board, boardId, cancellationToken);
        if (!decision.Allowed)
            throw new UnauthorizedAccessException(
                $"The current user does not have '{action}' on this board.");
        return decision;
    }

    private void AddActivity(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        OrganizationUser member,
        string action,
        string eventType,
        ScopedAuthorizationDecision decision,
        object data,
        DateTimeOffset occurredAt,
        string? idempotencyKey = null) =>
        db.WorkItemActivities.Add(new WorkItemActivity
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            BoardId = boardId,
            WorkItemId = itemId,
            EventType = eventType,
            Action = action,
            ActorKind = GrantSubjectKind.OrganizationUser,
            ActorSubjectId = member.Id,
            ActorDisplayName = member.DisplayName,
            AuthorizingGrantId = decision.GrantId,
            AuthorizingGrantRevision = decision.GrantRevision,
            IdempotencyKey = idempotencyKey,
            DataJson = JsonSerializer.Serialize(data, JsonOptions),
            OccurredAt = occurredAt
        });

    private Task QueueRealtimeAsync(Guid organizationId, Guid boardId, Guid itemId, string changeType, long revision,
        CancellationToken cancellationToken, Guid? relatedBoardId = null) =>
        QueueRealtimeAsync(db, organizationId, boardId, itemId, changeType, revision, cancellationToken, relatedBoardId);

    internal static async Task QueueRealtimeAsync(
        CSweetDbContext db,
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        string changeType,
        long revision,
        CancellationToken cancellationToken,
        Guid? relatedBoardId = null)
    {
        var recipients = await ResolveRecipientsAsync(db,
            organizationId, boardId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        db.ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            RecipientOrganizationUserIdsJson = JsonSerializer.Serialize(recipients, JsonOptions),
            EventType = AppRealtimeEvents.WorkBoardChanged,
            Subject = $"organizations/{organizationId:D}/work/boards/{boardId:D}",
            DataJson = JsonSerializer.Serialize(new
            {
                boardId,
                itemId,
                changeType,
                revision,
                relatedBoardId
            }, JsonOptions),
            Status = ApplicationRealtimeOutboxStatus.Pending,
            NextAttemptAt = now,
            OccurredAt = now
        });
    }

    private static async Task<IReadOnlyList<Guid>> ResolveRecipientsAsync(
        CSweetDbContext db,
        Guid organizationId,
        Guid boardId,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId &&
            x.SubjectKind == GrantSubjectKind.OrganizationUser &&
            x.RevokedAt == null &&
            (!x.ExpiresAt.HasValue || x.ExpiresAt > now) &&
            (x.ScopeKind == GrantScopeKind.Organization ||
             (x.ScopeKind == GrantScopeKind.Board && x.ScopeId == boardId)) &&
            (x.Action == WorkBoardActions.Read || x.Action == WorkItemActions.Read))
            .Select(x => new { x.SubjectId, x.Action })
            .ToListAsync(cancellationToken);
        var boardReaders = grants.Where(x => x.Action == WorkBoardActions.Read)
            .Select(x => x.SubjectId).ToHashSet();
        var itemReaders = grants.Where(x => x.Action == WorkItemActions.Read)
            .Select(x => x.SubjectId).ToHashSet();
        boardReaders.IntersectWith(itemReaders);
        return await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                boardReaders.Contains(x.Id) &&
                x.OrganizationId == organizationId &&
                x.EmployeeType == EmployeeType.Human &&
                x.IsActive)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task EnforceWipAsync(
        WorkBoardColumn column,
        CancellationToken cancellationToken)
    {
        if (column.WipPolicy != WorkBoardWipPolicy.HardLimit || !column.WipLimit.HasValue)
            return;
        if (await db.CoreWorkTasks.CountAsync(
                x => x.BoardColumnId == column.Id, cancellationToken) >= column.WipLimit.Value)
            throw new InvalidOperationException(
                $"Column '{column.Name}' has reached its WIP limit of {column.WipLimit.Value}.");
    }

    private Task WriteAuditAsync(
        Guid organizationId,
        Guid boardId,
        Guid itemId,
        OrganizationUser member,
        string action,
        ScopedAuthorizationDecision decision,
        object data,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(new AuditEventWriteRequest(
            action,
            "WorkManagement",
            "Inbound",
            "Completed",
            organizationId,
            "WorkItem",
            itemId,
            $"Completed {action}.",
            JsonSerializer.Serialize(new
            {
                boardId,
                grantId = decision.GrantId,
                grantRevision = decision.GrantRevision,
                data
            }, JsonOptions),
            Actor: new AuditActor(
                "Human", true, member.ApplicationUserId, member.Id, member.DisplayName)),
            cancellationToken);

    private void QueueInstructionMutationAudit(Guid organization, Guid board, Guid item, OrganizationUser actor,
        ScopedAuthorizationDecision grant, WorkItemComment comment, string change) =>
        db.QueueAudit(new AuditEventWriteRequest("work.instruction.changed.v1", "WorkManagement", OrganizationId: organization,
            EntityType: "WorkItem", EntityId: item, Summary: "A human changed a published work instruction.",
            MetadataJson: JsonSerializer.Serialize(new { boardId = board, itemId = item, commentId = comment.Id,
                comment.Revision, change, grantId = grant.GrantId, grantRevision = grant.GrantRevision }, JsonOptions),
            Actor: new AuditActor("Human", ApplicationUserId: actor.ApplicationUserId, OrganizationUserId: actor.Id),
            UseAmbientOrganization: false));

    private static void ValidateMutation(
        string? value,
        string? idempotencyKey,
        string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label} is required.");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 160)
            throw new ArgumentException("A non-empty idempotency key of at most 160 characters is required.");
    }

    private async Task<WorkItemCommentResponse> ToCommentResponseAsync(
        WorkItemComment comment,
        Guid organizationId,
        Guid boardId,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var permissions = await ResolveCommentPermissionsAsync(
            organizationId, boardId, memberId, cancellationToken);
        return ToComment(comment, memberId, permissions);
    }

    /// <summary>
    /// Resolves the caller's board-scoped comment authority once per response, so a collaboration
    /// payload costs three grant reads rather than one per comment.
    /// </summary>
    private async Task<CommentPermissions> ResolveCommentPermissionsAsync(
        Guid organizationId,
        Guid boardId,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        var comment = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.OrganizationUser, memberId,
            WorkItemActions.Comment, GrantScopeKind.Board, boardId, cancellationToken);
        var update = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.OrganizationUser, memberId,
            WorkItemActions.UpdateComment, GrantScopeKind.Board, boardId, cancellationToken);
        var delete = await authorization.AuthorizeAsync(
            organizationId, GrantSubjectKind.OrganizationUser, memberId,
            WorkItemActions.DeleteComment, GrantScopeKind.Board, boardId, cancellationToken);
        return new CommentPermissions(comment.Allowed, update.Allowed, delete.Allowed);
    }

    private static string ReadActionFor(WorkBoard board) =>
        board.Kind == WorkBoardKind.Personal ? PersonalTodoActions.Read : WorkItemActions.Read;

    private static bool IsAuthor(WorkItemComment comment, Guid memberId) =>
        comment.AuthorKind == GrantSubjectKind.OrganizationUser &&
        comment.AuthorSubjectId == memberId;

    private static void RequireCommentAuthor(WorkItemComment comment, OrganizationUser member)
    {
        if (!IsAuthor(comment, member.Id))
            throw new UnauthorizedAccessException(
                "Only the comment author can change this comment.");
    }

    private static void RequireExpectedRevision(long current, long expected, string label)
    {
        if (current != expected)
            throw new DbUpdateConcurrencyException(
                $"Expected {label} revision {expected}, current revision is {current}.");
    }

    private static WorkItemCommentResponse ToComment(
        WorkItemComment comment,
        Guid memberId,
        CommentPermissions permissions) => new(
        comment.Id, comment.WorkItemId, comment.AuthorKind.ToString(),
        comment.AuthorSubjectId, comment.AuthorDisplayName, comment.Body,
        comment.Revision, comment.CreatedAt, comment.EditedAt,
        permissions.CanUpdate && IsAuthor(comment, memberId),
        permissions.CanDelete && IsAuthor(comment, memberId))
        { Kind = comment.Kind, CausationId = comment.CausationId };

    private sealed record CommentPermissions(bool CanComment, bool CanUpdate, bool CanDelete);

    private static WorkBoardItemResponse ToItem(WorkTask item) => new(
        item.Id, item.BoardId!.Value, item.BoardColumnId!.Value,
        item.ParentWorkTaskId, item.SprintId, item.Kind.ToString(), item.Title, item.Description,
        item.Status.ToString(), item.Priority.ToString(),
        item.EstimatePoints, item.BoardRank, item.Revision,
        item.DueDate, item.CreatedAt, item.UpdatedAt);

    private static WorkTaskStatus StatusFor(WorkBoardColumnCategory category) => category switch
    {
        WorkBoardColumnCategory.ToDo => WorkTaskStatus.Ready,
        WorkBoardColumnCategory.InProgress => WorkTaskStatus.Running,
        WorkBoardColumnCategory.Blocked => WorkTaskStatus.Blocked,
        WorkBoardColumnCategory.Done => WorkTaskStatus.Completed,
        WorkBoardColumnCategory.Cancelled => WorkTaskStatus.Cancelled,
        _ => WorkTaskStatus.Ready
    };
}
