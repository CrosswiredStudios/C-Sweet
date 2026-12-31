using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class AgentOperatingStateCapabilityTests
{
    [Fact]
    public async Task Only_current_workers_can_report_and_only_eligible_declared_checks_are_visible()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var handler = new PluginOperationsCapabilityHandler(db, new TestAuditEventWriter());
        var org = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var session = Session(org, installation);
        var worker = new AgentRuntimeInstance { Id = Guid.Parse(session.RuntimeInstanceId), TickId = Guid.Parse(session.TickId),
            AgentInstallationId = installation, QueuedAt = DateTimeOffset.UtcNow };
        var check = new RuntimeCheck("local-render", true);
        var report = new RuntimeChecks(worker.Id, [check, new("undeclared", true)]);
        Task<CapabilityResult> Write(AgentSession sender, RuntimeChecks input) =>
            InvokeAsync(handler, sender, PlatformCapabilities.AgentOperatingStateWrite,
                new AgentOperatingStateWriteRequest(RuntimeChecks.StateKey, RuntimeChecks.Schema, 1, "Active",
                    new Dictionary<string, string>(), [], "check", [], Guid.NewGuid(), JsonSerializer.SerializeToElement(input, JsonOptions),
                    null, Guid.NewGuid().ToString()));

        Assert.False((await Write(session, report)).Succeeded);
        foreach (var status in new[] { AgentRuntimeStatus.Starting, AgentRuntimeStatus.WaitingForMcpSession, AgentRuntimeStatus.Running })
            worker.TransitionTo(status, DateTimeOffset.UtcNow);
        db.Add(worker);
        await db.SaveChangesAsync();
        Assert.False((await Write(session with { InstallationId = Guid.NewGuid().ToString() }, report)).Succeeded);
        Assert.False((await Write(session, report with { RuntimeId = Guid.NewGuid() })).Succeeded);
        Assert.False((await Write(session, report with { Checks = [check, check] })).Succeeded);
        Assert.Empty(db.PluginOperationalStates);
        Assert.True((await Write(session, report)).Succeeded);

        var member = new AgentTeammate("worker", "Renderer", "Agent", null, null, "peer", "online")
            { AgentInstallationId = installation, RuntimeEligibility = "Eligible", SpecializationKeys = [check.Specialization] };
        async Task<IReadOnlyList<RuntimeObservation>> Observe(Guid organization, AgentTeammate person)
        {
            List<AgentTeammate> page = [person];
            await RuntimeCheckProjection.ApplyAsync(db, organization, page, default);
            return page.Single().RuntimeObservations;
        }

        var result = Assert.Single(await Observe(org, member));
        Assert.Equal(check.Specialization, result.Specialization);
        Assert.True(result.Available);
        Assert.Empty(await Observe(Guid.NewGuid(), member));
        Assert.Empty(await Observe(org, member with { IsAvailable = false }));
        Assert.Empty(await Observe(org, member with { RuntimeEligibility = "Unavailable" }));
        Assert.Empty(await Observe(org, member with { SpecializationKeys = [] }));
        var saved = Assert.Single(db.PluginOperationalStates);
        var original = saved.PayloadJson;
        foreach (var malformed in new[] { "{", "null" })
        {
            saved.PayloadJson = malformed;
            await db.SaveChangesAsync();
            Assert.Empty(await Observe(org, member));
        }
        saved.PayloadJson = original;
        worker.TransitionTo(AgentRuntimeStatus.CompletionReported, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        Assert.False((await Write(session, report)).Succeeded);
        Assert.Empty(await Observe(org, member));
    }
}
