using System.Text.Json;
using CSweet.Api.Compute;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Contracts.Realtime;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Setup;
using CSweet.UI.Services;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class ComputeExplicitNetworkGrantTests
{
    internal static async Task ApprovePendingRestoreAsync(ComputeDispatchTests.Fixture fixture, Guid operationId, bool project = false)
    {
        var store = fixture.Broker;
        var db = store.Db;
        var environment = await db.ComputeEnvironments.SingleAsync();
        var user = Guid.NewGuid();
        db.CoreOrganizationUsers.Add(new OrganizationUser { Id = Guid.NewGuid(), ApplicationUserId = user,
            OrganizationId = store.Organization, EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true });
        await db.SaveChangesAsync();
        var dashboard = await ComputeDashboardEndpoints.ReadAsync(db, store.Organization, user, "", "", default, details: true);
        Assert.True(dashboard!.CanManageNetwork);
        var resource = Assert.Single(dashboard.Resources);
        Assert.Equal(operationId, resource.LatestOperation!.Id);
        Assert.Equal(ComputeNodeDependencyTests.Dependencies().LockfileSha256, resource.RecoverableLockfileSha256);
        Assert.Null(resource.ActiveRestoreGrantId);
        var requested = Assert.Single(resource.Packages);
        Assert.False(requested.PreviouslyApproved);
        Assert.Equal(ComputeNodeDependencyTests.Dependencies().Packages.Single().Url, requested.Url);
        var summary = await ComputeDashboardEndpoints.ReadAsync(db, store.Organization, user, "", "", default);
        Assert.Equal(1, OverviewAttentionItems.Count(null, null, null, summary));
        var card = Assert.Single(OverviewAttentionItems.ComputeRequests(summary));
        Assert.Equal((operationId, resource.RecoverableLockfileSha256), (card.LatestOperation!.Id, card.RecoverableLockfileSha256));
        var admin = new ComputeGrantAdministration(db, fixture.Time, new AuditExecutionContextAccessor());
        for (var i = 0; i < 2; i++)
            await ComputeNetworkGrantEndpoints.SetRestoreAsync(db, admin, store.Organization, user, environment.Id, operationId, true, default, project);
        Assert.Single(await db.AgentPlatformEventOutbox.Where(e => e.IdempotencyKey.StartsWith($"compute-grant:{operationId:N}:")).ToListAsync());
        summary = await ComputeDashboardEndpoints.ReadAsync(db, store.Organization, user, "", "", default);
        Assert.Equal(0, OverviewAttentionItems.Count(null, null, null, summary));
        Assert.DoesNotContain(OverviewAttentionItems.ComputeRequests(summary), OverviewAttentionItems.NeedsPackageRestore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_approves_one_recorded_manifest_and_can_revoke_it_during_recovery(bool project)
    {
        await using var f = new ComputeBrokerTests.Fixture();
        await f.SeedAsync();
        var view = await ComputeWorkloadTests.ReadyAsync(f);
        var env = await f.Db.ComputeEnvironments.SingleAsync();
        env.LeaseExpiresAt = DateTimeOffset.MaxValue;
        var pins = ComputeNodeDependencyTests.Dependencies();
        var restore = new ComputeWorkload(new(Guid.NewGuid(), "/bin/sh", "/tmp", ["-c", "npm ci --offline"], 30, 8192), NodeDependencies: pins);
        var interrupted = new CSweet.Domain.Compute.ComputeOperation
        {
            Id = Guid.NewGuid(), EnvironmentId = env.Id, OrganizationId = f.Organization, InstallationId = f.Installation,
            Action = InfrastructureActions.Execute, Generation = ++env.Generation, Status = "Completed", Attempts = 2,
            IdempotencyKey = "interrupted-restore", WorkloadJson = JsonSerializer.Serialize(restore, ComputeProtocol.Json),
            ResultJson = JsonSerializer.Serialize(new ComputeWorkloadResult(ErrorCode: "outcome-unknown"), ComputeProtocol.Json)
        };
        f.Db.ComputeOperations.Add(interrupted);
        var user = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), ApplicationUserId = user, OrganizationId = f.Organization,
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Contributor, IsActive = true };
        f.Db.CoreOrganizationUsers.Add(owner);
        await f.Db.SaveChangesAsync();
        var admin = new ComputeGrantAdministration(f.Db, TimeProvider.System, new AuditExecutionContextAccessor());
        Task Set(bool enable) => ComputeNetworkGrantEndpoints.SetRestoreAsync(f.Db, admin, f.Organization, user, view.Id, interrupted.Id, enable, default, project);
        var memberView = await ComputeDashboardEndpoints.ReadAsync(f.Db, f.Organization, user, "", "", default);
        var hidden = Assert.Single(memberView!.Resources);
        Assert.Null(hidden.LatestOperation);
        Assert.Null(hidden.RecoverableLockfileSha256);
        Assert.Empty(OverviewAttentionItems.ComputeRequests(memberView));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Set(true));
        owner.PermissionLevel = OrganizationPermissionLevel.Owner;
        await f.Db.SaveChangesAsync();
        var before = await ComputeDashboardEndpoints.ReadAsync(f.Db, f.Organization, user, "", "", default);
        Assert.Equal(interrupted.Id, Assert.Single(OverviewAttentionItems.ComputeRequests(before)).LatestOperation!.Id);
        await Set(true);
        await Set(true);
        var after = await ComputeDashboardEndpoints.ReadAsync(f.Db, f.Organization, user, "", "", default);
        Assert.DoesNotContain(OverviewAttentionItems.ComputeRequests(after), OverviewAttentionItems.NeedsPackageRestore);
        var grant = await f.Db.ScopedActionGrants.SingleAsync(g => g.Action == InfrastructureActions.Outbound);
        var scope = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json)!;
        Assert.Equal((view.Id, ComputeGrantConstraints.RestoreDigest(pins, restore.Command!)), (scope.EnvironmentId!.Value, scope.DependencyManifestDigest));
        Assert.Equal(1, grant.Revision);
        Assert.Equal(env.LeaseExpiresAt, grant.ExpiresAt);
        Assert.False(scope.AllowsRestore(restore with { NodeDependencies = ComputeNodeDependencyTests.Dependencies([8, 9]) }));
        Assert.False(scope.AllowsRestore(restore with { Command = restore.Command! with { WorkingDirectory = "/different" } }));
        env.Generation++;
        await f.Db.SaveChangesAsync();
        Assert.Equal(project, scope.FromProjectPackages);
        if (project)
        {
            var policy = await f.Db.ComputeProjectPackages.SingleAsync();
            Assert.Equal(1, policy.Revision);
            Assert.Equal(owner.Id, policy.ApprovedBy);
            Assert.Equal(env.WorkstreamId, policy.WorkstreamId);
            await ComputeNetworkGrantEndpoints.RevokeProjectAsync(f.Db, f.Organization, env.WorkstreamId, user, policy.Revision, default);
            Assert.Equal("[]", policy.PinsJson);
        }
        else Assert.Empty(await f.Db.ComputeProjectPackages.ToListAsync());
        await Set(false);
        await Set(false);
        Assert.NotNull(grant.RevokedAt);
        Assert.Equal(2, grant.Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Set(true));
    }

    [Fact]
    public async Task Owner_can_release_compute_idempotently_but_other_callers_cannot()
    {
        await using var f = new ComputeBrokerTests.Fixture(); await f.SeedAsync(); var view = await f.Send();
        var user = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ComputeNetworkGrantEndpoints.ReleaseAsync(f.Db, f.Broker, f.Organization, user, view.Id, default));
        f.Db.CoreOrganizationUsers.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Organization, ApplicationUserId = user,
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true });
        await f.Db.SaveChangesAsync();
        await ComputeNetworkGrantEndpoints.ReleaseAsync(f.Db, f.Broker, f.Organization, user, view.Id, default);
        await ComputeNetworkGrantEndpoints.ReleaseAsync(f.Db, f.Broker, f.Organization, user, view.Id, default);
        Assert.Single(await f.Db.ComputeOperations.Where(x => x.Action == InfrastructureActions.Destroy).ToListAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ComputeNetworkGrantEndpoints.ReleaseAsync(f.Db, f.Broker, Guid.NewGuid(), user, view.Id, default));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_owner_can_grant_exact_instance_local_access_and_revocation_emits_a_wake(bool untilReleased)
    {
        await using var f = new ComputeBrokerTests.Fixture(); await f.SeedAsync(); var view = await f.Send();
        var resource = await f.Db.ComputeEnvironments.SingleAsync(); resource.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
        if (untilReleased)
        {
            resource.LeaseExpiresAt = DateTimeOffset.MaxValue;
            var spec = JsonSerializer.Deserialize<CSweet.Domain.Compute.ComputeSpecification>(resource.SpecificationJson, ComputeProtocol.Json)!;
            resource.SpecificationJson = JsonSerializer.Serialize(spec with { LifetimeSeconds = 0 }, ComputeProtocol.Json);
        }
        var approval = await f.Db.AgentInstallationGrants.SingleAsync();
        approval.RequiredCapabilitiesJson = JsonSerializer.Serialize(new[] { InfrastructureActions.Inbound, InfrastructureActions.PublishPort });
        var user = Guid.NewGuid(); var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Organization, ApplicationUserId = user,
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Contributor, IsActive = true };
        f.Db.CoreOrganizationUsers.Add(owner); await f.Db.SaveChangesAsync();
        var service = new ComputeGrantAdministration(f.Db, TimeProvider.System, new AuditExecutionContextAccessor());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ComputeNetworkGrantEndpoints.SetLocalLinkAsync(f.Db, service,
            f.Organization, user, view.Id, true, default));
        owner.PermissionLevel = OrganizationPermissionLevel.Owner; await f.Db.SaveChangesAsync();
        var realtimeBefore = await f.Db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged);
        await ComputeNetworkGrantEndpoints.SetLocalLinkAsync(f.Db, service, f.Organization, user, view.Id, true, default);
        Assert.True(await f.Db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged) > realtimeBefore);
        var root = Path.GetTempPath();
        Assert.True(Assert.Single((await ComputeDashboardEndpoints.ReadAsync(f.Db, f.Organization, user, root, root, default))!.Resources).LocalLinkAllowed);
        var grants = await f.Db.ScopedActionGrants.Where(x => x.Action.StartsWith("network.")).ToListAsync();
        Assert.Equal(2, grants.Count);
        foreach (var grant in grants)
        {
            var limits = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json)!;
            Assert.Equal(view.Id, limits.EnvironmentId); Assert.Equal(new HashSet<int> { 8080 }, limits.AllowedPublishedPorts);
            Assert.False(limits.AllowOutbound); Assert.False(limits.AllowPublicEndpoint);
            Assert.Equal(resource.LeaseExpiresAt, grant.ExpiresAt);
        }
        realtimeBefore = await f.Db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged);
        await ComputeNetworkGrantEndpoints.SetLocalLinkAsync(f.Db, service, f.Organization, user, view.Id, false, default);
        Assert.True(await f.Db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged) > realtimeBefore);
        Assert.False(Assert.Single((await ComputeDashboardEndpoints.ReadAsync(f.Db, f.Organization, user, root, root, default))!.Resources).LocalLinkAllowed);
        Assert.All(grants, x => Assert.NotNull(x.RevokedAt));
        Assert.Equal(2, await f.Db.AgentPlatformEventOutbox.CountAsync(x => x.IdempotencyKey.StartsWith("network-grant:")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ComputeNetworkGrantEndpoints.SetLocalLinkAsync(f.Db, service,
            Guid.NewGuid(), user, view.Id, true, default));
    }

    [Fact]
    public void Public_exposure_requires_its_own_action_and_instance_grants_cannot_provision()
    {
        var spec = new CSweet.Domain.Compute.ComputeSpecification("linux", "x64", "ubuntu-clean", new(1, 1024, 20480), 600,
            Network: new(CSweet.Domain.Compute.ComputeNetworkMode.Inbound, PublicEndpoint: true, PublishedPorts: [8080]));
        Assert.Contains(InfrastructureActions.PublicEndpoint, ComputePolicy.RequiredProvisionActions(spec));
        Assert.DoesNotContain(InfrastructureActions.Outbound, ComputePolicy.RequiredProvisionActions(spec));
        var constraints = new ComputeGrantConstraints(1, spec.Resources, 1, 600, ["linux"], ["x64"], ["ubuntu-clean"],
            AllowedPublishedPorts: [8080], AllowPublicEndpoint: true, EnvironmentId: Guid.NewGuid());
        Assert.False(ComputePolicy.Evaluate(spec, new("ubuntu-clean", "linux", "x64", "sha256:" + new string('a', 64), []),
            constraints, [], 0, DateTimeOffset.UtcNow).Allowed);
    }
}
