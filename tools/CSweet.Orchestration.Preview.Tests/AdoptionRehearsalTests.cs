using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace CSweet.Orchestration.Preview.Tests;

[Trait("Category", "AgentHarness")]
public sealed class AdoptionRehearsalTests
{
    [Fact]
    public async Task Restore_retains_owner_choice_work_and_receipts_and_replay_does_not_publish_twice()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_P2_DATABASE"));
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
        settings.Pooling = false;
        var source = "preview_" + Guid.NewGuid().ToString("N");
        var copy = "restore_" + Guid.NewGuid().ToString("N");
        CSweetDbContext Open(string name) => new(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = name }.ConnectionString).Options);
        async Task<AdoptionSnapshot> Read(string name, Guid id)
        {
            await using var db = Open(name);
            var snapshot = await AdoptionSnapshot.ReadAsync(db, id, default);
            Assert.Empty(db.ChangeTracker.Entries());
            return snapshot;
        }

        var org = Guid.NewGuid();
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true, DisplayName = "Owner" };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Arcade", Outcome = "Score persists",
            AccountableManagerOrganizationUserId = manager.Id, Status = WorkstreamStatus.Active };
        var task = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Title = "private text", Revision = 17,
            AssignmentRevision = 5, WaitingOnOrganizationUserId = manager.Id };
        var other = Guid.NewGuid();
        ReconcileWorkOutcomesRequest command;
        await using var first = Open(source);
        await using var restored = Open(copy);
        try
        {
            await first.Database.EnsureCreatedAsync();
            first.AddRange(new Organization { Id = org, Name = "Arcade" }, manager, project, task,
                new Organization { Id = other, Name = "Other" },
                new WorkTask { Id = Guid.NewGuid(), OrganizationId = other, Title = "foreign", Revision = 49 },
                new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project.Id,
                    Summary = "private choice", SelectedOptionId = "keep", Revision = 3 });
            await first.SaveChangesAsync();
            var service = new WorkOutcomeService(first, TimeProvider.System);
            var page = await service.ReadAsync(project, new(project.Id), true, default);
            command = new(project.Id, page.Basis, [new(Assert.Single(page.Outcomes).Key, "Waiting for score evidence")], "score");
            Assert.True((await service.ReconcileAsync(org, manager.Id, command, default)).Applied);
            var before = await Read(source, org);
            Assert.Equal("owner", Assert.Single(before.Work).Wait);
            Assert.DoesNotContain("private", JsonSerializer.Serialize(before));
            Assert.Single((await Read(source, other)).Work, t => t.Revision == 49);
            Assert.Throws<InvalidDataException>(() => before.Differences(before with { Organization = other }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Read(source, Guid.NewGuid()));
            Assert.Empty(before.Differences(await Read(source, org)));

            // Only generated local database names are used. No live business, schema reset or downgrade.
            await using (var admin = new NpgsqlConnection(settings.ConnectionString))
            {
                await admin.OpenAsync();
                await using var clone = new NpgsqlCommand($"CREATE DATABASE {copy} TEMPLATE {source}", admin);
                await clone.ExecuteNonQueryAsync();
            }
            first.Entry(task).Property(t => t.AssignmentRevision).CurrentValue++;
            await first.SaveChangesAsync();
            Assert.Equal(["WorkTask"], before.Differences(await Read(source, org)));
            var rollback = await Read(copy, org);
            Assert.Empty(before.Differences(rollback));
            Assert.Equal(1, rollback.Sections["WorkstreamDecisionRecord"].Count);
            Assert.Equal(1, rollback.Sections["DurableMutationReceipt"].Count);
            Assert.Equal(1, rollback.Sections["AgentPlatformEventOutboxItem"].Count);
            var resumed = new WorkOutcomeService(restored, TimeProvider.System);
            Assert.True((await resumed.ReconcileAsync(org, manager.Id, command, default)).Applied);
            Assert.Empty(before.Differences(await Read(copy, org)));
        }
        finally
        {
            await restored.Database.EnsureDeletedAsync();
            await first.Database.EnsureDeletedAsync();
        }
    }
}
