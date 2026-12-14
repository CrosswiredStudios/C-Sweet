using CSweet.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace CSweet.UnitTests;

public sealed class WorkWakePostgresTests
{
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
