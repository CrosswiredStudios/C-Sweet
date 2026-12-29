using System.Data;
using System.Data.Common;
using CSweet.Api.Core;
using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CSweet.UnitTests;

public sealed class ProjectPortfolioReaderTests
{
    [Fact]
    public async Task SprintTicketsFollowBoardColumnsAndCurrentReviewerBeforeAndAfterPickup()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var author = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Author" };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Reviewer",
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid() };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = org, Status = WorkSprintStatus.Active };
        var ready = new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board.Id, Name = "Ready" };
        var review = new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board.Id, Name = "Technical Review",
            Category = WorkBoardColumnCategory.InProgress, Position = 1 };
        var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintId = sprint.Id,
            BoardColumnId = review.Id, Status = WorkTaskStatus.Ready, AssignedEmployeeId = author.Id };
        var other = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintId = sprint.Id,
            BoardColumnId = ready.Id, BoardRank = 10, Status = WorkTaskStatus.Ready, AssignedEmployeeId = author.Id };
        var execution = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = sprint.Id, Status = WorkSprintExecutionStatus.Active };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = execution.Id, WorkItemId = task.Id,
            CurrentStageKey = "review", Traversal = 1 };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
            Traversal = 1, Status = WorkStageExecutionStatus.Dispatching, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
            AgentInstallationId = reviewer.AgentInstallationId };
        db.AddRange(author, reviewer, board, sprint, ready, review, task, other, execution, item, stage,
            new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = item.CurrentStageKey,
                Traversal = 0, OrganizationUserId = author.Id, Status = WorkStageExecutionStatus.Completed });
        foreach (var action in new[] { WorkBoardActions.Read, WorkItemActions.Read, WorkSprintActions.Read })
            db.ScopedActionGrants.Add(new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = org,
                SubjectKind = GrantSubjectKind.OrganizationUser, SubjectId = author.Id, ScopeKind = GrantScopeKind.Board,
                ScopeId = board.Id, Action = action });
        await db.SaveChangesAsync();

        var summary = new ProjectPortfolioItem(project, "A", "", "Approved", "active", null, null, author.Id, null,
            null, null, 0, DateTimeOffset.UtcNow, 0, 1, 2, 0, 0, null);
        async Task<IReadOnlyList<ProjectTicket>> Read() => Assert.Single(Assert.Single(
            await ProjectPortfolioReader.PopulateAsync(db, author, [summary], default)).Sprints).Tickets;
        var queued = await Read();
        Assert.Equal([other.Id, task.Id], queued.Select(t => t.Id));
        Assert.Equal("Author", queued[0].Assignee);
        Assert.Equal("Ready", queued[1].Status);
        Assert.Equal(new ProjectTicketColumn(review.Id, "Technical Review", "InProgress"), queued[1].Column);
        Assert.Equal("Reviewer", queued[1].Assignee);

        stage.Status = WorkStageExecutionStatus.Running;
        task.Status = WorkTaskStatus.Running;
        await db.SaveChangesAsync();
        var running = (await Read())[1];
        Assert.Equal(queued[1] with { Status = "Running" }, running);

        // A handoff without a resolved member must not attribute the stage to the original author.
        stage.AgentInstallationId = null;
        stage.PrincipalKind = WorkOrchestrationPrincipalKind.Unassigned;
        await db.SaveChangesAsync();
        Assert.Null((await Read())[1].Assignee);
    }

    [Fact]
    public async Task SprintHoldsRespectEarlierCompletionsExplicitBlocksAndExecutionReadPermission()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var actor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = org, Status = WorkSprintStatus.Active };
        var previous = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = Guid.NewGuid(), Status = WorkTaskStatus.Completed };
        var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintId = sprint.Id,
            Status = WorkTaskStatus.Ready, Dependencies = [new() { DependsOnWorkItemId = previous.Id }] };
        var review = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintId = sprint.Id,
            Status = WorkTaskStatus.Backlog, Dependencies = [new() { DependsOnWorkItemId = task.Id }] };
        var execution = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = sprint.Id, Status = WorkSprintExecutionStatus.Active };
        db.AddRange(actor, board, sprint, previous, task, review, execution, new WorkItemExecution
        {
            Id = Guid.NewGuid(), SprintExecutionId = execution.Id, WorkItemId = task.Id, Status = WorkItemExecutionStatus.Blocked
        });
        void Grant(string action) => db.ScopedActionGrants.Add(new ScopedActionGrant
        {
            Id = Guid.NewGuid(), OrganizationId = org, SubjectKind = GrantSubjectKind.OrganizationUser,
            SubjectId = actor.Id, ScopeKind = GrantScopeKind.Board, ScopeId = board.Id, Action = action
        });
        Grant(WorkBoardActions.Read);
        Grant(WorkItemActions.Read);
        Grant(WorkSprintActions.Read);
        var summary = new ProjectPortfolioItem(project, "A", "", "Approved", "active", null, null, actor.Id, null,
            null, null, 0, DateTimeOffset.UtcNow, 0, 1, 2, 0, 0, null);
        async Task<Dictionary<Guid, WorkTicketHold>> Read()
        {
            await db.SaveChangesAsync();
            return Assert.Single(Assert.Single(await ProjectPortfolioReader.PopulateAsync(db, actor, [summary], default))
                .Sprints).Tickets.ToDictionary(t => t.Id, t => t.Hold);
        }
        var holds = await Read();
        Assert.Equal(2, holds.Count);
        Assert.Equal(WorkTicketHold.None, holds[task.Id]);
        Assert.Equal(WorkTicketHold.Dependencies, holds[review.Id]);
        Grant(WorkOrchestrationActions.Read);
        holds = await Read();
        Assert.Equal(WorkTicketHold.Blocked, holds[task.Id]);
        Assert.Equal(WorkTicketHold.Dependencies, holds[review.Id]);
        review.BlockReason = "Access denied";
        Assert.Equal(WorkTicketHold.Blocked, (await Read())[review.Id]);
        review.Status = WorkTaskStatus.Completed;
        Assert.Equal(WorkTicketHold.None, (await Read())[review.Id]);
    }

    [Fact]
    public async Task BetweenSprintsIncludesVisibleWorkflowTicketsButNeverTreatsPlannedScopeAsExecution()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Reviewer",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent };
        var summary = new ProjectPortfolioItem(project, "A", "", "Approved", "active", null, null, owner.Id, null,
            null, null, 0, now, 0, 1, 1, 0, 0, null);
        async Task<ProjectPortfolioItem> Read() => Assert.Single(await ProjectPortfolioReader.PopulateAsync(db, owner, [summary], default));
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Kind = WorkBoardKind.Standard };
        var other = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Kind = WorkBoardKind.Standard };
        WorkSprint Sprint(WorkSprintStatus state, int day) => new() { Id = Guid.NewGuid(), OrganizationId = org,
            BoardId = board.Id, Name = $"Sprint {day}", Status = state, StartsAt = now.AddDays(day),
            CompletedAt = state == WorkSprintStatus.Completed ? now.AddDays(day) : null };
        var last = Sprint(WorkSprintStatus.Completed, -1);
        var next = Sprint(WorkSprintStatus.Planned, 1);
        WorkTask Ticket(WorkTaskStatus status, Guid? sprint = null) => new() { Id = Guid.NewGuid(), OrganizationId = org,
            BoardId = board.Id, SprintId = sprint, Title = "Ticket", Status = status, UpdatedAt = now };
        var workflow = Ticket(WorkTaskStatus.WaitingForApproval);
        workflow.IsExecutable = false;
        workflow.TypeKey = CSweet.WorkManagement.Contracts.WorkItemTypeKeys.WorkflowTicketV1;
        workflow.WaitingReason = "build-readiness";
        workflow.BlockReason = "Waiting for the project test workspace to start.";
        workflow.AssignedEmployeeId = reviewer.Id;
        var hidden = Ticket(WorkTaskStatus.Running);
        hidden.BoardId = other.Id;
        var archived = Ticket(WorkTaskStatus.Running);
        archived.ArchivedAt = now;
        db.AddRange(owner, reviewer, board, other, last, next, Sprint(WorkSprintStatus.Completed, -2),
            Sprint(WorkSprintStatus.Planned, 3), Sprint(WorkSprintStatus.Cancelled, 0), workflow, hidden, archived,
            Ticket(WorkTaskStatus.Ready), Ticket(WorkTaskStatus.Running, last.Id), Ticket(WorkTaskStatus.Cancelled, next.Id));
        await db.SaveChangesAsync();
        var restricted = await Read();
        Assert.Null(restricted.BetweenSprints);
        Assert.Null(restricted.Blocker);
        foreach (var action in new[] { WorkBoardActions.Read, WorkItemActions.Read, WorkSprintActions.Read })
            db.ScopedActionGrants.Add(new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = org,
                SubjectKind = GrantSubjectKind.OrganizationUser, SubjectId = owner.Id, ScopeKind = GrantScopeKind.Board,
                ScopeId = board.Id, Action = action });
        await db.SaveChangesAsync();
        var visible = await Read();
        Assert.Empty(visible.Sprints);
        Assert.True(visible.HasRestrictedBoards);
        Assert.Equal(last.Id, visible.BetweenSprints!.Last!.Id);
        Assert.Equal(next.Id, visible.BetweenSprints.Next!.Id);
        Assert.Equal(0, visible.BetweenSprints.Next.TicketCount);
        Assert.Equal(workflow.Id, visible.BetweenSprints.Activity!.Id);
        Assert.Equal("Reviewer", visible.BetweenSprints.Activity.Assignee);
        Assert.Equal(workflow.BlockReason, visible.BetweenSprints.Activity.Reason);
        Assert.Equal(workflow.Id, visible.Blocker!.Id);
        Assert.Equal(workflow.BlockReason, visible.Blocker.Reason);

        var running = Ticket(WorkTaskStatus.Running);
        var held = Ticket(WorkTaskStatus.Blocked, last.Id);
        held.Identifier = "PROJ-15";
        held.BlockReason = "The required test record is missing.";
        held.AssignedEmployeeId = reviewer.Id;
        archived.Status = hidden.Status = WorkTaskStatus.Blocked;
        archived.UpdatedAt = hidden.UpdatedAt = now.AddHours(1);
        db.AddRange(running, held);
        await db.SaveChangesAsync();
        var concurrent = await Read();
        Assert.Equal(running.Id, concurrent.BetweenSprints!.Activity!.Id);
        Assert.Equal(held.Id, concurrent.Blocker!.Id);
        Assert.Equal(held.Identifier, concurrent.Blocker.Identifier);
        Assert.Equal(held.BlockReason, concurrent.Blocker.Reason);
        Assert.Equal("Reviewer", concurrent.Blocker.Assignee);
        held.Status = WorkTaskStatus.Cancelled;
        running.Status = WorkTaskStatus.Completed;

        workflow.Status = WorkTaskStatus.Completed;
        db.Add(Ticket(WorkTaskStatus.Ready, next.Id));
        await db.SaveChangesAsync();
        var completed = await Read();
        Assert.Null(completed.Blocker);
        var quiet = completed.BetweenSprints!;
        Assert.Null(quiet.Activity);
        Assert.Equal(1, quiet.Next!.TicketCount);
        next.Status = WorkSprintStatus.Active;
        next.StartedAt = now;
        await db.SaveChangesAsync();
        var started = await Read();
        Assert.Null(started.BetweenSprints);
        Assert.Equal(next.Id, Assert.Single(started.Sprints).Id);
    }

    [Fact]
    public async Task SoftwareReviewIsOwnerOnlyAndComputeBlockRequiresTheCurrentOperation()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var actor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Manager };
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            InstallationId = installation, Generation = 2, ProviderNodeId = Guid.NewGuid(), ProviderId = "test" };
        var operation = new ComputeOperation { Id = Guid.NewGuid(), OrganizationId = org, EnvironmentId = env.Id,
            InstallationId = installation, Status = "Blocked", FailureCode = "software-approval-required", Generation = 1 };
        var request = new ProjectSoftware { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            Requester = installation, OperationId = operation.Id };
        db.AddRange(actor, env, operation, request, new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org,
            AgentInstallationId = installation, DisplayName = "Reviewer" },
            new ProjectSoftware { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = Guid.NewGuid() });
        await db.SaveChangesAsync();
        var summary = new ProjectPortfolioItem(project, "A", "", "Approved", "active", null, null, actor.Id, null,
            null, null, 0, DateTimeOffset.UtcNow, 0, 1, 1, 0, 0, null);
        async Task<ProjectSoftwareReview?> Read() => Assert.Single(await ProjectPortfolioReader.PopulateAsync(db, actor, [summary], default)).SoftwareReview;
        Assert.Null(await Read());
        actor.PermissionLevel = OrganizationPermissionLevel.Owner;
        Assert.Equal(new ProjectSoftwareReview(1, "Reviewer", false), await Read());
        operation.Generation = env.Generation;
        await db.SaveChangesAsync();
        Assert.Equal(new ProjectSoftwareReview(1, "Reviewer", true), await Read());
        request.State = "Approved";
        await db.SaveChangesAsync();
        Assert.Null(await Read());
    }

    [Fact]
    public async Task PortfolioAggregationsTranslateToPostgresWithoutLoadingRawCalls()
    {
        var recorder = new QueryRecorder();
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=offline_query_only")
            .AddInterceptors(new OfflineConnection(), recorder).Options);
        var actor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(),
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner };
        var summary = new ProjectPortfolioItem(Guid.NewGuid(), "A", "", "Approved", "active", null, null,
            actor.Id, null, null, null, 0, DateTimeOffset.UtcNow, 0, 0, 0, 0, 0, null);
        await ProjectPortfolioReader.PopulateAsync(db, actor, [summary], default);
        await Infrastructure.WorkManagement.SprintAcceptance.ReadBoardsAsync(
            db, actor.OrganizationId, [Guid.NewGuid(), Guid.NewGuid()], default, includeCards: true);
        await ProjectPortfolioReader.ReadTransitionsAsync(db, actor.OrganizationId, [Guid.NewGuid()], default);
        await ProjectPortfolioReader.ReadBlockersAsync(db, actor.OrganizationId, [Guid.NewGuid()], default);
        recorder.Manager = actor.Id;
        await Infrastructure.Communications.ProjectStatusService.PopulateAsync(db, actor, [summary], default);
        Assert.Equal(2, recorder.Queries.Count(q => q.Contains("ChatTurns") && q.Contains("ROW_NUMBER()")));
        Assert.Contains(recorder.Queries, q => q.Contains("software-approval-required") && !q.Contains("ItemJson"));
        Assert.True(recorder.Queries.Count(q => q.Contains("ROW_NUMBER()")) >= 3);
        var sql = Assert.Single(recorder.Queries, q => q.Contains("AgentRunLogs"));
        Assert.Contains("GROUP BY", sql);
        Assert.DoesNotContain("PromptPreview", sql);
    }

    // Execute the Npgsql translation pipeline but never connect to a database.
    private sealed class OfflineConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken token = default)
            => ValueTask.FromResult(InterceptionResult.Suppress());
    }
    private sealed class QueryRecorder : DbCommandInterceptor
    {
        public Guid? Manager { get; set; }
        public List<string> Queries { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            Queries.Add(command.CommandText);
            var table = new DataTable();
            if (Manager.HasValue && command.CommandText.Contains("AgentInstallations"))
            {
                table.Columns.Add("Id", typeof(Guid));
                table.Rows.Add(Manager.Value);
            }
            else if (command.CommandText.Contains("SELECT EXISTS"))
            {
                table.Columns.Add("exists", typeof(bool));
                table.Rows.Add(false);
            }
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
        }
    }

    [Fact]
    public async Task SprintScopeAndUsageRespectGrantsTimeWindowsAndCapturedProject()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Manager",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Manager };
        var project = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, Kind = WorkBoardKind.Standard };
        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, Name = "Sprint 4",
            Status = WorkSprintStatus.Active, StartedAt = now.AddDays(-1) };
        var item = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id, SprintId = sprint.Id,
            Title = "Rebound", AssignedEmployeeId = manager.Id, Status = WorkTaskStatus.Running, EstimatePoints = 3 };
        db.AddRange(manager, board, sprint, item, new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = sprint.Id, Status = WorkTaskStatus.Cancelled });
        var provider = InferenceBudgetTests.Provider();
        var price = InferenceBudgetTests.Price();
        price.ObservedAt = now.AddDays(-5);
        db.AddRange(provider, price);
        await db.SaveChangesAsync();
        AgentRunLog Call(Guid? ticket, DateTimeOffset at) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, WorkItemId = ticket, StartedAt = at,
            ReportedInputTokens = 100, ReportedOutputTokens = 30, Model = price.Model, ProviderProfileId = provider.Id
        };
        var queue = Call(item.Id, now);
        queue.MeasurementKind = "Queue";
        var other = Call(item.Id, now);
        other.WorkstreamId = Guid.NewGuid();
        var incomplete = Call(null, now);
        incomplete.Model = "unknown";
        incomplete.ReportedOutputTokens = null;
        db.AddRange(Call(item.Id, now), Call(item.Id, now.AddDays(-2)), incomplete, queue, other);
        await db.SaveChangesAsync();
        var summary = new ProjectPortfolioItem(project, "A", "", "Approved", "active", null, null, manager.Id, null,
            null, null, 0, now, 0, 1, 1, 0, 0, null);
        async Task<ProjectPortfolioItem> Read() => Assert.Single(await ProjectPortfolioReader.PopulateAsync(db, manager, [summary], default));

        var hidden = await Read();
        Assert.True(hidden.HasRestrictedBoards);
        Assert.Empty(hidden.Sprints);
        Assert.Equal(new ProjectUsage(3, 300, 60, 1, 1, .00032m, .00032m), hidden.Usage);
        foreach (var action in new[] { WorkBoardActions.Read, WorkItemActions.Read, WorkSprintActions.Read, WorkSprintActions.ReadReports })
            db.ScopedActionGrants.Add(new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = org,
                SubjectKind = GrantSubjectKind.OrganizationUser, SubjectId = manager.Id, ScopeKind = GrantScopeKind.Board,
                ScopeId = board.Id, Action = action });
        await db.SaveChangesAsync();
        var visible = await Read();
        var current = Assert.Single(visible.Sprints);
        var ticket = Assert.Single(current.Tickets);
        Assert.Equal("Manager", ticket.Assignee);
        Assert.Equal("Running", ticket.Status);
        Assert.Equal(3m, ticket.Points);
        Assert.Equal(new ProjectUsage(1, 100, 30, 0, 0, .00016m, .00016m), current.Usage);
        Assert.Equal(ticket.Usage, current.Usage);
        Assert.Equal(hidden.Usage, visible.Usage);
        manager.PermissionLevel = OrganizationPermissionLevel.Contributor;
        var restricted = await Read();
        Assert.Null(restricted.Usage);
        Assert.Null(Assert.Single(restricted.Sprints).Usage);
        Assert.Null(Assert.Single(restricted.Sprints[0].Tickets).Usage);
    }
}
