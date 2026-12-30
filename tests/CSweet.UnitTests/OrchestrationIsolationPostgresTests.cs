using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CSweet.UnitTests;

public sealed class OrchestrationIsolationPostgresTests
{
    private sealed class LocalPostgresAttribute : FactAttribute
    {
        public LocalPostgresAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_P2_DATABASE")))
                Skip = "Set CSWEET_P2_DATABASE to the local disposable PostgreSQL test server.";
        }
    }

    private sealed class Errors : ILogger<WorkOrchestrator>
    {
        public System.Collections.Concurrent.ConcurrentQueue<Exception> Failures { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (level >= LogLevel.Error && exception != null) Failures.Enqueue(exception);
        }
    }

    [LocalPostgres]
    public async Task P2_rollback_keeps_the_sibling_and_two_hosts_close_the_recovered_sprint_only_once()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_P2_DATABASE"));
        Assert.Contains(settings.Host, new[] { "127.0.0.1", "::1", "localhost" });
        settings.Database = "orchestration_isolation_" + Guid.NewGuid().ToString("N");
        settings.Pooling = false;
        CSweetDbContext Open() => new(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql(settings.ConnectionString).Options);
        await using var owner = Open();
        try
        {
            await owner.Database.EnsureCreatedAsync();
            var org = new Organization { Id = Guid.NewGuid(), Name = "Arcade", Status = OrganizationStatus.Active };
            var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org.Id, Name = "Brick scoring", Key = "GAME" };
            var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = org.Id, BoardId = board.Id,
                Status = WorkSprintStatus.Active, Sequence = 1, Name = "Score" };
            var definition = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), BoardId = board.Id,
                OrganizationId = org.Id, Name = "Approved", Revision = 1, InitialStageKey = "done", IsPublished = true };
            definition.Stages.Add(new() { Id = Guid.NewGuid(), Key = "done", Name = "Done",
                Type = WorkOrchestrationStageType.Terminal, IsSuccessfulTerminal = true });
            var policy = new WorkOrchestrationPolicy { Id = Guid.NewGuid(), BoardId = board.Id, OrganizationId = org.Id,
                Revisions = [definition], PublishedRevisionId = definition.Id };
            var run = new WorkSprintExecution { Id = Guid.NewGuid(), SprintId = sprint.Id, BoardId = board.Id,
                OrganizationId = org.Id, PolicyRevisionId = definition.Id, Status = WorkSprintExecutionStatus.Active };
            for (var i = 1; i <= 2; i++)
            {
                var ticket = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org.Id, BoardId = board.Id, SprintId = sprint.Id,
                    Identifier = $"GAME-{i}", IdentifierSequence = i, Title = $"Brick score {i}", AssignmentRevision = 1,
                    Status = WorkTaskStatus.Assigned };
                var item = new WorkItemExecution { Id = i == 1 ? Guid.Parse("10000000-0000-0000-0000-000000000001")
                    : Guid.Parse("20000000-0000-0000-0000-000000000002"), WorkItemId = ticket.Id, WorkItem = ticket,
                    SprintExecutionId = run.Id, CurrentStageKey = "done", Status = WorkItemExecutionStatus.Pending };
                item.Stages.Add(new() { Id = Guid.NewGuid(), StageType = WorkOrchestrationStageType.Terminal, StageKey = "done",
                    PrincipalKind = WorkOrchestrationPrincipalKind.PlatformAction, Status = WorkStageExecutionStatus.Pending });
                run.Items.Add(item);
            }
            owner.AddRange(org, board, sprint, policy, run);
            await owner.SaveChangesAsync();
            owner.ChangeTracker.Clear();

            // A deferred trigger fails the actual COMMIT, after all associated writes.
            // PostgreSQL sequences survive rollback, so the next pulse can recover.
            var first = run.Items.First();
            var sql = $$"""
                CREATE SEQUENCE fail_once;
                CREATE FUNCTION fail_first_completion() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Id" = '{{first.Id}}' AND NEW."Status" = 'Completed' AND nextval('fail_once') = 1 THEN
                        RAISE EXCEPTION 'Injected completion rollback';
                    END IF;
                    RETURN NULL;
                END; $$;
                CREATE CONSTRAINT TRIGGER fail_commit AFTER UPDATE ON "WorkItemExecutions"
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION fail_first_completion();
                """;
            await owner.Database.ExecuteSqlRawAsync(sql);
            var errors = new Errors();
            Task Pulse(CSweetDbContext db) =>
                new WorkOrchestrator(db, null!, null!, null!, [], TimeProvider.System, errors).PulseAsync();
            await using (var worker = Open()) await Pulse(worker);
            Assert.True(errors.Failures.Count == 1 && errors.Failures.Single().ToString().Contains("Injected completion rollback"),
                string.Join("\n", errors.Failures.Select(x => x.ToString())));
            errors.Failures.Clear();
            var pending = await owner.WorkItemExecutions.AsNoTracking().SingleAsync(i => i.Id == first.Id);
            Assert.Equal(WorkItemExecutionStatus.Pending, pending.Status);
            Assert.Single(await owner.WorkItemExecutions.AsNoTracking().Where(i => i.Status == WorkItemExecutionStatus.Completed).ToArrayAsync());
            Assert.Empty(await owner.WorkOrchestrationEvents.ToArrayAsync());
            var firstHints = await owner.ApplicationRealtimeOutbox.AsNoTracking().Select(e => e.DataJson).ToArrayAsync();
            Assert.DoesNotContain(firstHints, hint => hint.Contains(first.WorkItemId.ToString()));
            Assert.Contains(firstHints, hint => hint.Contains(run.Items.Last().WorkItemId.ToString()));
            await using var left = Open();
            await using var right = Open();
            await left.Database.OpenConnectionAsync();
            await right.Database.OpenConnectionAsync();
            await Task.WhenAll(Pulse(left), Pulse(right));
            await Task.WhenAll(Pulse(right), Pulse(left));
            Assert.Empty(errors.Failures);
            Assert.Equal(WorkSprintExecutionStatus.Completed, (await owner.WorkSprintExecutions.SingleAsync()).Status);
            Assert.Equal(WorkSprintStatus.Completed, (await owner.WorkSprints.SingleAsync()).Status);
            Assert.Single(await owner.WorkSprintSnapshots.ToArrayAsync());
            Assert.Single(await owner.WorkOrchestrationEvents.Where(e => e.EventType == "sprint.execution.completed").ToArrayAsync());
            var hints = await owner.ApplicationRealtimeOutbox.AsNoTracking().Select(e => e.DataJson).ToArrayAsync();
            Assert.Single(hints, h => h.Contains("sprint.completed"));
            foreach (var item in run.Items) Assert.Single(hints, h => h.Contains(item.WorkItemId.ToString()));
            Assert.Empty(await owner.WorkExecutionAttempts.ToArrayAsync());
        }
        finally { await owner.Database.EnsureDeletedAsync(); }
    }
}
