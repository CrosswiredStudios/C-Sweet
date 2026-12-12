using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using CSweet.AI.Providers;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CSweet.UnitTests;

public sealed partial class InferenceBudgetTests
{
    internal const string Model = "budget-test";
    internal const string Tariff = """{"text":{"input":{"price":1},"output":{"price":2}}}""";
    internal static LlmProviderProfile Provider() => new() { Id = Guid.NewGuid(), Name = "Budget test", IsEnabled = true,
        BaseUrl = "https://api.deepseek.com/v1/", ProviderType = LlmProviderType.DeepSeek, ApiKeySecretName = "budget-test",
        DefaultChatModel = Model };
    internal static ModelPriceVersion Price() => new() { Id = Guid.NewGuid(), Provider = "deepseek", Model = Model,
        ObservedAt = DateTimeOffset.UtcNow.AddMinutes(-5), TariffJson = Tariff };
    internal static AgentRunLog Log(Guid org, Guid? project, Guid provider) => new() { Id = Guid.NewGuid(),
        OrganizationId = org, WorkstreamId = project, Model = Model, ProviderProfileId = provider, MeasurementKind = "ProviderAttempt",
        AttributionKind = project.HasValue ? "Execution" : "BusinessOverhead", StartedAt = DateTimeOffset.UtcNow, Status = "Running" };

