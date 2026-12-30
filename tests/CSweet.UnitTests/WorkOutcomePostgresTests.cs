using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.UnitTests;

[Trait("Category", "AgentHarness")]
public sealed class WorkOutcomePostgresTests
{
    [WorkSchedulingPostgresTests.Postgres]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_managers_publish_one_revision_and_one_wake(bool sameCommand)
    {
        await using var database = new WorkSchedulingPostgresTests.Database();
        await database.CreateAsync();
        var org = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true, DisplayName = "Owner" };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Arcade", Outcome = "Score persists",
            AccountableManagerOrganizationUserId = manager.Id, Status = WorkstreamStatus.Active };
        await using var db = database.Open();
        db.AddRange(new Organization { Id = org, Name = "Arcade" }, manager, project);
        await db.SaveChangesAsync();
        var service = new WorkOutcomeService(db, TimeProvider.System);
        var page = await service.ReadAsync(project, new(project.Id), true, default);
        var key = Assert.Single(page.Outcomes).Key;
        var command = new ReconcileWorkOutcomesRequest(project.Id, page.Basis, [new(key, "Waiting for score evidence")], "score");
        async Task<WorkOutcomeReceipt> Publish(ReconcileWorkOutcomesRequest request)
        {
            await using var connection = database.Open();
            return await new WorkOutcomeService(connection, TimeProvider.System).ReconcileAsync(org, manager.Id, request, default);
        }
        var receipts = await Task.WhenAll(Publish(command), Publish(sameCommand ? command :
            command with { IdempotencyKey = "controls", Changes = [new(key, "Needs a separate check")] }));
        Assert.Equal(sameCommand ? 2 : 1, receipts.Count(r => r.Applied));
        Assert.All(receipts, r => Assert.Equal(1, r.Basis.CoverageRevision));
        Assert.Equal(1, await db.DurableMutationReceipts.CountAsync());
        Assert.Equal(1, await db.AgentPlatformEventOutbox.CountAsync());
        Assert.Equal(1, await db.WorkOutcomeRecords.CountAsync(r => r.Key == key));
        var current = Assert.Single((await service.ReadAsync(project, new(project.Id), true, default)).Outcomes);
        Assert.Equal(1, current.CoverageRevision);
        Assert.Equal("Unverified", current.Status);
    }

    [WorkSchedulingPostgresTests.Postgres]
    [InlineData("20261229170000_FairWorkScheduling")]
    public async Task Additive_migration_replays_without_rewriting_an_existing_project(string previous)
    {
        await using var database = new WorkSchedulingPostgresTests.Database();
        await database.CreateAsync();
        await using var db = database.Open();
        Assert.False(db.Database.HasPendingModelChanges());
        const string current = "20261229190000_RequiredOutcomes";
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), Name = "Controls",
            Outcome = "Controls support a keyboard", Revision = 7 };
        db.AddRange(new Organization { Id = project.OrganizationId, Name = "Studio" }, project);
        await db.SaveChangesAsync();
        var migrator = db.GetService<IMigrator>();
        var history = db.GetService<IHistoryRepository>();
        await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
        await db.Database.ExecuteSqlRawAsync(migrator.GenerateScript(current, previous));
        var script = migrator.GenerateScript(previous, current, MigrationsSqlGenerationOptions.Idempotent);
        await db.Database.ExecuteSqlRawAsync(script);
        await db.Database.ExecuteSqlRawAsync(script);
        db.ChangeTracker.Clear();
        var existing = await db.Workstreams.SingleAsync();
        Assert.Equal(7, existing.Revision);
        var page = await new WorkOutcomeService(db, TimeProvider.System).ReadAsync(existing, new(project.Id), true, default);
        Assert.Equal(project.Outcome, Assert.Single(page.Outcomes).Statement);
        Assert.Empty(db.WorkOutcomeRecords);
    }
}
