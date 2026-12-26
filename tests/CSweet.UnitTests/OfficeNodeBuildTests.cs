using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class OfficeNodeBuildTests
{
    [Fact]
    public async Task Managed_offer_requires_a_scoped_image_and_rechecks_features_and_pins_at_dispatch()
    {
        await using var f = new ComputeBrokerTests.Fixture();
        var digest = "sha256:" + new string('a', 64);
        var template = new ComputeTemplate(OfficeComputePlacement.TemplateId(digest), "linux", "x64", digest,
            ["docker", "docker-apps-v1"]);
        var node = Guid.NewGuid();
        await ComputeWorkloadDispatchTests.RegisterOfficeAsync(f, node, template);
        var db = f.Db;
        var now = new ComputeBrokerTests.Clock().GetUtcNow();
        var office = await db.ExecutionNodes.AsTracking().SingleAsync();
        var env = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = f.Organization, WorkstreamId = f.Workstream,
            ProviderNodeId = node, ProviderId = OfficeComputePlacement.ProviderId };
        var spec = new ComputeSpecification("linux", "x64", template.Id, new(2, 2048, 20480), 600);
        var op = new ComputeOperation { Action = InfrastructureActions.Execute, IdempotencyKey = "project-job:" + Guid.NewGuid().ToString("N") + ":1" };
        Task<bool> Offered(Guid org) => OfficeComputePlacement.OffersNodeBuildAsync(db, org, template, default);
        Assert.False(await Offered(f.Organization));
        var offer = new CSweet.Office.Contracts.ControlPlane.OfficeComputeOffer
        {
            TemplateId = template.Id, OrganizationId = f.Organization.ToString("D"), ImageDigest = digest,
            MaximumEnvironments = 1, CpuCount = 2, MemoryMib = 4096, DiskMib = 20480
        };
        offer.Features.Add(template.Features);
        offer.Features.Add("office-npm-restore-v1");
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default,
            new() { ApprovedImages = [new(f.Organization, digest, [.. template.Features])] });
        await db.SaveChangesAsync();
        Assert.True(await Offered(f.Organization));
        Assert.False(await Offered(Guid.NewGuid()));
        Assert.True(await OfficeComputePlacement.VerifiedImageAsync(db, env, template, now, default));
        var restore = OfficeNodeBuild.Create(Guid.NewGuid(), Guid.NewGuid(), Archive(), 1);
        ComputeWorkload? dispatched = null;
        Task<bool> Prepare() => OfficeNodeBuild.PrepareAsync(db, env, op, template, spec, restore, x => dispatched = x, default);
        Assert.False(await Prepare());
        var policy = new ComputeProjectPackages { OrganizationId = f.Organization, WorkstreamId = f.Workstream,
            PinsJson = JsonSerializer.Serialize(restore.NodeDependencies!.Packages, ComputeProtocol.Json) };
        db.Add(policy);
        await db.SaveChangesAsync();
        Assert.True(await Prepare());
        Assert.StartsWith(ComputeReviewTools.Preflight(digest, false), dispatched!.Command!.Arguments.Last());
        policy.PinsJson = "[]";
        await db.SaveChangesAsync();
        Assert.False(await Prepare());
        office.RevokedAt = now;
        await db.SaveChangesAsync();
        Assert.False(await Offered(f.Organization));
        Assert.False(await OfficeComputePlacement.VerifiedImageAsync(db, env, template, now, default));
    }

    private static byte[] Archive() => RepositoryBuild.TransferArchive(new()
        {
            ["package.json"] = new("""{"scripts":{"build":"npm run custom"}}"""u8.ToArray(), "application/json"),
            ["package-lock.json"] = new(JsonSerializer.SerializeToUtf8Bytes(new { lockfileVersion = 3,
                packages = new Dictionary<string, object>
                {
                    ["node_modules/a"] = new { version = "1.0.0", resolved = "https://registry.npmjs.org/a/-/a-1.0.0.tgz",
                        integrity = "sha512-" + Convert.ToBase64String(new byte[64]) }
                } }), "application/json")
        });

    [Fact]
    public void Only_the_exact_pinned_restore_shares_the_Office_provider_contract()
    {
        var source = Archive();
        var attempt = Guid.NewGuid();
        var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        var root = $"{OfficeTestSoftware.Work}/review-{attempt:N}-{hash[..16]}";
        var steps = Enumerable.Range(0, 5).Select(i => OfficeNodeBuild.Create(Guid.NewGuid(), attempt, source, i)).ToArray();
        Assert.Same(steps[1], Assert.Single(steps, w => w.NodeDependencies != null));
        Assert.True(OfficeTestSoftware.MatchesRestore(steps[1], source, hash, root));
        Assert.False(OfficeTestSoftware.MatchesRestore(steps[1], source, new string('0', 64), root));
        Assert.Contains("--network=none", steps[2].Command!.Arguments.Last());
        Assert.Contains("npm run build", steps[2].Command!.Arguments.Last());
        Assert.All(steps, x => Assert.DoesNotContain("npm run custom", x.Command!.Arguments.Last()));
        Assert.Contains("source/dist", steps[3].Command!.Arguments.Last());
        Assert.Contains("output.zip", steps[4].Command!.Arguments.Last());
    }

    [Fact]
    public void Reservation_binds_the_exact_command_environment_sequence_and_generation_across_restart()
    {
        var env = new ComputeEnvironment { Id = Guid.NewGuid() };
        var job = OfficeNodeBuild.Create(Guid.NewGuid(), Guid.NewGuid(), [1, 2, 3], 0);
        var op = new ComputeOperation { Generation = 4, WorkloadJson = JsonSerializer.Serialize(job, ComputeBroker.Json) };
        var saved = JsonSerializer.Serialize(new OfficeNodeBuild.Reservation(env.Id, 0, 4, ComputeBroker.Digest(op.WorkloadJson)));
        Assert.True(OfficeNodeBuild.Matches(saved, env, op, 0));
        Assert.False(OfficeNodeBuild.Matches("[]", env, op, 0));
        Assert.False(OfficeNodeBuild.Matches(saved, new ComputeEnvironment { Id = Guid.NewGuid() }, op, 0));
        Assert.False(OfficeNodeBuild.Matches(saved, env, op, 1));
        op.Generation++;
        Assert.False(OfficeNodeBuild.Matches(saved, env, op, 0));
        op.Generation--;
        op.WorkloadJson = JsonSerializer.Serialize(job with { Command = job.Command! with { Arguments = ["-c", "true"] } }, ComputeBroker.Json);
        Assert.False(OfficeNodeBuild.Matches(saved, env, op, 0));
    }
}
