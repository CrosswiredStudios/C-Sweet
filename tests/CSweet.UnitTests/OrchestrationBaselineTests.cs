using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

// These probes use the production wall-clock visit limit. Keep unrelated test collections
// off the worker while measuring it. Races within a scenario still run concurrently.
[CollectionDefinition(nameof(OrchestrationBaselineTests), DisableParallelization = true)]
public sealed class OrchestrationVisitCollection { }

// Characterize retained state separately from the requirements for publishing new policies.
// Replace each defect expectation with its recovery invariant in the phase named below.
[Collection(nameof(OrchestrationBaselineTests))]
public sealed class OrchestrationBaselineTests
{
    private readonly Guid column = Guid.NewGuid();

    private W.WorkOrchestrationStageDefinition Stage(string key, string type) =>
        new(key, key, type, column, "", "{}", "{}", 60, null, new(), null, type == "Terminal");

    private IReadOnlyList<W.WorkOrchestrationValidationError> Validate(
        W.WorkOrchestrationStageDefinition[] stages, W.WorkOrchestrationTransitionDefinition[] transitions) =>
        WorkOrchestrationPolicyValidator.Validate(stages[0].Key, W.WorkMergeModes.ManagerApproval,
            new(12, 6, 3, 2, 1), stages, transitions, new HashSet<Guid> { column });

