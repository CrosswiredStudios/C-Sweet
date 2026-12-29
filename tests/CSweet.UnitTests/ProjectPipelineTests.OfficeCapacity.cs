using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ProjectPipelineTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("wake")]
    [InlineData("missed")]
    [InlineData("legacy")]
    [InlineData("revoked")]
    [InlineData("unrelated")]
    public Task Office_capacity_resumes_the_same_QA_build_once_after_restart(string scenario) =>
        ExerciseRepositoryAsync(() => new Builder(), null, "delegated", (options, db, pipeline, owner) =>
            ExerciseOfficeWaitAsync(options, db, pipeline, owner, scenario));

    private static async Task ExerciseOfficeWaitAsync(DbContextOptions<CSweetDbContext> options,
        CSweetDbContext db, ProjectPipeline pipeline, Guid owner, string scenario)
    {
        var org = pipeline.OrganizationId;
        var project = pipeline.WorkstreamId;
        var clock = new ComputeDispatchTests.Clock { Now = DateTimeOffset.UtcNow.AddSeconds(1) };
        var office = Guid.NewGuid();
        var digest = "sha256:" + new string('a', 64);
        var template = new ComputeTemplate(OfficeComputePlacement.TemplateId(digest), "linux", "x64", digest,
            ["docker", "docker-apps-v1"]);
        var source = new RepositorySource(null) { OfficeTemplate = template.Id };
        var run = await db.Set<PipelineRun>().AsTracking().SingleAsync();
        run.Retry = 1;
        var reservation = new QualityReservation { Id = Guid.NewGuid(), WorkstreamId = project, RunId = run.Id,
            StageId = Guid.NewGuid(), InstallationId = Guid.NewGuid(), Digest = run.CommitSha };
        db.Add(reservation);
        db.CoreOrganizations.Add(new() { Id = org, Name = "Office capacity" });
        var agent = await db.AgentInstallations.Include(x => x.Grant).AsTracking().SingleAsync();
        var required = JsonSerializer.Deserialize<string[]>(agent.Grant!.RequiredCapabilitiesJson)!;
        agent.Grant.RequiredCapabilitiesJson = JsonSerializer.Serialize(required.Append(InfrastructureActions.Provision));
        db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, SubjectId = agent.Id,
            SubjectKind = GrantSubjectKind.AgentInstallation, ScopeId = project, ScopeKind = GrantScopeKind.Workstream,
            Action = InfrastructureActions.Provision, GrantedAt = clock.Now.AddMinutes(-1), ExpiresAt = clock.Now.AddHours(1),
            ConstraintsJson = JsonSerializer.Serialize(new ComputeGrantConstraints(1, new(2, 2048, 20480), 1, 600,
                ["linux"], ["x64"], [template.Id]), ComputeProtocol.Json) });
        await ComputeWorkloadDispatchTests.RegisterOfficeAsync(db, org, office, template, clock.Now, "office-npm-restore-v1");
        var node = await db.ExecutionNodes.AsTracking().SingleAsync();
        node.LastHeartbeatAt = clock.Now.AddMinutes(-2);
        await db.SaveChangesAsync();

        async Task Advance()
        {
            await using var fresh = new CSweetDbContext(options);
            var registry = new ComputeRegistry(fresh, clock, new AuditExecutionContextAccessor());
            await new DeliveryEvidenceCapabilityHandler(fresh, clock).AdvancePipelineAsync(run.Id, default, source,
                new ComputeBroker(fresh, registry, clock, new ComputeBrokerTests.Audit()));
        }
        await Advance();
        db.ChangeTracker.Clear();
        var reviews = new SoftwareReviews(db, org, project, clock.Now);
        var item = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items);
        await reviews.DecideAsync(owner, null, new([new(item.Id, item.Revision)], "Approved", "Project packages"), default);
        await Advance();
        db.ChangeTracker.Clear();
        var held = await db.Set<PipelineRun>().AsTracking().SingleAsync();
        Assert.Equal(("Building", PipelineAuthority.WaitingForOffice), (held.Status, held.Diagnostic));
        var build = Assert.IsType<Guid>(held.BuildId);
        Assert.Empty(db.ComputeOperations);
        Assert.Single(db.Set<OfficeComputeCapacityRequest>());
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default));
        var refreshes = await db.ApplicationRealtimeOutbox.CountAsync(e => e.DataJson.Contains("pipeline.run"));
        var reads = source.Snapshots;
        clock.Now = held.DueAt;
        await Advance();
        Assert.Equal(reads, source.Snapshots);
        Assert.Equal(refreshes, await db.ApplicationRealtimeOutbox.CountAsync(e => e.DataJson.Contains("pipeline.run")));
        db.ChangeTracker.Clear();

        // Recreate the pre-upgrade block after its availability event was delivered.
        if (scenario is "legacy" or "unrelated")
        {
            var previous = await db.Set<PipelineRun>().AsTracking().SingleAsync();
            previous.Status = "Blocked";
            previous.Diagnostic = scenario == "legacy" ? "Waiting for available Office compute capacity." : "Access denied.";
            previous.DueAt = clock.Now;
        }
        if (scenario == "revoked")
            (await db.ScopedActionGrants.AsTracking().SingleAsync()).RevokedAt = clock.Now;
        if (scenario == "missed") clock.Now = clock.Now.AddSeconds(31);
        (await db.ExecutionNodes.AsTracking().SingleAsync()).LastHeartbeatAt = clock.Now;
        await db.SaveChangesAsync();
        if (scenario != "missed")
        {
            for (var i = 0; i < 2; ++i)
            {
                await OfficeComputePlacement.WakeWaitingAsync(db, org, office, 1, template.Id, clock.Now, default);
                await db.SaveChangesAsync();
            }
            Assert.Single(db.AgentPlatformEventOutbox.Where(e => e.EventType == "com.csweet.compute.available.v1"));
        }
        await Advance();
        await Advance();
        await using var check = new CSweetDbContext(options);
        var result = await check.Set<PipelineRun>().SingleAsync();
        Assert.Equal((run.Id, build, 1, 0), (result.Id, result.BuildId, result.Retry, result.Failures));
        Assert.Equal(build, (await check.Set<ProjectBuildAttempt>().SingleAsync()).Id);
        Assert.Equal(reservation.Id, (await check.Set<QualityReservation>().SingleAsync()).Id);
        Assert.Equal(1, (await check.ComputeProjectPackages.SingleAsync()).Revision);
        if (scenario is "revoked" or "unrelated")
        {
            Assert.Equal("Blocked", result.Status);
            Assert.Empty(check.ComputeEnvironments);
            Assert.Empty(check.ComputeOperations);
            return;
        }
        Assert.True(result.Status == "Building", result.Diagnostic);
        Assert.Equal(refreshes + 1, await check.ApplicationRealtimeOutbox.CountAsync(e => e.DataJson.Contains("pipeline.run")));
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(check, org, owner, default));
        var workspace = await check.ComputeEnvironments.SingleAsync();
        Assert.Equal("project-job:" + build.ToString("N"), workspace.DesiredEnvironmentKey);
        Assert.Equal(office, workspace.ProviderNodeId);
        var provision = await check.ComputeOperations.SingleAsync();
        Assert.Equal((workspace.Id, InfrastructureActions.Provision), (provision.EnvironmentId, provision.Action));
        Assert.Equal(provision.Id, (await check.ComputeProviderWakes.SingleAsync()).OperationId);
        Assert.Empty(check.Set<OfficeComputeCapacityRequest>());
    }
}
