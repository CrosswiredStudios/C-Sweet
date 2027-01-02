extern alias Quality;
using System.Diagnostics;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using CSweet.UnitTests;
using CSweet.WorkManagement.Contracts;
using Q = Quality::CSweet.Agent.QA.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    // Mount only the packaged runner in the same offline Office image as RunCheckoutAsync.
    private static Task<bool> ObserveBrowserAsync(CancellationToken ct)
    {
        var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "run", "--rm", "--network", "none", "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges", "--cpus", "3", "--memory", "3g", "--pids-limit", "384",
            "--mount", $"type=bind,src={Path.Combine(AppContext.BaseDirectory, "RetainedRunner")},target=/input,readonly",
            "--env", "NODE_PATH=/opt/browser/node_modules", "--entrypoint", "timeout",
            "csweet/ticket-replay-qa:office-24.15.0", "14", "node", "/input/qa-loopback-check.cjs" })
            start.ArgumentList.Add(arg);
        return RunProbeAsync(start, ct);
    }

    // For the synthetic source recovery journey only. This tests browser connectivity on
    // the test host, without loading any checkout or qualifying an Office image.
    private static Task<bool> ObserveLocalBrowserAsync(CancellationToken ct)
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "RetainedRunner", "qa-loopback-check.cjs"));
        start.ArgumentList.Add(Environment.GetEnvironmentVariable("CSWEET_G4_BROWSER")!);
        return RunProbeAsync(start, ct);
    }

    private static async Task<bool> RunProbeAsync(ProcessStartInfo start, CancellationToken ct)
    {
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        Assert.True(process.ExitCode == 0, await stderr + await stdout);
        return true;
    }

    internal sealed partial class PlanningTeam
    {
        public async Task<AgentRuntimeInstance> ActivateBrowserAsync(bool live, bool expected, bool sourceRecovery = false)
        {
            var id = platform.Quality.AgentInstallationId;
            var worker = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
                AgentInstallationId = id, QueuedAt = DateTimeOffset.UtcNow };
            foreach (var status in new[] { AgentRuntimeStatus.Starting, AgentRuntimeStatus.WaitingForMcpSession, AgentRuntimeStatus.Running })
                worker.TransitionTo(status, DateTimeOffset.UtcNow);
            platform.Db.AgentRuntimeInstances.Add(worker);
            await platform.Db.SaveChangesAsync();
            var handler = new PluginOperationsCapabilityHandler(platform.Db, new TestAuditEventWriter());
            var session = new AgentSession("readiness", platform.Quality.Role, id.ToString(), platform.Organization.ToString(),
                worker.Id.ToString(), worker.TickId.ToString(), new(new HashSet<string>(), new HashSet<string>(),
                    new HashSet<string> { PlatformCapabilities.AgentOperatingStateWrite, PlatformCapabilities.AgentOperatingStateRead }, 1));
            async Task<T> Invoke<T>(string capability, object payload, CancellationToken ct)
            {
                var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = capability,
                    Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web)) };
                var results = new List<CapabilityResult>();
                await foreach (var row in handler.HandleAsync(session, request, ct)) results.Add(row);
                var result = Assert.Single(results);
                Assert.True(result.Succeeded, result.Error?.ToString());
                return JsonSerializer.Deserialize<T>(result.Payload.ToByteArray(), JsonSerializerOptions.Web)!;
            }

            var runtime = new AgentTestRuntime();
            runtime.RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(
                PlatformCapabilities.AgentOperatingStateRead, (r, ct) => Invoke<AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead, r, ct));
            runtime.RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(
                PlatformCapabilities.AgentOperatingStateWrite, (r, ct) => Invoke<AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite, r, ct));
            var qa = new Q.SpecialistAgent { CheckBrowserRoute = !live ? _ => Task.FromResult(expected) :
                sourceRecovery && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_G4_BROWSER"))
                    ? ObserveLocalBrowserAsync : ObserveBrowserAsync };
            var host = new AgentTestHost(qa, runtime, businessId: platform.Organization.ToString(), installationId: id.ToString());
            await host.ActivateAsync(new(AgentActivationReason.OnDemand, worker.Id.ToString(), worker.TickId.ToString(), DateTimeOffset.UtcNow));
            var members = platform.Roster.Members.ToList();
            await RuntimeCheckProjection.ApplyAsync(platform.Db, Guid.NewGuid(), members, default);
            Assert.Empty(members.SelectMany(m => m.RuntimeObservations));
            await RuntimeCheckProjection.ApplyAsync(platform.Db, platform.Organization, members, default);
            var report = Assert.Single(members.Single(m => m.AgentInstallationId == id).RuntimeObservations);
            Assert.Equal("vite-clean-checkout-v2", report.Specialization);
            Assert.Equal(expected, report.Available);
            platforms[platform.Gabriel.OrganizationUserId].RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(
                PlatformCapabilities.TeamRosterReadV2, async (_, ct) =>
                {
                    var page = platform.Roster.Members.ToList();
                    await RuntimeCheckProjection.ApplyAsync(platform.Db, platform.Organization, page, ct);
                    return new TeamRosterV2Response(platform.Roster with { Members = page }, platform.Project);
                });
            return worker;
        }
    }
}