    internal sealed class Wire : HttpMessageHandler
    {
        private int calls;
        public int Calls => calls;
        public System.Collections.Concurrent.ConcurrentQueue<Uri> Requests { get; } = new();
        public IEnumerable<string> Hosts => Requests.Select(uri => uri.Host);
        public Action<HttpRequestMessage>? Observe { get; init; }
        public bool RetryFirst { get; init; }
        public HttpStatusCode? Rejection { get; init; }
        public string? RejectionHost { get; init; }
        public string RejectionCode { get; init; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Observe?.Invoke(request);
            Requests.Enqueue(request.RequestUri!);
            var n = Interlocked.Increment(ref calls);
            if (Rejection.HasValue && (RejectionHost == null || RejectionHost == request.RequestUri!.Host))
                return Task.FromResult(new HttpResponseMessage(Rejection.Value) { Content = new StringContent(
                    System.Text.Json.JsonSerializer.Serialize(new { error = new { code = RejectionCode } }), Encoding.UTF8, "application/json") });
            if (n == 1 && RetryFirst)
            {
                var retry = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") };
                retry.Headers.TryAddWithoutValidation("Retry-After","0"); return Task.FromResult(retry);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"id":"test","object":"chat.completion","created":1,"model":"budget-test","choices":[{"index":0,"message":{"role":"assistant","content":"Ready"},"finish_reason":"stop"}],"usage":{"prompt_tokens":100,"completion_tokens":20,"total_tokens":120}}""",
                Encoding.UTF8, "application/json") });
        }
    }

    internal static async Task<string> SendAsync(CSweetDbContext db, AgentRunLog log, LlmProviderProfile profile,
        Guid verifiedTariff, Wire wire, decimal maximum = 1m)
    {
        var prefix = $"CSweet:InferenceBudgets:ProviderLimits:{profile.Id:D}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [$"{prefix}:Endpoint"] = profile.BaseUrl, [$"{prefix}:SecretName"] = profile.ApiKeySecretName,
            [$"{prefix}:Models:0:Model"] = Model, [$"{prefix}:Models:0:ValidUntil"] = DateTimeOffset.UtcNow.AddDays(1).ToString("O"),
            [$"{prefix}:Models:0:MaximumUsd"] = maximum.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [$"{prefix}:Models:0:VerifiedTariff"] = verifiedTariff.ToString("D") }).Build();
        var secrets = new InMemoryLlmProviderSecretStore();
        await secrets.StoreAsync(profile.ApiKeySecretName!, "test");
        using var http = new HttpClient(wire, disposeHandler: false);
        var factory = new OpenAiCompatibleLlmProviderFactory(db, secrets, NullLogger<OpenAiCompatibleLlmProviderFactory>.Instance, config)
            { TransportOverride = new HttpClientPipelineTransport(http) };
        using var client = await factory.CreateChatClientAsync(profile.Id, Model);
        using var receipt = InferenceReceiptScope.Enter(log.Id);
        var response = await client.GetResponseAsync("Generate the test response.");
        log.ProviderStartedAt = log.StartedAt;
        log.CompletedAt = DateTimeOffset.UtcNow; log.Status = "Completed";
        log.ReportedInputTokens = response.Usage?.InputTokenCount;
        log.ReportedOutputTokens = response.Usage?.OutputTokenCount;
        await db.SaveChangesAsync();
        return response.Text;
    }

    [Theory]
    [InlineData("business")]
    [InlineData("project")]
    [InlineData("unknown")]
    [InlineData("another-business")]
    [InlineData("retry")]
    [InlineData("rate-changed")]
    [InlineData("settled")]
    public async Task TransportEnforcesEachScopeAndKeepsAttemptEvidence(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var provider = Provider(); var price = Price(); var business = new Organization { Id = Guid.NewGuid(), InferenceBudgetRevision = 1 };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = business.Id, InferenceBudgetRevision = 1 };
        db.AddRange(provider, price, business, project);
        if (scenario != "business") business.InferenceBudgetUsd = 1;
        if (scenario != "project") project.InferenceBudgetUsd = 1;
        if (scenario == "unknown") price.TariffJson = null;
        if (scenario == "another-business") project.OrganizationId = Guid.NewGuid();
        if (scenario == "rate-changed") db.Add(new ModelPriceVersion { Id = Guid.NewGuid(), Provider = price.Provider, Model = Model,
            ObservedAt = DateTimeOffset.UtcNow.AddSeconds(-1), TariffJson = Tariff.Replace("2", "4") });
        var log = Log(business.Id, project.Id, provider.Id); db.Add(log); await db.SaveChangesAsync();
        using var wire = new Wire { RetryFirst = scenario == "retry" };
        if (scenario is "rate-changed" or "settled")
        {
            Assert.Equal("Ready", await SendAsync(db, log, provider, price.Id, wire));
            var spend = await db.InferenceSpends.SingleAsync();
            Assert.Equal(1, wire.Calls);
            Assert.Equal(scenario == "settled" ? .00014m : (decimal?)null, spend.SettledUsd);
        }
        else
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SendAsync(db, log, provider, price.Id, wire));
            Assert.Equal(scenario == "retry" ? 1 : 0, wire.Calls);
            Assert.Equal(wire.Calls, await db.InferenceSpends.CountAsync());
        }
    }

    [Fact]
    public async Task ExactReceiptWakesOnlyAffordableWaitsAndReplayCreatesNoSecondWake()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid(), InferenceBudgetUsd = 2 };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, InferenceBudgetUsd = 2 };
        var unfunded = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id, InferenceBudgetRevision = 1 };
        var profile = Provider(); var price = Price(); var now = DateTimeOffset.UtcNow;
        var receipt = Log(org.Id, project.Id, profile.Id);
        var spend = new InferenceSpend { Id = Guid.NewGuid(), OrganizationId = org.Id, ProjectId = project.Id, RunLogId = receipt.Id,
            PriceVersionId = price.Id, Attempt = 1, MaximumUsd = 2, ReservedAt = now, ContractMatchesTariff = true };
        AgentWorkItem Waiting(Guid jobProject) => new() { Id = Guid.NewGuid(), OrganizationId = org.Id.ToString(), AgentInstallationId = Guid.NewGuid(),
            Status = AgentWorkStatus.WaitingForBudget, BudgetWaitMaximumUsd = 1, BudgetWaitProjectId = jobProject,
            BudgetWaitStartedAt = now.AddHours(-2), DeadlineAt = now.AddHours(-1), BudgetInterruptionCount = 1 };
        var ready = Waiting(project.Id); var blocked = Waiting(unfunded.Id);
        db.AddRange(org, project, unfunded, profile, price, receipt, spend, ready, blocked); await db.SaveChangesAsync();
        receipt.ProviderStartedAt = now; receipt.ReportedInputTokens = 100; receipt.ReportedOutputTokens = 20;
        receipt.Status = "Completed"; receipt.CompletedAt = now; await db.SaveChangesAsync();
        Assert.Equal(.00014m, spend.SettledUsd); Assert.Equal(AgentWorkStatus.Pending, ready.Status);
        Assert.True(ready.DeadlineAt > now); Assert.Equal(AgentWorkStatus.WaitingForBudget, blocked.Status);
        receipt.DurationMs = 1; await db.SaveChangesAsync();
        Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.EventType == "finance.inference-budget.changed").ToListAsync());
    }

    [Fact]
    public async Task DeliveryStageGetsItsProjectFromTheAssignedInboxWork()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid(); var installation = Guid.NewGuid(); var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org };
        var plan = new CSweet.Domain.WorkManagement.WorkDeliveryPlan { Id = Guid.NewGuid(), WorkstreamId = project.Id, OrganizationId = org };
        var execution = new CSweet.Domain.WorkManagement.WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = plan.Id };
        var stage = new CSweet.Domain.WorkManagement.WorkStageExecution { Id = Guid.NewGuid(), DeliveryExecutionId = execution.Id, AgentInstallationId = installation };
        var work = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = installation,
            SourceType = "WorkDeliveryStage", SourceId = stage.Id.ToString() };
        db.AddRange(project, plan, execution, stage, work, new CSweet.Domain.WorkManagement.WorkExecutionAttempt {
            Id = Guid.NewGuid(), StageExecutionId = stage.Id, AgentWorkItemId = work.Id });
        await db.SaveChangesAsync();
        var receipt = Log(org, null, Guid.NewGuid()); receipt.AgentInstallationId = installation;
        await CSweet.Infrastructure.Analytics.InferenceAttribution.CaptureAsync(db, receipt, work.Id);
        Assert.Equal(project.Id, receipt.WorkstreamId); Assert.Equal("DeliveryStage", receipt.AttributionKind);
        var other = Log(org, null, Guid.NewGuid()); other.AgentInstallationId = Guid.NewGuid();
        await CSweet.Infrastructure.Analytics.InferenceAttribution.CaptureAsync(db, other, work.Id);
        Assert.Null(other.WorkstreamId);
    }

    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, "billing", true)]
    [InlineData(HttpStatusCode.Forbidden, "insufficient_quota", true)]
    [InlineData(HttpStatusCode.Forbidden, "invalid_api_key", false)]
    public async Task ProviderRejectionsOnlyAlertFinanceForReportedFundingIssues(HttpStatusCode status, string code, bool alert)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var provider = Provider();
        var price = Price();
        var business = new Organization { Id = Guid.NewGuid(), InferenceBudgetUsd = 5 };
        var usage = Log(business.Id, null, provider.Id);
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = business.Id,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = Guid.NewGuid() };
        db.AddRange(provider, price, business, cfo, usage, new LeadershipAssignment { Id = Guid.NewGuid(),
            OrganizationId = business.Id, OrganizationUserId = cfo.Id, PositionKey = LeadershipPositionKeys.ChiefFinancialOfficer,
            StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var wire = new Wire { Rejection = status, RejectionCode = code };
        await Assert.ThrowsAnyAsync<Exception>(() => SendAsync(db, usage, provider, price.Id, wire));
        Assert.Equal(1, wire.Calls);
        Assert.Equal(alert ? 1 : 0, await db.UserNotifications.CountAsync(x => x.RecipientOrganizationUserId == cfo.Id));
        Assert.Equal(alert ? 1 : 0, await db.AgentPlatformEventOutbox.CountAsync(x => x.EventType == InferenceBudgetService.AttentionEvent));
    }

    [Fact]
    public async Task FundingRequestReplaysToOneCfoWakeAndPrivateUsageBriefing()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = new Organization { Id = Guid.NewGuid() };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, EmployeeType = EmployeeType.Agent,
            AgentInstallationId = Guid.NewGuid() };
        var staff = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, DisplayName = "Manager" };
        var usage = Log(org.Id, null, Guid.NewGuid());
        usage.ProviderStartedAt = usage.StartedAt;
        usage.ReportedInputTokens = 42;
        var foreignUsage = Log(Guid.NewGuid(), null, Guid.NewGuid());
        foreignUsage.ProviderStartedAt = foreignUsage.StartedAt;
        foreignUsage.ReportedInputTokens = 999;
        db.AddRange(org, ceo, cfo, staff, usage, foreignUsage, new LeadershipAssignment { Id = Guid.NewGuid(),
            OrganizationId = org.Id, OrganizationUserId = ceo.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer,
            StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        await finance.AppointCfoAsync(org.Id, ceo.Id, cfo.Id, default);
        var id = Guid.NewGuid();
        await finance.RequestFundingAsync(org.Id, staff.Id, id, "Fund the next test", default);
        await finance.RequestFundingAsync(org.Id, staff.Id, id, "Fund the next test", default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.BriefingAsync(org.Id, staff.Id, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.RequestFundingAsync(Guid.NewGuid(), staff.Id, id, "Fund work", default));
        var wake = Assert.Single(await db.AgentPlatformEventOutbox.Where(x => x.EventType == InferenceBudgetService.AttentionEvent).ToListAsync());
        Assert.Equal(cfo.AgentInstallationId, wake.TargetInstallationId);
        var alertId = System.Text.Json.JsonDocument.Parse(wake.DataJson).RootElement.GetProperty("alertId").GetGuid();
        var briefing = await finance.BriefingAsync(org.Id, cfo.Id, alertId, default);
        Assert.Equal(ceo.Id, Assert.Single(briefing.ExecutiveIds));
        Assert.Equal(42, briefing.Tokens.ReportedInput);
        Assert.Equal(1, briefing.Tokens.IncompleteCalls);
        Assert.Contains("Fund the next test", Assert.Single(briefing.Alerts).Body);
        Assert.Empty(briefing.Budget.Proposals);
        Assert.Equal(0, briefing.Budget.Scopes[0].CeilingUsd);
    }

    [Fact]
    public async Task ReviewedTermsRequireDistinctCurrentOfficersAndOneRevision()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var business = new Organization { Id = Guid.NewGuid() };
        var ceo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = business.Id };
        var cfo = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = business.Id, ApplicationUserId = Guid.NewGuid() };
        db.AddRange(business, ceo, cfo, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = business.Id,
            OrganizationUserId = ceo.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var finance = new InferenceBudgetService(db);
        await finance.AppointCfoAsync(business.Id, ceo.Id, cfo.Id, default);
        var request = new InferenceBudgetChange(Guid.NewGuid(), null, 2m, 0, "Brief the customer");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.ProposeAsync(business.Id, ceo.Id, request, default));
        var p = await finance.ProposeAsync(business.Id, cfo.Id, request, default);
        Assert.Equal(p, await finance.ProposeAsync(business.Id, cfo.Id, request, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.ProposeAsync(business.Id, cfo.Id, request with { CeilingUsd = 3 }, default));
        var stale = await finance.ProposeAsync(business.Id, cfo.Id, request with { RequestId = Guid.NewGuid(), CeilingUsd = 5 }, default);
        var rejected = await finance.ProposeAsync(business.Id, cfo.Id, request with { RequestId = Guid.NewGuid(), CeilingUsd = 4 }, default);
        await finance.DecideAsync(business.Id, ceo.Id, rejected.Id, false, default);
        Assert.Equal(0, (await finance.ReadAsync(business.Id, ceo.Id, default)).Scopes[0].CeilingUsd);
        await finance.DecideAsync(business.Id, ceo.Id, p.Id, true, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.DecideAsync(business.Id, ceo.Id, stale.Id, true, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.DecideAsync(Guid.NewGuid(), ceo.Id, p.Id, true, default));
        Assert.Equal(2, (await finance.ReadAsync(business.Id, ceo.Id, default)).Scopes[0].CeilingUsd);
        var approved = await db.InferenceBudgetProposals.AsNoTracking().SingleAsync(x => x.Id == p.Id);
        Assert.Equal(cfo.Id, approved.ProposedBy); Assert.Equal(ceo.Id, approved.DecidedBy);
        Assert.Equal(ProposalStatus.Approved, approved.Status);
    }

    [InferenceBudgetPostgresFact]
    public async Task ConcurrentConnectionsCannotOverspendEitherCeiling()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_BUDGET_TEST_POSTGRES"));
        Assert.True(settings.Host is "127.0.0.1" or "localhost");
        settings.Database = "csweet_budget_test_" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(settings.ConnectionString).Options;
        await using var db = new CSweetDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            var business = new Organization { Id = Guid.NewGuid(), Name = "Concurrency", InferenceBudgetUsd = 5 };
            var a = new Workstream { Id = Guid.NewGuid(), Name = "A", OrganizationId = business.Id, InferenceBudgetUsd = 2 };
            var b = new Workstream { Id = Guid.NewGuid(), Name = "B", OrganizationId = business.Id, InferenceBudgetUsd = 4 };
            var profile = Provider(); var rate = Price();
            db.AddRange(business, a, b, profile, rate);
            var logs = Enumerable.Range(0, 16).Select(i => Log(business.Id, i % 2 == 0 ? a.Id : b.Id, profile.Id)).ToList();
            db.AddRange(logs); await db.SaveChangesAsync();
            using var wire = new Wire();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = logs.Select(async log =>
            {
                await using var worker = new CSweetDbContext(options);
                var receipt = await worker.AgentRunLogs.SingleAsync(x => x.Id == log.Id);
                await start.Task;
                try { await SendAsync(worker, receipt, profile, Guid.Empty, wire); return true; }
                catch (InferenceBudgetException) { return false; }
            }).ToArray();
            start.SetResult();
            var results = await Task.WhenAll(calls);
            Assert.Equal(5, results.Count(x => x)); Assert.Equal(5, wire.Calls);
            var spends = await db.InferenceSpends.ToListAsync();
            Assert.Equal(5m, spends.Sum(x => x.MaximumUsd));
            Assert.InRange(spends.Where(x => x.ProjectId == a.Id).Sum(x => x.MaximumUsd), 1m, 2m);
            Assert.InRange(spends.Where(x => x.ProjectId == b.Id).Sum(x => x.MaximumUsd), 3m, 4m);
            Assert.All(spends, x => Assert.Null(x.SettledUsd));
            var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = business.Id, DisplayName = "Owner" };
            db.AddRange(owner, new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = business.Id,
                OrganizationUserId = owner.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = DateTimeOffset.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
            var finance = new InferenceBudgetService(db);
            await finance.SetFinanceScopeAsync(business.Id, owner.Id, new("Provider", profile.Id, 8, 0), default);
            var overview = await finance.BusinessFinanceAsync(business.Id, owner.Id, default);
            Assert.Equal(5m, Assert.Single(overview.Spending).Reserved);
            Assert.Equal(0m, overview.InferenceAvailable);
            Assert.Equal(8m, Assert.Single(overview.Scopes, s => s.Id == profile.Id).LimitUsd);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class InferenceBudgetPostgresFactAttribute : FactAttribute
    {
        public InferenceBudgetPostgresFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_BUDGET_TEST_POSTGRES")))
                Skip = "Set CSWEET_BUDGET_TEST_POSTGRES to a disposable loopback PostgreSQL server.";
        }
    }
}