    [Theory]
    [InlineData("ready")]
    [InlineData("other")]
    public void Queue_publication(string outcome)
    {
        var errors = Validate([Stage("queue", "Queue"), Stage("done", "Terminal")],
            [new("queue", outcome, "done")]);
        if (outcome == "ready") Assert.Empty(errors);
        else Assert.Contains(errors, e => e.Code == "transition.missing_outcome" && e.StageKey == "queue");
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void Independent_review_loop(bool detour, bool bounded, bool detectsCycle)
    {
        var stages = new List<W.WorkOrchestrationStageDefinition>
            { Stage("author", "AgentExecution"), Stage("review", "AgentExecution"), Stage("done", "Terminal") };
        var edges = new List<W.WorkOrchestrationTransitionDefinition>
        {
            new("author", "completed", "review"), new("review", "passed", "done"),
            new("review", "returned", "author", bounded ? 2 : null)
        };
        if (detour)
        {
            stages.Add(Stage("inspect", "AgentExecution"));
            edges.Add(new("author", "inspect", "inspect"));
            edges.Add(new("inspect", "retry", "author", 1));
        }
        var errors = Validate([.. stages], [.. edges]);
        if (detectsCycle) Assert.Contains(errors, e => e.Code == "transition.unbounded_cycle");
        else Assert.Empty(errors);
    }

    [Theory]
    [InlineData("Write src/score.ts", null, false)]
    [InlineData("Read src/score.ts without editing it", null, false)]
    [InlineData("Write only src/score.tsx", null, false)]
    [InlineData("Write src/paddle.ts", null, false)]
    [InlineData("Maintain the scoreboard", "src/score.ts", true)]
    [InlineData("Maintain the scoreboard", "src/score.tsx", false)]
    public async Task P7_scoring_file_ownership_from_prose(string note, string? explicitTarget, bool conflict)
    {
        var store = Store();
        var board = Guid.NewGuid();
        var org = Guid.NewGuid();
        var task = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var writer = new EvidenceWriteScope(["src/score.ts"], [Guid.NewGuid()]);
        static string Plan(EvidenceWriteScope scope) => JsonSerializer.Serialize(
            new W.WorkItemPlanningSpecification(["Score a brick hit"], ["Verify score"], [scope.Constraint()]),
            JsonSerializerOptions.Web);
        await using (var seed = new CSweetDbContext(store))
        {
            seed.AddRange(new WorkTask { Id = task, OrganizationId = org, BoardId = board, Kind = WorkItemKind.Task,
                    Status = WorkTaskStatus.Ready, PlanningSpecificationJson = Plan(writer) },
                new WorkTask { Id = peer, OrganizationId = org, BoardId = board, Kind = WorkItemKind.Task,
                    Title = note, Status = WorkTaskStatus.Ready, PlanningSpecificationJson = explicitTarget is null
                        ? null : Plan(new EvidenceWriteScope([explicitTarget], [Guid.NewGuid()])) });
            if (conflict)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => seed.SaveChangesAsync());
                Assert.Empty(await seed.CoreWorkTasks.AsNoTracking().ToListAsync());
                seed.CoreWorkTasks.Local.Single(t => t.Id == peer).Status = WorkTaskStatus.Completed;
            }
            await seed.SaveChangesAsync();
        }
        await using var db = new CSweetDbContext(store);
        var scope = await WorkEvidenceOwnership.ReadAsync(db, org, task, default);
        Assert.NotNull(scope);
        scope.VerifyChanges(["src/score.ts"]);
        Assert.Throws<InvalidOperationException>(() => scope.VerifyChanges(["src/score.tsx"]));
    }

    private static DbContextOptions<CSweetDbContext> Store() =>
        new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;

    [Theory]
    [InlineData(WorkSprintExecutionStatus.Active)]
    [InlineData(WorkSprintExecutionStatus.Paused)]
    public async Task Audit_pages_retained_pins_without_changing_work_or_disclosing_foreign_graphs(
        WorkSprintExecutionStatus openStatus)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseSqlite(connection).AddInterceptors(new SqliteRealtimeSequence()).Options);
        await db.Database.EnsureCreatedAsync();
        var org = Guid.NewGuid();
        var principal = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = principal,
            IsActive = true, EmployeeType = EmployeeType.Human };
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, ManagerOrganizationUserId = manager.Id };
        var current = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = org,
            Revision = 2, IsPublished = true, InitialStageKey = "queue" };
        current.Stages.Add(new() { Id = Guid.NewGuid(), Key = "queue", Type = WorkOrchestrationStageType.Queue });
        current.Stages.Add(new() { Id = Guid.NewGuid(), Key = "done", Type = WorkOrchestrationStageType.Terminal, IsSuccessfulTerminal = true });
        current.Transitions.Add(new() { Id = Guid.NewGuid(), FromStageKey = "queue", OutcomeCode = "ready", ToStageKey = "done" });
        var old = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = org,
            Revision = 1, IsPublished = true, InitialStageKey = "queue" };
        old.Stages.Add(new() { Id = Guid.NewGuid(), Key = "queue", Type = WorkOrchestrationStageType.Queue });
        old.Stages.Add(new() { Id = Guid.NewGuid(), Key = "done", Type = WorkOrchestrationStageType.Terminal });
        old.Transitions.Add(new() { Id = Guid.NewGuid(), FromStageKey = "queue", OutcomeCode = "other", ToStageKey = "done" });
        var foreign = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), BoardId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(), Revision = 2, Name = "Private" };
        db.AddRange(board, manager, foreign, new WorkOrchestrationPolicy { Id = Guid.NewGuid(),
            OrganizationId = org, BoardId = board.Id, PublishedRevisionId = current.Id, Revisions = [old, current] });
        var expected = new HashSet<Guid>();
        for (var i = 0; i < 30; i++)
        {
            var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
                SprintId = Guid.NewGuid(), PolicyRevisionId = i == 0 ? foreign.Id : old.Id,
                Status = i switch
                {
                    26 => WorkSprintExecutionStatus.Completed, 27 => WorkSprintExecutionStatus.Cancelled,
                    // A board can have only one active or paused execution alongside earlier reviews.
                    1 => openStatus,
                    _ => WorkSprintExecutionStatus.AwaitingAcceptance
                } };
            if (i == 28) run.BoardId = foreign.BoardId;
            if (i == 29) run.OrganizationId = foreign.OrganizationId;
            if (i < 26) expected.Add(run.Id);
            db.Add(run);
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new WorkOrchestrationService(db, TimeProvider.System);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.AuditPolicyAsync(org, board.Id, Guid.NewGuid()));
        await Assert.ThrowsAsync<WorkBoardManagerRequiredException>(() =>
            service.AuditPolicyAsync(org, foreign.BoardId, principal));
        var first = await service.AuditPolicyAsync(org, board.Id, principal);
        Assert.Equal(current.Id, first.PublishedRevisionId);
        Assert.Empty(Assert.Single(first.Revisions, r => r.PolicyRevisionId == current.Id).Errors);
        Assert.Equal(25, first.Pins.Count);
        Assert.Equal(first.Pins[^1].ExecutionId, first.NextAfterExecutionId);
        var second = await service.AuditPolicyAsync(org, board.Id, principal, first.NextAfterExecutionId);
        Assert.Single(second.Pins);
        Assert.Null(second.NextAfterExecutionId);
        Assert.True(expected.SetEquals(first.Pins.Concat(second.Pins).Select(pin => pin.ExecutionId)));
        Assert.Single(first.Pins.Concat(second.Pins), pin => pin.Status == openStatus.ToString());
        var checks = first.Revisions.Concat(second.Revisions).ToArray();
        Assert.Contains(checks, x => x.PolicyRevisionId == old.Id && x.Errors.Any(e => e.Code == "transition.missing_outcome"));
        var unresolved = Assert.Single(checks, x => x.PolicyRevisionId == foreign.Id);
        Assert.Null(unresolved.Revision);
        Assert.Equal("policy.missing_revision", Assert.Single(unresolved.Errors).Code);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.WorkOrchestrationEvents.ToArrayAsync());
        Assert.Empty(await db.AgentWorkItems.ToArrayAsync());
    }

    private sealed class Errors : ILogger<WorkOrchestrator>
    {
        public List<Exception> Failures { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (level >= LogLevel.Error && exception is not null) Failures.Add(exception);
        }
    }

    [Theory]
    [InlineData("other")]
    [InlineData("ready")]
    public async Task P2_retained_queue_and_unrelated_completed_score_review(string exit)
    {
        var options = Store();
        var org = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, Name = "Brick scoring" };
        var policy = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Name = "Retained policy", InitialStageKey = "queue", IsPublished = true, Revision = 1 };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
            IsActive = true, EmployeeType = EmployeeType.Human };
        board.ManagerOrganizationUserId = manager.Id;
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = Guid.NewGuid(), PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active,
            AssignmentSnapshotJson = "[]" };
        policy.Transitions.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id,
            FromStageKey = "queue", OutcomeCode = exit, ToStageKey = "done" });
        foreach (var (key, type) in new[] { ("done", WorkOrchestrationStageType.Terminal), ("queue", WorkOrchestrationStageType.Queue) })
        {
            policy.Stages.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, Key = key,
                Name = key, Type = type, IsSuccessfulTerminal = key == "done" });
            var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
                Identifier = key == "done" ? "SCORE-1" : "PADDLE-2", AssignmentRevision = 1 };
            var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = run.Id, WorkItemId = task.Id,
                WorkItem = task, CurrentStageKey = key, Status = WorkItemExecutionStatus.Pending };
            item.Stages.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = key, StageType = type,
                Status = WorkStageExecutionStatus.Pending, PrincipalKind = WorkOrchestrationPrincipalKind.PlatformAction });
            run.Items.Add(item);
        }
        var source = run.Items.Single(i => i.CurrentStageKey == "queue");
        var dependent = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Identifier = "BOUNCE-3", AssignmentRevision = 1 };
        dependent.Dependencies.Add(new() { WorkItemId = dependent.Id, DependsOnWorkItemId = source.WorkItemId });
        var waiting = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = dependent.Id, WorkItem = dependent,
            SprintExecutionId = run.Id, CurrentStageKey = "done", Status = WorkItemExecutionStatus.Pending };
        waiting.Stages.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = waiting.Id, StageKey = "done",
            StageType = WorkOrchestrationStageType.Terminal, Status = WorkStageExecutionStatus.Pending });
        run.Items.Add(waiting);
        await using (var seed = new CSweetDbContext(options))
        {
            seed.AddRange(board, manager, run, new WorkSprint { Id = run.SprintId, BoardId = board.Id, OrganizationId = org,
                Sequence = 1, Status = WorkSprintStatus.Active },
                new WorkOrchestrationPolicy { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
                    PublishedRevisionId = policy.Id, Revisions = [policy] });
            await seed.SaveChangesAsync();
        }
        long? scoreRevision = null;
        var log = new Errors();
        for (var i = 0; i < (exit == "ready" ? 1 : 2); i++)
        {
            await using var db = new CSweetDbContext(options);
            await new WorkOrchestrator(db, null!, null!, null!, [], TimeProvider.System, log).PulseAsync();
            db.ChangeTracker.Clear();
            var items = await db.WorkItemExecutions.Include(x => x.WorkItem).ToListAsync();
            var score = items.Single(x => x.WorkItem!.Identifier == "SCORE-1");
            Assert.Equal(WorkItemExecutionStatus.Completed, score.Status);
            scoreRevision ??= score.WorkItem!.Revision;
            Assert.Equal(scoreRevision.Value, score.WorkItem!.Revision);
            var child = items.Single(x => x.Id == waiting.Id);
            Assert.Equal(WorkItemExecutionStatus.Pending, child.Status);
            Assert.Null(child.WorkItem!.BlockReason);
            Assert.Contains("PADDLE-2", child.WorkItem.WaitingReason);
            var faults = await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.faulted").ToArrayAsync();
            if (exit == "ready")
            {
                Assert.Empty(log.Failures);
                Assert.Empty(faults);
                Assert.All(items, i => Assert.Equal("done", i.CurrentStageKey));
            }
            else
            {
                var fault = Assert.Single(faults);
                Assert.Equal(source.Id, fault.ItemExecutionId);
                Assert.Contains(policy.Id.ToString(), fault.DataJson);
                Assert.NotNull(fault.IdempotencyKey);
                Assert.Single(log.Failures);
                Assert.Equal(WorkItemExecutionStatus.Blocked, items.Single(x => x.Id == source.Id).Status);
            }
            Assert.Empty(await db.WorkExecutionAttempts.ToListAsync());
        }
        if (exit == "ready") return;
        await using var upgrade = new CSweetDbContext(options);
        var published = await upgrade.WorkOrchestrationPolicies.SingleAsync();
        var corrected = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), PolicyId = published.Id,
            OrganizationId = org, BoardId = board.Id, Name = "Corrected", InitialStageKey = "queue", Revision = 2,
            IsPublished = true, DefaultAssigneeConcurrencyLimit = 2 };
        foreach (var s in policy.Stages)
            corrected.Stages.Add(new() { Id = Guid.NewGuid(), Key = s.Key, Name = s.Name, Type = s.Type, IsSuccessfulTerminal = s.IsSuccessfulTerminal });
        corrected.Transitions.Add(new() { Id = Guid.NewGuid(), FromStageKey = "queue", OutcomeCode = "ready", ToStageKey = "done" });
        upgrade.Add(corrected);
        published.PublishedRevisionId = corrected.Id;
        await upgrade.SaveChangesAsync();
        var actor = manager.ApplicationUserId!.Value;
        var service = new WorkOrchestrationService(upgrade, TimeProvider.System);
        var pin = Assert.Single((await service.AuditPolicyAsync(org, board.Id, actor)).Pins);
        var repair = new CSweet.Contracts.WorkManagement.RepairRetainedQueueRequest(policy.Id, corrected.Id, pin.ExecutionRevision);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RepairRetainedQueueAsync(org, board.Id, run.Id, Guid.NewGuid(), repair));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.RepairRetainedQueueAsync(org, board.Id, run.Id, actor,
            repair with { ExecutionRevision = pin.ExecutionRevision - 1 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RepairRetainedQueueAsync(org, board.Id, run.Id, actor, repair));
        Assert.Equal(policy.Id, (await upgrade.WorkSprintExecutions.SingleAsync()).PolicyRevisionId);
        corrected.DefaultAssigneeConcurrencyLimit = policy.DefaultAssigneeConcurrencyLimit;
        await upgrade.SaveChangesAsync();
        upgrade.ChangeTracker.Clear();
        var receipt = await service.RepairRetainedQueueAsync(org, board.Id, run.Id, actor, repair);
        for (var n = 0; n < 4; n++)
        {
            await using var restarted = new CSweetDbContext(options);
            await new WorkOrchestrator(restarted, null!, null!, null!, [], TimeProvider.System, log).PulseAsync();
        }
        upgrade.ChangeTracker.Clear();
        Assert.Equal(receipt, await service.RepairRetainedQueueAsync(org, board.Id, run.Id, actor, repair));
        Assert.Equal(WorkSprintExecutionStatus.Completed, (await upgrade.WorkSprintExecutions.SingleAsync()).Status);
        Assert.Equal(scoreRevision, (await upgrade.CoreWorkTasks.SingleAsync(t => t.Identifier == "SCORE-1")).Revision);
        Assert.Single(await upgrade.WorkOrchestrationEvents.Where(e => e.EventType == "sprint.queue.repaired").ToArrayAsync());
        Assert.Single(await upgrade.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisites.completed").ToArrayAsync());
        Assert.Equal("other", (await upgrade.WorkOrchestrationPolicyRevisions.Include(p => p.Transitions)
            .SingleAsync(p => p.Id == policy.Id)).Transitions.Single().OutcomeCode);
        Assert.Empty(await upgrade.WorkExecutionAttempts.ToArrayAsync());
        Assert.Single(log.Failures);
    }

    [Theory]
    [InlineData(WorkItemExecutionStatus.Failed)]
    [InlineData(WorkItemExecutionStatus.Cancelled)]
    public async Task P2_stopped_prerequisite_holds_only_its_dependents_across_pages(WorkItemExecutionStatus stopped)
    {
        var options = Store();
        var org = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, Name = "Brick scoring" };
        var policy = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            InitialStageKey = "done", IsPublished = true };
        policy.Stages.Add(new() { Id = Guid.NewGuid(), Key = "done", Name = "Done",
            Type = WorkOrchestrationStageType.Terminal, IsSuccessfulTerminal = true });
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            SprintId = Guid.NewGuid(), PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active };
        var source = Guid.NewGuid();
        for (var i = 0; i <= 66; i++)
        {
            var task = new WorkTask { Id = i == 0 ? source : Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
                Identifier = $"BRICK-{i}", AssignmentRevision = 1 };
            if (i > 1) task.Dependencies.Add(new() { WorkItemId = task.Id, DependsOnWorkItemId = source });
            var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = run.Id, WorkItemId = task.Id, WorkItem = task,
                CurrentStageKey = "done", Status = i == 0 ? stopped : WorkItemExecutionStatus.Pending };
            item.Stages.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = "done",
                StageType = WorkOrchestrationStageType.Terminal, Status = i != 0 ? WorkStageExecutionStatus.Pending :
                    stopped == WorkItemExecutionStatus.Failed ? WorkStageExecutionStatus.Failed : WorkStageExecutionStatus.Cancelled });
            run.Items.Add(item);
        }
        await using (var seed = new CSweetDbContext(options))
        {
            seed.AddRange(board, policy, run);
            await seed.SaveChangesAsync();
        }
        var log = new Errors();
        for (var pass = 0; pass < 2; pass++)
        {
            await using var db = new CSweetDbContext(options);
            await new WorkOrchestrator(db, null!, null!, null!, [], TimeProvider.System, log).PulseAsync();
            var rows = await db.WorkItemExecutions.AsNoTracking().Include(i => i.WorkItem).ToArrayAsync();
            Assert.Equal(stopped, rows.Single(i => i.WorkItemId == source).Status);
            Assert.Equal("BRICK-1", Assert.Single(rows, i => i.Status == WorkItemExecutionStatus.Completed).WorkItem!.Identifier);
            var held = rows.Where(i => i.Status == WorkItemExecutionStatus.Pending).ToArray();
            Assert.Equal(65, held.Length);
            Assert.All(held, i =>
            {
                Assert.Contains("BRICK-0", i.WorkItem!.BlockReason);
                Assert.Contains("board manager", i.WorkItem.BlockReason);
                Assert.Null(i.WorkItem.WaitingReason);
            });
            Assert.Empty(log.Failures);
            Assert.Empty(await db.WorkOrchestrationEvents.ToArrayAsync());
            Assert.Empty(await db.WorkExecutionAttempts.ToArrayAsync());
        }
    }

    [Fact]
    public async Task P5_all_active_plans_are_examined_across_two_pulses_without_a_pause()
    {
        var options = Store();
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        var org = Guid.NewGuid();
        await using (var seed = new CSweetDbContext(options))
        {
            for (var i = 1; i <= 101; i++)
                seed.WorkDeliveryPlans.Add(new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = i == 101 ? Guid.NewGuid() : org,
                    WorkstreamId = Guid.NewGuid(), Name = i.ToString(), Status = "Active", CreatedAt = start.AddSeconds(i) });
            await seed.SaveChangesAsync();
        }
        var examined = new HashSet<int>();
        for (var pass = 1; pass <= 2; pass++)
        {
            await using var db = new CSweetDbContext(options);
            var seen = new HashSet<int>();
            db.ChangeTracker.Tracked += (_, e) =>
            {
                if (e.FromQuery && e.Entry.Entity is WorkDeliveryPlan p) seen.Add(int.Parse(p.Name));
            };
            await new WorkDeliveryService(db, null!, null!, TimeProvider.System).PulseAsync();
            Assert.Equal(100, seen.Count);
            Assert.Contains(101, seen);
            examined.UnionWith(seen);
            Assert.Equal(101, await db.WorkDeliveryPlans.CountAsync(p => p.Status == "Active" && p.Revision == 1));
        }
        Assert.Equal(Enumerable.Range(1, 101), examined.Order());
    }
}
