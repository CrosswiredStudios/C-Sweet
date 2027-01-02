using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Application.Infrastructure;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Infrastructure;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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

    public static async Task<InfrastructureOperationReceipt> ExerciseRenewalAsync(string fault)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseSqlite(connection)
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer,PluginAccountUpgradeTests.SqliteModelCustomizer>()
            .AddInterceptors(new SqliteRealtimeSequence()).Options;
        return await ExerciseRenewalAsync(fault,options);
    }

    private static async Task<InfrastructureOperationReceipt> ExerciseRenewalAsync(string fault,
        DbContextOptions<CSweetDbContext> options)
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
        var request = new InfrastructureOperationExecuteRequest(id,digest);
        async Task<InfrastructureOperationReceipt> Deliver(bool replacement)
        {
            await using var db = new CSweetDbContext(options);
            var handler = new InfrastructurePlatformCapabilityHandler(db,provider,
                new InfrastructureChangeExecutionService(db,provider,audit),audit);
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
        if (fault == "clean") first = await Deliver(false);
        else if (fault is "crash" or "lookup-down") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Deliver(false));
        else Assert.Contains(installation.ToString(),(await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(false))).Message);
        await using var observer = new CSweetDbContext(options);
        var record = await observer.PluginOperationalStates.AsNoTracking().SingleAsync();
        if (fault == "revoked")
        {
            (await observer.ActionProposals.SingleAsync()).Status = ProposalStatus.Cancelled;
            await observer.SaveChangesAsync();
        }
        var uncertain = fault is "missing" or "foreign" or "changed" or "revoked" or "lookup-down";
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
                var proof = confirmed.SanitizedResult.Deserialize<ProviderCommit>(Json)!;
                Assert.Equal(provider.Committed!.Operation,proof.Operation);
                Assert.Equal(provider.Committed.ReceiptId,proof.ReceiptId);
            }
        }
        var saved = (await observer.PluginOperationalStates.AsNoTracking().SingleAsync(x => x.Id == record.Id)).PayloadJson;
        Assert.Equal(uncertain ? "ReconciliationRequired" : "Succeeded",JsonSerializer.Deserialize<InfrastructureOperationReceipt>(saved,Json)!.Status);
        Assert.Equal(1,provider.Writes);
        Assert.Equal(fault is "clean" or "revoked" ? 0 : uncertain || fault == "late-proof" ? 2 : 1,provider.Reads);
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
                new InfrastructureChangeExecutionService(observer,provider,audit).ExecuteAsync(proposal));
            Assert.Equal(1,provider.Writes);
        }
        Assert.Equal(new DateOnly(2027,3,1),provider.Until);
        Assert.Single(await observer.BudgetReservations.ToListAsync());
        await ReviewAsync(Guid.NewGuid(),false);
        await ReviewAsync(change.EnvironmentId,uncertain);
        Assert.Equal(1,provider.Writes);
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
            var handler = new InfrastructurePlatformCapabilityHandler(current,provider,
                new InfrastructureChangeExecutionService(current,provider,audit),audit);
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
