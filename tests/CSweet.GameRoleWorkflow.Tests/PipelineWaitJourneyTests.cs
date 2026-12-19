extern alias Director;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Game = Director::CSweet.Agent.Director.VideoGame;
using Pipeline = CSweet.Domain.WorkManagement.ProjectPipeline;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class PipelineWaitJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("retained")]
    [InlineData("rolling-upgrade")]
    [InlineData("next-review")]
    [InlineData("already-active")]
    [InlineData("expired")]
    [InlineData("source-only")]
    public async Task Supervisor_tracks_pipeline_before_a_plan_and_finishes_once_after_restart(string scenario)
        => await RunAsync(scenario);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("revoked")]
    [InlineData("defer-revoked")]
    [InlineData("claim-revoked")]
    [InlineData("truncated")]
    [InlineData("another-claim")]
    [InlineData("human-revision")]
    [InlineData("unrelated-denial")]
    public async Task Recovery_preserves_unrelated_or_unverifiable_stops(string scenario)
        => await RunAsync(scenario, mustRemainBlocked: true);

    private static async Task RunAsync(string scenario, bool mustRemainBlocked = false)
    {
        var name = "pipeline_wait_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<CSweetDbContext>();
        if (Environment.GetEnvironmentVariable("CSWEET_PERSONAL_TODO_TEST_POSTGRES") is { Length: > 0 } server)
        {
            var connection = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false };
            Assert.Contains(connection.Host, new[] { "localhost", "127.0.0.1", "::1" });
            options.UseNpgsql(connection.ConnectionString);
        }
        else options.UseInMemoryDatabase(name);
        await using var db = new CSweetDbContext(options.Options);
        await db.Database.EnsureCreatedAsync();
        try { await ExerciseAsync(db, options.Options, scenario, mustRemainBlocked); }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static async Task ExerciseAsync(CSweetDbContext db, DbContextOptions<CSweetDbContext> options,
        string scenario, bool mustRemainBlocked)
    {
        var org = new Organization { Id = Guid.NewGuid(), Name = "Studio" };
        var project = Guid.NewGuid();
        var source = new AgentPackageSource { Id = Guid.NewGuid(), RepositoryUrl = "https://example.test/director" };
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), PackageSourceId = source.Id,
            AgentId = "director", Version = "1.0.0", ManifestJson = "{}" };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), InstallationKey = Guid.NewGuid(),
            PackageVersionId = package.Id, BusinessId = org.Id.ToString() };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Manager",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true };
        var supervisor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Supervisor",
            EmployeeType = EmployeeType.Agent, IsActive = true, AgentInstallationId = installation.Id,
            ReportsToOrganizationUserId = manager.Id };
        db.AddRange(org, source, package, installation, manager, supervisor,
            new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
                RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Read,
                    PersonalTodoCapabilities.Defer, PersonalTodoCapabilities.Claim }) },
            new Workstream { Id = project, OrganizationId = org.Id, Name = "New project", Status = WorkstreamStatus.Approved,
                AccountableManagerOrganizationUserId = manager.Id },
            new WorkstreamSupervisionAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id,
                WorkstreamId = project, SupervisorOrganizationUserId = supervisor.Id, RoleKey = "supervisor" });
        await db.SaveChangesAsync();
        var actor = new PersonalTodoActor(supervisor.Id, installation.Id);
        var work = new PersonalTodoService(db, TimeProvider.System);
        await work.ReconcileAsync();
        var card = await work.AddAsync(org.Id, actor, new("Track setup", null, WorkPriorities.Medium, null,
            "track-project", CorrelationId: $"creative-production-decision:pipeline:{project:N}:pitch")
            { WorkContext = new(WorkstreamId: project) });
        var wake = new PersonalTodoAvailableEvent(supervisor.Id, card.BoardId, card.Id);
        var first = Guid.NewGuid();
        var completions = 0;
        DeferPersonalTodoItemRequest? rejected = null;

        async Task DeliverAsync(CSweetDbContext context, Guid eventId, bool legacy = false)
        {
            var service = new PersonalTodoService(context, TimeProvider.System);
            var runtime = new AgentTestRuntime();
            var digest = new string('a', 64);
            new OperatingStateFixture(runtime).Seed($"{Game.VideoGameDirectorAgent.StateKey}:workstream:{project:N}",
                new Game.GameDirectorOperatingState { WorkstreamId = project,
                    AcceptedVision = new(1, digest, "Pitch", Guid.NewGuid(), Guid.NewGuid(), digest,
                        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow) });
            runtime.RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim, async (r, ct) =>
            {
                if (context.Database.IsRelational()) return await service.ClaimAsync(org.Id, actor, r, ct);
                // EF InMemory lacks ExecuteUpdate. The PostgreSQL run uses the real compare-and-set claim.
                var row = await context.CoreWorkTasks.SingleAsync(t => t.Id == card.Id, ct);
                if (row.Status != WorkTaskStatus.Ready) return new(null);
                row.Status = WorkTaskStatus.Running;
                row.ClaimEventId = r.EventId;
                row.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
                row.Revision++;
                AgentTicketFeedback.RecordClaim(context, row, installation.Id, r.EventId, DateTimeOffset.UtcNow);
                await context.SaveChangesAsync(ct);
                return new(card with { Revision = row.Revision, Status = PersonalTodoStatuses.Running });
            });
            runtime.RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read, async (r, ct) =>
            {
                Assert.True(await ProjectPipelines.CanReadAsync(context, org.Id, r.WorkstreamId, supervisor.Id, ct));
                return await ProjectPipelines.ReadAsync(context, org.Id, r.WorkstreamId, ct);
            });
            runtime.RegisterCapability<DeferPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Defer, async (r, ct) =>
            {
                Assert.Equal(new PersonalTodoDependency(ProjectPipelineCapabilities.Changed, project, "missing"), r.Dependency);
                if (!legacy) return await service.DeferAsync(org.Id, actor, r, ct);
                rejected = r;
                return card;
            });
            runtime.RegisterCapability<CompletePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Complete, async (r, ct) =>
            {
                completions++;
                return await service.CompleteAsync(org.Id, actor, r, ct);
            });
            var result = await new AgentTestHost(new Game.VideoGameDirectorAgent(), runtime)
                .DeliverEventAsync(PersonalTodoEvents.Available, wake, eventId);
            Assert.True(result.Succeeded, result.Error);
        }

        void Activate(CSweetDbContext context) => context.Add(new Pipeline { Id = Guid.NewGuid(), WorkstreamId = project,
            OrganizationId = org.Id, RepositoryId = Guid.NewGuid(), ActorId = supervisor.Id, InstallationId = installation.Id,
            Revision = 1, Status = "Active", Engine = ProjectPipelines.RepositoryEngine, Specification = "{}" });
        var retained = mustRemainBlocked || scenario is "retained" or "already-active" or "rolling-upgrade" or "expired" or "next-review";
        const string error = "agent-failure:v1;code=platform.capability.denied;retryable=false;capability=work.personal-todo.defer.v1";
        await DeliverAsync(db, first, retained);
        if (retained)
        {
            var request = Assert.IsType<DeferPersonalTodoItemRequest>(rejected);
            if (scenario == "another-claim") request = request with { EventId = Guid.NewGuid() };
            var row = await db.CoreWorkTasks.SingleAsync(x => x.Id == card.Id);
            var now = DateTimeOffset.UtcNow;
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org.Id, IdentityVerified = true,
                ActorInstallationId = installation.Id, EventType = "agent.capability.executed", Outcome = "Failed",
                PayloadTruncated = scenario == "truncated", OccurredAt = now,
                ErrorMessage = scenario == "unrelated-denial" ? "Grant revoked." : "The waiting employee must manage this project's delivery plan.",
                PayloadPreview = JsonSerializer.Serialize(new { arguments = request }, JsonSerializerOptions.Web) });
            Assert.False(await AgentTicketFeedback.RecordFailureAsync(db, row, installation.Id, "first", error, false, now, default, awaitingManager: true));
            await db.SaveChangesAsync();
            Assert.True(await AgentTicketFeedback.RecordFailureAsync(db, row, installation.Id, "second", error, false, now.AddMilliseconds(1), default));
            if (scenario == "revoked") (await db.WorkstreamSupervisionAssignments.SingleAsync()).EndsAt = now;
            if (scenario is "defer-revoked" or "claim-revoked")
                (await db.AgentInstallationGrants.SingleAsync()).RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] {
                    ProjectPipelineCapabilities.Read,
                    scenario == "claim-revoked" ? PersonalTodoCapabilities.Defer : PersonalTodoCapabilities.Claim });
            if (scenario == "human-revision") row.Revision++;
            if (scenario == "already-active") Activate(db);
            await db.SaveChangesAsync();
            Assert.Equal(WorkTaskStatus.Blocked, row.Status);
            Assert.Equal(2, await db.UserNotifications.CountAsync(n => n.DismissedAt == null));
        }

        await using var restarted = new CSweetDbContext(options);
        TimeProvider clock = scenario == "expired" ? new AfterDeadline(rejected!.NextReviewAt.AddMinutes(1)) : TimeProvider.System;
        var reconciler = new PersonalTodoService(restarted, clock);
        var engine = new WorkItemMutationEngine(restarted, TimeProvider.System);
        if (scenario == "rolling-upgrade")
        {
            Assert.Equal(0, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, Guid.NewGuid(), false, default));
            Assert.Equal(1, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, true, default));
            Assert.Equal(WorkTaskStatus.Blocked, (await restarted.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == card.Id)).Status);
            Assert.Equal(1, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
            Assert.Equal(0, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
        }
        await reconciler.ReconcileAsync();
        Assert.Empty(await restarted.Set<CSweet.Domain.WorkManagement.WorkDeliveryPlan>().ToListAsync());
        var original = await restarted.CoreWorkTasks.SingleAsync(t => t.Id == card.Id);
        if (mustRemainBlocked)
        {
            Assert.Equal(WorkTaskStatus.Blocked, original.Status);
            Assert.Equal(2, await restarted.UserNotifications.CountAsync(n => n.DismissedAt == null));
            Assert.Null(original.WaitingDependencyJson);
            Assert.False(await restarted.WorkItemActivities.AnyAsync(a => a.EventType == "platform.pipeline-wait.restored"));
            Assert.False(await restarted.AgentPlatformEventOutbox.AnyAsync(e =>
                e.IdempotencyKey.StartsWith($"personal-todo-available:{card.Id:N}:dependency-")));
            return;
        }
        if (retained) Assert.Equal(2, await restarted.UserNotifications.CountAsync(n => n.DismissedAt != null));
        if (scenario == "next-review")
        {
            // A server still running the old guard can reject a fresh defer after the timer fires.
            var later = new PersonalTodoService(restarted, new AfterDeadline(original.NextReviewAt!.Value.AddSeconds(1)));
            await later.ReconcileAsync();
            Assert.Equal(WorkTaskStatus.Ready, original.Status);
            var review = Guid.NewGuid();
            await DeliverAsync(restarted, review, legacy: true);
            Assert.Equal(review, rejected!.EventId);
            var now = DateTimeOffset.UtcNow;
            restarted.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = org.Id, IdentityVerified = true,
                ActorInstallationId = installation.Id, EventType = "agent.capability.executed", Outcome = "Failed",
                OccurredAt = now, ErrorMessage = "The waiting employee must manage this project's delivery plan.",
                PayloadPreview = JsonSerializer.Serialize(new { arguments = rejected }, JsonSerializerOptions.Web) });
            Assert.True(await AgentTicketFeedback.RecordFailureAsync(restarted, original, installation.Id, "review",
                error, false, now.AddMilliseconds(1), default));
            await restarted.SaveChangesAsync();
            restarted.ChangeTracker.Clear();
            Assert.Equal(1, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
            Assert.Equal(0, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
            original = await restarted.CoreWorkTasks.SingleAsync(t => t.Id == card.Id);
        }
        if (scenario == "expired")
        {
            Assert.Equal(WorkTaskStatus.Ready, original.Status);
            Assert.Null(original.NextReviewAt);
            Activate(restarted);
            await restarted.SaveChangesAsync();
        }
        else if (scenario != "already-active")
        {
            Assert.Equal(WorkTaskStatus.Running, original.Status);
            Assert.Null(original.ClaimEventId);
            Assert.NotNull(original.NextReviewAt);
            Assert.Contains(ProjectPipelineCapabilities.Changed, original.WaitingDependencyJson);
            if (scenario == "source-only")
            {
                var env = new CSweet.Domain.WorkManagement.ProjectEnvironments { WorkstreamId = project,
                    OrganizationId = org.Id, AssessmentRepositoryId = Guid.NewGuid(), ReadinessStatus = "Pending" };
                restarted.Add(env);
                await restarted.SaveChangesAsync();
                Assert.Equal(WorkTaskStatus.Running, original.Status);
                env.ReadinessStatus = "SourceOnly";
            }
            else if (scenario == "rolling-upgrade")
            {
                var supervision = await restarted.WorkstreamSupervisionAssignments.SingleAsync();
                supervision.EndsAt = DateTimeOffset.UtcNow;
                await restarted.SaveChangesAsync();
                Activate(restarted);
                await restarted.SaveChangesAsync();
                Assert.Equal(WorkTaskStatus.Running, original.Status);
                supervision.EndsAt = null;
                await restarted.SaveChangesAsync();
                restarted.ChangeTracker.Clear();
                Assert.Equal(1, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, true, default));
                Assert.Equal(1, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
                Assert.Equal(0, await engine.ReconcileProjectPipelineWaitsAsync(org.Id, project, false, default));
                original = await restarted.CoreWorkTasks.SingleAsync(t => t.Id == card.Id);
            }
            else Activate(restarted);
            await restarted.SaveChangesAsync();
        }
        Assert.Equal(WorkTaskStatus.Ready, original.Status);
        await reconciler.ReconcileAsync();
        var next = Assert.Single(await restarted.AgentPlatformEventOutbox.Where(e =>
            e.IdempotencyKey.StartsWith($"personal-todo-available:{card.Id:N}:dependency-")).ToListAsync());
        Assert.Equal(installation.Id, next.TargetInstallationId);
        await DeliverAsync(restarted, next.Id);
        await using var replay = new CSweetDbContext(options);
        await DeliverAsync(replay, next.Id);
        await new PersonalTodoService(replay, TimeProvider.System).ReconcileAsync();
        Assert.Equal(1, completions);
        Assert.Equal(WorkTaskStatus.Completed, (await replay.CoreWorkTasks.SingleAsync(t => t.Id == card.Id)).Status);
        Assert.Equal(scenario == "next-review" ? 2 : retained ? 1 : 0,
            await replay.WorkItemActivities.CountAsync(a => a.EventType == "platform.pipeline-wait.restored"));
    }

    private sealed class AfterDeadline(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
