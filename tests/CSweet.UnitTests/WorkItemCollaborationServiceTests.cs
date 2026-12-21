using CSweet.Application.Security;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class WorkItemCollaborationServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Wording_only_changes_an_unedited_platform_comment_in_the_discussion(bool edited)
    {
        await using var db = CreateDb();
        var owner = SeedOwner(db);
        var board = Board(owner.OrganizationId, "Delivery");
        var item = Item(owner.OrganizationId, board);
        const string suffix = " The ticket is blocked. Automatic retries have stopped.";
        var comment = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = Guid.NewGuid(), Kind = "agent.failure",
            IdempotencyKey = $"ticket-failure:one:{item.Id:N}", Body = TicketFailureLanguage.Fallback + suffix,
            EditedAt = edited ? DateTimeOffset.UtcNow : null,
            FailureExplanation = "I couldn't read the ticket because the service was unavailable." + suffix };
        db.AddRange(board, item, comment);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = CreateService(db, new TestAuditEventWriter());
        var thread = await service.GetAsync(owner.OrganizationId, board.Id, item.Id, owner.ApplicationUserId);
        Assert.Equal(edited ? comment.Body : comment.FailureExplanation, Assert.Single(thread!.Comments).Body);
        Assert.Equal(comment.Body, Assert.Single(db.WorkItemComments).Body);
    }

    [Theory]
    [InlineData("Blocked", true, true)]
    [InlineData("Completed", true, false)]
    [InlineData("Blocked", false, false)]
    public async Task Review_failure_summary_requires_an_exact_blocked_processing_result(
        string disposition, bool processingError, bool explain)
    {
        await using var db = CreateDb();
        var owner = SeedOwner(db);
        var board = Board(owner.OrganizationId, "Delivery");
        var item = Item(owner.OrganizationId, board);
        var work = new AgentWorkItem { Id = Guid.NewGuid(), AgentInstallationId = Guid.NewGuid(), OrganizationId = owner.OrganizationId.ToString() };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = new() { Id = Guid.NewGuid(), WorkItemId = item.Id } };
        const string detail = "Invalid response at offset 0. No review decision was accepted.";
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecution = stage, AgentWorkItem = work };
        attempt.ResultJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            attemptId = attempt.Id, stageExecutionId = stage.Id, disposition, outcomeCode = "blocked", summary = detail,
            output = new { reviewProcessingError = processingError ? detail : null }, evidence = Array.Empty<string>(), diagnostics = new[] { detail }
        });
        var comment = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = work.AgentInstallationId, Kind = "agent.failure",
            IdempotencyKey = $"ticket-failure:outcome:{attempt.Id:N}:{item.Id:N}", Body = detail };
        db.AddRange(board, item, attempt, comment);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = CreateService(db, new TestAuditEventWriter());
        var thread = await service.GetAsync(owner.OrganizationId, board.Id, item.Id, owner.ApplicationUserId);
        var shown = Assert.Single(thread!.Comments);
        Assert.Equal(detail, shown.Body);
        if (explain) Assert.Contains("No decision was recorded", shown.ReviewFailureSummary);
        else Assert.Null(shown.ReviewFailureSummary);
    }

    [Theory]
    [InlineData("same-ticket")]
    [InlineData("other-ticket")]
    [InlineData("other-installation")]
    [InlineData("edited")]
    public async Task Legacy_failure_is_explained_only_for_its_own_unedited_ticket_without_rewriting_history(string scenario)
    {
        await using var db = CreateDb();
        var owner = SeedOwner(db);
        var board = Board(owner.OrganizationId, "Delivery");
        var item = Item(owner.OrganizationId, board);
        var installation = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var work = new AgentWorkItem { Id = Guid.NewGuid(), AgentInstallationId = installation, OrganizationId = owner.OrganizationId.ToString() };
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = installation,
            LogExcerpt = """{"log":"private.Out of memory."}""" };
        runtime.TransitionTo(AgentRuntimeStatus.Failed, now, "The isolated guest workload exited (process-exited, exit 134).");
        var claim = new AgentWorkAttempt { Id = Guid.NewGuid(), RuntimeInstance = runtime, AgentWorkItem = work,
            Attempt = 1, Error = "lease_expired" };
        var execution = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = scenario == "other-ticket" ? Guid.NewGuid() : item.Id };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecution = execution };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecution = stage, AgentWorkItem = work, Attempt = 2 };
        var old = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = scenario == "other-installation" ? Guid.NewGuid() : installation,
            EditedAt = scenario == "edited" ? now : null, Kind = "agent.failure",
            IdempotencyKey = $"ticket-failure:{work.Id:N}:1:{item.Id:N}",
            Body = "This execution attempt expired because C-Sweet stopped receiving its work heartbeat. I’ll retry from the saved work." };
        db.AddRange(board, item, claim, attempt, old);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = CreateService(db, new TestAuditEventWriter());
        var thread = await service.GetAsync(owner.OrganizationId, board.Id, item.Id, owner.ApplicationUserId);
        var actual = Assert.Single(thread!.Comments).Body;
        if (scenario == "same-ticket")
        {
            Assert.StartsWith("Attempt 2 stopped.", actual);
            Assert.Contains("reported that it ran out of memory", actual);
            Assert.DoesNotContain("heartbeat", actual);
            Assert.DoesNotContain("private", actual);
        }
        else Assert.Equal(old.Body, actual);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(old.Body, Assert.Single(db.WorkItemComments).Body);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("changed")]
    [InlineData("deleted")]
    [InlineData("foreign-ticket")]
    [InlineData("foreign-tenant")]
    [InlineData("not-question")]
    [InlineData("missing-revision")]
    [InlineData("denied")]
    [InlineData("archived-board")]
    public async Task HumanRepliesBindCurrentAgentQuestionsWithoutGrantingExecution(string scenario)
    {
        await using var db = CreateDb();
        var owner = SeedOwner(db); var board = Board(owner.OrganizationId, "Delivery"); var item = Item(owner.OrganizationId, board);
        var installation = Guid.NewGuid();
        db.AddRange(board, item, new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId,
            AgentInstallationId = installation, EmployeeType = EmployeeType.Agent, IsActive = true, DisplayName = "Developer" });
        foreach (var action in new[] { WorkItemActions.Read, WorkItemActions.ReadComments })
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = installation,
                ScopeKind = GrantScopeKind.Board, ScopeId = board.Id, Action = action });
        var question = new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = installation,
            Body = "Which existing behavior applies?", Kind = "discussion.request", Revision = 3, IdempotencyKey = "question" };
        if (scenario == "changed") question.Revision++;
        if (scenario == "deleted") question.DeletedAt = DateTimeOffset.UtcNow;
        if (scenario == "foreign-ticket") question.WorkItemId = Guid.NewGuid();
        if (scenario == "foreign-tenant") question.OrganizationId = Guid.NewGuid();
        if (scenario == "not-question") question.Kind = null;
        if (scenario == "archived-board") board.ArchivedAt = DateTimeOffset.UtcNow;
        db.WorkItemComments.Add(question);
        var actor = scenario == "denied" ? SeedMember(db, owner) : owner;
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());
        var request = new AddWorkItemCommentRequest("Use the documented existing behavior.", "answer")
            { ReplyToCommentId = question.Id, ReplyToCommentRevision = scenario == "missing-revision" ? null : 3 };
        Task<WorkItemCommentResponse?> Post() => service.AddCommentAsync(owner.OrganizationId, board.Id, item.Id, actor.ApplicationUserId, request);
        if (scenario != "active")
        {
            var expected = scenario switch
            {
                "changed" => typeof(DbUpdateConcurrencyException),
                "missing-revision" => typeof(ArgumentException),
                "denied" => typeof(UnauthorizedAccessException),
                _ => typeof(InvalidOperationException)
            };
            await Assert.ThrowsAsync(expected, Post);
            Assert.DoesNotContain(db.WorkItemComments, x => x.AuthorKind == GrantSubjectKind.OrganizationUser);
            Assert.Empty(db.AgentPlatformEventOutbox);
            return;
        }
        var first = await Post(); var replay = await Post();
        Assert.Equal(first, replay);
        Assert.Equal("OrganizationUser", first!.AuthorKind);
        Assert.Equal("discussion.reply", first.Kind);
        Assert.Equal($"{question.Id:D}:3", first.CausationId);
        Assert.Equal(2, await db.WorkItemComments.CountAsync());
        Assert.Single(db.AgentPlatformEventOutbox);
        Assert.Equal(WorkTaskStatus.Ready, item.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddCommentAsync(owner.OrganizationId, board.Id, item.Id,
            owner.ApplicationUserId, request with { ReplyToCommentId = Guid.NewGuid() }));
        var thread = await service.GetAsync(owner.OrganizationId, board.Id, item.Id, owner.ApplicationUserId);
        Assert.Equal("discussion.request", thread!.Comments.Single(x => x.Id == question.Id).Kind);
        Assert.Equal(first.CausationId, thread.Comments.Single(x => x.Id == first.Id).CausationId);
    }

    [Theory]
    [InlineData(true, true, "Daniel Kim", "Daniel Kim")]
    [InlineData(true, false, "Daniel Kim", "com.csweet.software-developer")]
    [InlineData(false, true, "Other company's employee", "com.csweet.software-developer")]
    [InlineData(true, true, " ", "com.csweet.software-developer")]
    public async Task AgentCommentLabelsUseScopedEmployeeIdentityWithoutChangingStoredAuthors(
        bool sameOrganization, bool active, string employeeName, string expectedName)
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        var installationId = Guid.NewGuid();
        var producerId = Guid.NewGuid();
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        db.CoreOrganizationUsers.AddRange(
            new OrganizationUser
            {
                Id = Guid.NewGuid(), OrganizationId = sameOrganization ? setup.OrganizationId : Guid.NewGuid(),
                AgentInstallationId = installationId, DisplayName = employeeName, IsActive = active,
                EmployeeType = EmployeeType.Agent
            },
            new OrganizationUser
            {
                Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId,
                AgentInstallationId = producerId, DisplayName = "Producer's employee name",
                EmployeeType = EmployeeType.Agent
            });
        var developer = new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = installationId,
            AuthorDisplayName = "com.csweet.software-developer", Body = "Implementation completed.",
            IdempotencyKey = "developer", CreatedAt = DateTimeOffset.UtcNow
        };
        var producer = new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = producerId,
            AuthorDisplayName = "com.csweet.producer", Body = "Planning completed.",
            IdempotencyKey = "producer", CreatedAt = DateTimeOffset.UtcNow
        };
        var human = new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.OrganizationUser, AuthorSubjectId = installationId,
            AuthorDisplayName = "Human author", Body = "Human feedback.",
            IdempotencyKey = "human", CreatedAt = DateTimeOffset.UtcNow
        };
        var unlinked = new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = setup.OrganizationId, WorkItemId = item.Id,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = Guid.NewGuid(),
            AuthorDisplayName = "Former agent", Body = "Historical feedback.",
            IdempotencyKey = "unlinked", CreatedAt = DateTimeOffset.UtcNow
        };
        db.WorkItemComments.AddRange(developer, producer, human, unlinked);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());

        var result = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId);

        Assert.NotNull(result);
        var displayed = result.Comments.ToDictionary(c => c.Id);
        Assert.Equal(expectedName, displayed[developer.Id].AuthorDisplayName);
        Assert.Equal("Producer's employee name", displayed[producer.Id].AuthorDisplayName);
        Assert.Equal("Human author", displayed[human.Id].AuthorDisplayName);
        Assert.Equal("Former agent", displayed[unlinked.Id].AuthorDisplayName);
        Assert.Equal(installationId, displayed[developer.Id].AuthorSubjectId);
        Assert.False(displayed[developer.Id].CanEdit);
        Assert.False(displayed[developer.Id].CanDelete);
        Assert.Equal("com.csweet.software-developer", (await db.WorkItemComments.FindAsync(developer.Id))!.AuthorDisplayName);
    }

    [Fact]
    public async Task CommentIsIdempotentAndCreatesActivityAndRealtimeEvent()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var audit = new TestAuditEventWriter();
        var service = CreateService(db, audit);
        var request = new AddWorkItemCommentRequest(
            "The acceptance criteria are ready.", "comment-1");

        var first = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId, request);
        var replay = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId, request);

        Assert.NotNull(first);
        Assert.Equal(first, replay);
        Assert.Single(await db.WorkItemComments.ToListAsync());
        Assert.Single(await db.WorkItemActivities.ToListAsync());
        Assert.Single(await db.ApplicationRealtimeOutbox.ToListAsync(),
            x => x.EventType == AppRealtimeEvents.WorkBoardChanged);
        Assert.Contains(audit.Events, x => x.EventType == WorkItemActions.Comment);
        var collaboration = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId);
        Assert.Single(collaboration!.Comments);
        Assert.Equal("comment.created", Assert.Single(collaboration.Activity).EventType);
    }

    [Fact]
    public async Task TransferMovesCanonicalItemOnceAndNotifiesBothBoards()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var source = Board(setup.OrganizationId, "Intake");
        var target = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, source);
        item.SprintId = Guid.NewGuid();
        db.WorkBoards.AddRange(source, target);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());
        var request = new TransferWorkItemRequest(
            target.Id, null, item.Revision, "transfer-1");

        var transferred = await service.TransferAsync(
            setup.OrganizationId, source.Id, item.Id, setup.ApplicationUserId, request);
        var replay = await service.TransferAsync(
            setup.OrganizationId, source.Id, item.Id, setup.ApplicationUserId, request);

        Assert.NotNull(transferred);
        Assert.Equal(target.Id, transferred.BoardId);
        Assert.Equal(transferred, replay);
        var persisted = await db.CoreWorkTasks.SingleAsync();
        Assert.Equal(target.Id, persisted.BoardId);
        Assert.Equal(target.Columns.Single().Id, persisted.BoardColumnId);
        Assert.Null(persisted.SprintId);
        Assert.Single(await db.WorkItemActivities.ToListAsync());
        Assert.Equal(2, await db.ApplicationRealtimeOutbox.CountAsync(
            x => x.EventType == AppRealtimeEvents.WorkBoardChanged));
    }

    [Fact]
    public async Task HierarchicalItemCannotBeTransferredAlone()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var source = Board(setup.OrganizationId, "Product");
        var target = Board(setup.OrganizationId, "Delivery");
        var parent = Item(setup.OrganizationId, source);
        var child = Item(setup.OrganizationId, source);
        child.ParentWorkTaskId = parent.Id;
        db.WorkBoards.AddRange(source, target);
        db.CoreWorkTasks.AddRange(parent, child);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TransferAsync(
                setup.OrganizationId, source.Id, parent.Id, setup.ApplicationUserId,
                new TransferWorkItemRequest(
                    target.Id, null, parent.Revision, "transfer-hierarchy")));

        Assert.Contains("hierarchical", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(source.Id, (await db.CoreWorkTasks.FindAsync(parent.Id))!.BoardId);
        Assert.Empty(db.WorkItemActivities);
    }

    [Fact]
    public async Task CommentUpdateRewritesTheBodyAndIsReplaySafe()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var audit = new TestAuditEventWriter();
        var service = CreateService(db, audit);
        var comment = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId,
            new AddWorkItemCommentRequest("First wording.", "comment-1"));
        Assert.NotNull(comment);
        var request = new UpdateWorkItemCommentRequest(
            "Corrected wording.", comment.Revision, "update-1");

        var updated = await service.UpdateCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId, request);
        var replay = await service.UpdateCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId, request);

        Assert.NotNull(updated);
        Assert.Equal("Corrected wording.", updated!.Body);
        Assert.Equal(comment.Revision + 1, updated.Revision);
        Assert.NotNull(updated.EditedAt);
        Assert.True(updated.CanEdit);
        Assert.True(updated.CanDelete);
        Assert.Equal(updated, replay);
        Assert.Single(await db.WorkItemActivities.Where(x => x.EventType == "comment.updated").ToListAsync());
        Assert.Single(await db.WorkItemActivities.Where(x => x.EventType == "comment.created").ToListAsync());
        Assert.Contains(audit.Events, x => x.EventType == WorkItemActions.UpdateComment);
        Assert.Contains(await db.ApplicationRealtimeOutbox.ToListAsync(),
            x => x.DataJson.Contains("comment.updated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommentDeleteSoftDeletesTheRowAndKeepsTheTrail()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var audit = new TestAuditEventWriter();
        var service = CreateService(db, audit);
        var comment = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId,
            new AddWorkItemCommentRequest("Withdrawn guidance.", "comment-1"));
        Assert.NotNull(comment);

        var deleted = await service.DeleteCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId,
            new DeleteWorkItemCommentRequest(comment.Revision, "delete-1"));

        Assert.NotNull(deleted);
        var persisted = await db.WorkItemComments.SingleAsync();
        Assert.NotNull(persisted.DeletedAt);
        Assert.Equal(comment.Revision + 1, persisted.Revision);
        var collaboration = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId);
        Assert.Empty(collaboration!.Comments);
        Assert.Contains(collaboration.Activity, x => x.EventType == "comment.deleted");
        Assert.Contains(audit.Events, x => x.EventType == WorkItemActions.DeleteComment);
    }

    [Fact]
    public async Task OnlyTheAuthorCanChangeAComment()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var member = SeedMember(db, setup);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());
        // The owner's pass provisions the member, so the denial below is authorship, not a missing grant.
        var comment = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId,
            new AddWorkItemCommentRequest("Owner guidance.", "comment-1"));
        Assert.NotNull(comment);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdateCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, member.ApplicationUserId,
            new UpdateWorkItemCommentRequest("Hijacked.", comment.Revision, "update-2")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DeleteCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, member.ApplicationUserId,
            new DeleteWorkItemCommentRequest(comment.Revision, "delete-2")));

        var collaboration = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, member.ApplicationUserId);
        var other = Assert.Single(collaboration!.Comments);
        Assert.False(other.CanEdit);
        Assert.False(other.CanDelete);
        Assert.True(collaboration.CanComment);
        Assert.Equal("Owner guidance.", (await db.WorkItemComments.SingleAsync()).Body);
    }

    [Fact]
    public async Task CommentMutationRejectsAStaleRevisionAndDeletedRows()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());
        var comment = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId,
            new AddWorkItemCommentRequest("Original.", "comment-1"));
        Assert.NotNull(comment);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdateCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId,
            new UpdateWorkItemCommentRequest("Stale.", comment.Revision + 5, "update-2")));

        await service.DeleteCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId,
            new DeleteWorkItemCommentRequest(comment.Revision, "delete-1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId,
            new UpdateWorkItemCommentRequest("After delete.", comment.Revision + 1, "update-3")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteCommentAsync(
            setup.OrganizationId, board.Id, item.Id, comment.Id, setup.ApplicationUserId,
            new DeleteWorkItemCommentRequest(comment.Revision + 1, "delete-3")));
    }

    [Fact]
    public async Task MemberGetsCommentAuthorityOnATeamBoardByDefault()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var member = SeedMember(db, setup);
        var board = Board(setup.OrganizationId, "Delivery");
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());
        await service.GetAsync(setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId);

        var collaboration = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, member.ApplicationUserId);
        var posted = await service.AddCommentAsync(
            setup.OrganizationId, board.Id, item.Id, member.ApplicationUserId,
            new AddWorkItemCommentRequest("Member view.", "member-1"));

        Assert.True(collaboration!.CanComment);
        Assert.NotNull(posted);
        Assert.True(posted!.CanEdit);
        Assert.True(posted.CanDelete);
    }

    [Fact]
    public async Task PersonalBoardThreadAuthorizesWithThePersonalTodoReadGrant()
    {
        await using var db = CreateDb();
        var setup = SeedOwner(db);
        var member = SeedMember(db, setup);
        var board = Board(setup.OrganizationId, "Personal board", WorkBoardKind.Personal);
        var item = Item(setup.OrganizationId, board);
        db.WorkBoards.Add(board);
        db.CoreWorkTasks.Add(item);
        // PersonalTodoService provisions this board-scoped read grant for the board owner.
        db.ScopedActionGrants.Add(Grant(
            setup.OrganizationId, setup.OrganizationUserId, PersonalTodoActions.Read, board.Id));
        await db.SaveChangesAsync();
        var service = CreateService(db, new TestAuditEventWriter());

        var collaboration = await service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, setup.ApplicationUserId);

        Assert.NotNull(collaboration);
        Assert.Equal(setup.OrganizationUserId, collaboration!.CurrentOrganizationUserId);
        // Ordinary item read does not open a personal board, and the owner would need an
        // explicit comment grant to post one.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAsync(
            setup.OrganizationId, board.Id, item.Id, member.ApplicationUserId));
        Assert.Empty(await db.WorkItemComments.ToListAsync());
    }

    private static WorkItemCollaborationService CreateService(
        CSweetDbContext db,
        TestAuditEventWriter audit)
    {
        IScopedActionAuthorizationService authorization =
            new ScopedActionAuthorizationService(db);
        return new WorkItemCollaborationService(db, authorization, audit);
    }

    private static Setup SeedOwner(CSweetDbContext db)
    {
        var setup = new Setup(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        db.CoreOrganizations.Add(new Organization
        {
            Id = setup.OrganizationId,
            Name = "Test company",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = setup.OrganizationUserId,
            OrganizationId = setup.OrganizationId,
            ApplicationUserId = setup.ApplicationUserId,
            DisplayName = "Owner",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        return setup;
    }

    private static Setup SeedMember(CSweetDbContext db, Setup setup)
    {
        var applicationUserId = Guid.NewGuid();
        var organizationUserId = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = organizationUserId,
            OrganizationId = setup.OrganizationId,
            ApplicationUserId = applicationUserId,
            DisplayName = "Member",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        return setup with
        {
            OrganizationUserId = organizationUserId,
            ApplicationUserId = applicationUserId
        };
    }

    private static ScopedActionGrant Grant(
        Guid organizationId,
        Guid subjectId,
        string action,
        Guid? boardId = null) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = organizationId,
        SubjectKind = GrantSubjectKind.OrganizationUser,
        SubjectId = subjectId,
        Action = action,
        ScopeKind = boardId.HasValue ? GrantScopeKind.Board : GrantScopeKind.Organization,
        ScopeId = boardId,
        GrantedBySubjectKind = GrantSubjectKind.OrganizationUser,
        GrantedAt = DateTimeOffset.UtcNow
    };

    private static WorkBoard Board(Guid organizationId, string name, WorkBoardKind kind = WorkBoardKind.Standard)
    {
        var board = new WorkBoard
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Name = name,
            Description = "",
            Kind = kind,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        board.Columns.Add(new WorkBoardColumn
        {
            Id = Guid.NewGuid(),
            BoardId = board.Id,
            Name = "To Do",
            Category = WorkBoardColumnCategory.ToDo,
            Position = 0
        });
        return board;
    }

    private static WorkTask Item(Guid organizationId, WorkBoard board) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = organizationId,
        BoardId = board.Id,
        BoardColumnId = board.Columns.Single().Id,
        Kind = WorkItemKind.Task,
        Title = "Canonical item",
        Description = "",
        Status = WorkTaskStatus.Ready,
        Priority = WorkTaskPriority.Medium,
        BoardRank = 1024,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static CSweetDbContext CreateDb() => new(
        new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);

    private sealed record Setup(
        Guid OrganizationId,
        Guid OrganizationUserId,
        Guid ApplicationUserId);
}
