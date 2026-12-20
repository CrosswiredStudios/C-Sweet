using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class AgentRuntimeManagerTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Runtime_activation_and_passive_discovery_do_not_request_a_workspace_after_restart()
    {
        await using var fixture = new ComputeBrokerTests.Fixture();
        await fixture.SeedAsync();
        fixture.Db.AgentSchedules.Add(new AgentSchedule { Id = Guid.NewGuid(), AgentInstallationId = fixture.Installation,
            ActivationMode = ActivationMode.OnDemand, IsEnabled = true });
        (await fixture.Db.Workstreams.SingleAsync()).Status = WorkstreamStatus.Active;
        await fixture.Db.SaveChangesAsync();

        var delivery = Guid.NewGuid();
        for (var pass = 0; pass < 2; pass++)
        {
            await using var db = new CSweetDbContext(fixture.Options);
            var defaults = new ComputeDefaultsService(db, TimeProvider.System,
                new ComputeGrantAdministration(db, TimeProvider.System, new AuditExecutionContextAccessor()));
            var manager = CreateManager(db, new FakeRunner(), computeDefaults: defaults);
            Assert.Equal(pass == 0, await manager.EnsureRuntimeQueuedAsync(fixture.Installation, "Hired employee"));
            var observed = await ReadFromHiredAgentAsync(fixture, defaults, delivery);
            Assert.Equal(OfficeComputeCapacityRequest.WaitingReason, observed.ErrorCode);
            Assert.Equal("Pending", observed.State);
            Assert.Null(observed.TemplateId);
            Assert.Empty(await db.Set<ComputeLocalSetup>().ToListAsync());
            Assert.Empty(await db.Set<OfficeComputeCapacityRequest>().ToListAsync());
            Assert.Empty(await db.ComputeEnvironments.ToListAsync());
            Assert.Single(await db.AgentRuntimeInstances.ToListAsync());
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Only_explicit_development_mode_uses_a_ready_legacy_template_after_an_office_wait()
    {
        await using var fixture = new ComputeBrokerTests.Fixture();
        await fixture.SeedAsync();
        (await fixture.Db.Workstreams.SingleAsync()).Status = WorkstreamStatus.Active;
        var template = new ComputeTemplate("test-linux", "linux", "x64", "sha256:" + new string('a', 64), ["docker"]);
        fixture.Db.ComputeTemplates.Add(new() { Id = Guid.NewGuid(), OrganizationId = fixture.Organization,
            TemplateId = template.Id, Enabled = true, TemplateJson = JsonSerializer.Serialize(template, ComputeProtocol.Json) });
        fixture.Db.Add(new ComputeLocalSetup { Id = Guid.NewGuid(), OrganizationId = fixture.Organization,
            State = "Ready", TemplateId = template.Id, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        await fixture.Db.SaveChangesAsync();

        var delivery = Guid.NewGuid();
        foreach (var legacy in new[] { false, true, false })
        {
            await using var db = new CSweetDbContext(fixture.Options);
            var defaults = new ComputeDefaultsService(db, TimeProvider.System,
                new ComputeGrantAdministration(db, TimeProvider.System, new AuditExecutionContextAccessor()),
                preparation: new ComputePreparationMode(legacy));
            var beforeDelivery = await ReadFromHiredAgentAsync(fixture, defaults, delivery);
            Assert.Equal(legacy ? template.Id : null, beforeDelivery.TemplateId);
            await defaults.EnsureRequestedAsync(fixture.Installation, default);
            var observed = await ReadFromHiredAgentAsync(fixture, defaults, delivery);
            Assert.Equal(legacy ? "Ready" : "Pending", observed.State);
            Assert.Equal(legacy ? template.Id : null, observed.TemplateId);
            Assert.Equal(legacy ? null : OfficeComputeCapacityRequest.WaitingReason, observed.ErrorCode);
            Assert.Empty(await db.Set<OfficeComputeCapacityRequest>().ToListAsync());
        }
    }

    private static async Task<CSweet.Agent.SDK.Compute.ComputeDefaults> ReadFromHiredAgentAsync(
        ComputeBrokerTests.Fixture fixture, ComputeDefaultsService defaults, Guid delivery, bool requestWorkspace = false, string? requiredOs = null, string? preferredOs = null)
    {
        var employee = new ComputeStatusReader(fixture.Workstream, requestWorkspace, requiredOs, preferredOs);
        var handler = new ComputeCapabilityHandler(fixture.Broker, defaults);
        var capabilities = new HashSet<string> { InfrastructureActions.Read, InfrastructureActions.Provision };
        var session = new AgentSession("session", employee.AgentId, fixture.Installation.ToString("D"),
            fixture.Organization.ToString("D"), "runtime", "tick", new(new HashSet<string>(), new HashSet<string>(), capabilities, 1));
        var tool = new McpToolCatalog([handler]).List(capabilities).Single(x => x.Capability == InfrastructureActions.Read);
        var platform = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(
            InfrastructureActions.Read, async (request, _) =>
            {
                JsonSchemaValidator.Validate(request, tool.InputSchema);
                var response = await ComputeCapabilityTests.Invoke(handler, session, tool.Capability, request);
                Assert.True(response.Succeeded, response.Error);
                return response.Payload.ToElement();
            });
        var host = new AgentTestHost(employee, platform, businessId: fixture.Organization.ToString("D"),
            installationId: fixture.Installation.ToString("D"));
        var reply = await host.DeliverEventAsync("project-work-available", new { }, delivery);
        Assert.True(reply.Succeeded, reply.Error);
        return Assert.IsType<CSweet.Agent.SDK.Compute.ComputeDefaults>(employee.Observed);
    }

    private sealed class ComputeStatusReader(Guid project, bool requestWorkspace, string? requiredOs = null, string? preferredOs = null) : ICSweetAgent
    {
        public string AgentId => "compute-status-reader";
        public string Version => "1.0.0";
        public CSweet.Agent.SDK.Compute.ComputeDefaults? Observed { get; private set; }
        public async Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken token) =>
            Observed = requiredOs != null || preferredOs != null ? await context.Platform.Compute.RequestProjectWorkspaceAsync(project, requiredOs, preferredOs, token) :
                requestWorkspace ? await context.Platform.Compute.RequestProjectWorkspaceAsync(project, token) : await context.Platform.Compute.GetProjectDefaultsAsync(project, token);
        public Task<AgentWorkResult> ExecuteCapabilityAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken token) =>
            throw new NotSupportedException();
    }

    [Fact, Trait("Category", "AgentHarness")]
    public Task Hired_employee_replays_office_availability_and_only_the_assigned_office_claims_the_vm()
        => VerifyHiredOfficePlacementAsync(new ComputeBrokerTests.Fixture());

    [Fact, Trait("Category", "AgentHarness")]
    public Task Mac_office_claims_an_arm64_workspace_after_replayed_availability()
        => VerifyHiredOfficePlacementAsync(new ComputeBrokerTests.Fixture(), architecture: "arm64");

    private static async Task<Guid> RegisterWorkspaceImageAsync(ComputeBrokerTests.Fixture fixture)
    {
        var owner = await ComputeSoftwareTests.AddOwnerAsync(fixture);
        await new ComputeRegistry(fixture.Db, TimeProvider.System, new AuditExecutionContextAccessor())
            .PutInventoryAsync(fixture.Organization, "sha256:" + new string('a', 64),
                [new SoftwareItem("tool", "docker", "1", "guest:/usr/bin/docker", new string('d', 64), "Workspace")], default);
        return owner;
    }

    private static async Task ApproveWorkspaceAsync(CSweetDbContext db, ComputeBrokerTests.Fixture fixture, Guid owner)
    {
        var reviews = new SoftwareReviews(db, fixture.Organization, fixture.Workstream, DateTimeOffset.UtcNow);
        var queue = (await reviews.ReadAsync(null, default)).Reviews.Items;
        Assert.Single(queue);
        Assert.All(queue, item => { Assert.Equal("Pending", item.State); Assert.Null(item.Reviewer); });
        Assert.Contains(queue, item => item.Item.Source == "guest:/usr/bin/docker");
        await reviews.DecideAsync(owner, null, new(queue.Select(item => new SoftwareChoice(item.Id, item.Revision)).ToArray(),
            "Approved", "Approve the extra tool for this project"), default);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("pending")]
    [InlineData("missing")]
    [InlineData("declined")]
    public Task VerifiedOfficeResumesTheSameTestComputerWithoutAnOwnerGrant(string scenario) =>
        VerifyHiredOfficePlacementAsync(new ComputeBrokerTests.Fixture(), automatic: scenario);

    internal static async Task<Guid?> VerifyHiredOfficePlacementAsync(ComputeBrokerTests.Fixture storage,
        Func<ICSweetAgent>? createEmployee = null, Action<AgentTestRuntime>? configurePlatform = null, string architecture = "x64",
        string? automatic = null)
    {
        await using var fixture = storage;
        await fixture.SeedAsync(false);
        var reviewer = automatic == null ? await RegisterWorkspaceImageAsync(fixture) : await ComputeSoftwareTests.AddOwnerAsync(fixture);
        using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = TimeProvider.System;
        var now = clock.GetUtcNow();
        using var cert = new CertificateRequest("CN=Office-test", nodeKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        var pool = new ExecutionPool { Id = Guid.NewGuid(), AllowedBusinessIdsJson = JsonSerializer.Serialize(new[] { fixture.Organization }) };
        var office = new ExecutionNode { Id = Guid.NewGuid(), ExecutionPoolId = pool.Id, ApprovedAt = now,
            OperatingSystem = architecture == "arm64" ? "macos" : "windows", Architecture = architecture, NodeVersion = "0.17.2",
            Status = ExecutionNodeStatus.Ready, LastHeartbeatAt = now, CertificateExpiresAt = now.AddDays(1),
            IssuedCertificateBase64 = Convert.ToBase64String(cert.RawData), CertificateThumbprint = cert.Thumbprint };
        var db = fixture.Db;
        db.ExecutionPools.Add(pool);
        db.ExecutionNodes.Add(office);
        var agentImage = "sha256:" + new string('c', 64);
        var fleet = new ExecutionFleetOptions { PublicLaunchEnabled = office.OperatingSystem == "macos" };
        if (office.OperatingSystem == "windows")
        {
            var enrollment = new ExecutionNodeEnrollment { Id = Guid.NewGuid(), ExecutionPoolId = pool.Id, ExecutionNodeId = office.Id,
                ApprovedAt = now, Status = ExecutionEnrollmentStatus.Approved, TokenHash = Guid.NewGuid().ToString("N") };
            db.ExecutionNodeEnrollments.Add(enrollment);
            db.ExecutionNodeProviders.Add(new() { Id = Guid.NewGuid(), ExecutionNodeId = office.Id, ProviderId = "hyperv-gen2",
                BrokerProtocolVersion = "1.1", GuestImageDigest = agentImage, CertificationSuiteVersion = "hire-suite",
                CertificationEvidenceDigest = "sha256:" + new string('e', 64), CertifiedAt = now.AddHours(-1),
                IsAvailable = true, SupportsBuilderWorkloads = true, SupportsRuntimeWorkloads = true });
            fleet.CombinedOfficeEnrollmentId = enrollment.Id;
        }
        var pinnedImages = Microsoft.Extensions.Options.Options.Create(new AgentRuntimeManagerOptions {
            RequiredCertificationSuiteVersion = "hire-suite", BuilderGuestImageDigest = agentImage, RuntimeGuestImageDigest = agentImage });
        db.AgentSchedules.Add(new AgentSchedule { Id = Guid.NewGuid(), AgentInstallationId = fixture.Installation,
            ActivationMode = ActivationMode.OnDemand, IsEnabled = true });
        (await db.Workstreams.SingleAsync()).Status = WorkstreamStatus.Active;
        await db.SaveChangesAsync();
        ComputeDefaultsService Defaults(CSweetDbContext store) => new(store, clock,
            new ComputeGrantAdministration(store, clock, new AuditExecutionContextAccessor()));
        var defaults = Defaults(db);
        Assert.True(await CreateManager(db, new FakeRunner(), computeDefaults: defaults)
            .EnsureRuntimeQueuedAsync(fixture.Installation, "Hired employee"));
        var taskDelivery = Guid.NewGuid();
        await ReadFromHiredAgentAsync(fixture, defaults, taskDelivery, requestWorkspace: true);
        await ReadFromHiredAgentAsync(fixture, defaults, taskDelivery, requestWorkspace: true);
        Assert.Equal(fixture.Workstream, (await db.Set<OfficeComputeCapacityRequest>().SingleAsync()).ProjectId);
        var digest = "sha256:" + new string('a', 64);
        var template = OfficeComputePlacement.TemplateId(digest);
        var offer = new Office.Contracts.ControlPlane.OfficeComputeOffer { OrganizationId = fixture.Organization.ToString("D"),
            TemplateId = template, ImageDigest = digest, MaximumEnvironments = 1, CpuCount = 2, MemoryMib = 2048, DiskMib = 20480 };
        offer.Features.Add("docker");
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default);
        Assert.Null(office.ComputeTemplateId);
        var installed = new OfficeComputeImageApproval(fixture.Organization, digest, ["docker"]);
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default,
            new() { CombinedInstallImage = installed with { OrganizationId = Guid.NewGuid() } });
        Assert.Null(office.ComputeTemplateId);
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default,
            new() { CombinedInstallImage = installed, ApprovedImages = [installed with { ImageDigest = "sha256:" + new string('b', 64) }] });
        Assert.Null(office.ComputeTemplateId);
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default,
            new() { CombinedInstallImage = installed });
        Assert.Equal(template, office.ComputeTemplateId);
        await OfficeComputePlacement.WakeWaitingAsync(db, fixture.Organization, office.Id, 1, template, now, default);
        await db.SaveChangesAsync();
        await OfficeComputePlacement.WakeWaitingAsync(db, fixture.Organization, office.Id, 1, template, now, default);
        await db.SaveChangesAsync();
        var wake = await db.AgentPlatformEventOutbox.SingleAsync(x => x.EventType == "com.csweet.compute.available.v1");
        Assert.Equal(fixture.Installation, wake.TargetInstallationId);
        using var signer = new ComputeDispatchTests.Signer();
        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var restarted = new CSweetDbContext(fixture.Options, fleetOptions: Microsoft.Extensions.Options.Options.Create(fleet), runtimeOptions: pinnedImages);
            var registry = new ComputeRegistry(restarted, clock, new AuditExecutionContextAccessor());
            var broker = new ComputeBroker(restarted, registry, clock, fixture.Ledger);
            var employee = createEmployee?.Invoke() ?? new ProjectWorkspaceRequester(architecture, automatic != null);
            var handler = new ComputeCapabilityHandler(broker, Defaults(restarted));
            var capabilities = new HashSet<string> { InfrastructureActions.Read, InfrastructureActions.Provision };
            var session = new AgentSession("session", employee.AgentId, fixture.Installation.ToString("D"),
                fixture.Organization.ToString("D"), "runtime", "tick", new(new HashSet<string>(), new HashSet<string>(), capabilities, 1));
            var platform = new AgentTestRuntime();
            foreach (var action in capabilities)
                platform.RegisterCapability<JsonElement, JsonElement>(action, async (input, _) =>
                {
                    var response = await ComputeCapabilityTests.Invoke(handler, session, action, input);
                    Assert.True(response.Succeeded, response.Error);
                    return response.Payload.ToElement();
                });
            configurePlatform?.Invoke(platform);
            var host = new AgentTestHost(employee, platform,
                businessId: fixture.Organization.ToString("D"), installationId: fixture.Installation.ToString("D"));
            var reply = await host.DeliverEventAsync(wake.EventType, JsonSerializer.Deserialize<JsonElement>(wake.DataJson), wake.Id);
            Assert.True(reply.Succeeded, reply.Error);
            if (createEmployee != null)
            {
                Assert.Empty(await restarted.ComputeOperations.ToListAsync());
                Assert.Empty(await restarted.ComputeEnvironments.ToListAsync());
                continue;
            }
            var op = await restarted.ComputeOperations.SingleAsync();
            var authorizer = new ComputeDispatchAuthorizer(restarted, broker, signer, clock);
            Assert.Null(await authorizer.ClaimAsync(op.Id, default));
            Assert.Null(await authorizer.ClaimOfficeWorkAsync(Guid.NewGuid(), signer, default));
            if (automatic != null)
            {
                var original = await restarted.ComputeEnvironments.SingleAsync();
                var reviews = new SoftwareReviews(restarted, fixture.Organization, fixture.Workstream, now);
                if (delivery == 0)
                {
                    Assert.Equal("Pending", op.Status);
                    Assert.Empty(await restarted.Set<ProjectSoftware>().ToListAsync());
                    if (automatic != "fresh")
                    {
                        // Retain the old software hold before restarting the platform and redelivering.
                        await reviews.RequireAsync(fixture.Installation, op.Id, [ComputeSoftware.Image(template, digest)], default);
                        await restarted.SaveChangesAsync();
                        if (automatic is "declined" or "missing")
                        {
                            var item = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items);
                            await reviews.DecideAsync(reviewer, null, new([new(item.Id, item.Revision)],
                                automatic == "declined" ? "Declined" : "Approved", "Owner decision"), default);
                        }
                        op.Status = "Blocked";
                        original.LastFailureCode = op.FailureCode = automatic == "missing" ? ComputeSoftware.Missing : ComputeSoftware.Pending;
                        await restarted.SaveChangesAsync();
                    }
                    continue;
                }
                var originalWake = await restarted.ComputeProviderWakes.SingleAsync();
                Assert.Equal(op.Id, originalWake.OperationId);
                if (automatic == "pending")
                {
                    var receipt = JsonSerializer.Deserialize<ComputeTemplate>(op.TemplateJson!, ComputeProtocol.Json)!;
                    var stale = now + OfficeComputePlacement.MaximumHeartbeatAge + TimeSpan.FromSeconds(1);
                    Assert.Equal(ComputeSoftware.Missing, await ComputeSoftware.CheckAsync(restarted, original, op, stale, true, default));

                    // The public template name includes only a prefix of the disk digest.
                    var changed = digest[..^1] + "b";
                    Assert.Equal(template, OfficeComputePlacement.TemplateId(changed));
                    Assert.False(await OfficeComputePlacement.VerifiedImageAsync(restarted, original,
                        receipt with { ImageDigest = changed }, now, default));
                    var node = await restarted.ExecutionNodes.AsTracking().SingleAsync(x => x.Id == office.Id);
                    node.ComputeCapacityJson = node.ComputeCapacityJson!.Replace(digest, changed, StringComparison.Ordinal);
                    await restarted.SaveChangesAsync();
                    await ComputeSoftware.RecoverOfficeAsync(restarted, office.Id, now, default);
                    Assert.Equal("Blocked", op.Status);
                    Assert.Equal("Pending", Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items).State);
                    Assert.Equal(0, op.Attempts);
                    await OfficeComputePlacement.ApplyOfferAsync(restarted, node, offer, now, default,
                        new() { CombinedInstallImage = installed });
                    await restarted.SaveChangesAsync();
                }
                await ComputeSoftware.RecoverOfficeAsync(restarted, office.Id, now, default);
                var revision = originalWake.Revision;
                await ComputeSoftware.RecoverOfficeAsync(restarted, office.Id, now, default);
                Assert.Equal(revision, originalWake.Revision);
                var history = (await reviews.ReadAsync(null, default)).Reviews.Items;
                if (automatic == "fresh") Assert.Empty(history);
                else
                {
                    var item = Assert.Single(history);
                    Assert.Equal(op.Id, item.OperationId);
                    Assert.Equal(automatic switch { "declined" => "Declined", "missing" => "Approved", _ => "Superseded" }, item.State);
                    Assert.Equal(automatic == "pending" ? null : (Guid?)reviewer, item.DecidedBy);
                }
                Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(restarted, fixture.Organization, reviewer, default, now));
                var resumed = await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default);
                Assert.Null(await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default));
                if (automatic == "declined")
                {
                    Assert.Null(resumed);
                    Assert.Empty(signer.Claims);
                    return null;
                }
                Assert.NotNull(resumed);
                Assert.Equal(op.Id, Assert.Single(signer.Claims).OperationId);
                Assert.Equal(original.Id, op.EnvironmentId);
                Assert.Equal(1, op.Attempts);
                return original.Id;
            }
            if (delivery == 0)
            {
                Assert.Equal(ComputeSoftware.Pending, op.FailureCode);
                Assert.Null(await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default));
                await ApproveWorkspaceAsync(restarted, fixture, reviewer);
            }
            var packet = await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default);
            Assert.Equal(delivery == 0, packet is not null);
            var claim = Assert.Single(signer.Claims);
            var env = await restarted.ComputeEnvironments.SingleAsync();
            Assert.Null(await registry.ResolveAsync(fixture.Organization, template, default));
            Assert.Equal(architecture == "arm64" ? OfficeComputePlacement.AppleProviderId : OfficeComputePlacement.ProviderId, claim.ProviderId);
            Assert.Equal(architecture, JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json)!.Architecture);
            Assert.Equal(office.Id, env.ProviderNodeId);
            Assert.Equal(fixture.Workstream, env.WorkstreamId);
            Assert.Equal(env.Id, claim.EnvironmentId);
            Assert.Equal(fixture.Installation, claim.InstallationId);
            Assert.Equal(office.Id, claim.NodeId);
            Assert.Equal(claim.DispatchId, op.DispatchLeaseId);
            if (delivery == 1)
            {
                var node = await restarted.ExecutionNodes.SingleAsync(x => x.Id == office.Id);
                offer.MaximumEnvironments = 4;
                offer.CpuCount = 4;
                offer.MemoryMib = 4096;
                offer.DiskMib = 40960;
                await OfficeComputePlacement.ApplyOfferAsync(restarted, node, offer, now, default);
                await restarted.SaveChangesAsync();
                Assert.NotNull(await registry.ResolveAsync(fixture.Organization, template, default));
                var limits = new CSweet.Contracts.Setup.OfficeWorkspaceBudget(2, 2048, 40960);
                await CSweet.Api.Setup.ExecutionFleetEndpoints.UpdateOfficeSettingsAsync(node.Id, new("Private Office", pool.Id, limits), restarted, clock, default);
                Assert.Equal(JsonSerializer.Serialize(limits), node.WorkspaceBudgetJson);
                env.DesiredState = ComputeDesiredState.Stopped;
                env.State = ComputeLifecycleState.Stopping;
                await restarted.SaveChangesAsync();
                Assert.Null(await registry.ResolveAsync(fixture.Organization, template, default));
                env.State = ComputeLifecycleState.Stopped;
                await restarted.SaveChangesAsync();
                Assert.NotNull(await registry.ResolveAsync(fixture.Organization, template, default));
                node.WorkspaceBudgetJson = JsonSerializer.Serialize(limits with { DiskMiB = 20480 });
                await restarted.SaveChangesAsync();
                Assert.Null(await registry.ResolveAsync(fixture.Organization, template, default));
                var resume = await OfficeComputePlacement.FindAsync(restarted, fixture.Organization, now, default, template,
                    node.Id, OfficeComputePlacement.WorkspaceResources, env.Id);
                Assert.NotNull(resume);

                // Defaults were ready before another reservation consumed the remaining disk.
                var late = JsonSerializer.SerializeToElement(new { workstreamId = fixture.Workstream,
                    desiredEnvironmentKey = "second-workspace", idempotencyKey = "second-workspace",
                    specification = JsonSerializer.Deserialize<ComputeSpecification>(env.SpecificationJson, ComputeProtocol.Json) }, ComputeProtocol.Json);
                for (var retry = 0; retry < 2; retry++)
                {
                    var blocked = await ComputeCapabilityTests.Invoke(handler, session, InfrastructureActions.Provision, late);
                    Assert.Equal("compute_capacity_unavailable", blocked.FailureCode);
                    Assert.True(blocked.Retryable);
                }
                var demand = await restarted.Set<OfficeComputeCapacityRequest>().SingleAsync();
                Assert.Equal(fixture.Workstream, demand.ProjectId);
                (await restarted.ExecutionNodes.SingleAsync(x => x.Id == office.Id)).WorkspaceBudgetJson = JsonSerializer.Serialize(limits);
                await restarted.SaveChangesAsync();
                var admitted = await ComputeCapabilityTests.Invoke(handler, session, InfrastructureActions.Provision, late);
                Assert.True(admitted.Succeeded, admitted.Error);
                Assert.Empty(await restarted.Set<OfficeComputeCapacityRequest>().ToListAsync());
            }
        }
        return createEmployee == null ? Assert.Single(signer.Claims).EnvironmentId : null;
    }

    [Theory, InlineData(false), InlineData(true), Trait("Category", "AgentHarness")]
    public async Task Two_businesses_lease_separate_workspaces_on_one_Office_and_share_the_disk_limit(bool combinedInstaller)
    {
        await using var first = new ComputeBrokerTests.Fixture();
        await using var second = new ComputeBrokerTests.Fixture(first.Options);
        await first.SeedAsync(false);
        await second.SeedAsync(false);
        var reviewers = new Dictionary<Guid, Guid> {
            [first.Organization] = await RegisterWorkspaceImageAsync(first),
            [second.Organization] = await RegisterWorkspaceImageAsync(second)
        };
        var db = first.Db;
        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var cert = new CertificateRequest("CN=Shared Office", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        var pool = new ExecutionPool { Id = Guid.NewGuid(), AllowedBusinessIdsJson = "[]" };
        var office = new ExecutionNode { Id = Guid.NewGuid(), ExecutionPoolId = pool.Id, ApprovedAt = now,
            OperatingSystem = "windows", Architecture = "x64", Status = ExecutionNodeStatus.Ready, LastHeartbeatAt = now,
            CertificateExpiresAt = now.AddDays(1), IssuedCertificateBase64 = Convert.ToBase64String(cert.RawData),
            CertificateThumbprint = cert.Thumbprint };
        db.ExecutionPools.Add(pool);
        db.ExecutionNodes.Add(office);
        foreach (var project in await db.Workstreams.ToListAsync()) project.Status = WorkstreamStatus.Active;
        await db.SaveChangesAsync();
        var digest = "sha256:" + new string('a', 64);
        var offer = new Office.Contracts.ControlPlane.OfficeComputeOffer { TemplateId = OfficeComputePlacement.TemplateId(digest),
            ImageDigest = digest, MaximumEnvironments = 2, CpuCount = 4, MemoryMib = 4096, DiskMib = 40960 };
        offer.Features.Add("docker");
        var businesses = new[] { first, second };
        offer.Features.Add("distro-alpine");
        var catalog = new OfficeComputeCatalogOptions { ApprovedImages = businesses
            .Select(b => new OfficeComputeImageApproval(b.Organization, digest, ["docker"])).ToArray() };
        if (combinedInstaller)
        {
            var enrollment = new ExecutionNodeEnrollment { Id = Guid.NewGuid(), ExecutionPoolId = pool.Id,
                ExecutionNodeId = office.Id, ApprovedAt = now, Status = ExecutionEnrollmentStatus.Approved,
                TokenHash = Guid.NewGuid().ToString("N") };
            db.ExecutionNodeEnrollments.Add(enrollment);
            await db.SaveChangesAsync();
            catalog = new() { CombinedInstallImage = new(Guid.Empty, digest, ["docker"]), CombinedInstallEnrollmentId = Guid.NewGuid() };
            office.NodeVersion = "0.20.0";
            await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default, catalog);
            Assert.Null(office.ComputeTemplateId);
            catalog.CombinedInstallEnrollmentId = enrollment.Id;
        }
        office.NodeVersion = "0.19.3";
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default, catalog);
        Assert.Null(office.ComputeTemplateId);
        office.NodeVersion = "0.20.0";
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default, catalog);
        await db.SaveChangesAsync();
        var selection = new ComputeDefaultsService(db, TimeProvider.System,
            new ComputeGrantAdministration(db, TimeProvider.System, new AuditExecutionContextAccessor()));
        var unavailable = await ReadFromHiredAgentAsync(first, selection, Guid.NewGuid(), true, "windows", "alpine");
        Assert.Equal("required_os_unavailable", unavailable.ErrorCode);
        var compatible = await ReadFromHiredAgentAsync(first, selection, Guid.NewGuid(), true, "linux", "alpine");
        Assert.Equal(offer.TemplateId, compatible.TemplateId);
        Assert.Equal("linux", compatible.OperatingSystem);
        Assert.Null(compatible.Distribution);
        using var signer = new ComputeDispatchTests.Signer();
        foreach (var owner in businesses)
        {
            var eventId = Guid.NewGuid();
            for (var pass = 0; pass < 2; pass++)
            {
                await using var restarted = new CSweetDbContext(first.Options);
                var registry = new ComputeRegistry(restarted, TimeProvider.System, new AuditExecutionContextAccessor());
                var broker = new ComputeBroker(restarted, registry, TimeProvider.System, owner.Ledger);
                var defaults = new ComputeDefaultsService(restarted, TimeProvider.System,
                    new ComputeGrantAdministration(restarted, TimeProvider.System, new AuditExecutionContextAccessor()));
                var handler = new ComputeCapabilityHandler(broker, defaults);
                var worker = new ProjectWorkspaceRequester("x64");
                var capabilities = new HashSet<string> { InfrastructureActions.Read, InfrastructureActions.Provision };
                var session = new AgentSession("session", worker.AgentId, owner.Installation.ToString("D"), owner.Organization.ToString("D"),
                    "runtime", "tick", new(new HashSet<string>(), new HashSet<string>(), capabilities, 1));
                var platform = new AgentTestRuntime();
                foreach (var capability in capabilities)
                    platform.RegisterCapability<JsonElement, JsonElement>(capability, async (input, _) =>
                    {
                        var reply = await ComputeCapabilityTests.Invoke(handler, session, capability, input);
                        Assert.True(reply.Succeeded, reply.Error);
                        return reply.Payload.ToElement();
                    });
                var host = new AgentTestHost(worker, platform, businessId: session.BusinessId, installationId: session.InstallationId);
                var result = await host.DeliverEventAsync("com.csweet.compute.available.v1", new { workstreamId = owner.Workstream }, eventId);
                Assert.True(result.Succeeded, result.Error);
                var authorizer = new ComputeDispatchAuthorizer(restarted, broker, signer, TimeProvider.System);
                if (pass == 0)
                {
                    Assert.Null(await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default));
                    await ApproveWorkspaceAsync(restarted, owner, reviewers[owner.Organization]);
                }
                var packet = await authorizer.ClaimOfficeWorkAsync(office.Id, signer, default);
                Assert.Equal(pass == 0, packet != null);
                if (packet is not null)
                {
                    var certified = new ComputeTemplate(offer.TemplateId, "linux", "x64", digest, offer.Features.ToHashSet());
                    var provider = OfficeComputePlacement.ProviderId;
                    var verifier = new CSweet.Compute.Runtime.ComputeDispatchVerifier(
                        new(Guid.Empty, office.Id, provider, await signer.GetIdentityAsync(default)) { SharedOffice = true },
                        new(provider, [certified.Id], [InfrastructureActions.Provision], [ComputeNetworkMode.None], false, false),
                        new(4, 4096, 40960), new Dictionary<string, ComputeTemplate> { [certified.Id] = certified }, TimeProvider.System);
                    Assert.Equal(owner.Organization, verifier.Verify(packet).Authorization.OrganizationId);
                }
            }
        }
        Assert.Equal(2, signer.Claims.Count);
        Assert.All(signer.Claims, c => Assert.Equal(office.Id, c.NodeId));
        Assert.Equal(2, signer.Claims.Select(c => c.EnvironmentId).Distinct().Count());
        foreach (var owner in businesses)
        {
            var claim = Assert.Single(signer.Claims, c => c.OrganizationId == owner.Organization);
            Assert.Equal(owner.Installation, claim.InstallationId);
            Assert.Null(await OfficeComputePlacement.FindAsync(db, owner.Organization, now, default));
        }
        var retired = await db.ComputeEnvironments.SingleAsync(x => x.OrganizationId == first.Organization);
        retired.TeardownConfirmedAt = now;
        await db.SaveChangesAsync();
        Assert.NotNull(await OfficeComputePlacement.FindAsync(db, second.Organization, now, default));
        pool.AllowedBusinessIdsJson = JsonSerializer.Serialize(new[] { first.Organization });
        await db.SaveChangesAsync();
        Assert.Null(await OfficeComputePlacement.FindAsync(db, second.Organization, now, default));
        Assert.NotNull(await OfficeComputePlacement.FindAsync(db, first.Organization, now, default));
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task Workspace_request_prefers_verified_Alpine_and_honors_a_required_distribution()
    {
        await using var fixture = new ComputeBrokerTests.Fixture();
        await fixture.SeedAsync();
        var db = fixture.Db;
        (await db.Workstreams.SingleAsync()).Status = WorkstreamStatus.Active;
        var now = DateTimeOffset.UtcNow;
        var pool = new ExecutionPool { Id = Guid.NewGuid(), AllowedBusinessIdsJson = "[]" };
        db.ExecutionPools.Add(pool);
        await db.SaveChangesAsync();
        foreach (var (index, distro, version) in new[] { (1, "ubuntu", "24-04"), (2, "alpine", "3-23") })
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var cert = new CertificateRequest("CN=Office-" + distro, key, HashAlgorithmName.SHA256)
                .CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
            var office = new ExecutionNode { Id = new Guid(index, 0, 0, new byte[8]), ExecutionPoolId = pool.Id,
                ApprovedAt = now, NodeVersion = "0.20.0", OperatingSystem = "windows", Architecture = "x64",
                Status = ExecutionNodeStatus.Ready, LastHeartbeatAt = now, CertificateExpiresAt = now.AddDays(1),
                IssuedCertificateBase64 = Convert.ToBase64String(cert.RawData), CertificateThumbprint = cert.Thumbprint };
            db.ExecutionNodes.Add(office);
            var digest = "sha256:" + new string((char)('a' + index), 64);
            string[] features = ["docker", "distro-" + distro, $"distro-{distro}-{version}"];
            var offer = new Office.Contracts.ControlPlane.OfficeComputeOffer { TemplateId = OfficeComputePlacement.TemplateId(digest),
                ImageDigest = digest, MaximumEnvironments = 2, CpuCount = 4, MemoryMib = 4096, DiskMib = 40960 };
            offer.Features.Add(features);
            var catalog = new OfficeComputeCatalogOptions { ApprovedImages = [new(fixture.Organization, digest, features)] };
            await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default, catalog);
            await db.SaveChangesAsync();
        }
        var service = new ComputeDefaultsService(db, TimeProvider.System,
            new ComputeGrantAdministration(db, TimeProvider.System, new AuditExecutionContextAccessor()));
        var defaultVm = await ReadFromHiredAgentAsync(fixture, service, Guid.NewGuid(), true);
        Assert.Equal("alpine-3-23", defaultVm.Distribution);
        var requiredVm = await ReadFromHiredAgentAsync(fixture, service, Guid.NewGuid(), true, "ubuntu", "alpine");
        Assert.Equal("ubuntu-24-04", requiredVm.Distribution);
        var unavailable = await ReadFromHiredAgentAsync(fixture, service, Guid.NewGuid(), true, "macos", "ubuntu");
        Assert.Equal("required_os_unavailable", unavailable.ErrorCode);
    }

    private sealed class ProjectWorkspaceRequester(string architecture, bool testing = false) : ICSweetAgent
    {
        public string AgentId => "office-compute-test";
        public string Version => "1.0.0";
        public async Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken token)
        {
            var defaults = await context.Platform.Compute.GetDefaultsAsync(token);
            Assert.Equal("Ready", defaults.State);
            var project = defaults.WorkstreamId!.Value;
            var key = testing ? $"project-test:{project:N}" : $"project:{project:N}:developer:{context.InstallationId}:generation:0";
            await context.Platform.Compute.ProvisionAsync(new(project, key, key,
                new("linux", architecture, defaults.TemplateId!, new(2, 2048, 20480), 0)), token);
        }
        public Task<AgentWorkResult> ExecuteCapabilityAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
