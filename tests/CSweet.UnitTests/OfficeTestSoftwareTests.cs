using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Compute.Runtime;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.ExecutionGateway;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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

    [Fact]
    public async Task Retained_chunk_upload_still_authorizes_only_the_original_candidate_validation()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(),
            InstallationId = Guid.NewGuid(), WorkstreamId = Guid.NewGuid(), ProviderNodeId = Guid.NewGuid(),
            ProviderId = OfficeComputePlacement.ProviderId };
        var template = new ComputeTemplate("office", "linux", "x64", "sha256:" + new string('a', 64), ["docker-apps-v1"]);
        var spec = new ComputeSpecification("linux", "x64", template.Id, new(2, 2048, 20480), 0);
        var repo = new WorkDeliveryRepositoryCandidate(Guid.NewGuid(), "release", "main",
            new string('b', 40), new string('c', 40), new string('d', 40));
        var candidate = new WorkDeliveryCandidate(new string('e', 64), 1, [repo], []);
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = env.OrganizationId,
            WorkstreamId = env.WorkstreamId, Status = "Active" };
        var execution = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = plan.Id, ScopeRevision = 1,
            CandidateJson = JsonSerializer.Serialize(candidate, Json), CurrentStageKey = "build-readiness",
            Stages = [new() { Id = Guid.NewGuid(), AgentInstallationId = env.InstallationId, StageKey = "build-readiness" }] };
        db.AddRange(env, plan, execution);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("index.html", CompressionLevel.NoCompression).Open()))
            writer.Write(new string('x', 12500));
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var root = $"{OfficeTestSoftware.Work}/review-{repo.RepositoryId:N}-{candidate.Digest[..16]}";
        ComputeOperation Operation(int step) => new() { Id = Guid.NewGuid(), OrganizationId = env.OrganizationId,
            EnvironmentId = env.Id, InstallationId = env.InstallationId, Generation = step + 2,
            IdempotencyKey = $"compute-node2:{execution.Id:N}:{new string('a', 64)}:cmd:{step}", Action = InfrastructureActions.Execute };
        static ComputeWorkload Command(string script) => new(new(Guid.NewGuid(), "/bin/sh", OfficeTestSoftware.Work, ["-c", script], 30, 8192));
        await db.SaveChangesAsync();
        for (var step = 0; step < 2; step++)
        {
            var op = Operation(step);
            var offset = step * 12000;
            var part = Convert.ToBase64String(bytes, offset, Math.Min(12000, bytes.Length - offset));
            var upload = Command($"set -eu\nmkdir -p {root}\nprintf '%s' '{part}' | base64 -d | dd of={root}/source.zip bs=1 seek={offset} conv=notrunc status=none\n");
            Assert.True(await OfficeTestSoftware.CoversAsync(db, env, op, spec, template, upload, default));
            op.Status = "Completed";
            op.WorkloadJson = JsonSerializer.Serialize(upload, ComputeProtocol.Json);
            op.CompletedAt = DateTimeOffset.UtcNow;
            op.ResultJson = JsonSerializer.Serialize(new ComputeWorkloadResult(
                new(1, Guid.NewGuid(), upload.Command!.RequestId, 0, false, [], [], false)), ComputeProtocol.Json);
            db.Add(op);
            await db.SaveChangesAsync();
        }
        var script = DeliveryComputeTest.ValidationScript(root, repo, hash, "static", plan.Id);
        Assert.True(await OfficeTestSoftware.CoversAsync(db, env, Operation(2), spec, template, Command(script), default));
        Assert.False(await OfficeTestSoftware.CoversAsync(db, env, Operation(2), spec, template, Command(script + "\nexit 0"), default));
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task OnlyExactSdkTestStepsReachTheVerifiedOffice(bool node, bool multiSegment) =>
        VerifyReadinessAsync(new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            node, multiSegment, [1, 2, 3]);

    internal static async Task VerifyReadinessAsync(DbContextOptions<CSweetDbContext> dbOptions, bool node,
        bool multiSegment, byte[] package, Action<string>? log = null)
    {
        await using var fixture = new ComputeBrokerTests.Fixture(dbOptions);
        var org = fixture.Organization;
        var project = fixture.Workstream;
        var installation = fixture.Installation;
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
        var template = new ComputeTemplate(OfficeComputePlacement.TemplateId(digest), "linux", "x64", digest,
            ["docker", "docker-apps-v1", ComputeBrowserTest.Feature]);
        var spec = new ComputeSpecification("linux", "x64", template.Id, new(2, 2048, 20480), 0);
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = org, InstallationId = installation,
            WorkstreamId = project, ProviderNodeId = Guid.NewGuid(), ProviderId = OfficeComputePlacement.ProviderId };
        var manager = employee;
        var pin = ComputeNodeDependencyTests.Dependencies(package).Packages.Single();
        if (node)
        {
            await ComputeWorkloadDispatchTests.RegisterOfficeAsync(fixture, env.ProviderNodeId.Value, template);
            manager = (await fixture.Db.CoreOrganizationUsers.SingleAsync()).Id;
            var item = ComputeSoftware.Package(pin);
            var identity = SoftwareReviews.Identity(item);
            if (!await fixture.Db.Set<ProjectSoftware>().AnyAsync(x => x.Identity == identity))
            {
                fixture.Db.Add(new ProjectSoftware { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
                    State = "Approved", ItemJson = JsonSerializer.Serialize(item), Identity = identity });
                await fixture.Db.SaveChangesAsync();
            }
            await ComputeWorkloadTests.ReadyAsync(fixture);
            await ComputeWorkloadTests.GrantAsync(fixture, InfrastructureActions.Execute);
            await ComputeNodeDependencyTests.GrantRestore(fixture, ComputeNodeDependencies.Registry);
            env = await fixture.Db.ComputeEnvironments.AsNoTracking().SingleAsync();
        }
        await using (var db = new CSweetDbContext(dbOptions))
        {
            if (!node) db.Add(env);
            db.AddRange(new WorkDeliveryPlan { Id = planId, OrganizationId = org, WorkstreamId = project,
                    ManagerOrganizationUserId = manager, Status = "Active" },
                new WorkDeliveryExecution { Id = executionId, PlanId = planId, ScopeRevision = 1,
                    CandidateJson = JsonSerializer.Serialize(candidate, Json), CurrentStageKey = stage.StageKey,
                    Stages = [new() { Id = stage.Id, AgentInstallationId = installation, StageKey = stage.StageKey }] });
            await db.SaveChangesAsync();
        }
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("index.html", CompressionLevel.NoCompression).Open()))
                writer.Write(new string('x', multiSegment ? ComputeBuildArchive.MaximumBytes + 1024 : 41760));
            if (node)
            {
                using (var writer = new StreamWriter(zip.CreateEntry("package.json").Open()))
                    writer.Write("""{"scripts":{"build":"node build.mjs"}}""");
                using (var writer = new StreamWriter(zip.CreateEntry("package-lock.json").Open()))
                    writer.Write(JsonSerializer.Serialize(new { lockfileVersion = 3, packages = new Dictionary<string, object>
                        { [""] = new { }, ["node_modules/phaser"] = new { resolved = pin.Url, integrity = pin.Integrity } } }));
            }
        }
        // Optional offline replay. Only the SDK and verifier read the ZIP. No project code runs.
        var archivePath = Environment.GetEnvironmentVariable("CSWEET_STATIC_TEST_ARCHIVE");
        var source = !node && !string.IsNullOrEmpty(archivePath) ? await File.ReadAllBytesAsync(archivePath) : buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        var defaults = new Sdk.ComputeDefaults("Ready", project, template.Id, null) {
            Features = ["guest-execution", "python", "docker-apps-v1", "office-npm-restore-v1", ComputeBuildArchive.Feature],
            CachedImages = ["csweet/python:3.12", "csweet/node:22"], LinkReachability = "local-machine" };
        var environment = new Sdk.ComputeEnvironment(env.Id, 1, 1, "running", "ready", "ephemeral",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), null);
        var states = new Dictionary<string, AgentOperatingStateResponse>();
        var receipts = new Dictionary<Guid, Sdk.ComputeOperation>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,
                (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]))
            .RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(WorkDeliveryCapabilities.Evidence,
                (_, _) => Task.FromResult(new WorkDeliveryEvidenceResponse(candidate, [], source, hash, repo.CandidateCommitSha)))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, _) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                async (r, ct) =>
                {
                    var state = states.GetValueOrDefault(r.StateKey);
                    Assert.Equal(state?.Revision, r.ExpectedRevision);
                    var now = DateTimeOffset.UtcNow;
                    states[r.StateKey] = state = new(Guid.NewGuid(), r.StateKey, r.SchemaId, r.SchemaVersion, r.Status, r.SourceRevisions, r.ConditionCodes,
                        r.DecisionFingerprint, r.OpenCommitmentCorrelations, r.AttentionReviewId, r.Payload, (state?.Revision ?? 0) + 1, now, now);
                    if (r.SchemaId == ComputeBuildArchive.SchemaId)
                    {
                        await using var db = new CSweetDbContext(dbOptions);
                        db.PluginOperationalStates.Add(new() { Id = state.Id, OrganizationId = org,
                            AgentInstallationId = installation, Kind = "agent-operating-state", ExternalKey = r.StateKey,
                            PayloadJson = JsonSerializer.Serialize(state, Json) });
                        await db.SaveChangesAsync(ct);
                    }
                    return state;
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
            ComputeWorkload? packet = null;
            Assert.True(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, work, ct, w => packet = w));
            if (work.Command is { } command)
            {
                Assert.StartsWith("set -eu\n/usr/bin/python3 -I", packet!.Command!.Arguments[1]);
                Assert.EndsWith(command.Arguments[1], packet.Command.Arguments[1]);
                Assert.Contains(receipts.Values.All(x => x.Result?.Command == null) ? "if True:" : "if False:", packet.Command.Arguments[1]);
                var extra = work with { Command = command with { Arguments = ["-c", command.Arguments[1] + "\necho extra"] } };
                Assert.False(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, extra, ct));
                var other = work with { Command = command with { Executable = "/bin/other" } };
                Assert.False(await OfficeTestSoftware.CoversAsync(db, computer, op, spec, template, other, ct));
            }
            if (work.NodeDependencies != null)
            {
                op = await AssertSignedRestoreAsync(fixture, db, computer, work, op.IdempotencyKey!, package, log, ct);
                computer.State = ComputeLifecycleState.Ready;
            }
            else
            {
                computer.Generation = op.Generation;
                db.Add(op);
            }
            var response = new Sdk.ComputeOperation(op.Id, env.Id, op.Generation, "Completed", null,
                work.BuildArchive is { } transfer ? new(BuildArchive: new(transfer.SourceCommitSha, transfer.BuildSha256, transfer.Length)) : work.Command == null
                ? new(Url: "http://127.0.0.1:1234/", UrlExpiresAt: DateTimeOffset.UtcNow.AddHours(1))
                : new(new(work.Command.RequestId, 0, false, Encoding.UTF8.GetBytes(DeliveryComputeTest.Marker(repo.CandidateCommitSha, hash)))));
            op.Status = "Completed";
            op.CompletedAt = DateTimeOffset.UtcNow;
            op.ResultJson = JsonSerializer.Serialize(response.Result, Json);
            op.Attempts = 1;
            await db.SaveChangesAsync(ct);
            environment = environment with { Generation = op.Generation };
            receipts.Add(op.Id, response);
            return response;
        }

        var expectedSteps = 1 + (source.Length - 1) / ComputeBuildArchive.MaximumBytes + (node ? 4 : 3);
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
            if (node) Assert.Single(await fresh.ComputeOperations.Where(x => x.Status == "Completed" &&
                x.DispatchLeaseId != null && x.WorkloadJson!.Contains("\"nodeDependencies\"")).ToArrayAsync());
            return;
        }
        Assert.Fail("The assigned test did not reach the local preview.");
    }

    private static async Task<ComputeOperation> AssertSignedRestoreAsync(ComputeBrokerTests.Fixture fixture,
        CSweetDbContext db, ComputeEnvironment env, ComputeWorkload work, string key, byte[] package, Action<string>? log, CancellationToken ct)
    {
        if (db.Database.IsRelational()) await db.Database.OpenConnectionAsync(ct);
        var clock = new ComputeBrokerTests.Clock();
        var broker = new ComputeBroker(db, fixture.Templates, clock, fixture.Ledger);
        var receipt = await broker.SubmitWorkloadAsync(env.OrganizationId, env.InstallationId,
            new(env.Id, env.Generation, key, work), ct);
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new ExecutionAssignmentSigner(Options.Create(new ExecutionGatewayOptions {
            AssignmentSigningPrivateKeyPkcs8Base64 = Convert.ToBase64String(signingKey.ExportPkcs8PrivateKey()) }), null!);
        var authorizer = new ComputeDispatchAuthorizer(db, broker, signer, clock);
        var packet = await authorizer.ClaimOfficeWorkAsync(env.ProviderNodeId!.Value, signer, ct);
        Assert.NotNull(packet);
        var claim = JsonSerializer.Deserialize<ComputeDispatchAuthorization>(packet.Authorization.PayloadJson, ComputeProtocol.Json)!;
        Assert.Equal(receipt.Id, claim.OperationId);
        var verifier = new ComputeDispatchVerifier(new(claim.OrganizationId, claim.NodeId, claim.ProviderId,
            await ((IComputeDispatchSigner)signer).GetIdentityAsync(ct)),
            new(claim.ProviderId, [fixture.Templates.TemplateId], [InfrastructureActions.Execute], [ComputeNetworkMode.None], false, false),
            new(4, 8192, 40960), new Dictionary<string, ComputeTemplate>(), clock);
        var verified = verifier.Verify(packet).Workload!;
        var review = ComputePackageProxy.IdentifyReview(verified.Command!);
        Assert.NotNull(review);
        Assert.NotEmpty(review.Preflight);
        using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trust = new ComputeResultTests.Trust(new("node", claim.OrganizationId, claim.NodeId, claim.ProviderId,
            Convert.ToBase64String(nodeKey.ExportSubjectPublicKeyInfo())));
        var access = new ComputeDependencyAccess(db, new(trust, clock), broker, clock);
        var pins = verified.NodeDependencies!;
        var pin = Assert.Single(pins.Packages);
        var file = ComputeNodeDependencies.FileName(pin)[..^4];
        var packages = new CSweet.Infrastructure.Packages.VerifiedPackageService((_, _) => Task.FromResult(package));
        var unwrapped = claim with { WorkloadDigest = ComputeProtocol.Digest(JsonSerializer.Serialize(work, ComputeProtocol.Json)) };
        Assert.Null(await access.FetchPackageAsync(unwrapped, file, _ => Task.FromResult(true), packages, ct));
        Assert.False((await access.CheckOfficeAsync(claim with { DispatchId = Guid.NewGuid() }, ct)).Allowed);
        var body = JsonSerializer.SerializeToUtf8Bytes(packet.Authorization, ComputeProtocol.Json);
        int checks = 0, reports = 0;
        async Task<bool> CheckAsync(CancellationToken token)
        {
            checks++;
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = new MemoryStream(body);
            var result = await OfficeComputeAccessEndpoints.CheckAsync(context, signer, db, null!, access, token);
            return ((IStatusCodeHttpResult)result).StatusCode == 204;
        }
        var reporter = new ComputeRestoreProgress(_ => { }, async (offset, token) =>
        {
            reports++;
            var now = clock.GetUtcNow();
            var proof = new ComputeProviderWorkRequest(claim.OrganizationId, claim.NodeId, claim.ProviderId, Guid.NewGuid(),
                now, now.AddMinutes(1), OperationId: receipt.Id, InputOffset: offset, DispatchId: claim.DispatchId);
            var json = JsonSerializer.Serialize(proof, ComputeProtocol.Json);
            var signature = nodeKey.SignData(ComputeProtocol.WorkRequestPayload(json), HashAlgorithmName.SHA256);
            return (await access.ReportProgressAsync(new("node", json, Convert.ToBase64String(signature)), token)).Allowed;
        }, clock);
        var proxy = new ComputePackageProxy(pins, async (_, token) =>
            (await access.FetchPackageAsync(claim, file, _ => Task.FromResult(true), packages, token))!,
            CheckAsync, reporter.AdvanceAsync);
        using var bytes = new MemoryStream(package.Length + 4);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var offset = 0; offset < package.Length; offset += 4 * 1024 * 1024)
            await proxy.ServeAsync(new Uri(pin.Url).AbsolutePath, bytes, ct, offset);
        Assert.True(await reporter.FlushAsync(ct));
        timer.Stop();
        log?.Invoke($"Verified {package.Length} bytes in {timer.Elapsed.TotalSeconds:F3} s, " +
            $"{package.Length / 1048576d / timer.Elapsed.TotalSeconds:F2} MiB/s, {checks} checks, {reports} reports.");
        Assert.Equal(2 + (package.Length - 1) / (512 * 1024), checks);
        Assert.Equal(package.Length, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.GetBuffer()));
        Assert.True(bytes.GetBuffer().AsSpan(4).SequenceEqual(package));
        Assert.Equal(package.Length, (await db.ComputeOperations.AsNoTracking().SingleAsync(x => x.Id == receipt.Id, ct)).DependencyVerifiedBytes);
        Assert.Null(await authorizer.ClaimOfficeWorkAsync(env.ProviderNodeId.Value, signer, ct));
        return await db.ComputeOperations.SingleAsync(x => x.Id == receipt.Id, ct);
    }
}
