using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Compute.Runtime;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ProjectPipelineTests
{
    // Test provider only. No host mounts except the transport, no network or host VM privileges.
    private sealed class BuildVm(string script) : IAsyncDisposable
    {
        private readonly Process vm = Process.Start(new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
            ArgumentList = { "run", "--rm", "-i", "--network", "none", "--pull=never", "--read-only", "--cap-drop", "ALL",
                "--security-opt", "no-new-privileges", "--pids-limit", "64", "--memory", "1g",
                "--tmpfs", "/tmp:rw,noexec,nosuid,size=256m", "--mount", $"type=bind,source={script},target=/vm.py,readonly",
                "csweet/project-guest-verification:local" }
        })!;

        private async Task<string> ReadAsync() =>
            await vm.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? throw new IOException("Test VM stopped.");
        public async Task<SoftwareItem[]> ReadInventoryAsync() =>
            JsonSerializer.Deserialize<SoftwareItem[]>(await ReadAsync(), JsonSerializerOptions.Web)!;
        private async Task<byte[]> SendAsync(object payload)
        {
            await vm.StandardInput.WriteLineAsync(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
            await vm.StandardInput.FlushAsync();
            using var response = JsonDocument.Parse(await ReadAsync());
            var root = response.RootElement;
            Assert.True(root.GetProperty("exit").GetInt32() == 0, root.GetProperty("error").GetString());
            return root.GetProperty("output").GetBytesFromBase64();
        }

        public async Task BuildAsync(CSweetDbContext db, SoftwareReviews reviews, Guid org, Guid project, Guid installation,
            Guid owner, Guid runId, RepositorySource source)
        {
            var items = (await reviews.ReadAsync(null, default)).Reviews.Items;
            Assert.Equal(3, items.Count(i => i.Item.Kind == "tool"));
            Assert.Contains(items, i => i.Item.Kind == "library");
            Assert.All(items, i => Assert.Equal("Pending", i.State));
            Assert.Empty(db.ComputeOperations);
            Assert.Empty(db.DeliveryBuilds);
            await reviews.DecideAsync(owner, null, new(items.Select(i => new SoftwareChoice(i.Id, i.Revision)).ToArray(),
                "Once", "One isolated executable build"), default);

            var clock = new ComputeDispatchTests.Clock { Now = DateTimeOffset.UtcNow.AddSeconds(1) };
            db.CoreOrganizations.Add(new() { Id = org, Name = "Project guest test" });
            await db.SaveChangesAsync();
            var registry = new ComputeRegistry(db, clock, new AuditExecutionContextAccessor());
            using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var signer = new ComputeDispatchTests.Signer();
            var node = Guid.NewGuid();
            var catalog = new ComputeTemplate("test-linux", "linux", "x64", "sha256:" + new string('c',64), []);
            await registry.PutNodeAsync(org, node, 0, "Guest test", "qemu", "node",
                Convert.ToBase64String(nodeKey.ExportSubjectPublicKeyInfo()), true, default);
            var registration = await registry.PutTemplateAsync(org, catalog, 0, default);
            await registry.PutPlacementAsync(org, registration.Id, node, 0, true, default);
            var actions = new[] { InfrastructureActions.Provision, InfrastructureActions.Execute };
            var agent = await db.AgentInstallations.Include(x => x.Grant).AsTracking().SingleAsync();
            var required = JsonSerializer.Deserialize<string[]>(agent.Grant!.RequiredCapabilitiesJson)!;
            agent.Grant.RequiredCapabilitiesJson = JsonSerializer.Serialize(required.Concat(actions));
            foreach (var action in actions)
                db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, SubjectId = installation,
                    SubjectKind = GrantSubjectKind.AgentInstallation, ScopeId = project, ScopeKind = GrantScopeKind.Workstream,
                    Action = action, GrantedAt = clock.Now.AddMinutes(-1), ExpiresAt = clock.Now.AddHours(1),
                    ConstraintsJson = JsonSerializer.Serialize(new ComputeGrantConstraints(1, new(1,512,512), 1, 600,
                        ["linux"], ["x64"], [catalog.Id]), ComputeProtocol.Json) });
            await db.SaveChangesAsync();
            var audit = new ComputeBrokerTests.Audit();
            var broker = new ComputeBroker(db, registry, clock, audit);
            var dispatch = new ComputeDispatchAuthorizer(db, broker, signer, clock);
            var provider = new ComputeDispatchVerifier(new(org, node, "qemu", await signer.GetIdentityAsync(default)),
                new("qemu", [catalog.Id], [.. actions], [ComputeNetworkMode.None], false, false),
                new(1,512,512), new Dictionary<string, ComputeTemplate> { [catalog.Id] = catalog }, clock);
            var results = new ComputeResultReconciler(db, new(registry, clock), clock, audit);
            var steps = new List<string>();
            for (int n = 0; n < 20; ++n)
            {
                db.ChangeTracker.Clear();
                clock.Now = clock.Now.AddSeconds(6);
                await new DeliveryEvidenceCapabilityHandler(db, clock).AdvancePipelineAsync(runId, default, source, broker);
                var run = await db.Set<PipelineRun>().AsNoTracking().SingleAsync();
                if (run.Status == "Succeeded") break;
                Assert.True(run.Status == "Building", run.Status + " " + run.Diagnostic);
                var pending = await db.ComputeOperations.SingleAsync(o => o.Status == "Pending");
                var packet = await dispatch.ClaimAsync(pending.Id, default);
                Assert.NotNull(packet);
                var verified = provider.Verify(packet);
                var claim = signer.Claims.Last();
                ComputeWorkloadResult? workload = null;
                if (verified.Workload?.Command is { } command)
                {
                    steps.Add(command.Arguments[5]);
                    var output = await SendAsync(command);
                    workload = new(new(1, Guid.NewGuid(), command.RequestId, 0, false, output, [], false));
                }
                else Assert.Equal(InfrastructureActions.Provision, claim.Action);
                var result = new ComputeProviderResult(claim.OperationId, claim.EnvironmentId, org, installation,
                    "qemu", node, claim.Generation, claim.Action, claim.SpecificationDigest, 1, "isolated-test-vm",
                    ComputeLifecycleState.Ready, false, clock.Now, clock.Now.AddMinutes(2), Workload: workload);
                var json = JsonSerializer.Serialize(result, ComputeProtocol.Json);
                var envelope = new SignedComputeProviderResult("node", json, Convert.ToBase64String(
                    nodeKey.SignData(ComputeProtocol.ResultPayload(json), HashAlgorithmName.SHA256)));
                Assert.True(await results.ApplyAsync(envelope, default));
                Assert.False(await results.ApplyAsync(envelope, default));
            }
            Assert.Equal("Succeeded", (await db.Set<PipelineRun>().SingleAsync()).Status);
            Assert.Equal(["upload", "prepare", "step", "step", "export"], steps.Take(5));
            Assert.All(steps.Skip(5), s => Assert.Equal("read", s));
            var outputFile = await db.Set<PipelineSite>().SingleAsync();
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(outputFile.Content)), outputFile.Sha256);
            Assert.Equal("Hello C-Sweet", Encoding.UTF8.GetString(await SendAsync(new { verify = outputFile.Content })));
            Assert.Single(db.ComputeEnvironments);
            Assert.Empty(db.DeliveryBuilds);
            Console.WriteLine($"Verified {items.Length} exact software approvals, {steps.Count} signed commands, ELF {outputFile.Sha256}: Hello C-Sweet");
        }

        public async ValueTask DisposeAsync()
        {
            vm.StandardInput.Close();
            await vm.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            vm.Dispose();
        }
    }
}
