using System.ClientModel.Primitives;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Contracts.Llm;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmCapabilityHandlerTests
{
    private sealed class FinanceWorker(Guid provider, bool explicitEffort = false) : CSweetAgentBase
    {
        public override string AgentId => "test.finance-worker";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken ct)
        {
            using var client = context.CreateChatClient(new(provider, InferenceBudgetTests.Model));
            await client.GetResponseAsync("Review work", explicitEffort
                ? new ChatOptions { Reasoning = new() { Effort = ReasoningEffort.High } } : null, cancellationToken: ct);
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("Local", false)]
    [InlineData("Local", true)]
    [InlineData("Cfo", false)]
    [InlineData("Cfo", true)]
    public async Task BudgetExhaustionRoutesAgentLocallyAndRestoresPaidProvider(string mode, bool notify)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var org = new Organization { Id = Guid.NewGuid(), Name = "Business", InferenceBudgetUsd = 100 };
        var paid = InferenceBudgetTests.Provider();
        var local = new LlmProviderProfile { Id = Guid.NewGuid(), BaseUrl = "http://office.invalid/v1/", Name = "Office", IsEnabled = true,
            ProviderType = LlmProviderType.Ollama, DefaultChatModel = "office-local" };
        local.ReasoningSettingsJson = JsonSerializer.Serialize(new ProviderReasoningSettings("medium",
            [new("office-local", null, new("reasoning_effort", ["medium", "high"]))]));
        var session = new AgentSession(Guid.NewGuid().ToString("N"), "test.finance-worker", Guid.NewGuid().ToString("D"),
            org.Id.ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string>([PlatformCapabilities.LlmChatStream]), 1));
        var staff = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeType = EmployeeType.Agent,
            AgentInstallationId = Guid.Parse(session.InstallationId), DisplayName = "Worker" };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "CEO" };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeType = EmployeeType.Agent, DisplayName = "CFO" };
        var price = InferenceBudgetTests.Price();
        var previous = InferenceBudgetTests.Log(org.Id, null, paid.Id);
        db.AddRange(org, paid, local, price, staff, ceo, cfo, previous, new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id,
            RunLogId = previous.Id, PriceVersionId = price.Id, MaximumUsd = 100, SettledUsd = 100, ReservedAt = DateTimeOffset.UtcNow });
        foreach (var (person, role) in new[] { (ceo, LeadershipPositionKeys.ChiefExecutiveOfficer), (cfo, LeadershipPositionKeys.ChiefFinancialOfficer) })
            db.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org.Id, OrganizationUserId = person.Id,
                PositionKey = role, StartsAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await SeedDispatchAuthorityAsync(db, session);
        var prefix = $"CSweet:InferenceBudgets:ProviderLimits:{paid.Id:D}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = local.BaseUrl, [$"{prefix}:Endpoint"] = paid.BaseUrl, [$"{prefix}:SecretName"] = paid.ApiKeySecretName,
            [$"{prefix}:Models:0:Model"] = paid.DefaultChatModel, [$"{prefix}:Models:0:MaximumUsd"] = "1",
            [$"{prefix}:Models:0:ValidUntil"] = DateTimeOffset.UtcNow.AddDays(1).ToString("O") }).Build();
        var finance = new InferenceBudgetService(db, config);
        await finance.SaveFallbackAsync(org.Id, ceo.Id, new(mode == "Local" ? staff.Id : null, mode, mode == "Local" ? local.Id : null, notify, 0), default);
        var efforts = new List<string>();
        using var wire = new InferenceBudgetTests.Wire
        {
            Observe = request =>
            {
                if (request.RequestUri!.Host != "office.invalid") return;
                using var body = JsonDocument.Parse(request.Content!.ReadAsStream());
                efforts.Add(body.RootElement.GetProperty("reasoning_effort").GetString()!);
            }
        };
        using var http = new HttpClient(wire);
        var keys = new InMemoryLlmProviderSecretStore();
        await keys.StoreAsync(paid.ApiKeySecretName!, "test");

        async Task Deliver()
        {
            await using var fresh = new CSweetDbContext(options);
            var factory = new OpenAiCompatibleLlmProviderFactory(fresh, keys, NullLogger<OpenAiCompatibleLlmProviderFactory>.Instance, config)
                { TransportOverride = new HttpClientPipelineTransport(http) };
            var broker = new PlatformLlmCapabilityHandler(fresh, factory, new AgentEmployeeIdentityResolver(fresh),
                new AgentInstallationConfigurationService(fresh, new TestAuditEventWriter()), [], new TestMediaAssetService(),
                NullLogger<PlatformLlmCapabilityHandler>.Instance, configuration: config);
            var platform = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream,
                async (payload, ct) =>
                {
                    var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = PlatformCapabilities.LlmChatStream,
                        Payload = JsonPayload.From(payload) };
                    var reply = "";
                    await foreach (var result in broker.StreamAsync(session, request, ct))
                    {
                        Assert.True(result.Succeeded, result.Error);
                        if (result.Payload.ToElement().TryGetProperty("text", out var part)) reply += part.GetString();
                    }
                    Assert.Equal("Ready", reply);
                    return JsonSerializer.SerializeToElement(new { text = reply, role = "assistant" });
                });
            var host = new AgentTestHost(new FinanceWorker(paid.Id, explicitEffort: notify), platform, businessId: session.BusinessId, installationId: session.InstallationId);
            Assert.True((await host.DeliverEventAsync("work.ready", JsonSerializer.SerializeToElement(new { }), Guid.NewGuid())).Succeeded);
        }

        await Deliver();
        await Deliver();
        Assert.Equal(new[] { "office.invalid", "office.invalid" }, wire.Hosts.ToArray());
        Assert.Equal(notify ? 1 : 0, await db.UserNotifications.CountAsync(n => n.DeduplicationKey != null && n.DeduplicationKey.StartsWith("local-switch:")));
        Assert.Equal(notify ? 1 : 0, await db.InferenceBudgetProposals.CountAsync());
        var locals = await db.AgentRunLogs.AsNoTracking().Where(x => x.FallbackPreferenceId != null).ToListAsync();
        Assert.Equal(2, locals.Count);
        Assert.Equal(2, efforts.Count);
        Assert.All(efforts, value => Assert.Equal(notify ? "high" : "medium", value));
        foreach (var receipt in locals)
        {
            Assert.Equal(local.Id, receipt.ProviderProfileId);
            using var settings = JsonDocument.Parse(receipt.InferenceSettingsJson!);
            Assert.Equal(notify ? "SDK" : "Provider", settings.RootElement.GetProperty("ReasoningSource").GetString());
            Assert.Equal(0m, receipt.EstimatedCostLowUsd);
            Assert.Equal(0m, receipt.EstimatedCostHighUsd);
            Assert.Equal(100, receipt.ReportedInputTokens);
            Assert.Equal(20, receipt.ReportedOutputTokens);
            var denied = await db.AgentRunLogs.SingleAsync(x => x.Id == receipt.FallbackFromReceiptId);
            Assert.Null(denied.ProviderStartedAt);
            Assert.Equal(paid.Id, denied.ProviderProfileId);
        }
        var proposalId = notify ? (await db.InferenceBudgetProposals.SingleAsync(p => p.ProposedBy == cfo.Id && p.ProposedUsd == 101)).Id
            : (await finance.ProposeAsync(org.Id, cfo.Id, new(Guid.NewGuid(), null, 102, 0, "Restart paid work"), default)).Id;
        await finance.DecideAsync(org.Id, ceo.Id, proposalId, true, default);
        await Deliver();
        Assert.Equal("api.deepseek.com", wire.Hosts.Last());
        Assert.Equal(2, await db.InferenceSpends.CountAsync());
    }
}
