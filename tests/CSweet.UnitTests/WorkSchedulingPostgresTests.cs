using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CSweet.UnitTests;

[Trait("Category", "AgentHarness")]
public sealed class WorkSchedulingPostgresTests
{
    internal sealed class PostgresAttribute : TheoryAttribute
    {
        public PostgresAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_P2_DATABASE")))
                Skip = "Requires an isolated local PostgreSQL server.";
        }
    }

    internal sealed class Database : IAsyncDisposable
    {
        private readonly NpgsqlConnectionStringBuilder settings =
            new(Environment.GetEnvironmentVariable("CSWEET_P2_DATABASE"));
        private readonly string name = "schedule_test_" + Guid.NewGuid().ToString("N");
        public DbContextOptions<CSweetDbContext> Options => new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql(settings.ConnectionString).Options;
        public CSweetDbContext Open() => new(Options);

        public async Task CreateAsync()
        {
            Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
            settings.Database = name;
            settings.Pooling = false;
            await using var db = Open();
            await db.Database.EnsureCreatedAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (settings.Database != name) return;
            await using var db = Open();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<WorkDeliveryPlan[]> SeedAsync(CSweetDbContext db, int count)
    {
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        var plans = new List<WorkDeliveryPlan>();
        foreach (var size in new[] { count - 1, 1 })
        {
            var org = new Organization { Id = Guid.NewGuid(), Name = "Arcade", Status = OrganizationStatus.Active };
            var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Manager" };
            var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, Name = "Brick scoring" };
            db.AddRange(org, manager, project);
            for (var n = 0; n < size; n++)
            {
                var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org.Id, WorkstreamId = project.Id,
                    ManagerOrganizationUserId = manager.Id, Status = "Active", Name = $"Build {plans.Count}",
                    CreatedAt = start.AddSeconds(plans.Count) };
                db.Add(plan);
                plans.Add(plan);
            }
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return plans.ToArray();
    }

    [Postgres]
    [InlineData(101)]
    [InlineData(1001)]
    public async Task Active_prefix_cannot_hide_the_last_business_or_a_peer_after_restart(int count)
    {
        await using var database = new Database();
        await database.CreateAsync();
        await using var seed = database.Open();
        var plans = await SeedAsync(seed, count);
        for (int pass = 1; pass <= (count + 99) / 100; pass++)
        {
            await using var host = database.Open();
            await host.Database.OpenConnectionAsync(); // one fresh connection per page
            await new WorkDeliveryService(host, null!, null!, TimeProvider.System).PulseAsync();
            var turns = await seed.WorkDeliveryPlans.AsNoTracking()
                .Where(p => EF.Property<DateTimeOffset?>(p, "ExaminedAt") != null)
                .Select(p => p.Id).ToListAsync();
            Assert.Contains(plans[^1].Id, turns);
            Assert.InRange(turns.Count, Math.Min(count, pass * 99 + 1), pass * 100);
        }
        Assert.Equal(count, await seed.WorkDeliveryPlans.CountAsync(p => p.Status == "Active" && p.Revision == 1));
        Assert.Empty(await seed.WorkExecutionAttempts.ToListAsync());
    }

    [Postgres]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_one_host_can_claim_and_stale_release_cannot_undo_recovery(bool pause)
    {
        await using var database = new Database();
        await database.CreateAsync();
        await using var db = database.Open();
        var plan = (await SeedAsync(db, 2))[0];
        await using var peer = database.Open();
        var left = new WorkSchedule(db, TimeProvider.System, true);
        var right = new WorkSchedule(peer, TimeProvider.System, true);
        var visit = (await left.PageAsync(false, default)).Single(v => v.Id == plan.Id);
        var winners = await Task.WhenAll(left.ClaimAsync(visit, default), right.ClaimAsync(visit, default));
        Assert.Single(winners, won => won);
        Assert.DoesNotContain(await right.PageAsync(true, default), v => v.Id == plan.Id);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"WorkDeliveryPlans\" SET \"ScheduleExpiresAt\" = now() - interval '1 second' WHERE \"Id\" = {plan.Id}");
        var retry = (await right.PageAsync(false, default)).Single(v => v.Id == plan.Id);
        Assert.Equal(visit.Generation + 1, retry.Generation);
        if (pause)
        {
            await db.CoreOrganizations.Where(o => o.Id == plan.OrganizationId)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, OrganizationStatus.Paused));
            Assert.False(await right.ClaimAsync(retry, default));
            Assert.DoesNotContain(await left.PageAsync(true, default), v => v.Id == plan.Id);
            return;
        }
        Assert.True(await right.ClaimAsync(retry, default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => left.RequireCurrentAsync(visit, default));
        await right.RequireCurrentAsync(retry, default);
        await left.FinishAsync(visit, true, default);
        Assert.DoesNotContain(await left.PageAsync(true, default), v => v.Id == plan.Id);
        await right.FinishAsync(retry, false, default);
        Assert.DoesNotContain(await left.PageAsync(false, default), v => v.Id == plan.Id);
        Assert.Contains(await left.PageAsync(true, default), v => v.Id == plan.Id);
    }
    [Postgres]
    [InlineData("global")]
    [InlineData("business")]
    [InlineData("board")]
    [InlineData("stage")]
    [InlineData("worker")]
    [InlineData("column")]
    public async Task Simultaneous_capacity_release_allows_one_durable_permit(string limit)
    {
        await using var database = new Database();
        await database.CreateAsync();
        await using var db = database.Open();
        var plans = await SeedAsync(db, 3);
        var board = Guid.NewGuid();
        var worker = Guid.NewGuid();
        var policy = new WorkOrchestrationPolicyRevision
        {
            GlobalConcurrencyLimit = limit == "global" ? 1 : 8,
            OrganizationConcurrencyLimit = limit == "business" ? 1 : 8,
            BoardConcurrencyLimit = limit == "board" ? 1 : 8,
            DefaultStageConcurrencyLimit = limit == "stage" ? 1 : 8,
            DefaultAssigneeConcurrencyLimit = 1
        };
        if (limit == "column")
        {
            var column = new WorkBoardColumn { Id = Guid.NewGuid(), BoardId = board, Name = "Review",
                WipPolicy = WorkBoardWipPolicy.HardLimit, WipLimit = 1 };
            db.Add(new WorkBoard { Id = board, OrganizationId = plans[0].OrganizationId, Key = "BRICK",
                Name = "Review", Columns = [column] });
            foreach (var key in new[] { "review", "verification" })
                policy.Stages.Add(new WorkOrchestrationStage { Id = Guid.NewGuid(), Key = key, ColumnId = column.Id });
        }
        var stages = plans.Select((plan, i) => new WorkStageExecution
        {
            Id = Guid.NewGuid(), StageKey = limit == "column" && i == 2 ? "verification" : "review",
            Status = i == 0 ? WorkStageExecutionStatus.Running : WorkStageExecutionStatus.Pending,
            AgentInstallationId = limit == "worker" ? worker : Guid.NewGuid(),
            DeliveryExecution = new WorkDeliveryExecution
            {
                Id = Guid.NewGuid(), BoardId = board, PlanId = limit == "global" ? plan.Id : plans[0].Id,
                ScopeRevision = 1, Scope = $"Test-{i}", CurrentStageKey = "review"
            }
        }).ToArray();
        db.AddRange(stages);
        await db.SaveChangesAsync();
        var org = plans[0].OrganizationId;
        Assert.False(await new WorkCapacity(db).AvailableAsync(org, board, stages[1], policy, default));
        stages[0].Status = WorkStageExecutionStatus.Completed;
        await db.SaveChangesAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        async Task<bool> AdmitAsync(Guid id)
        {
            await using var host = database.Open();
            await using var tx = await host.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            try
            {
                var stage = await host.WorkStageExecutions.SingleAsync(s => s.Id == id);
                Assert.True(await new WorkCapacity(host).AvailableAsync(org, board, stage, policy, default));
                if (Interlocked.Increment(ref arrivals) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(timeout.Token);
                stage.Status = WorkStageExecutionStatus.Dispatching;
                host.WorkExecutionAttempts.Add(new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = id,
                    Attempt = 1, Status = WorkExecutionAttemptStatus.Pending, IdempotencyKey = id.ToString() });
                await host.SaveChangesAsync();
                await tx.CommitAsync();
                return true;
            }
            catch (Exception ex) when (ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
            {
                return false;
            }
        }
        var won = await Task.WhenAll(AdmitAsync(stages[1].Id), AdmitAsync(stages[2].Id));
        Assert.Single(won, x => x);
        var winner = await db.WorkStageExecutions.AsNoTracking().SingleAsync(s => s.Status == WorkStageExecutionStatus.Dispatching);
        Assert.Equal(winner.Id, (await db.WorkExecutionAttempts.SingleAsync()).StageExecutionId);
    }

    [Postgres]
    [InlineData(true)]
    public async Task A_locked_tenant_cannot_delay_the_other_business_and_is_revisited_after_release(bool delivery)
    {
        await using var database = new Database();
        await database.CreateAsync();
        await using var db = database.Open();
        var plans = await SeedAsync(db, 2);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped(_ => database.Open());
        services.AddScoped(p => new WorkDeliveryService(p.GetRequiredService<CSweetDbContext>(), null!, null!, TimeProvider.System));
        services.AddScoped<WorkPulse>();
        await using var provider = services.BuildServiceProvider(true);

        async Task PulseAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            var pulse = scope.ServiceProvider.GetRequiredService<WorkPulse>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await pulse.RunAsync(WorkLane.Delivery, true, timeout.Token);
        }

        await using (var blocked = database.Open())
        await using (var tx = await blocked.Database.BeginTransactionAsync())
        {
            await blocked.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"WorkDeliveryPlans\" WHERE \"Id\" = {plans[0].Id} FOR UPDATE");
            await PulseAsync();
            var due = await new WorkSchedule(db, TimeProvider.System, delivery).PageAsync(false, default);
            Assert.Equal(plans[0].Id, Assert.Single(due).Id);
            await tx.RollbackAsync();
        }
        await PulseAsync();
        Assert.Equal(2, await db.WorkDeliveryPlans.CountAsync(p => EF.Property<DateTimeOffset?>(p, "ExaminedAt") != null));
    }
}
