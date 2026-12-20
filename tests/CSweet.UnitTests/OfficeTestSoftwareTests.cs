using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Sdk = CSweet.Agent.SDK.Compute;

namespace CSweet.UnitTests;

public sealed class OfficeTestSoftwareTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private sealed class ReadinessAgent : ICSweetAgent
    {
        public string AgentId => "test.readiness";
        public string Version => "1.0.0";
        public Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<AgentWorkResult> ExecuteCapabilityAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken ct) =>
            DeliveryBuildReadiness.ExecuteAsync(request.Arguments.Deserialize<WorkExecutionAssignment>(Json)!, context, ct);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyExactSdkTestStepsReachTheVerifiedOffice(bool node)
    {
        var dbOptions = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid();
        var project = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var candidate = new WorkDeliveryCandidate(new string('a', 64), 1,
            [new(Guid.NewGuid(), "release", "main", new string('b', 40), new string('c', 40), new string('d', 40))], []);
        var repo = candidate.Repositories.Single();
        var stage = JsonSerializer.Deserialize<WorkStageExecutionResponse>("{}")! with {
            Id = Guid.NewGuid(), StageKey = "build-readiness", AgentInstallationId = installation, OrganizationUserId = employee };
        var execution = JsonSerializer.Deserialize<WorkDeliveryExecutionResponse>("{}")! with {
            Id = executionId, CurrentStageKey = stage.StageKey, Candidate = candidate, Stages = [stage] };
        var plan = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with {
            Id = planId, WorkstreamId = project, Status = "Active", ScopeRevision = 1, Executions = [execution],
            Branches = [new(repo.RepositoryId, "Release", null, "release", "main") { ReadinessMode = "compute-test" }],
            Scopes = [new("Release", null, Guid.NewGuid(), 1, [], new(["Run source"], ["HTTP works"]), [])] };
        var assignment = new WorkExecutionAssignment(executionId, stage.Id, Guid.NewGuid(), org, project, Guid.NewGuid(), null,
            "Release", planId, 1, null, null, 1, "Release", null, stage.StageKey, 0, 1, DateTimeOffset.UtcNow.AddHours(1), "Test",
            JsonSerializer.SerializeToElement(new {}), JsonSerializer.SerializeToElement(new {}), [], [], candidate)
            { OrganizationUserId = employee, AgentInstallationId = installation };

        var digest = "sha256:" + new string('e', 64);
        var template = new ComputeTemplate(OfficeComputePlacement.TemplateId(digest), "linux", "x64", digest, ["docker", "docker-apps-v1"]);
        var spec = new ComputeSpecification("linux", "x64", template.Id, new(2, 2048, 20480), 0);
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = org, InstallationId = installation,
            WorkstreamId = project, ProviderNodeId = Guid.NewGuid(), ProviderId = OfficeComputePlacement.ProviderId };
        await using (var db = new CSweetDbContext(dbOptions))
        {
            db.AddRange(env, new WorkDeliveryPlan { Id = planId, OrganizationId = org, WorkstreamId = project, Status = "Active" },
                new WorkDeliveryExecution { Id = executionId, PlanId = planId, ScopeRevision = 1,
                    CandidateJson = JsonSerializer.Serialize(candidate, Json), CurrentStageKey = stage.StageKey,
                    Stages = [new() { Id = stage.Id, AgentInstallationId = installation, StageKey = stage.StageKey }] });
            await db.SaveChangesAsync();
        }
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("index.html", CompressionLevel.NoCompression).Open()))
                writer.Write(new string('x', 12500)); // split upload
            if (node)
            {
                using (var writer = new StreamWriter(zip.CreateEntry("package.json").Open()))
                    writer.Write("""{"scripts":{"build":"node build.mjs"}}""");
                using (var writer = new StreamWriter(zip.CreateEntry("package-lock.json").Open()))
                    writer.Write("""{"lockfileVersion":3,"packages":{"":{}}}""");
            }
        }
        // Optional offline replay. Only the SDK and verifier read the ZIP. No project code runs.
        var fixture = Environment.GetEnvironmentVariable("CSWEET_STATIC_TEST_ARCHIVE");
        var source = !node && !string.IsNullOrEmpty(fixture) ? await File.ReadAllBytesAsync(fixture) : buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        var defaults = new Sdk.ComputeDefaults("Ready", project, template.Id, null) {
            Features = ["guest-execution", "python", "docker-apps-v1", "office-npm-restore-v1"],
            CachedImages = ["csweet/python:3.12", "csweet/node:22"], LinkReachability = "local-machine" };
        var environment = new Sdk.ComputeEnvironment(env.Id, 1, 1, "running", "ready", "ephemeral",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), null);
        AgentOperatingStateResponse? state = null;
        var receipts = new Dictionary<Guid, Sdk.ComputeOperation>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]))
            .RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(WorkDeliveryCapabilities.Evidence,
                (_, _) => Task.FromResult(new WorkDeliveryEvidenceResponse(candidate, [], source, hash, repo.CandidateCommitSha)))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (_, _) => Task.FromResult(new AgentOperatingStateReadResponse(state)))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, _) =>
                {
                    Assert.Equal(state?.Revision, r.ExpectedRevision);
                    var now = DateTimeOffset.UtcNow;
                    state = new(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion, r.Status, r.SourceRevisions, r.ConditionCodes,
                        r.DecisionFingerprint, r.OpenCommitmentCorrelations, r.AttentionReviewId, r.Payload, (state?.Revision ?? 0) + 1, now, now);
                    return Task.FromResult(state);
                })
            .RegisterCapability<Sdk.ProvisionComputeRequest, Sdk.ComputeEnvironment>(Sdk.ComputeCapabilities.Provision,
                (_, _) => Task.FromResult(environment))
            .RegisterCapability<JsonElement, JsonElement>(Sdk.ComputeCapabilities.Read, (input, ct) =>
            {
                object data = input.TryGetProperty("defaults", out _) ? defaults :
                    input.TryGetProperty("operationId", out var id) ? receipts[id.GetGuid()] : environment;
                return Task.FromResult(JsonSerializer.SerializeToElement(data, Json));
            })
            .RegisterCapability<JsonElement, Sdk.ComputeOperation>(Sdk.ComputeCapabilities.Execute, Submit)
            .RegisterCapability<JsonElement, Sdk.ComputeOperation>(Sdk.ComputeCapabilities.PublishPort, Submit);

        async Task<Sdk.ComputeOperation> Submit(JsonElement input, CancellationToken ct)
        {
            var work = input.GetProperty("workload").Deserialize<ComputeWorkload>(ComputeProtocol.Json)!.Validate("linux");
            var op = new ComputeOperation { Id = Guid.NewGuid(), OrganizationId = org, InstallationId = installation, EnvironmentId = env.Id,
                Action = work.PublishPort == null ? InfrastructureActions.Execute : InfrastructureActions.PublishPort,
                Generation = environment.Generation + 1, IdempotencyKey = input.GetProperty("idempotencyKey").GetString(),
                WorkloadJson = JsonSerializer.Serialize(work, ComputeProtocol.Json), Status = "Pending" };
            await using var db = new CSweetDbContext(dbOptions);
            var computer = await db.ComputeEnvironments.AsTracking().SingleAsync(ct);
            computer.Generation = op.Generation;
            ComputeWorkload? packet = null;
            Assert.True(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, work, ct, w => packet = w));
            if (work.Command is { } command)
            {
                Assert.StartsWith("set -eu\n/usr/bin/python3 -I", packet!.Command!.Arguments[1]);
                Assert.EndsWith(command.Arguments[1], packet.Command.Arguments[1]);
                Assert.Contains(receipts.Count == 0 ? "if True:" : "if False:", packet.Command.Arguments[1]);
                var extra = work with { Command = command with { Arguments = ["-c", command.Arguments[1] + "\necho extra"] } };
                Assert.False(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, extra, ct));
                var other = work with { Command = command with { Executable = "/bin/other" } };
                Assert.False(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, other, ct));
            }
            op.Status = "Completed";
            db.Add(op);
            await db.SaveChangesAsync(ct);
            environment = environment with { Generation = op.Generation };
            var response = new Sdk.ComputeOperation(op.Id, env.Id, op.Generation, "Completed", null, work.Command == null
                ? new(Url: "http://127.0.0.1:1234/", UrlExpiresAt: DateTimeOffset.UtcNow.AddHours(1))
                : new(new(work.Command.RequestId, 0, false, Encoding.UTF8.GetBytes(DeliveryComputeTest.Marker(repo.CandidateCommitSha, hash)))));
            receipts.Add(op.Id, response);
            return response;
        }

        var expectedSteps = (source.Length + 11999) / 12000 + (node ? 3 : 2);
        for (var i = 0; i < expectedSteps + 3; i++)
        {
            var host = new AgentTestHost(new ReadinessAgent(), runtime, businessId: org.ToString(), installationId: installation.ToString());
            var result = await host.ExecuteCapabilityAsync(DeliveryBuildReadiness.ExecutionCapability, assignment);
            Assert.True(result.Succeeded, result.Error);
            var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            if (outcome.OutcomeCode == "awaiting-compute") continue;
            Assert.Equal("approved", outcome.OutcomeCode);
            Assert.Equal(expectedSteps, receipts.Count);
            await using var fresh = new CSweetDbContext(dbOptions);
            Assert.Single(await fresh.ComputeOperations.Where(x => x.Action == InfrastructureActions.PublishPort).ToArrayAsync());
            return;
        }
        Assert.Fail("The assigned test did not reach the local preview.");
    }
}
