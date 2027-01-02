using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Application.Infrastructure;
using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Infrastructure;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CSweet.UnitTests;

public sealed class ProviderReceiptRecoveryTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private sealed class Operator(string key) : CSweetAgentBase
    {
        public override string AgentId => key;
        public override string Version => "1.0.0";
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
            AgentRuntimeContext context, CancellationToken token)
        {
            if (request.Capability == "review")
                return AgentWorkResult.Success(await context.Platform.Infrastructure.ReconcileAsync(
                    request.Arguments.Deserialize<InfrastructureReconcileRequest>(Json)!,token));
            var input = request.Arguments.Deserialize<InfrastructureOperationExecuteRequest>(Json)!;
            var receipts = await context.Platform.Infrastructure.ExecuteApprovedChangeAsync(input,token);
            return AgentWorkResult.Success(receipts);
        }
    }

    // Independent provider ledger. A second write really would extend the term twice.
    private sealed class Sandbox(string fault) : IInfrastructureProviderGateway, IInfrastructureOperationReceipts
    {
        public DateOnly Until { get; private set; } = new(2027,2,1);
        public int Writes { get; private set; }
        public int Reads { get; private set; }
        public ProviderCommit? Committed { get; private set; }

        public Task<ProviderCommit?> SubmitApprovedAsync(ProviderOperation operation, JsonElement input, CancellationToken token)
        {
            Writes++;
            Until = Until.AddMonths(input.GetProperty("months").GetInt32());
            Committed = new(operation,"sandbox-1",JsonSerializer.SerializeToElement(new { until = Until }));
            if (fault is "crash" or "lookup-down") throw new OperationCanceledException();
            if (fault != "clean") throw new IOException("Acknowledgment lost");
            return Task.FromResult<ProviderCommit?>(Committed);
        }

        public Task<ProviderCommit?> FindCommittedAsync(ProviderOperation operation, CancellationToken token)
        {
            Reads++;
            Assert.Equal(Committed!.Operation,operation);
            return Task.FromResult(fault switch {
                "lookup-down" => throw new IOException("Receipt service unavailable"),
                "late-proof" when Reads == 1 => null,
                "missing" => null,
                "foreign" => Committed with { Operation = operation with { InstallationId = Guid.NewGuid() } },
                "changed" => Committed with { Operation = operation with { PayloadHash = "different" } },
                _ => Committed
            });
        }
        public Task<JsonElement> InvokeAsync(Guid org,Guid installation,string capability,JsonElement input,CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<JsonElement> InvokeApprovedAsync(Guid org,Guid installation,string capability,JsonElement input,CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<InfrastructureFileTransferResponse> TransferAsync(Guid org,Guid installation,InfrastructureFileTransferRequest request,CancellationToken ct) =>
            throw new NotSupportedException();
    }

    public static TheoryData<string> ReceiptCases => new()
        { "clean", "lost", "crash", "lookup-down", "late-proof", "missing", "foreign", "changed", "revoked" };

    [Theory,Trait("Category","AgentHarness"),MemberData(nameof(ReceiptCases))]
    public async Task A4_renewal_reconciles_exact_provider_commit_or_holds(string fault) =>
        _ = await ExerciseRenewalAsync(fault);

    [WorkSchedulingPostgresTests.Postgres,Trait("Category","AgentHarness"),MemberData(nameof(ReceiptCases))]
    public async Task A4_postgres_renewal_retains_scoped_operator_evidence(string fault)
    {
        await using var store = new WorkSchedulingPostgresTests.Database();
        await store.CreateAsync();
        await ExerciseRenewalAsync(fault,store.Options);
    }

    [Theory, Trait("Category","AgentHarness")]
    [InlineData("accepted")]
    [InlineData("accepted-text")]
    [InlineData("refused")]
    [InlineData("unrelated")]
    [InlineData("missing-id")]
    [InlineData("invalid-flag")]
    [InlineData("invalid-structured")]
    [InlineData("empty")]
    [InlineData("empty-content")]
    [InlineData("empty-structured")]
    [InlineData("rpc-error")]
    [InlineData("lost-response")]
    public async Task A4_manifest_gateway_never_confirms_an_error_or_resubmits_an_uncertain_write(string reply)
    {
        using var transport = new ToolTransport(reply);
        var receipt = await ExerciseSqliteAsync(reply,transport);
        Assert.Equal(reply is "accepted" or "accepted-text" ? "Succeeded" : "ReconciliationRequired",receipt.Status);
        Assert.Equal(1,transport.Requests);
        Assert.Equal(0,transport.SecretWrites);
    }

    // No network or real credentials. Only the HTTP reply is simulated. The configured
    // gateway has no operation lookup, so ambiguous writes must stay with their owner.
    private sealed class ToolTransport(string reply) : HttpMessageHandler, IHttpClientFactory, IPluginOAuthTokenBroker, IPluginSecretStore
    {
        public int Requests { get; private set; }
        public int SecretWrites { get; private set; }
        public Task SetAsync(Guid installationId,string key,string value,CancellationToken cancellationToken)
        {
            SecretWrites++;
            return Task.CompletedTask;
        }
        public Task<string?> GetAsync(Guid installationId,string key,CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RemoveAsync(Guid installationId,string key,CancellationToken cancellationToken) => throw new NotSupportedException();
        public HttpClient CreateClient(string name) => new(this,disposeHandler:false);
        public Task<string?> GetAccessTokenAsync(Guid installationId,PluginConnection connection,CancellationToken cancellationToken) =>
            Task.FromResult<string?>("fixture");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Requests++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var call = body.RootElement;
            Assert.Equal("renew",call.GetProperty("params").GetProperty("name").GetString());
            Assert.Equal(1,call.GetProperty("params").GetProperty("arguments").GetProperty("months").GetInt32());
            if (reply == "lost-response") throw new IOException("Response lost");
            var id = reply=="unrelated" ? "other" : call.GetProperty("id").GetString();
            object result = reply switch
            {
                "accepted-text" => new { content=new[]{new { type="text",text="""{"status":"confirmed"}""" }} },
                "invalid-structured" => new { structuredContent=(object?)null },
                "empty" => new { },
                "empty-content" => new { content=Array.Empty<object>() },
                "empty-structured" => new { structuredContent=new { } },
                "refused" => new { isError=true,structuredContent=new { checkoutUrl="https://namecheap.com/fixture" } },
                _ => new { isError = reply=="invalid-flag" ? (object)"false" : false, structuredContent=new { status="confirmed" } }
            };
            object response = reply switch
            {
                "missing-id" => new { jsonrpc="2.0",result },
                "rpc-error" => new { jsonrpc="2.0",id,error=new { code=-32603,message="Unconfirmed" } },
                _ => new { jsonrpc="2.0",id,result }
            };
            return new(System.Net.HttpStatusCode.OK) { Content=System.Net.Http.Json.JsonContent.Create(response) };
        }

        public static void Seed(CSweetDbContext db,Guid org,Guid installation)
        {
            var manifest = new { mcpServers = new[] { new { id="test",connection="sandbox",endpoint="https://provider.invalid/mcp",
                protocolVersions=new[]{"2025-06-18"},tools=new[]{new { capability="sandbox.renew",remoteName="renew",effect="write" }} } } };
            db.AgentInstallations.Add(new() { Id=installation,BusinessId=org.ToString(),InstallationKey=Guid.NewGuid(),
                PackageVersion=new() { Id=Guid.NewGuid(),PackageSource=new() {Id=Guid.NewGuid()},ManifestJson=JsonSerializer.Serialize(manifest) } });
            db.PluginConnections.Add(new() { Id=Guid.NewGuid(),AgentInstallationId=installation,
                DeclarationId="sandbox",Status=PluginConnectionStatus.Connected });
        }
    }

    public static Task<InfrastructureOperationReceipt> ExerciseRenewalAsync(string fault) => ExerciseSqliteAsync(fault,null);

    private static async Task<InfrastructureOperationReceipt> ExerciseSqliteAsync(string fault,ToolTransport? transport)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseSqlite(connection)
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer,PluginAccountUpgradeTests.SqliteModelCustomizer>()
            .AddInterceptors(new SqliteRealtimeSequence()).Options;
        return await ExerciseRenewalAsync(fault,options,transport);
    }

    private static async Task<InfrastructureOperationReceipt> ExerciseRenewalAsync(string fault,
        DbContextOptions<CSweetDbContext> options,ToolTransport? transport=null)
    {
        var id = Guid.NewGuid();
        var org = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var change = new InfrastructureChangeProposalRequest(Guid.NewGuid(),null,null,"Extend sandbox by one month",
            [new("sandbox.renew",JsonSerializer.SerializeToElement(new { months = 1 }),"write","term-2027-02")],
            new(true,1,1,"USD",true,"Monthly","Reserved"),"Contact operator",now.AddHours(1),"renewal");
        var digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(change, Json)));
        var envelope = new InfrastructureChangeEnvelope("sandbox",InfrastructureChangeExecutionService.ActionType,
            digest,change.IdempotencyKey,null,null,false,change,[]);
        await using (var db = new CSweetDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            if (transport!=null) ToolTransport.Seed(db,org,installation);
            db.ActionProposals.Add(new() { Id = id,OrganizationId = org,AgentInstallationId = installation,
                ActionType = envelope.ActionType,PayloadJson = JsonSerializer.Serialize(envelope,Json),
                Status = ProposalStatus.Approved,RiskClass = "FiscalWrite",CreatedAt = now });
            db.Budgets.Add(new() { Id = id,OrganizationId = org,PeriodStart = now,PeriodEnd = now.AddMonths(1) });
            db.BudgetReservations.Add(new() { Id = id,BudgetId = id,OrganizationId = org,Amount = 1,CreatedAt = now,
                Status = BudgetReservationStatus.Active,ExpiresAt = change.ExpiresAt });
            await db.SaveChangesAsync();
        }
        var provider = new Sandbox(fault);
        var audit = new TestAuditEventWriter();
        IInfrastructureProviderGateway Gateway(CSweetDbContext db) => transport == null ? provider :
            new ManifestInfrastructureProviderGateway(db,transport,transport,transport,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
                    ["FeatureFlags:ProviderGateway"]="true",["FeatureFlags:InfrastructureGovernance"]="true"
                }).Build(),audit);
        var request = new InfrastructureOperationExecuteRequest(id,digest);
        async Task<InfrastructureOperationReceipt> Deliver(bool replacement)
        {
            await using var db = new CSweetDbContext(options);
            var gateway = Gateway(db);
            var handler = new InfrastructurePlatformCapabilityHandler(db,gateway,
                new InfrastructureChangeExecutionService(db,gateway,audit),audit);
            var agent = new Operator(replacement ? "operations.replacement" : "operations.assigned");
            var session = new AgentSession("sandbox",agent.AgentId,installation.ToString(),org.ToString(),"run","tick",
                new(new HashSet<string>(),new HashSet<string>(),new HashSet<string> { InfrastructureCapabilityNames.OperationExecute },1));
            var runtime = new AgentTestRuntime().RegisterCapability<InfrastructureOperationExecuteRequest,IReadOnlyList<InfrastructureOperationReceipt>>(
                InfrastructureCapabilityNames.OperationExecute, async (r,ct) => {
                    var call = new RequestCapability { RequestId = Guid.NewGuid().ToString(),
                        Capability = InfrastructureCapabilityNames.OperationExecute,Payload = JsonPayload.From(r,Json) };
                    await foreach (var row in handler.HandleAsync(session,call,ct))
                    {
                        if (!row.Succeeded) throw new InvalidOperationException(row.Error);
                        return row.Payload.ToElement().Deserialize<InfrastructureOperationReceipt[]>(Json)!;
                    }
                    throw new InvalidOperationException("Missing response");
                });
            var host = new AgentTestHost(agent,runtime,installationId:installation.ToString(),businessId:org.ToString());
            var response = await host.ExecuteCapabilityAsync("renew",request);
            Assert.True(response.Succeeded,response.Error);
            return Assert.Single(response.Value!.Value.Deserialize<InfrastructureOperationReceipt[]>(Json)!);
        }

        InfrastructureOperationReceipt? first = null;
        if (fault is "clean" or "accepted" or "accepted-text") first = await Deliver(false);
        else if (fault is "crash" or "lookup-down") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Deliver(false));
        else Assert.Contains(installation.ToString(),(await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(false))).Message);
        await using var observer = new CSweetDbContext(options);
        var record = await observer.PluginOperationalStates.AsNoTracking().SingleAsync();
        if (fault == "revoked")
        {
            (await observer.ActionProposals.SingleAsync()).Status = ProposalStatus.Cancelled;
            await observer.SaveChangesAsync();
        }
        var uncertain = transport != null ? fault is not ("accepted" or "accepted-text") :
            fault is "missing" or "foreign" or "changed" or "revoked" or "lookup-down";
        if (fault == "late-proof")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(true));
            await ReviewAsync(change.EnvironmentId,true);
        }
        if (fault == "crash") await ReviewAsync(change.EnvironmentId,true);
        foreach (var alternate in new[] { true,false })
        {
            if (uncertain)
            {
                var hold = await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(alternate));
                if (fault != "revoked") Assert.Contains(installation.ToString(),hold.Message);
            }
            else
            {
                var confirmed = await Deliver(alternate);
                first ??= confirmed;
                Assert.Equal(record.Id,confirmed.Id);
                Assert.Equal(JsonSerializer.Serialize(first),JsonSerializer.Serialize(confirmed));
                Assert.Equal("Succeeded",confirmed.Status);
                if (transport!=null)
                {
                    Assert.Equal("confirmed",confirmed.SanitizedResult.GetProperty("status").GetString());
                    continue;
                }
                var proof = confirmed.SanitizedResult.Deserialize<ProviderCommit>(Json)!;
                Assert.Equal(provider.Committed!.Operation,proof.Operation);
                Assert.Equal(provider.Committed.ReceiptId,proof.ReceiptId);
            }
        }
        var saved = (await observer.PluginOperationalStates.AsNoTracking().SingleAsync(x => x.Id == record.Id)).PayloadJson;
        Assert.Equal(uncertain ? "ReconciliationRequired" : "Succeeded",JsonSerializer.Deserialize<InfrastructureOperationReceipt>(saved,Json)!.Status);
        if (transport == null)
        {
            Assert.Equal(1,provider.Writes);
            Assert.Equal(fault is "clean" or "revoked" ? 0 : uncertain || fault == "late-proof" ? 2 : 1,provider.Reads);
        }
        if (uncertain)
        {
            var pending = JsonSerializer.Deserialize<InfrastructureOperationReceipt>(saved,Json)!;
            Assert.Equal(installation,pending.SanitizedResult.GetProperty("responsibleInstallationId").GetGuid());
            Assert.Equal(2, (await observer.PluginOperationalStates.AsNoTracking().SingleAsync()).Revision);
        }
        else
        {
            var altered = change with { Summary = "Changed after confirmation" };
            var alteredHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(altered,Json)));
            var proposal = await observer.ActionProposals.SingleAsync();
            proposal.PayloadJson = JsonSerializer.Serialize(envelope with { Change = altered, PayloadHash = alteredHash },Json);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new InfrastructureChangeExecutionService(observer,Gateway(observer),audit).ExecuteAsync(proposal));
        }
        if (transport == null) Assert.Equal(new DateOnly(2027,3,1),provider.Until);
        Assert.Single(await observer.BudgetReservations.ToListAsync());
        await ReviewAsync(Guid.NewGuid(),false);
        await ReviewAsync(change.EnvironmentId,uncertain);
        Assert.Equal(1,transport?.Requests ?? provider.Writes);
        return JsonSerializer.Deserialize<InfrastructureOperationReceipt>(saved,Json)!;

        async Task ReviewAsync(Guid environmentId, bool pending)
        {
            await using var current = new CSweetDbContext(options);
            var revisit = await current.PluginOperationalStates.AnyAsync(x => x.Id == environmentId);
            if (!revisit) current.PluginOperationalStates.Add(new() {
                Id = environmentId, OrganizationId = org, AgentInstallationId = installation,
                Kind = "infrastructure-environment", ExternalKey = environmentId.ToString("N"),
                PayloadJson = JsonSerializer.Serialize(new { provider = "sandbox", accountReference = "synthetic",
                    environment = "test", observedStateRevisionId = Guid.NewGuid() },Json),
                Revision = 1, CreatedAt = now, UpdatedAt = now });
            await current.SaveChangesAsync();
            var agent = new Operator("operations.reviewer");
            var capability = InfrastructureCapabilityNames.Reconcile;
            var session = new AgentSession("sandbox",agent.AgentId,installation.ToString(),org.ToString(),"run","tick",
                new(new HashSet<string>(),new HashSet<string>(),new HashSet<string> { capability },1));
            var gateway = Gateway(current);
            var handler = new InfrastructurePlatformCapabilityHandler(current,gateway,
                new InfrastructureChangeExecutionService(current,gateway,audit),audit);
            var runtime = new AgentTestRuntime().RegisterCapability<InfrastructureReconcileRequest,InfrastructureReconciliationReport>(
                capability, async (r,ct) => {
                    var call = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = capability,
                        Payload = JsonPayload.From(r,Json) };
                    await foreach (var row in handler.HandleAsync(session,call,ct))
                    {
                        Assert.True(row.Succeeded,row.Error);
                        return row.Payload.ToElement().Deserialize<InfrastructureReconciliationReport>(Json)!;
                    }
                    throw new InvalidOperationException("Missing report");
                });
            var host = new AgentTestHost(agent,runtime,installationId:installation.ToString(),businessId:org.ToString());
            var response = await host.ExecuteCapabilityAsync("review",new InfrastructureReconcileRequest(environmentId,Force:revisit));
            Assert.True(response.Succeeded,response.Error);
            var report = response.Value!.Value.Deserialize<InfrastructureReconciliationReport>(Json)!;
            Assert.Equal(pending ? "AttentionRequired" : "Reconciled",report.Status);
            if (pending) Assert.Contains(record.ExternalKey,Assert.Single(report.RequiredActions));
            else Assert.Empty(report.RequiredActions);
            await using var check = new CSweetDbContext(options);
            var stored = await check.PluginOperationalStates.SingleAsync(x=>x.Id == report.Id);
            Assert.Equal(installation,stored.AgentInstallationId);
            Assert.Equal(JsonSerializer.Serialize(report,Json),stored.PayloadJson);
            if (revisit)
            {
                var prior = await check.PluginOperationalStates.AsNoTracking().SingleAsync(x =>
                    x.Id != report.Id && x.Kind == "infrastructure-reconciliation" &&
                    x.ExternalKey.StartsWith(environmentId.ToString("N") + ":"));
                Assert.Equal("AttentionRequired",JsonSerializer.Deserialize<InfrastructureReconciliationReport>(prior.PayloadJson,Json)!.Status);
            }
        }
    }
}
