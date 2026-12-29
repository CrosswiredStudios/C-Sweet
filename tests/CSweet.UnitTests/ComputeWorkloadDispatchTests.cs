using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Compute.Runtime;
using CSweet.Domain.Compute;
using CSweet.Infrastructure.Compute;
using CSweet.ExecutionGateway;
using CSweet.Domain.Setup;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class ComputeWorkloadDispatchTests
{
    internal static async Task RegisterOfficeAsync(ComputeBrokerTests.Fixture fixture, Guid node, ComputeTemplate template)
    {
        fixture.Templates.OfficePlacement = new(template, OfficeComputePlacement.ProviderId, node);
        await fixture.SeedAsync();
        await RegisterOfficeAsync(fixture.Db, fixture.Organization, node, template, new ComputeBrokerTests.Clock().GetUtcNow());
    }

    internal static async Task RegisterOfficeAsync(CSweet.Infrastructure.Persistence.CSweetDbContext db, Guid organization,
        Guid node, ComputeTemplate template, DateTimeOffset now, params string[] features)
    {
        var digest = template.ImageDigest;
        var templateId = template.Id;
        // Register the actual business-scoped Office offer before provisioning the guest.
        using var officeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // Gateway certificate checks use wall time while placement uses the fixture clock.
        var wallTime = DateTimeOffset.UtcNow;
        var expires = (wallTime > now ? wallTime : now).AddDays(1);
        using var cert = new CertificateRequest("CN=Office review", officeKey, HashAlgorithmName.SHA256)
            .CreateSelfSigned((wallTime < now ? wallTime : now).AddDays(-1), expires);
        var pool = new ExecutionPool { Id = Guid.NewGuid(), AllowedBusinessIdsJson = "[]" };
        var office = new ExecutionNode
        {
            Id = node, ExecutionPoolId = pool.Id, ApprovedAt = now, Status = ExecutionNodeStatus.Ready,
            LastHeartbeatAt = now, CertificateExpiresAt = expires, CertificateThumbprint = cert.Thumbprint,
            IssuedCertificateBase64 = Convert.ToBase64String(cert.RawData), OperatingSystem = "windows", Architecture = "x64"
        };
        db.AddRange(pool, office);
        await db.SaveChangesAsync();
        var offer = new CSweet.Office.Contracts.ControlPlane.OfficeComputeOffer
        {
            TemplateId = templateId, OrganizationId = organization.ToString("D"), ImageDigest = digest,
            MaximumEnvironments = 1, CpuCount = 2, MemoryMib = 4096, DiskMib = 20480
        };
        offer.Features.Add(template.Features);
        offer.Features.Add(features);
        await OfficeComputePlacement.ApplyOfferAsync(db, office, offer, now, default,
            new() { ApprovedImages = [new(organization, digest, [.. template.Features])] });
        await db.SaveChangesAsync();
        Assert.Equal(templateId, office.ComputeTemplateId);
    }

    [Fact]
    public async Task Office_review_connections_require_a_signed_dispatch_and_current_tenant_access()
    {
        await using var fixture = new ComputeBrokerTests.Fixture();
        var db = fixture.Db;
        var now = new ComputeBrokerTests.Clock().GetUtcNow();
        var digest = "sha256:" + new string('a', 64);
        var node = Guid.NewGuid();
        await RegisterOfficeAsync(fixture, node, new(OfficeComputePlacement.TemplateId(digest), "linux", "x64", digest, ["docker"]));
        var view = await ComputeWorkloadTests.ReadyAsync(fixture);
        await ComputeWorkloadTests.GrantAsync(fixture, InfrastructureActions.PublishPort);
        await ComputeWorkloadTests.GrantAsync(fixture, InfrastructureActions.Inbound);
        var op = await fixture.Broker.SubmitWorkloadAsync(fixture.Organization, fixture.Installation,
            new(view.Id, 1, "review", new(PublishPort: 8080)), default);
        var env = await db.ComputeEnvironments.SingleAsync();
        Assert.Equal(node, env.ProviderNodeId);
        Assert.Equal(OfficeComputePlacement.ProviderId, env.ProviderId);
        var pool = await db.ExecutionPools.SingleAsync();
        var office = await db.ExecutionNodes.SingleAsync();
        (await db.ComputeOperations.SingleAsync(x => x.Id == op.Id)).Status = "Dispatching";
        await db.SaveChangesAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = new ExecutionAssignmentSigner(Options.Create(new ExecutionGatewayOptions {
            AssignmentSigningPrivateKeyPkcs8Base64 = Convert.ToBase64String(key.ExportPkcs8PrivateKey()) }), null!);
        var authorization = new ComputeDispatchAuthorization(Guid.NewGuid(), op.Id, env.Id, fixture.Organization,
            fixture.Installation, node, OfficeComputePlacement.ProviderId, env.Generation, InfrastructureActions.PublishPort,
            ComputeDispatchMode.Execute, "", null, env.ProviderResourceId, now, now.AddMinutes(1), env.LeaseExpiresAt, []);
        var receipt = await ((IComputeDispatchSigner)signer).SignAsync(authorization, default);
        var access = new ComputePublicationAccess(db, null!, fixture.Broker, new ComputeBrokerTests.Clock());
        async Task<int?> Check(SignedComputeDispatch input)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            var body = JsonSerializer.SerializeToUtf8Bytes(input, ComputeProtocol.Json);
            context.Request.Body = new MemoryStream(body);
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            var result = await OfficeComputeAccessEndpoints.CheckAsync(context, signer, db, access, null!, default);
            return ((IStatusCodeHttpResult)result).StatusCode;
        }
        Assert.Equal(204, await Check(receipt));
        Assert.Equal(401, await Check(receipt with { PayloadJson = receipt.PayloadJson + " " }));
        pool.AllowedBusinessIdsJson = JsonSerializer.Serialize(new[] { Guid.NewGuid() });
        await db.SaveChangesAsync();
        Assert.Equal(401, await Check(receipt));
        pool.AllowedBusinessIdsJson = "[]";
        var verifiedOffer = office.ComputeCapacityJson;
        office.ComputeCapacityJson = null;
        await db.SaveChangesAsync();
        Assert.Equal(403, await Check(receipt));
        office.ComputeCapacityJson = verifiedOffer;
        await db.SaveChangesAsync();
        Assert.Equal(204, await Check(receipt));
        (await db.ScopedActionGrants.SingleAsync(x => x.Action == InfrastructureActions.Inbound)).RevokedAt = now;
        await db.SaveChangesAsync();
        Assert.Equal(403, await Check(receipt));
    }

    [Fact]
    public async Task Dispatch_binds_command_bytes_and_observation_cannot_reexecute_them()
    {
        await using var f = new ComputeDispatchTests.Fixture(); await f.InitializeAsync();
        var environment = await f.Broker.Db.ComputeEnvironments.SingleAsync();
        environment.State = ComputeLifecycleState.Ready; environment.ProviderResourceId = Guid.NewGuid().ToString("D");
        (await f.Broker.Db.ComputeOperations.SingleAsync()).Status = "Completed"; await f.Broker.Db.SaveChangesAsync();
        await ComputeWorkloadTests.GrantAsync(f.Broker, InfrastructureActions.Execute);
        var request = new RequestComputeWorkload(environment.Id, 1, "run", new(new(Guid.NewGuid(), "/bin/echo", "/tmp", ["Hello World"], 10, 1024)));
        var operation = await f.Broker.Broker.SubmitWorkloadAsync(f.Broker.Organization, f.Broker.Installation, request, default);
        var packet = (await f.Authorizer().ClaimAsync(operation.Id, default))!;
        var claim = f.Signing.Claims.Last();
        var verifier = new ComputeDispatchVerifier(new(claim.OrganizationId, claim.NodeId, claim.ProviderId, await f.Signing.GetIdentityAsync(default)),
            new(claim.ProviderId, ["ubuntu-clean"], [InfrastructureActions.Execute], [ComputeNetworkMode.None], false, false),
            new(4, 8192, 40960), new Dictionary<string, ComputeTemplate>(), f.Time);
        Assert.NotNull(verifier.Verify(packet).Workload?.Command);
        Assert.Throws<UnauthorizedAccessException>(() => verifier.Verify(packet with { Workload = new(request.Workload.Command! with { Arguments = ["different"] }) }));
        f.Time.Now = f.Time.Now.AddSeconds(61);
        var recovery = (await f.Authorizer().ClaimAsync(operation.Id, default))!;
        Assert.Null(verifier.Verify(recovery).Workload);
        Assert.Equal(ComputeDispatchMode.Observe, verifier.Verify(recovery).Authorization.Mode);
        Assert.Throws<UnauthorizedAccessException>(() => verifier.Verify(recovery with { Workload = request.Workload }));
    }

    [Theory]
    [InlineData(false,InfrastructureActions.Inbound)]
    [InlineData(true,InfrastructureActions.Inbound)]
    [InlineData(true,InfrastructureActions.Outbound)]
    public async Task Published_connections_recheck_current_grants_and_exact_node_ownership(bool networked,string revokedAction)
    {
        await using var f = new ComputeBrokerTests.Fixture(); await f.SeedAsync();
        var environment = await ComputeWorkloadTests.ReadyAsync(f);
        await ComputeWorkloadTests.GrantAsync(f, InfrastructureActions.PublishPort);
        await ComputeWorkloadTests.GrantAsync(f, InfrastructureActions.Inbound);
        if(networked) {
            await ComputeWorkloadTests.GrantAsync(f,InfrastructureActions.Outbound);
            var recorded=await f.Db.ComputeEnvironments.SingleAsync();
            var spec=JsonSerializer.Deserialize<ComputeSpecification>(recorded.SpecificationJson,ComputeProtocol.Json)!;
            recorded.SpecificationJson=JsonSerializer.Serialize(spec with {Network=new(ComputeNetworkMode.OutboundOnly,true)},ComputeProtocol.Json);
            foreach(var grant in await f.Db.ScopedActionGrants.ToArrayAsync()) {
                var constraints=JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson,ComputeProtocol.Json)!;
                grant.ConstraintsJson=JsonSerializer.Serialize(constraints with {AllowOutbound=true},ComputeProtocol.Json);
            }
            await f.Db.SaveChangesAsync();
        }
        var operation = await f.Broker.SubmitWorkloadAsync(f.Organization, f.Installation, new(environment.Id, 1, "publish", new(PublishPort: 8080)), default);
        (await f.Db.ComputeOperations.SingleAsync(x => x.Id == operation.Id)).Status = "Dispatching"; await f.Db.SaveChangesAsync();
        var placed = await f.Db.ComputeEnvironments.SingleAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trust = new ComputeResultTests.Trust(new("node", f.Organization, placed.ProviderNodeId!.Value, placed.ProviderId!, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())));
        var access = new ComputePublicationAccess(f.Db, new(trust, new ComputeBrokerTests.Clock()), f.Broker, new ComputeBrokerTests.Clock());
        var now = new ComputeBrokerTests.Clock().GetUtcNow();
        var proof = new ComputeProviderWorkRequest(f.Organization, placed.ProviderNodeId.Value, placed.ProviderId!, Guid.NewGuid(), now, now.AddMinutes(1), operation.Id);
        string json = JsonSerializer.Serialize(proof, ComputeProtocol.Json);
        var signed = new SignedComputeProviderWorkRequest("node", json, Convert.ToBase64String(key.SignData(ComputeProtocol.WorkRequestPayload(json), HashAlgorithmName.SHA256)));
        Assert.True((await access.AuthorizeAsync(signed, default)).Allowed);
        (await f.Db.ScopedActionGrants.SingleAsync(x => x.Action == revokedAction)).RevokedAt = now;
        await f.Db.SaveChangesAsync();
        Assert.False((await access.AuthorizeAsync(signed, default)).Allowed);
    }
}
