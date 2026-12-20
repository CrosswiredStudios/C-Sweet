using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class ComputeSoftwareTests
{
    private static readonly string Digest = "sha256:" + new string('a', 64);
    private static readonly SoftwareItem Echo = new("tool", "echo", "1", "guest:/bin/echo", new string('b',64), "Run a command");
    private static readonly SoftwareItem Library = new("library", "libc", "1", "guest:/lib/libc.so", new string('c',64), "Run a command");

    [Fact]
    public async Task SoftwareOverview_identifies_the_environment_and_inventory_without_authorizing_it()
    {
        await using var f = new ComputeDispatchTests.Fixture();
        await f.InitializeAsync(false);
        var b = f.Broker;
        var db = b.Db;
        var owner = await AddOwnerAsync(b);
        (await db.Workstreams.AsTracking().SingleAsync()).Status = WorkstreamStatus.Approved;
        (await db.CoreOrganizationUsers.AsTracking().SingleAsync(u => u.AgentInstallationId == b.Installation)).DisplayName = "Test engineer";
        await db.SaveChangesAsync();
        var card = Assert.Single(await OverviewIssueReader.PipelineAttentionAsync(db, b.Organization, owner, default, f.Time.Now));
        var image = Assert.Single(card.SoftwareReview!.Requests);
        Assert.Equal("Test engineer", image.Requester);
        Assert.Equal("Create a project environment", image.Operation);
        Assert.Equal(f.OperationId, image.OperationId);
        Assert.False(image.InventoryRegistered);
        Assert.Equal(Digest, image.Item.Version);
        Assert.Equal("Blocked", (await db.ComputeOperations.SingleAsync()).Status);
        var reviews = new SoftwareReviews(db, b.Organization, b.Workstream, f.Time.Now);
        await reviews.DecideAsync(owner, null, new([image.Choice], "Once", "Only this operation"), default);
        Assert.Empty(await OverviewIssueReader.PipelineAttentionAsync(db, b.Organization, owner, default, f.Time.Now));
        Assert.Null(await f.Authorizer().ClaimAsync(f.OperationId, default));
        Assert.Equal(ComputeSoftware.Missing, (await db.ComputeOperations.SingleAsync()).FailureCode);
    }

    internal static async Task<Guid> AddOwnerAsync(ComputeBrokerTests.Fixture f)
    {
        var owner = Guid.NewGuid();
        var user = new CSweet.Infrastructure.Auth.ApplicationUser { Id = Guid.NewGuid(), UserName = "approval-owner" };
        f.Db.Add(user);
        f.Db.Add(new OrganizationUser { Id = owner, OrganizationId = f.Organization, ApplicationUserId = user.Id,
            IsActive = true, PermissionLevel = OrganizationPermissionLevel.Owner });
        await f.Db.SaveChangesAsync();
        return owner;
    }

    private static SoftwareDecision Choose(IEnumerable<SoftwareReview> items, string action) =>
        new(items.Select(i => new SoftwareChoice(i.Id, i.Revision)).ToArray(), action, "Review exact inventory");

    [Fact]
    public Task ProvisionWaitsForInventoryAndEveryItemThenDispatchesOnceAfterRestart() => VerifyRecoveryAsync(null);

    internal static async Task VerifyRecoveryAsync(DbContextOptions<CSweetDbContext>? options)
    {
        await using var f = new ComputeDispatchTests.Fixture(options);
        await f.InitializeAsync(false);
        var b = f.Broker;
        var db = b.Db;
        var owner = await AddOwnerAsync(b);
        var reviews = new SoftwareReviews(db, b.Organization, b.Workstream, f.Time.Now);
        var image = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items);
        Assert.Null(image.Reviewer);
        Assert.Null(await f.Authorizer().ClaimAsync(f.OperationId, default));
        await reviews.DecideAsync(owner, null, Choose([image], "Approved"), default);
        Assert.Null(await f.Authorizer().ClaimAsync(f.OperationId, default));
        Assert.Equal(ComputeSoftware.Missing, (await db.ComputeOperations.SingleAsync()).FailureCode);
        var registry = new ComputeRegistry(db, f.Time, new AuditExecutionContextAccessor());
        await registry.PutInventoryAsync(b.Organization, Digest, [Echo, Library], default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.PutInventoryAsync(b.Organization, Digest, [Echo], default));
        Assert.Null(await f.Authorizer().ClaimAsync(f.OperationId, default));
        var pending = (await reviews.ReadAsync(null, default)).Reviews.Items.Where(x => x.State == "Pending").ToArray();
        Assert.Equal(2, pending.Length);
        await reviews.DecideAsync(owner, null, Choose([pending[0]], "Approved"), default);
        Assert.Null(await f.Authorizer().ClaimAsync(f.OperationId, default));
        await reviews.DecideAsync(owner, null, Choose([pending[1]], "Once"), default);
        await using var retained = new CSweetDbContext(b.Options);
        Assert.NotNull(await f.Authorizer(retained).ClaimAsync(f.OperationId, default));
        Assert.Null(await f.Authorizer(retained).ClaimAsync(f.OperationId, default));
        Assert.Single(f.Signing.Claims);
        Assert.Single(retained.ComputeProviderWakes);
        Assert.Equal(3, await retained.Set<ProjectSoftware>().CountAsync());
    }

    [Theory]
    [InlineData("command")]
    [InlineData("restart")]
    [InlineData("start")]
    public async Task RevokingSoftwareAfterAdmissionPreventsExecutionButNotTeardown(string kind)
    {
        await using var f = new ComputeDispatchTests.Fixture();
        await f.InitializeAsync();
        var b = f.Broker;
        var db = b.Db;
        var owner = await AddOwnerAsync(b);
        var env = await db.ComputeEnvironments.SingleAsync();
        env.State = kind == "start" ? ComputeLifecycleState.Stopped : ComputeLifecycleState.Ready;
        env.ProviderResourceId = Guid.NewGuid().ToString();
        (await db.ComputeOperations.SingleAsync()).Status = "Completed";
        await db.SaveChangesAsync();
        if (kind == "command")
        {
            await ComputeWorkloadTests.GrantAsync(b, InfrastructureActions.Execute);
            await b.Broker.SubmitWorkloadAsync(b.Organization, b.Installation, new(env.Id, 1, "cmd",
                new(Command: new(Guid.NewGuid(), "/bin/echo", "/tmp", ["hi"], 5, 100))), default);
        }
        else await b.Broker.ChangeLifecycleAsync(b.Organization, b.Installation, new(env.Id, 1,
            kind == "start" ? InfrastructureActions.Start : InfrastructureActions.Restart, "project-job:spoof"), default);
        var op = await db.ComputeOperations.SingleAsync(x => x.Generation == 2);
        Assert.Equal("Pending", op.Status);
        var reviews = new SoftwareReviews(db, b.Organization, b.Workstream, f.Time.Now);
        var tool = (await reviews.ReadAsync(null, default)).Reviews.Items.Single(x => x.Item.Source == "guest:/bin/echo");
        await reviews.DecideAsync(owner, null, Choose([tool], "Revoked"), default);
        Assert.Null(await f.Authorizer().ClaimAsync(op.Id, default));
        Assert.Empty(f.Signing.Claims);
        Assert.Equal(ComputeSoftware.Pending, op.FailureCode);
        await b.Broker.ChangeLifecycleAsync(b.Organization, b.Installation,
            new(env.Id, 2, InfrastructureActions.Destroy, "destroy"), default);
        var destroy = await db.ComputeOperations.SingleAsync(x => x.Action == InfrastructureActions.Destroy);
        Assert.NotNull(await f.Authorizer().ClaimAsync(destroy.Id, default));
    }

    [Fact]
    public async Task PreviouslyRestoredPackagesRequireCurrentApprovalOnAnOrdinaryCommand()
    {
        await using var f = new ComputeBrokerTests.Fixture();
        await f.SeedAsync();
        await ComputeWorkloadTests.ReadyAsync(f);
        var db = f.Db;
        var env = await db.ComputeEnvironments.SingleAsync();
        var saved = ComputeNodeDependencyTests.Dependencies();
        var owner = await AddOwnerAsync(f);
        var command = new ComputeGuestCommand(Guid.NewGuid(), "/bin/echo", "/tmp", [], 5, 100);
        db.ComputeOperations.Add(new ComputeOperation { Id = Guid.NewGuid(), OrganizationId = f.Organization,
            InstallationId = f.Installation, EnvironmentId = env.Id, Action = InfrastructureActions.Execute,
            Generation = ++env.Generation, Attempts = 1, Status = "Failed", IdempotencyKey = "partial",
            WorkloadJson = JsonSerializer.Serialize(new ComputeWorkload(command, NodeDependencies: saved), ComputeProtocol.Json) });
        await db.SaveChangesAsync();
        var reviews = new SoftwareReviews(db, f.Organization, f.Workstream, DateTimeOffset.UtcNow);
        var library = Assert.Single((await reviews.ReadAsync(null, default)).Reviews.Items, x => x.Item.Kind == "library");
        await reviews.DecideAsync(owner, null, Choose([library], "Revoked"), default);
        await ComputeWorkloadTests.GrantAsync(f, InfrastructureActions.Execute);
        var result = await f.Broker.SubmitWorkloadAsync(f.Organization, f.Installation,
            new(env.Id, env.Generation, "reuse", new(Command: command)), default);
        Assert.Equal("Blocked", result.Status);
        Assert.Equal(ComputeSoftware.Pending, result.FailureCode);
    }

    [Fact]
    public async Task UnlistedCommandCannotUseAnApprovedImage()
    {
        await using var f = new ComputeBrokerTests.Fixture();
        await f.SeedAsync();
        var env = await ComputeWorkloadTests.ReadyAsync(f);
        await ComputeWorkloadTests.GrantAsync(f, InfrastructureActions.Execute);
        var op = await f.Broker.SubmitWorkloadAsync(f.Organization, f.Installation, new(env.Id, env.Generation, "other",
            new(Command: new(Guid.NewGuid(), "/tmp/downloaded", "/tmp", [], 5, 100))), default);
        Assert.Equal("Blocked", op.Status);
        Assert.Equal(ComputeSoftware.Missing, op.FailureCode);
    }

    [Fact]
    public async Task StandaloneAndRetainedBuildsNeedImageProviderAndLibraryGrants()
    {
        await using var f = new ComputeBrokerTests.Fixture();
        await f.SeedAsync(false);
        var owner = await AddOwnerAsync(f);
        var now = DateTimeOffset.UtcNow;
        await new ComputeRegistry(f.Db, TimeProvider.System, new AuditExecutionContextAccessor())
            .PutInventoryAsync(f.Organization, Digest, [Echo, Library], default);
        var build = new DeliveryBuildRecord { Id = Guid.NewGuid(), OrganizationId = f.Organization, WorkstreamId = f.Workstream,
            RequestedByInstallationId = f.Installation, ProviderInstallationId = Guid.NewGuid(), RecipeKey = "test" };
        var reviews = new SoftwareReviews(f.Db, f.Organization, f.Workstream, now);
        Task<string?> Check(string digest, bool request) => ComputeSoftware.LegacyAsync(f.Db, build, Digest, digest,
            now, request, default, [ComputeSoftware.Package(ComputeNodeDependencyTests.Dependencies().Packages.Single())]);
        Assert.Equal(ComputeSoftware.Pending, await Check(Digest, true));
        await f.Db.SaveChangesAsync();
        var items = (await reviews.ReadAsync(null, default)).Reviews.Items;
        Assert.Equal(5, items.Length);
        await reviews.DecideAsync(owner, null, Choose(items, "Once"), default);
        Assert.Null(await Check(Digest, false));
        Assert.Equal(ComputeSoftware.Pending, await Check("sha256:" + new string('b',64), false));
        build.Id = Guid.NewGuid();
        Assert.Equal(ComputeSoftware.Pending, await Check(Digest, false));
    }
}
