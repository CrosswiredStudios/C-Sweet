using CSweet.Infrastructure.Persistence.Migrations;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace CSweet.UnitTests;

public sealed class WorkWakePostgresTests
{
    [PostgresFact]
    public async Task Platform_event_listener_only_wakes_for_committed_due_events_and_requeues()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE"))
            { Pooling = false };
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
        await using var provider = new ServiceCollection().AddDbContext<CSweetDbContext>(
            o => o.UseNpgsql(settings.ConnectionString)).BuildServiceProvider();
        using var wake = new AgentPlatformEventWake();
        using var listener = new AgentPlatformEventListener(provider.GetRequiredService<IServiceScopeFactory>(),
            wake, NullLogger<AgentPlatformEventListener>.Instance);
        await using var writer = new NpgsqlConnection(settings.ConnectionString);
        await writer.OpenAsync();
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, writer);
            await command.ExecuteNonQueryAsync();
        }
        var migration = new WakePlatformEventDispatcher { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };
        var schema = "event_wake_" + Guid.NewGuid().ToString("N");
        await Execute($"CREATE SCHEMA {schema}; SET search_path TO {schema}");
        try
        {
            await Execute("""CREATE TEMP TABLE "AgentPlatformEventOutbox" ("Status" text, "NextAttemptAt" timestamptz)""");
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql);
            await listener.StartAsync(default);
            var timeout = TimeSpan.FromSeconds(5);
            Assert.True(await wake.WaitAsync(timeout, default)); // LISTEN established, rescan after reconnect
            await Execute("""
                BEGIN;
                INSERT INTO "AgentPlatformEventOutbox" VALUES ('Pending',now());
                ROLLBACK;
                INSERT INTO "AgentPlatformEventOutbox" VALUES ('Pending',now()+interval '1 hour'),('Published',now());
                BEGIN;
                INSERT INTO "AgentPlatformEventOutbox" SELECT 'Pending',now() FROM generate_series(1,3);
                """);
            Assert.False(await wake.WaitAsync(TimeSpan.FromMilliseconds(200), default));
            await Execute("COMMIT");
            Assert.True(await wake.WaitAsync(timeout, default));
            await Execute("""UPDATE "AgentPlatformEventOutbox" SET "Status"='Published'""");
            Assert.False(await wake.WaitAsync(TimeSpan.FromMilliseconds(200), default));
            await Execute("""UPDATE "AgentPlatformEventOutbox" SET "Status"='Pending', "NextAttemptAt"=now()""");
            Assert.True(await wake.WaitAsync(timeout, default));
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.DownOperations)).Sql);
        }
        finally
        {
            await listener.StopAsync(default);
            await Execute($"ROLLBACK; DROP SCHEMA {schema} CASCADE");
        }
    }

    [Fact]
    public async Task Concurrent_scheduler_hints_are_coalesced_and_can_be_rearmed()
    {
        using var wake = new Infrastructure.Setup.AgentScheduleWake();
        Parallel.For(0, 100, _ => wake.Signal());
        Assert.True(await wake.WaitAsync(TimeSpan.Zero, default));
        Assert.False(await wake.WaitAsync(TimeSpan.Zero, default));
        var next = wake.WaitAsync(TimeSpan.FromSeconds(1), default);
        wake.Signal();
        Assert.True(await next);
    }

    [PostgresFact]
    public async Task Runtime_wakes_follow_committed_demand_and_confirmed_capacity_release()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE"))
            { Pooling = false };
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
        await using var reader = new NpgsqlConnection(settings.ConnectionString);
        await using var writer = new NpgsqlConnection(settings.ConnectionString);
        await reader.OpenAsync();
        await writer.OpenAsync();
        var migration = new WakeAgentScheduler { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, writer);
            await command.ExecuteNonQueryAsync();
        }
        await using (var listen = new NpgsqlCommand("LISTEN csweet_agent_ready", reader)) await listen.ExecuteNonQueryAsync();
        var schema = "wake_" + Guid.NewGuid().ToString("N");
        await Execute($"CREATE SCHEMA {schema}; SET search_path TO {schema}");
        try
        {
            await Execute("""
                CREATE TEMP TABLE "AgentWorkItems" ("Status" text, "AvailableAt" timestamptz, "DeadlineAt" timestamptz);
                CREATE TEMP TABLE "AgentRuntimeInstances" ("Status" text);
                """);
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql);
            await Execute("""
                BEGIN;
                INSERT INTO "AgentWorkItems" VALUES ('Pending',now(),now()+interval '1 hour');
                ROLLBACK;
                INSERT INTO "AgentRuntimeInstances" VALUES ('Running');
                UPDATE "AgentRuntimeInstances" SET "Status"='Stopping';
                INSERT INTO "AgentWorkItems" VALUES ('Pending',now()+interval '1 minute',now()+interval '1 hour');
                BEGIN;
                INSERT INTO "AgentWorkItems" SELECT 'Pending',now(),now()+interval '1 hour' FROM generate_series(1,3);
                """);
            Assert.False(await reader.WaitAsync(200));
            foreach (var sql in new[] { "COMMIT", """UPDATE "AgentWorkItems" SET "AvailableAt"=now()""",
                         """UPDATE "AgentRuntimeInstances" SET "Status"='Cancelled'""" })
            {
                await Execute(sql);
                Assert.True(await reader.WaitAsync(3000));
                Assert.False(await reader.WaitAsync(100));
            }
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.DownOperations)).Sql);
        }
        finally { await Execute($"DROP SCHEMA {schema} CASCADE"); }
    }

    [PostgresFact]
    public async Task OnlyCommittedStageResultsRepliesAndEventsWakeAnotherConnection()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE"))
            { Pooling = false };
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
        await using var reader = new NpgsqlConnection(settings.ConnectionString);
        await using var writer = new NpgsqlConnection(settings.ConnectionString);
        await reader.OpenAsync();
        await writer.OpenAsync();
        var migration = new WakeWorkOrchestration { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };
        var signals = new List<string>();
        reader.Notification += (_, e) => signals.Add(e.Channel);
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, writer);
            await command.ExecuteNonQueryAsync();
        }
        await using (var listen = new NpgsqlCommand("LISTEN csweet_work_ready", reader)) await listen.ExecuteNonQueryAsync();
        var schema = "wake_" + Guid.NewGuid().ToString("N");
        await Execute($"CREATE SCHEMA {schema}; SET search_path TO {schema}");
        try
        {
            await Execute("""
                CREATE TEMP TABLE "AgentWorkItems" ("Status" text, "SourceType" text);
                CREATE TEMP TABLE "WorkItemComments" ("Kind" text);
                CREATE TEMP TABLE "WorkOrchestrationEvents" ("Id" int);
                INSERT INTO "AgentWorkItems" VALUES ('Leased','WorkStageExecution');
                """);
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql);
            await Execute("""
                BEGIN;
                UPDATE "AgentWorkItems" SET "Status" = 'Completed';
                ROLLBACK;
                INSERT INTO "WorkItemComments" VALUES ('discussion.request');
                BEGIN;
                UPDATE "AgentWorkItems" SET "Status" = 'Completed';
                """);
            Assert.False(await reader.WaitAsync(200));
            foreach (var sql in new[] { "COMMIT", """INSERT INTO "WorkItemComments" VALUES ('discussion.reply')""",
                         """INSERT INTO "WorkOrchestrationEvents" VALUES (1), (2)""" })
            {
                await Execute(sql);
                Assert.True(await reader.WaitAsync(3000));
                Assert.Equal("csweet_work_ready", Assert.Single(signals));
                signals.Clear();
            }
            await Execute(Assert.IsType<SqlOperation>(Assert.Single(migration.DownOperations)).Sql);
        }
        finally { await Execute($"DROP SCHEMA {schema} CASCADE"); }
    }

    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_COMPUTE_TEST_DATABASE")))
                Skip = "Set CSWEET_COMPUTE_TEST_DATABASE for isolated PostgreSQL tests.";
        }
    }
}
