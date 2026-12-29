using System.Text;
using System.Text.Json;
using CSweet.Domain.Compute;
using CSweet.Compute.Contracts;
using CSweet.Infrastructure.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class RepositoryBuildTests
{
    private readonly DbContextOptions<CSweetDbContext> options = new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly Guid org = Guid.NewGuid(), project = Guid.NewGuid(), owner = Guid.NewGuid(),
        agent = Guid.NewGuid(), installation = Guid.NewGuid(), requester = Guid.NewGuid();
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    private static readonly SoftwareItem Library = new("library", "core", "1.0", "repo:modules/core", new string('a', 64), "compile");
    private static readonly SoftwareItem Tool = new("tool", "compiler", "1.2", "guest:/opt/compiler", new string('b', 64), "compile");
    private static SoftwareDecision Choose(SoftwareReview row, string action) => new([new(row.Id, row.Revision)], action, "test");

    private async Task<SoftwareReviews> ArrangeAsync(CSweetDbContext db)
    {
        db.AddRange(new OrganizationUser { Id = owner, OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
                IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner },
            new Workstream { Id = project, OrganizationId = org, AccountableManagerOrganizationUserId = agent },
            new OrganizationUser { Id = agent, OrganizationId = org, EmployeeType = EmployeeType.Agent,
                AgentInstallationId = installation, IsActive = true, DisplayName = "Reviewer" },
            new AgentInstallation { Id = installation, BusinessId = org.ToString(), IsEnabled = true, SetupState = PluginSetupState.Ready,
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation,
                    RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Software }) } });
        await db.SaveChangesAsync();
        return new(db, org, project, now);
    }

    [Fact]
    public async Task SoftwareOverview_explains_the_test_computer_in_the_owners_language()
    {
        await using var db = new CSweetDbContext(options);
        var reviews = await ArrangeAsync(db);
        var stream = await db.Workstreams.AsTracking().SingleAsync();
        stream.Status = WorkstreamStatus.Active;
        stream.Name = "Demo";
        var environment = Guid.NewGuid();
        var operation = Guid.NewGuid();
        db.Add(new ComputeEnvironment { Id = environment, OrganizationId = org, WorkstreamId = project,
            InstallationId = installation, DesiredEnvironmentKey = $"project-test:{project:N}",
            ProviderNodeId = Guid.NewGuid(), ProviderId = OfficeComputePlacement.ProviderId });
        db.Add(new ComputeOperation { Id = operation, EnvironmentId = environment, OrganizationId = org,
            InstallationId = installation, Action = InfrastructureActions.Provision, Status = "Blocked", Generation = 1 });
        var digest = "sha256:" + new string('b', 64);
        var image = ComputeSoftware.Image(OfficeComputePlacement.TemplateId(digest), digest);
        await reviews.RequireAsync(installation, operation, [image], default);
        await db.SaveChangesAsync();

        var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default, now));
        Assert.Equal("Can Reviewer use a C-Sweet computer to test Demo?", card.Title);
        var request = Assert.Single(card.SoftwareReview!.Requests);
        Assert.True(request.ForTesting);
        Assert.True(request.IsOfficeImage);
        Assert.False(request.InventoryRegistered);
        Assert.Equal(image, request.Item);
    }

    [Theory]
    [InlineData("waiting")]
    [InlineData("expired")]
    [InlineData("disabled")]
    [InlineData("timeout")]
    [InlineData("referred")]
    public async Task SoftwareOverview_only_asks_owner_for_current_owner_decisions(string scenario)
    {
        await using (var db = new CSweetDbContext(options))
        {
            var reviews = await ArrangeAsync(db);
            (await db.Workstreams.AsTracking().SingleAsync()).Status = WorkstreamStatus.Active;
            await reviews.SetPolicyAsync(owner, new(0, installation, false, true, false,
                scenario == "expired" ? now.AddMinutes(1) : now.AddDays(2)), default);
            await reviews.RequireAsync(requester, Guid.NewGuid(), [Library, Tool], default);
            await db.SaveChangesAsync();
            var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default, now));
            var tool = Assert.Single(card.SoftwareReview!.Requests);
            Assert.Equal(Tool, tool.Item);
            Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, org, agent, default, now));
            await reviews.DecideAsync(owner, null, new([tool.Choice], "Approved", "Allow this compiler"), default);
            Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, org, owner, default, now));
            if (scenario == "disabled")
            {
                (await db.AgentInstallations.AsTracking().SingleAsync()).IsEnabled = false;
                await db.SaveChangesAsync();
            }
            if (scenario == "referred")
            {
                var library = (await reviews.ReadAsync(null, default)).Reviews.Items.Single(x => x.Item == Library);
                await reviews.DecideAsync(agent, installation, Choose(library, "Refer"), default);
            }
        }

        await using var fresh = new CSweetDbContext(options);
        var after = now.AddHours(scenario == "timeout" ? 24 : 1);
        var cards = await OverviewIssueReader.PipelineAttentionAsync(fresh, org, owner, default, after);
        if (scenario == "waiting") { Assert.Empty(cards); return; }
        var request = Assert.Single(Assert.Single(cards).SoftwareReview!.Requests);
        Assert.Equal(Library, request.Item);
        if (scenario == "referred") Assert.Equal("test", request.ReviewNote);
    }

    [Fact]
    public async Task OnlyExplicitlyDelegatedCategoriesCanBeDecidedAndRevocationStopsReuse()
    {
        await using var db = new CSweetDbContext(options);
        var service = await ArrangeAsync(db);
        await service.SetPolicyAsync(owner, new(0, installation, false, true, false, now.AddDays(1)), default);
        var op = Guid.NewGuid();
        await service.RequireAsync(requester, op, [Tool, Library, Library], default);
        await db.SaveChangesAsync();
        var queue = await service.ReadAsync(null, default);
        Assert.Equal(2, queue.Reviews.Items.Length);
        var tool = queue.Reviews.Items.Single(x => x.Item == Tool);
        var library = queue.Reviews.Items.Single(x => x.Item == Library);
        Assert.Null(tool.Reviewer);
        Assert.Equal(installation, library.Reviewer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.DecideAsync(agent, installation, Choose(tool, "Approved"), default));
        await service.DecideAsync(agent, installation, Choose(library, "Approved"), default);
        Assert.True(await service.CoveredAsync(Guid.NewGuid(), [Library], default));
        Assert.False(await service.CoveredAsync(op, [Library, Tool], default));
        Assert.False(await service.CoveredAsync(op, [Library with { Version = "2" }], default));
        Assert.False(await service.CoveredAsync(op, [Library with { Integrity = new string('c', 64) }], default));
        var approved = (await service.ReadAsync(null, default)).Reviews.Items.Single(x => x.Id == library.Id);
        await service.DecideAsync(owner, null, Choose(approved, "Revoked"), default);
        Assert.False(await service.CoveredAsync(op, [Library], default));
        Assert.Contains("Revoked", await service.RequireAsync(requester, op, [Library], default));
        Assert.Equal(3, await db.Set<SoftwareAudit>().CountAsync(x => x.SubjectId == library.Id));
    }

    [Theory]
    [InlineData("project")]
    [InlineData("once")]
    [InlineData("delegated")]
    [InlineData("wrong-source")]
    [InlineData("wrong-version")]
    [InlineData("unpinned")]
    public async Task Only_owner_project_approval_includes_exact_registry_downloads(string mode)
    {
        await using var db = new CSweetDbContext(options);
        var service = await ArrangeAsync(db);
        if (mode == "delegated")
            await service.SetPolicyAsync(owner, new(0, installation, false, true, false, now.AddDays(1)), default);
        var pin = ComputeNodeDependencyTests.Dependencies().Packages.Single() with
            { Url = "https://registry.npmjs.org/@scope/pkg/-/pkg-1.2.3.tgz" };
        var item = ComputeSoftware.Package(pin);
        item = mode switch
        {
            "wrong-source" => item with { Source = "https://example.org/@scope/pkg/-/pkg-1.2.3.tgz" },
            "wrong-version" => item with { Version = "1.2.4" },
            "unpinned" => item with { Integrity = new string('a', 64) },
            _ => item
        };
        await service.RequireAsync(requester, Guid.NewGuid(), [item], default);
        await db.SaveChangesAsync();
        var row = Assert.Single((await service.ReadAsync(null, default)).Reviews.Items);
        await service.DecideAsync(mode == "delegated" ? agent : owner, mode == "delegated" ? installation : null,
            Choose(row, mode == "once" ? "Once" : "Approved"), default);
        await using var restarted = new CSweetDbContext(options);
        if (mode != "project")
        {
            Assert.Empty(restarted.ComputeProjectPackages);
            return;
        }
        var policy = await restarted.ComputeProjectPackages.SingleAsync();
        Assert.Equal((org, project, owner, 1L), (policy.OrganizationId, policy.WorkstreamId, policy.ApprovedBy, policy.Revision));
        Assert.Equal(pin, Assert.Single(JsonSerializer.Deserialize<ComputeNodePackage[]>(policy.PinsJson, ComputeProtocol.Json)!));
        Assert.Null(await new SoftwareReviews(restarted, org, project, now)
            .RequireAsync(installation, Guid.NewGuid(), [item], default));
        Assert.Empty(restarted.ScopedActionGrants);
    }

    [Fact]
    public async Task DelegationDoesNotTransferOutstandingCardsOrPermitUnconfirmedSelfApproval()
    {
        await using var db = new CSweetDbContext(options);
        var service = await ArrangeAsync(db);
        await service.RequireAsync(requester, null, [Library], default);
        await db.SaveChangesAsync();
        await service.SetPolicyAsync(owner, new(0, installation, true, true, false, now.AddDays(1)), default);
        await service.RequireAsync(installation, null, [Tool], default);
        await db.SaveChangesAsync();
        var queue = await service.ReadAsync(null, default);
        Assert.All(queue.Reviews.Items, x => Assert.Null(x.Reviewer));
        var batch = queue.Reviews.Items.Select(x => new SoftwareChoice(x.Id, x.Revision)).ToArray();
        await service.DecideAsync(owner, null, Choose(queue.Reviews.Items[0], "Declined"), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DecideAsync(owner, null, new(batch, "Approved", "stale selection"), default));
        Assert.Equal(1, await db.Set<ProjectSoftware>().CountAsync(x => x.State == "Pending"));
    }

    [Theory]
    [InlineData("expiry")]
    [InlineData("revoke")]
    [InlineData("disable")]
    public async Task FreshHostRejectsStaleDelegatedResponse(string change)
    {
        SoftwareReview row;
        await using (var db = new CSweetDbContext(options))
        {
            var service = await ArrangeAsync(db);
            await service.SetPolicyAsync(owner, new(0, installation, true, true, true, now.AddHours(1)), default);
            await service.RequireAsync(installation, null, [Tool], default);
            await db.SaveChangesAsync();
            row = Assert.Single((await service.ReadAsync(null, default)).Reviews.Items);
            Assert.Equal(installation, row.Reviewer);
            if (change == "revoke") await service.SetPolicyAsync(owner, new(1, null, false, false, false, null), default);
            if (change == "disable") (await db.AgentInstallations.AsTracking().SingleAsync()).IsEnabled = false;
            await db.SaveChangesAsync();
        }
        await using var restarted = new CSweetDbContext(options);
        var current = new SoftwareReviews(restarted, org, project, now.AddHours(change == "expiry" ? 2 : 0));
        var review = Assert.Single((await current.ReadAsync(null, default)).Reviews.Items);
        Assert.Equal(row.Id, review.Id);
        Assert.Null(review.Reviewer);
        var failure = await Record.ExceptionAsync(() => current.DecideAsync(agent, installation, Choose(row, "Approved"), default));
        Assert.True(failure is InvalidOperationException or UnauthorizedAccessException);
        await current.DecideAsync(owner, null, Choose(review, "Approved"), default);
        Assert.True(await current.CoveredAsync(Guid.NewGuid(), [Tool], default));
    }

    [Fact]
    public async Task DuplicateRequestsBeforeCommitCreateOneReviewPerIdentityAndOneOwnerRefresh()
    {
        await using var db = new CSweetDbContext(options);
        var reviews = await ArrangeAsync(db);
        for (int n = 0; n < 2; ++n)
            await reviews.RequireAsync(requester, null, [Tool, Library, Tool], default);
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.Set<ProjectSoftware>().CountAsync());
        Assert.Equal(2, await db.AgentPlatformEventOutbox.CountAsync());
        Assert.Single(await db.ApplicationRealtimeOutbox.Where(x => x.DataJson.Contains("pipeline.software")).ToListAsync());
    }

    [Fact]
    public void UploadIsStableAndValidatesRepositoryInputsAndExecutables()
    {
        var bytes = RepositoryBuild.TransferArchive(new() { ["b"] = new([1], "binary"), ["a"] = new([2], "binary") });
        var files = RepositoryBuild.Files(bytes);
        Assert.Equal(bytes, RepositoryBuild.TransferArchive(files));
        var step = new ProjectDeclaration(1, [new("compile", ["compiler"])], []);
        Assert.Throws<InvalidDataException>(() => RepositoryBuild.Inventory(step, files));
        Assert.Throws<InvalidDataException>(() => RepositoryBuild.Inventory(step with
            { Software = [Tool, Library with { Source = "repo:a" }] }, files));
        Assert.Equal(Tool, Assert.Single(RepositoryBuild.Inventory(step with { Software = [Tool] }, files)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchRechecksTheExactAttemptAndCurrentApproval(bool managed)
    {
        await using var db = new CSweetDbContext(options);
        var service = await ArrangeAsync(db);
        var repo = Guid.NewGuid();
        var team = Guid.NewGuid();
        var pipeline = new ProjectPipeline { Id = Guid.NewGuid(), WorkstreamId = project, OrganizationId = org,
            RepositoryId = repo, ApprovedBy = owner, ActorId = agent, InstallationId = installation, Status = "Active",
            Engine = ProjectPipelines.RepositoryEngine, Specification = JsonSerializer.Serialize(new RepositoryExecution()) };
        var run = new PipelineRun { Id = Guid.NewGuid(), BuildId = Guid.NewGuid(), PipelineId = pipeline.Id,
            WorkstreamId = project, RepositoryId = repo, Status = "Building" };
        var attempt = new ProjectBuildAttempt { Id = run.BuildId.Value, RunId = run.Id, Status = "Building",
            Declaration = JsonSerializer.Serialize(new ProjectDeclaration(1, [new("compile", ["compiler"])], [])
                { Software = [Tool] }, JsonSerializerOptions.Web) };
        db.AddRange(pipeline, run, attempt,
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, RepositoryId = repo, TeamId = team },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project, TeamId = team });
        var builder = await db.AgentInstallations.Include(x => x.Grant).AsTracking().SingleAsync();
        builder.Grant!.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { ProjectPipelineCapabilities.Propose,
            ProjectPipelineCapabilities.Software, DeliveryEvidenceCapabilityNames.BuildRequestV2 });
        (await db.Workstreams.AsTracking().SingleAsync()).Status = WorkstreamStatus.Active;
        await service.RequireAsync(installation, attempt.Id, [managed ? Library : Tool], default);
        await db.SaveChangesAsync();
        var key = RepositoryGuest.Prefix + attempt.Id.ToString("N");
        var guest = new ComputeEnvironment { OrganizationId = org, InstallationId = installation, WorkstreamId = project,
            DesiredEnvironmentKey = key };
        var command = RepositoryGuest.Command(key + ":0", attempt.Id, ["upload", "0", "YQ=="]);
        var templateId = OfficeComputePlacement.TemplateId("sha256:" + new string('a', 64));
        var spec = new ComputeSpecification("linux", "x64", templateId, new(2, 2048, 20480), 600);
        if (managed)
        {
            guest.Id = Guid.NewGuid();
            guest.SpecificationJson = JsonSerializer.Serialize(spec, ComputeProtocol.Json);
            command = OfficeNodeBuild.Create(command.RequestId, attempt.Id, [1], 0).Command!;
            attempt.Declaration = JsonSerializer.Serialize(new ProjectDeclaration(1, [], [new("site", "static-site", "dist")])
            {
                Environment = new("linux", "x64", new(2, 2048, 20480)) { TemplateId = templateId },
                ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic,
                Software = [Library]
            }, JsonSerializerOptions.Web);
        }
        var operation = new ComputeOperation { IdempotencyKey = key + ":0", Action = InfrastructureActions.Execute,
            WorkloadJson = JsonSerializer.Serialize(new ComputeWorkload(Command: command), ComputeProtocol.Json) };
        if (managed)
        {
            operation.Generation = 2;
            attempt.Receipts = JsonSerializer.Serialize(new OfficeNodeBuild.Reservation(guest.Id, 0, operation.Generation,
                ComputeBroker.Digest(operation.WorkloadJson)));
            await db.SaveChangesAsync();
        }
        Task<bool> Allowed() => RepositoryGuest.AuthorizedAsync(db, guest, operation, now, default);
        Assert.False(await Allowed());
        var request = Assert.Single((await service.ReadAsync(null, default)).Reviews.Items);
        await service.DecideAsync(owner, null, Choose(request, "Once"), default);
        Assert.True(await Allowed());
        if (managed)
        {
            var approved = guest.SpecificationJson;
            guest.SpecificationJson = JsonSerializer.Serialize(spec with { TemplateId = "swapped" }, ComputeProtocol.Json);
            Assert.False(await Allowed());
            guest.SpecificationJson = approved;
        }
        var original = operation.WorkloadJson;
        operation.WorkloadJson = JsonSerializer.Serialize(new ComputeWorkload(Command:
            command with { Arguments = ["-I", "-S", "-c", "pass", attempt.Id.ToString("N"), "step", "0"] }), ComputeProtocol.Json);
        Assert.False(await Allowed());
        operation.WorkloadJson = original;
        guest.DesiredEnvironmentKey = key + "-other";
        Assert.False(await Allowed());
        guest.DesiredEnvironmentKey = key;
        var granted = Assert.Single((await service.ReadAsync(null, default)).Reviews.Items);
        await service.DecideAsync(owner, null, Choose(granted, "Revoked"), default);
        Assert.False(await Allowed());
    }

    [Fact]
    public async Task ProjectEnvironmentProvisionsOneReservedOfflineGuestAndRejectsInteractiveUse()
    {
        await using var f = new ComputeBrokerTests.Fixture();
        await f.SeedAsync();
        var pipeline = new ProjectPipeline { OrganizationId = f.Organization, WorkstreamId = f.Workstream,
            InstallationId = f.Installation };
        var attempt = new ProjectBuildAttempt { Id = Guid.NewGuid() };
        var run = new PipelineRun();
        var plan = new ProjectDeclaration(1, [new("compile", ["compiler"])], [])
        {
            Software = [Tool],
            Environment = new("linux", "x64", new(2, 4096, 20480)) { TemplateId = "ubuntu-clean" }
        };
        for (int replay = 0; replay < 2; replay++)
            Assert.Null(await RepositoryGuest.ExecuteAsync(f.Db, f.Broker, pipeline, run, attempt, new(), plan, [1], default));
        var guest = Assert.Single(await f.Db.ComputeEnvironments.ToArrayAsync());
        var spec = JsonSerializer.Deserialize<ComputeSpecification>(guest.SpecificationJson, ComputeBroker.Json)!;
        Assert.Equal(ComputeNetworkMode.None, spec.NetworkPolicy.Mode);
        Assert.Equal(ComputePersistence.Ephemeral, spec.Persistence);
        Assert.Equal(600, spec.LifetimeSeconds);
        Assert.True(await RepositoryGuest.ReservedAsync(f.Db, guest, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Send(f.Request with
            { DesiredEnvironmentKey = guest.DesiredEnvironmentKey }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Broker.SubmitWorkloadAsync(f.Organization,
            f.Installation, new(guest.Id, guest.Generation, "interactive",
                new(Command: new(Guid.NewGuid(), "/bin/true", "/", [], 1, 10))), default));
        Assert.Single(await f.Db.ComputeOperations.ToArrayAsync());
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("^1.2.0")]
    [InlineData(">=1")]
    public void VersionRangesCannotBecomeApprovals(string version) =>
        Assert.Throws<ArgumentException>(() => SoftwareReviews.Identity(Tool with { Version = version }));

    [Fact]
    public void AllLockedDependenciesAreVisible()
    {
        var integrity = "sha512-" + Convert.ToBase64String(new byte[64]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { packages = new Dictionary<string, object>
        {
            [""] = new { },
            ["node_modules/a"] = new { version = "1", resolved = "https://registry.npmjs.org/a/-/a.tgz", integrity },
            ["node_modules/a/node_modules/b"] = new { version = "2", resolved = "https://registry.npmjs.org/b/-/b.tgz", integrity }
        } });
        var inventory = RepositoryBuild.Inventory(new(1, [], []), new() { ["package-lock.json"] = new(bytes, "application/json") });
        Assert.Equal(new[] { "a", "b" }, inventory.Select(x => x.Name));
        Assert.Contains("node_modules/a/node_modules/b", inventory[1].DependencyPath);
    }

    [Theory]
    [InlineData("""{"version":2,"steps":[],"outputs":[]}""")]
    [InlineData("""{"version":1,"steps":[],"outputs":[{"id":"file","kind":"file","path":"../secret"}]}""")]
    [InlineData("""{"version":1,"steps":[{"id":"a","argv":["sh"]},{"id":"a","argv":["sh"]}],"outputs":[]}""")]
    [InlineData("""{"version":1,"steps":[],"outputs":[],"version":1}""")]
    public void BadDeclarationsCannotDispatch(string json)
    {
        var error = Record.Exception(() => RepositoryBuild.Parse(Encoding.UTF8.GetBytes(json)));
        Assert.True(error is JsonException or InvalidDataException);
    }
}
