using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class PersonalTodoServiceTests
{
    private sealed class WaitingEmployee(bool replacement, PersonalTodoDependency dependency, Guid manager,
        Action<Guid,bool> observe) : CSweetAgentBase
    {
        public override string AgentId => replacement ? "review.peer" : "review.assigned";
        public override string Version => "1.0.0";
        public override async Task<PersonalTodoResult> HandlePersonalTodoAsync(PersonalTodoItem item,
            AgentRuntimeContext context, CancellationToken cancellationToken)
        {
            var current = replacement
                ? await context.Platform.ReadResourceChangeContextAsync(cancellationToken)
                : await context.Platform.ReadResourceChangesAsync(new(RequestId: dependency.ResourceId), cancellationToken);
            var request = Assert.Single(current.Requests, r => r.Id == dependency.ResourceId);
            Assert.Equal(item.OwnerOrganizationUserId, request.RequesterOrganizationUserId);
            Assert.Equal(manager, request.ManagerOrganizationUserId);
            Assert.Equal(item.WorkContext!.WorkstreamId, request.WorkstreamId);
            Assert.Contains(request.Status, new[] { "Pending", "RevisionRequested" });
            var resolved = request.Status == "RevisionRequested";
            observe(item.Id, resolved);
            if (resolved) return PersonalTodoResult.Completed("Revision requested. Retained the original assignment.");
            return PersonalTodoResult.WaitingUntil(DateTimeOffset.UtcNow.AddHours(1),"Awaiting review",manager,dependency);
        }
    }

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P4_remote_resolution_reconnects_activity_and_card_without_repeating_work(bool alternate)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseSqlite(connection)
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer,PluginAccountUpgradeTests.SqliteModelCustomizer>()
            .AddInterceptors(new SqliteRealtimeSequence()).Options;
        await using var db = new CSweetDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var setup = Seed(db);
        var org = setup.Organization.Id;
        var actor = new PersonalTodoActor(setup.Agent.Id,setup.Agent.AgentInstallationId);
        var user = Guid.NewGuid();
        setup.FirstManager.ApplicationUserId = user;
        var team = Guid.NewGuid();
        var project = Guid.NewGuid();
        SeedDependencyScope(db,setup,team,project);
        var record = new ResourceChangeRequestRecord { Id = Guid.NewGuid(), OrganizationId = org,
            RequesterOrganizationUserId = setup.Agent.Id,RequesterInstallationId = setup.Agent.AgentInstallationId!.Value,
            ManagerOrganizationUserId = setup.FirstManager.Id,TeamId = team,WorkstreamId = project,
            Status = ResourceChangeRequestStatus.Pending };
        db.ResourceChangeRequests.Add(record);
        await db.SaveChangesAsync();
        var service = new PersonalTodoService(db,TimeProvider.System);
        var task = await service.AddAsync(org,actor,Add("Check reviewer response","review-reconnect",null) with {
            WorkContext = new(WorkstreamId:project,TeamId:team) });
        var dependency = new PersonalTodoDependency(PersonalTodoDependencyKinds.ResourceChange,record.Id,"Pending");
        var calls = new List<(Guid Item,bool Resolved)>();
        var protection = new EphemeralDataProtectionProvider();
        async Task Deliver(AgentPlatformEventOutboxItem wake,bool replacement)
        {
            await using var current = new CSweetDbContext(options);
            // The transport acknowledges routing before the worker receives the event.
            var routed = await current.AgentPlatformEventOutbox.SingleAsync(e => e.Id == wake.Id);
            routed.Status = AgentPlatformEventOutboxStatus.Published;
            routed.PublishedAt ??= DateTimeOffset.UtcNow;
            await current.SaveChangesAsync();
            var work = new PersonalTodoService(current,TimeProvider.System);
            var changes = new ResourceChangeService(current, new TestAuditEventWriter());
            var runtime = new AgentTestRuntime()
                .RegisterCapability<ResourceChangeReadRequest,ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead, async (r,ct) =>
                {
                    var response = await changes.ReadForInstallationAsync(org, setup.Agent.AgentInstallationId!.Value,
                        new(r.RequestId, r.Statuses), ct);
                    return JsonSerializer.SerializeToElement(response, JsonSerializerOptions.Web)
                        .Deserialize<ResourceChangeReadResponse>(JsonSerializerOptions.Web)!;
                })
                .RegisterCapability<object,PersonalTodoDirectory>(PersonalTodoCapabilities.Read,(_,ct)=>work.ListAsync(org,actor,false,ct))
                .RegisterCapability<ClaimPersonalTodoItemRequest,PersonalTodoClaim>(PersonalTodoCapabilities.Claim,(r,ct)=>work.ClaimAsync(org,actor,r,ct))
                .RegisterCapability<DeferPersonalTodoItemRequest,PersonalTodoItem>(PersonalTodoCapabilities.Defer,(r,ct)=>work.DeferAsync(org,actor,r,ct))
                .RegisterCapability<CompletePersonalTodoItemRequest,PersonalTodoItem>(PersonalTodoCapabilities.Complete,(r,ct)=>work.CompleteAsync(org,actor,r,ct));
            var employee = new WaitingEmployee(replacement, dependency, setup.FirstManager.Id,
                (item, resolved) => calls.Add((item, resolved)));
            var host = new AgentTestHost(employee,runtime,installationId:setup.Agent.AgentInstallationId.Value.ToString(),businessId:org.ToString());
            Assert.Equal(setup.Agent.AgentInstallationId,wake.TargetInstallationId);
            var delivery = await host.DeliverEventAsync(wake.EventType,
                JsonSerializer.Deserialize<PersonalTodoAvailableEvent>(wake.DataJson,JsonSerializerOptions.Web)!,wake.Id);
            Assert.True(delivery.Succeeded,delivery.Error);
        }
        var original = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(e => e.EventType == PersonalTodoEvents.Available);
        await Deliver(original,alternate);
        var before = new CurrentActivityService(db,new CurrentActivityTests.Grants(),new(db,protection),TimeProvider.System);
        var waiting = Assert.Single((await before.ReadAsync(org,user)).Items);
        Assert.Equal((task.Id,setup.Agent.Id,"Waiting",dependency),(waiting.WorkItemId,waiting.EmployeeId,waiting.State,waiting.WaitDependency));
        var decision = new CSweet.Contracts.Core.ResourceChangeDecisionRequest(record.Id, "RequestRevision",
            "Revise the proposal.", "remote-review");
        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var remote = new CSweetDbContext(options);
            var serviceOnDevice = new ResourceChangeService(remote, new TestAuditEventWriter());
            var decided = await serviceOnDevice.DecideForUserAsync(org, user, decision);
            Assert.Equal("RevisionRequested", decided.Status);
            Assert.Equal(record.Id, decided.Id);
        }
        await using var reconnected = new CSweetDbContext(options);
        Assert.Single(await reconnected.AgentPlatformEventOutbox.AsNoTracking().Where(e =>
            e.EventType == CSweet.Contracts.Core.ResourceChangeEvents.Decided).ToListAsync());
        var recovery = new PersonalTodoService(reconnected,TimeProvider.System);
        await recovery.ReconcileAsync();
        var visible = new CurrentActivityService(reconnected,new CurrentActivityTests.Grants(),new(reconnected,protection),TimeProvider.System);
        async Task<PersonalTodoItem> Card() => Assert.Single((await recovery.ListAsync(org,actor)).Boards.SelectMany(b => b.Items),i => i.Id == task.Id);
        var ready = await Card();
        Assert.Equal(PersonalTodoStatuses.Ready,ready.Status);
        Assert.Null(ready.Wait);
        Assert.Equal(setup.Agent.Id,ready.OwnerOrganizationUserId);
        var resumed = (await visible.ReadAsync(org,user)).Items;
        Assert.DoesNotContain(resumed,i => i.WorkItemId == task.Id && i.WaitDependency != null);
        var next = await reconnected.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(e =>
            e.EventType == PersonalTodoEvents.Available && e.Id != original.Id);
        await Deliver(next,!alternate);
        await Deliver(original,alternate);
        reconnected.ChangeTracker.Clear();
        await recovery.ReconcileAsync();
        Assert.Equal(PersonalTodoStatuses.Completed,(await Card()).Status);
        Assert.Equal([(task.Id,false),(task.Id,true)],calls);
        Assert.Single(await reconnected.ResourceChangeRequests.ToListAsync());
        var finished = (await visible.ReadAsync(org,user)).Items;
        Assert.DoesNotContain(finished,i => i.WorkItemId == task.Id && i.State == "Waiting");
        await CurrentActivityRenderingTests.VerifyReconnectAsync(org,waiting,resumed,finished);
    }
}
