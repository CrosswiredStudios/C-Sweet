using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Fixture = CSweet.UnitTests.HierarchicalDeliveryServiceTests.Fixture;
using Sdk = CSweet.Agent.SDK.Compute;
using TechnicalAgent = CSweet.Agent.TechnicalDirector.VideoGame.SpecialistAgent;

namespace CSweet.DeliveryWorkflow.Tests;

public sealed partial class AgentDeliveryJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(ComputeSoftware.Pending)]
    [InlineData(ComputeSoftware.Missing)]
    public async Task Software_hold_survives_the_retry_deadline_and_resumes_one_review_on_receipt(string reason)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new Fixture(false, options);
        await f.Seed();
        var protection = new EphemeralDataProtectionProvider();
        var (agent, inbox, clock, service, session) = await SetUpVictorReviewAsync(f, protection);
        var first = await inbox.ClaimAsync(session, default);
        var current = first!.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        var key = $"compute-node2:{current.ExecutionId:N}:{Hash(current.Candidate!.Digest + ":initial")}";
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            ProviderNodeId = Guid.NewGuid(), ProviderId = OfficeComputePlacement.ProviderId, ProviderResourceId = "verified-guest",
            InstallationId = agent.Id, Generation = 6, State = ComputeLifecycleState.Busy, LeaseExpiresAt = DateTimeOffset.MaxValue };
        var op = new ComputeOperation { Id = Guid.NewGuid(), EnvironmentId = env.Id, InstallationId = agent.Id,
            OrganizationId = f.Org, Generation = 6, Status = "Blocked", Action = InfrastructureActions.Execute,
            IdempotencyKey = key + ":cmd:2", FailureCode = reason };
        f.Db.AddRange(env, op);
        await f.Db.SaveChangesAsync();
        var runtime = new AgentTestRuntime();
        var pending = new Sdk.ExecuteComputeCommandRequest(env.Id, 5, op.IdempotencyKey,
            new(Guid.NewGuid(), "/bin/sh", OfficeTestSoftware.Work, ["-c", "npm ci --offline"]));
        new OperatingStateFixture(runtime).Seed(key, new { environmentId = env.Id, generation = 5, step = 2,
            networked = false, mode = "node", operationId = op.Id, pendingStage = "restore", pending });
        var plan = await f.Read();
        runtime.RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(
            WorkDeliveryCapabilities.Read, (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]));
        runtime.RegisterCapability<JsonElement, JsonElement>(Sdk.ComputeCapabilities.Read, (input, ct) =>
            Task.FromResult(input.TryGetProperty("defaults", out _) ? Element(new Sdk.ComputeDefaults("Ready", f.Project, "office", null)
                { Features = ["guest-execution", "python"], CachedImages = ["csweet/python:3.12"] }) :
                input.TryGetProperty("operationId", out var id) ? Element(new Sdk.ComputeOperation(id.GetGuid(), env.Id, 6, "Pending", reason, null)) :
                Element(new Sdk.ComputeEnvironment(env.Id, 1, 6, "running", "busy", "ephemeral", clock.Now, env.LeaseExpiresAt, reason))));
        async Task<JsonElement> Review()
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, businessId: f.Org.ToString(), installationId: agent.Id.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, current);
            Assert.True(reply.Succeeded, reply.Error);
            var wait = reply.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.Equal("awaiting-compute", wait.OutcomeCode);
            Assert.Equal(op.Id, Assert.Single(wait.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds));
            return reply.Value.Value;
        }
        var result = await Review();
        await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, result, null), default);
        await service.PulseAsync();
        await using var db = new CSweetDbContext(options);
        var restarted = new AgentWorkInbox(db, protection, TimeProvider.System);
        var recovery = new WorkDeliveryService(db, new ScopedActionAuthorizationService(db), f.Client, clock, restarted);
        await Review();
        await restarted.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, result, null), default);
        await recovery.PulseAsync();
        clock.Now = clock.Now.AddMinutes(10);
        await recovery.PulseAsync();
        Assert.Null(await restarted.ClaimAsync(session, default));
        Assert.Equal("WaitingForEvidence", (await db.WorkDeliveryExecutions.AsNoTracking().SingleAsync(e => e.Id == current.ExecutionId)).Status);
        // Approval can clear while the original provider request is still in flight.
        // Expired hints, reconnection and duplicate pulses must not spend another review.
        foreach (var status in new[] { "Pending", "Running", "Reconciling", "Unknown" })
        {
            var active = await db.ComputeOperations.AsTracking().SingleAsync();
            active.Status = status;
            active.FailureCode = null;
            await db.SaveChangesAsync();
            clock.Now = clock.Now.AddMinutes(10);
            await recovery.PulseAsync();
            await recovery.PulseAsync();
            Assert.Null(await restarted.ClaimAsync(session, default));
            Assert.Equal(first.WorkId, (await db.AgentWorkItems.SingleAsync(w => w.SourceType == "WorkDeliveryStage")).Id);
            Assert.Equal(op.Id, (await db.ComputeOperations.SingleAsync()).Id);
        }
        var receipt = await db.ComputeOperations.AsTracking().SingleAsync();
        receipt.Status = "Completed";
        receipt.Attempts = 1;
        receipt.CompletedAt = clock.Now;
        receipt.FailureCode = null;
        receipt.ResultJson = JsonSerializer.Serialize(new Sdk.ComputeWorkloadResult(new(pending.Command.RequestId, 0, false)), Json);
        (await db.ComputeEnvironments.SingleAsync()).State = ComputeLifecycleState.Ready;
        await db.SaveChangesAsync();
        await recovery.PulseAsync();
        await recovery.PulseAsync();
        var next = await restarted.ClaimAsync(session, default);
        Assert.NotNull(next);
        var resumed = next.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        Assert.Equal((current.ExecutionId, agent.Id, current.Candidate.Digest),
            (resumed.ExecutionId, resumed.AgentInstallationId, resumed.Candidate!.Digest));
        Assert.Equal(2, await db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
        Assert.Single(await db.ComputeOperations.ToArrayAsync());
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("replaced")]
    [InlineData("attempted")]
    [InlineData("lease")]
    [InlineData("unrelated")]
    [InlineData("approval")]
    [InlineData("wrong-receipt")]
    [InlineData("changed-part")]
    [InlineData("wrong-source")]
    [InlineData("stale-generation")]
    [InlineData("unknown-result")]
    [InlineData("different-command")]
    [InlineData("restore")]
    [InlineData("restore-rechecked")]
    [InlineData("restore-unbound")]
    [InlineData("restore-drift")]
    public async Task Corrective_readiness_releases_only_the_replaced_undispatched_command_after_restart(string scenario)
    {
        var restore = scenario.StartsWith("restore", StringComparison.Ordinal);
        var heldGeneration = restore ? 4 : 3;
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new Fixture(false, options);
        await f.Seed();
        var protection = new EphemeralDataProtectionProvider();
        var (agent, inbox, clock, service, session) = await SetUpVictorReviewAsync(f, protection);
        var first = await inbox.ClaimAsync(session, default);
        Assert.NotNull(first);
        var current = first.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        var currentPlan = await f.Read();
        var old = current with { ExecutionId = Guid.NewGuid(), DeliveryPlanId = Guid.NewGuid(), AttemptId = Guid.NewGuid(),
            StageExecutionId = Guid.NewGuid(), Candidate = current.Candidate! with { Digest = Hash("old candidate"),
                Repositories = [current.Candidate.Repositories.Single() with { CandidateCommitSha = new string('a', 40) }] } };
        var original = currentPlan.Executions.Single(e => e.Id == current.ExecutionId);
        var plan = currentPlan with { Id = old.DeliveryPlanId.Value, Executions = [original with { Id = old.ExecutionId,
            Candidate = old.Candidate, Stages = [original.Stages.Last() with { Id = old.StageExecutionId }] }] };
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = f.Org, InstallationId = agent.Id,
            WorkstreamId = f.Project, DesiredEnvironmentKey = $"project-test:{f.Project:N}", ProviderNodeId = Guid.NewGuid(),
            ProviderId = OfficeComputePlacement.ProviderId, ProviderResourceId = "verified-guest", LeaseExpiresAt = DateTimeOffset.MaxValue,
            State = ComputeLifecycleState.Ready };
        f.Db.Add(env);
        await f.Db.SaveChangesAsync();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("index.html", CompressionLevel.NoCompression).Open()))
                writer.Write(new string('x', 41000));
            if (restore)
            {
                using (var writer = new StreamWriter(zip.CreateEntry("package.json").Open()))
                    writer.Write("""{"scripts":{"build":"node build.mjs"}}""");
                var pin = CSweet.UnitTests.ComputeNodeDependencyTests.Dependencies().Packages.Single();
                using var file = new StreamWriter(zip.CreateEntry("package-lock.json").Open());
                file.Write(JsonSerializer.Serialize(new { lockfileVersion = 3, packages = new Dictionary<string, object> {
                    ["node_modules/phaser"] = new { resolved = pin.Url, integrity = pin.Integrity } } }));
            }
        }
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var db = f.Db;
        var responses = new Dictionary<Guid, Sdk.ComputeOperation>();
        async Task<Sdk.ComputeEnvironment> ReadWorkspace()
        {
            var row = await db.ComputeEnvironments.AsNoTracking().SingleAsync();
            return new(row.Id, row.Revision, row.Generation, "running", row.State.ToString().ToLowerInvariant(),
                "ephemeral", clock.Now, row.LeaseExpiresAt, row.LastFailureCode);
        }
        var runtime = StateRuntime()
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(
                WorkDeliveryCapabilities.Read, (_, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]))
            .RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(WorkDeliveryCapabilities.Evidence,
                (r, _) => {
                    var candidate = plan.Executions.Single(e => e.Id == r.ExecutionId).Candidate!;
                    return Task.FromResult(new WorkDeliveryEvidenceResponse(candidate, [], bytes, hash, candidate.Repositories.Single().CandidateCommitSha));
                })
            .RegisterCapability<Sdk.ProvisionComputeRequest, Sdk.ComputeEnvironment>(Sdk.ComputeCapabilities.Provision, (_, _) => ReadWorkspace())
            .RegisterCapability<JsonElement, JsonElement>(Sdk.ComputeCapabilities.Read, async (r, ct) =>
                r.TryGetProperty("defaults", out _) ? Element(new Sdk.ComputeDefaults("Ready", f.Project, "office", null)
                { Features = ["guest-execution", "python", "docker-apps-v1", "office-npm-restore-v1", ComputeBuildArchive.Feature],
                    CachedImages = ["csweet/python:3.12", "csweet/node:22"] }) :
                r.TryGetProperty("operationId", out var id) ? Element(responses[id.GetGuid()]) : Element(await ReadWorkspace()))
            .RegisterCapability<JsonElement, Sdk.ComputeOperation>(Sdk.ComputeCapabilities.Execute, async (input, ct) =>
            {
                var work = input.GetProperty("workload").Deserialize<ComputeWorkload>(ComputeProtocol.Json)!.Validate("linux");
                var workspace = await db.ComputeEnvironments.SingleAsync(ct);
                if (work.NodeDependencies != null && workspace.State == ComputeLifecycleState.Busy)
                {
                    var previous = await db.ComputeOperations.SingleAsync(o => o.Generation == heldGeneration, ct);
                    Assert.Equal(previous.IdempotencyKey, input.GetProperty("idempotencyKey").GetString());
                    Assert.Equal(previous.WorkloadJson, JsonSerializer.Serialize(work, ComputeProtocol.Json));
                    previous.FailureCode = workspace.LastFailureCode = ComputeSoftware.Pending;
                    await db.SaveChangesAsync(ct);
                    return new Sdk.ComputeOperation(previous.Id, env.Id, previous.Generation, previous.Status, previous.FailureCode, null);
                }
                Assert.Equal(ComputeLifecycleState.Ready, workspace.State);
                Assert.Equal(workspace.Generation, input.GetProperty("expectedGeneration").GetInt64());
                var op = new ComputeOperation { Id = Guid.NewGuid(), EnvironmentId = env.Id, OrganizationId = f.Org,
                    InstallationId = agent.Id, Generation = ++workspace.Generation, Action = InfrastructureActions.Execute,
                    IdempotencyKey = input.GetProperty("idempotencyKey").GetString(), WorkloadJson = JsonSerializer.Serialize(work, ComputeProtocol.Json) };
                Sdk.ComputeWorkloadResult? result = null;
                if (op.Generation == 2)
                {
                    var part = Assert.IsType<ComputeBuildArchive>(work.BuildArchive);
                    db.PluginOperationalStates.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, AgentInstallationId = agent.Id,
                        Kind = "agent-operating-state", ExternalKey = part.PartKey(0), PayloadJson = JsonSerializer.Serialize(new {
                            schemaId = ComputeBuildArchive.SchemaId,
                            payload = new ComputeBuildInputPart(part.SourceCommitSha, hash, bytes.Length, 0, bytes) }, Json) });
                    result = new(BuildArchive: new(part.SourceCommitSha, hash, bytes.Length));
                    op.Status = "Completed";
                    op.Attempts = 1;
                    op.CompletedAt = clock.Now;
                    op.ResultJson = JsonSerializer.Serialize(result, Json);
                }
                else if (restore && op.Generation == 3)
                {
                    result = new(new(work.Command!.RequestId, 0, false));
                    op.Status = "Completed";
                    op.Attempts = 1;
                    op.CompletedAt = clock.Now;
                    op.ResultJson = JsonSerializer.Serialize(result, Json);
                }
                else if (restore && op.Generation == heldGeneration)
                {
                    workspace.State = ComputeLifecycleState.Busy;
                    op.Status = "Blocked";
                    op.FailureCode = "dispatch-authority-denied";
                    db.Add(op);
                    await new SoftwareReviews(db, f.Org, f.Project, clock.Now).RequireAsync(agent.Id,
                        scenario == "restore-unbound" ? Guid.NewGuid() : op.Id,
                        work.NodeDependencies!.Packages.Select(ComputeSoftware.Package).ToArray(), ct);
                    await db.SaveChangesAsync(ct);
                    throw new PlatformCapabilityException(Sdk.ComputeCapabilities.Execute, PlatformCapabilityErrorCode.Denied, "Download permission");
                }
                else
                {
                    workspace.State = ComputeLifecycleState.Busy;
                    if (op.Generation == 3)
                    {
                        // Reproduce the pre-upgrade inventory hold before the first shell dispatch.
                        Assert.NotNull(work.Command);
                        op.Status = "Blocked";
                        workspace.LastFailureCode = op.FailureCode = ComputeSoftware.Missing;
                    }
                    else
                    {
                        Assert.Equal(heldGeneration + 1, op.Generation);
                        Assert.Equal(current.Candidate!.Repositories.Single().CandidateCommitSha, work.BuildArchive!.SourceCommitSha);
                    }
                }
                db.Add(op);
                await db.SaveChangesAsync(ct);
                return responses[op.Id] = new(op.Id, env.Id, op.Generation, op.Status, op.FailureCode, result);
            });

        async Task<JsonElement> Review(WorkExecutionAssignment assignment)
        {
            var host = new AgentTestHost(new TechnicalAgent(), runtime, businessId: f.Org.ToString(), installationId: agent.Id.ToString());
            var reply = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(reply.Succeeded, reply.Error);
            return reply.Value!.Value;
        }

        var transfer = (await Review(old)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        Assert.Equal("awaiting-compute", transfer.OutcomeCode);
        var held = (await Review(old)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        if (restore)
        {
            held = (await Review(old)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
            Assert.Equal("awaiting-compute", held.OutcomeCode);
            Assert.Empty(held.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
        }
        var opId = restore ? (await db.ComputeOperations.SingleAsync(o => o.Generation == heldGeneration)).Id :
            Assert.Single(held.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
        var rejection = (await Review(old)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        Assert.Equal("changes_requested", rejection.OutcomeCode);
        Assert.Contains(restore ? ComputeSoftware.Pending : ComputeSoftware.Missing, rejection.Summary);
        var paused = new WorkDeliveryPlan { Id = old.DeliveryPlanId.Value, OrganizationId = f.Org,
            WorkstreamId = f.Project, Status = "Paused", CorrectionsJson = WorkDeliveryService.Encode(new[] {
                new WorkDeliveryCorrection(Guid.NewGuid(), old.ExecutionId, old.Candidate!.Digest, f.Board.Id, f.Manager.Id,
                    "Assigned", 3, [Guid.NewGuid()], FollowUpPlanId: scenario == "unrelated" ? Guid.NewGuid() : currentPlan.Id,
                    RemediationTaskIds: [f.Task.Id]) }) };
        paused.Executions.Add(new() { Id = old.ExecutionId, ScopeRevision = 1, BoardId = f.Board.Id, Scope = old.Scope,
            CandidateJson = WorkDeliveryService.Encode(old.Candidate), Status = "Blocked", CurrentStageKey = old.StageKey,
            Stages = [
                new() { Id = held.StageExecutionId, StageKey = old.StageKey, AgentInstallationId = agent.Id, Traversal = 2,
                    Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = held.OutcomeCode, Attempts = [
                        new() { Id = held.AttemptId, Status = WorkExecutionAttemptStatus.Completed, ResultJson = WorkDeliveryService.Encode(held) }] },
                new() { Id = Guid.NewGuid(), StageKey = old.StageKey, AgentInstallationId = agent.Id, Traversal = 3,
                    Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = rejection.OutcomeCode }] });
        db.Add(paused);
        var blocked = await db.ComputeOperations.SingleAsync(o => o.Id == opId);
        switch (scenario)
        {
            case "attempted": blocked.Attempts = 1; break;
            case "lease": blocked.DispatchLeaseId = Guid.NewGuid(); break;
            case "approval": blocked.FailureCode = env.LastFailureCode = ComputeSoftware.Pending; break;
            case "restore-rechecked": blocked.FailureCode = env.LastFailureCode = ComputeSoftware.Missing; break;
            case "restore-drift": blocked.WorkloadJson = blocked.WorkloadJson!.Replace("phaser-3.90.0", "phaser-3.91.0"); break;
            case "wrong-receipt": (await db.ComputeOperations.SingleAsync(o => o.Generation == 2)).ResultJson = "{}"; break;
            case "wrong-source":
                var input = await db.ComputeOperations.SingleAsync(o => o.Generation == 2);
                input.WorkloadJson = input.WorkloadJson!.Replace(new string('a', 40), new string('b', 40));
                break;
            case "changed-part":
                var saved = await db.PluginOperationalStates.SingleAsync(s => s.Kind == "agent-operating-state");
                saved.PayloadJson = saved.PayloadJson.Replace(Convert.ToBase64String(bytes), Convert.ToBase64String(new byte[bytes.Length]));
                break;
            case "stale-generation": env.Generation++; break;
            case "unknown-result": blocked.LastResultSequence = 1; break;
            case "different-command": blocked.WorkloadJson = blocked.WorkloadJson!.Replace("import hashlib", "import sys,hashlib"); break;
        }
        await db.SaveChangesAsync();
        plan = currentPlan;
        var waiting = await Review(current);
        Assert.Empty(waiting.Deserialize<WorkExecutionOutcomeV1>(Json)!.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
        await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, waiting, null), default);
        await service.PulseAsync();
        Assert.Equal("WaitingForEvidence", (await f.Read()).Executions.Single(e => e.Id == current.ExecutionId).Status);

        await using var fresh = new CSweetDbContext(options);
        db = fresh;
        var restarted = new AgentWorkInbox(db, protection, TimeProvider.System);
        var recovery = new WorkDeliveryService(db, new ScopedActionAuthorizationService(db), f.Client, clock, restarted);
        await recovery.PulseAsync();
        await restarted.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, waiting, null), default);
        await recovery.PulseAsync();
        var next = await restarted.ClaimAsync(session, default);
        var retained = await db.ComputeOperations.SingleAsync(o => o.Id == opId);
        if (scenario is not ("replaced" or "restore" or "restore-rechecked"))
        {
            Assert.Null(next);
            Assert.Equal("Blocked", retained.Status);
            Assert.Equal("busy", (await ReadWorkspace()).State);
            return;
        }
        Assert.NotNull(next);
        var resumed = next.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
        Assert.Equal(current.ExecutionId, resumed.ExecutionId);
        Assert.Equal(current.Candidate!.Digest, resumed.Candidate!.Digest);
        Assert.Equal(agent.Id, resumed.AgentInstallationId);
        Assert.NotEqual(first.WorkId, next.WorkId);
        Assert.Equal("Superseded", retained.Status);
        Assert.Equal(0, retained.Attempts);
        Assert.Equal(scenario == "restore" ? ComputeSoftware.Pending : ComputeSoftware.Missing, retained.FailureCode);
        if (restore) Assert.Equal("Pending", (await db.Set<ProjectSoftware>().SingleAsync()).State);
        Assert.Null(retained.ResultJson);
        Assert.Equal(DateTimeOffset.MaxValue, (await db.ComputeProviderWakes.SingleAsync(w => w.Id == opId)).NextAttemptAt);
        Assert.Single(await db.AuditOutbox.Where(a => a.RequestJson.Contains(opId.ToString())).ToArrayAsync());
        Assert.Equal("ready", (await ReadWorkspace()).State);
        Assert.Equal(2, await db.AgentWorkItems.CountAsync(w => w.SourceType == "WorkDeliveryStage"));
        Assert.Equal("Paused", (await db.WorkDeliveryPlans.SingleAsync(p => p.Id == paused.Id)).Status);
        plan = (await recovery.ReadAsync(f.Org, f.Manager.Id, new(f.Project, f.PlanId))).Single();
        var sent = (await Review(resumed)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        var replay = (await Review(resumed)).Deserialize<WorkExecutionOutcomeV1>(Json)!;
        var sentId = Assert.Single(sent.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds);
        Assert.Equal(sentId, Assert.Single(replay.Output.Deserialize<WorkDeliveryComputePending>(Json)!.OperationIds));
        Assert.Equal(sentId, (await db.ComputeOperations.SingleAsync(o => o.Generation > heldGeneration)).Id);
        Assert.Single(await db.ComputeProviderWakes.Where(w => w.Id == sentId).ToArrayAsync());
        if (scenario == "restore")
            await CheckSoftwareDiscussionAsync(f, db, restarted, retained, clock, bytes, current);
    }

    private static async Task CheckSoftwareDiscussionAsync(Fixture f, CSweetDbContext db, AgentWorkInbox inbox,
        ComputeOperation retained, TimeProvider clock, byte[] source, WorkExecutionAssignment original)
    {
        var pins = JsonSerializer.Deserialize<ComputeWorkload>(retained.WorkloadJson!, ComputeProtocol.Json)!.NodeDependencies!;
        var task = await db.CoreWorkTasks.SingleAsync(t => t.Id == f.Task.Id);
        var sha = new string('c', 40);
        task.Status = CSweet.Domain.Core.WorkTaskStatus.Blocked;
        task.MergeCommitSha = sha;
        var assignments = await db.WorkItemStageAssignments.Where(a => a.WorkItemId == task.Id).ToListAsync();
        var qa = assignments.Single(a => a.StageKey == "quality");
        qa.PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation;
        qa.AgentInstallationId = Guid.NewGuid();
        var plan = await db.WorkDeliveryPlans.SingleAsync(p => p.Id == f.PlanId);
        plan.ScopesJson = WorkDeliveryService.Encode(WorkDeliveryService.Scopes(plan).Select(s =>
            !s.ChildIds.Contains(task.Id) ? s : s with { ChildDeliveryDigests = new Dictionary<Guid, string>(s.ChildDeliveryDigests)
                { [task.Id] = WorkDeliveryService.TaskDeliveryDigest(task, assignments) } }).ToArray());
        (await db.SourceControlRepositories.SingleAsync()).IsPrivate = true;
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "quality", Traversal = 1,
            AgentInstallationId = qa.AgentInstallationId, OrganizationUserId = qa.OrganizationUserId,
            Status = WorkStageExecutionStatus.Blocked, LastOutcomeCode = "blocked" };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Status = WorkExecutionAttemptStatus.Completed };
        stage.Attempts.Add(attempt);
        var run = new WorkSprintExecution { OrganizationId = f.Org, BoardId = f.Board.Id,
            Status = WorkSprintExecutionStatus.Active, Items = [new() { WorkItemId = task.Id, WorkItem = task,
                CurrentStageKey = "quality", Traversal = 1, Status = WorkItemExecutionStatus.Blocked, Stages = [stage] }] };
        string Observation(string digest) => WorkDeliveryService.Encode(new WorkExecutionOutcomeV1(stage.Id, attempt.Id,
            "Blocked", "blocked", "Verify the permission for this lock.", Element(new { }),
            [new("commit", "source", sha), new("qa-development-launch", "observation",
                JsonSerializer.Serialize(new { SourceCommitSha = sha, LockSha256 = digest }))],
            [AgentTicketFeedback.DecisionRequiredDiagnostic]));
        attempt.ResultJson = Observation(pins.LockfileSha256);
        var downloads = new ComputeProjectPackages { WorkstreamId = f.Project, OrganizationId = f.Org, Revision = 1,
            PinsJson = JsonSerializer.Serialize(pins.Packages, ComputeProtocol.Json) };
        db.Add(downloads);
        db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation, SubjectId = retained.InstallationId,
            ScopeKind = CSweet.Domain.Security.GrantScopeKind.Board, ScopeId = f.Board.Id,
            Action = CSweet.Contracts.WorkManagement.WorkItemActions.ReadComments });
        await db.SaveChangesAsync();
        var repository = System.Reflection.DispatchProxy.Create<CSweet.Application.SourceControl.ITrustedSourceControlHostClient, PermissionSource>();
        var snapshots = (PermissionSource)repository;
        var orchestrator = new WorkOrchestrator(db, inbox, null!, null!, [], clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkOrchestrator>.Instance, repository);
        async Task Pulse()
        {
            await orchestrator.RestoreSoftwareDiscussionAsync(run, clock.GetUtcNow(), default);
            await db.SaveChangesAsync();
        }
        await Pulse();
        var software = await db.Set<ProjectSoftware>().SingleAsync();
        software.State = "Approved";
        await db.SaveChangesAsync();
        attempt.ResultJson = Observation(Hash("other lock"));
        await Pulse();
        Assert.False(await db.WorkItemComments.AnyAsync(c => c.WorkItemId == task.Id && c.Kind == "build.recovery"));
        attempt.ResultJson = Observation(pins.LockfileSha256);
        await Pulse();
        db.ChangeTracker.Clear();
        await Pulse();
        var comment = await db.WorkItemComments.SingleAsync(c => c.WorkItemId == task.Id && c.Kind == "build.recovery");
        Assert.Equal(retained.Id.ToString("D"), comment.CausationId);
        Assert.Contains(pins.LockfileSha256, comment.Body);
        Assert.Single(await db.WorkItemActivities.Where(a => a.IdempotencyKey == comment.IdempotencyKey).ToListAsync());
        Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
        Assert.Single(stage.Attempts);
        var notification = await db.AgentPlatformEventOutbox.SingleAsync(n => n.EventType == WorkItemDiscussion.Changed &&
            n.TargetInstallationId == retained.InstallationId && n.IdempotencyKey.StartsWith($"ticket-discussion:{comment.Id:N}:"));
        var hint = JsonSerializer.Deserialize<JsonElement>(notification.DataJson);
        Assert.True(hint.GetProperty("requiresResponse").GetBoolean());
        var reviewer = await db.CoreOrganizationUsers.SingleAsync(u => u.AgentInstallationId == retained.InstallationId);
        var ticket = new WorkItem(task.Id, f.Org, null, null, "Task", "Independent check", "", "Blocked", "High", null, 0, 1, null);
        var thread = new List<CSweet.WorkManagement.Contracts.WorkItemComment> {
            new(comment.Id, task.Id, comment.AuthorKind.ToString(), comment.AuthorSubjectId, comment.AuthorDisplayName,
                comment.Body, comment.Revision, comment.CreatedAt, null) { Kind = comment.Kind } };
        var runtime = StateRuntime()
            .RegisterCapability<WorkItemReference, WorkItem>(WorkItemCapabilities.Read, (_, _) => Task.FromResult(ticket))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkItemCapabilities.ReadComments,
                (_, _) => Task.FromResult(new WorkItemCommentPage(thread.ToArray(), 1, 100, false, 1)))
            .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (request, _) =>
            {
                Assert.Contains(pins.LockfileSha256, request.GetRawText());
                return Task.FromResult(Element(new { text = "The record covers package permissions only. QA is still open.", finishReason = "stop" }));
            })
            .RegisterCapability<CommentOnWorkItemRequest, CSweet.WorkManagement.Contracts.WorkItemComment>(
                WorkItemCapabilities.Comment, (request, _) =>
                {
                    Assert.Equal($"{comment.Id:D}:{comment.Revision}", request.CausationId);
                    thread.Add(new(Guid.NewGuid(), task.Id, "AgentInstallation", retained.InstallationId,
                        reviewer.DisplayName, request.Body, 1, clock.GetUtcNow(), null)
                        { Kind = request.Kind, CausationId = request.CausationId });
                    return Task.FromResult(thread.Last());
                });
        for (var delivery = 0; delivery < 2; delivery++)
        {
            var agent = new TechnicalAgent();
            var configured = await runtime.ExecuteCapabilityAsync(agent, AgentConfigurationCapabilities.Update,
                new { settings = new { llmProviderId = Guid.NewGuid(), llmModel = "scripted-test" } });
            Assert.True(configured.Succeeded, configured.Error);
            var host = new AgentTestHost(agent, runtime, new(reviewer.Id.ToString(), reviewer.DisplayName, null,
                "Reviewer", null, [], null, null, null), f.Org.ToString(), retained.InstallationId.ToString());
            var reply = await host.DeliverEventAsync(notification.EventType, hint, notification.Id);
            Assert.True(reply.Succeeded, reply.Error);
        }
        var report = Assert.Single(thread, c => c.Kind == "discussion.reply");
        Assert.Equal(retained.InstallationId, report.AuthorSubjectId);
        var saved = new CSweet.Domain.WorkManagement.WorkItemComment { Id = report.Id, WorkItemId = task.Id, OrganizationId = f.Org,
            Kind = report.Kind, AuthorKind = CSweet.Domain.Security.GrantSubjectKind.AgentInstallation, AuthorSubjectId = Guid.NewGuid(),
            AuthorDisplayName = report.AuthorDisplayName, Body = report.Body, CausationId = report.CausationId, CreatedAt = report.CreatedAt };
        db.Add(saved);
        await db.SaveChangesAsync();
        await Pulse();
        Assert.Equal(0, snapshots.Reads);
        saved.AuthorSubjectId = report.AuthorSubjectId;
        await db.SaveChangesAsync();
        snapshots.Sha = new string('d', 40);
        snapshots.Archive = source;
        await Pulse();
        snapshots.Sha = sha;
        snapshots.Archive = [];
        await Pulse();
        Assert.False(await db.WorkItemComments.AnyAsync(c => c.Kind == "software.approval.v1"));
        snapshots.Archive = source;
        await Pulse();
        db.ChangeTracker.Clear();
        await Pulse();
        Assert.Equal(3, snapshots.Reads);
        var proof = await db.WorkItemComments.SingleAsync(c => c.Kind == "software.approval.v1");
        Assert.Equal($"{attempt.Id:N}:{sha}:{report.Id:N}:1", proof.CausationId);
        Assert.Equal(pins.LockfileSha256, proof.ArtifactDigest);
        Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
        var next = original with { StageExecutionId = stage.Id, ItemId = task.Id, StageKey = "quality",
            DeliveryPlanId = plan.Id, Attempt = 2 };
        var current = await orchestrator.CurrentSoftwareEvidenceAsync(stage, next, sha, f.Repositories.Single(), default);
        Assert.Equal(proof.Kind, current?.Kind);
        Assert.Contains(sha, current!.Value);
        (await db.Set<ProjectSoftware>().SingleAsync()).State = "Revoked";
        await db.SaveChangesAsync();
        Assert.Equal("software.unverified.v1",
            (await orchestrator.CurrentSoftwareEvidenceAsync(stage, next, sha, f.Repositories.Single(), default))?.Kind);
    }

    public class PermissionSource : System.Reflection.DispatchProxy
    {
        public string Sha = "";
        public byte[] Archive = [];
        public int Reads;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            Assert.Equal("PrepareInternalWorkspaceAsync", method!.Name);
            Reads++;
            return Task.FromResult(new CSweet.Application.SourceControl.TrustedWorkspaceSnapshot(
                "review", Sha, false, Archive, Hash("manifest"), 1, Archive.Length));
        }
    }
}
