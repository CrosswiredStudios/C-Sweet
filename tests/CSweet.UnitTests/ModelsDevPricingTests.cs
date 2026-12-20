using System.Text.Json;
using CSweet.Contracts.Analytics;
using CSweet.Contracts.Llm;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Analytics;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using CSweet.UI.Components;

namespace CSweet.UnitTests;

public sealed class ModelsDevPricingTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
    private const string Base = "https://api.deepseek.com/v1";
    private static CSweetDbContext Database() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static JsonElement Shard(string models) => JsonSerializer.Deserialize<JsonElement>(
        """{"id":"deepseek","models":{MODELS}}""".Replace("MODELS", models));
    private static string Model(int output) => """ "flash":{"cost":{"text":{"input":{"price":2,"cache":{"read":0.5}},"output":{"price":RATE}}}} """
        .Replace("RATE", output.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static AgentRunLog Call(Guid org, Guid profile, DateTimeOffset at, string? model = "flash") =>
        new() { Id = Guid.NewGuid(), OrganizationId = org, ProviderProfileId = profile, Model = model,
            StartedAt = at, ProviderStartedAt = at, MeasurementKind = "ProviderAttempt", Status = "Completed",
            CompletedAt = at.AddSeconds(3), ReportedInputTokens = 100_000, TokenCachedInputCount = 10_000,
            ReportedOutputTokens = 20_000, TokenReasoningCount = 1_000 };

    [Fact]
    public async Task RefreshDuringCall_PinsTariffAndUsageAcrossBusinessesEmployeesAndWork()
    {
        await using var db = Database();
        var catalog = new ModelsDevCatalog(db);
        var org = Guid.NewGuid();
        var provider = new LlmProviderProfile { Id = Guid.NewGuid(), BaseUrl = Base };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Launch" };
        var work = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Title = "Review" };
        var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Fin", EmployeeType = EmployeeType.Agent };
        db.AddRange(provider, project, work, employee);
        await db.SaveChangesAsync();
        await catalog.ImportAsync("deepseek", Shard(Model(4)), Start, default);
        var first = Call(org, provider.Id, Start.AddMinutes(5), null);
        first.ReportedInputTokens = first.ReportedOutputTokens = null;
        first.CompletedAt = null;
        first.Status = "Running";
        first.EmployeeId = employee.Id; first.WorkItemId = work.Id; first.WorkstreamId = project.Id;
        db.Add(first);
        await db.SaveChangesAsync();
        await catalog.ImportAsync("deepseek", Shard(Model(8)), Start.AddMinutes(10), default);
        await catalog.ImportAsync("deepseek", Shard(Model(8)), Start.AddMinutes(11), default);
        // The provider returned its model and usage only at completion.
        first.Model = "flash"; first.ReportedInputTokens = 100_000; first.ReportedOutputTokens = 20_000;
        first.CompletedAt = Start.AddMinutes(12); first.Status = "Completed";
        var second = Call(org, provider.Id, Start.AddMinutes(13));
        second.EmployeeId = employee.Id; second.WorkItemId = work.Id; second.WorkstreamId = project.Id;
        db.AddRange(second, Call(Guid.NewGuid(), provider.Id, Start.AddMinutes(15)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var saved = await db.AgentRunLogs.FindAsync(first.Id);
        Assert.Equal(.265m, saved!.EstimatedCostLowUsd);
        Assert.Equal(saved.EstimatedCostLowUsd, saved.EstimatedCostHighUsd);
        Assert.Equal(.345m, second.EstimatedCostLowUsd);
        Assert.NotEqual(saved.ModelPriceVersionId, second.ModelPriceVersionId);
        Assert.Equal(Start, (await db.ModelPrices.FindAsync(saved.ModelPriceVersionId))!.ObservedAt);
        Assert.Equal(2, await db.ModelPrices.CountAsync());
        saved.ReportedInputTokens = 0; // A duplicate completion has less information.
        await db.SaveChangesAsync();
        Assert.Equal(100_000, saved.ReportedInputTokens);
        Assert.Equal(.265m, saved.EstimatedCostHighUsd);
        var clock = new Clock(Start.AddHours(1));
        var report = await new WorkEfficiencyService(db, clock).GetAsync(org);
        var expected = new InferenceCostSummary(.61m, .61m, 2, 0);
        Assert.Equal(expected, report.BusinessTotal.Cost);
        Assert.Equal(expected, Assert.Single(report.Projects).Total.Cost);
        Assert.Equal(expected, Assert.Single(report.Projects.Single().EmployeeCosts).Cost);
        Assert.Equal(employee.Id, Assert.Single(report.WorkItems.Single().EmployeeCosts).EmployeeId);
        Assert.Equal(expected, Assert.Single(report.WorkItems).Direct.Cost);
        var analysis = await new InferenceAnalyticsService(db, new AgentInstallationConfigurationService(db, new TestAuditEventWriter()), clock)
            .GetAsync(org, InferenceAnalyticsWindow.Last24Hours);
        Assert.Equal(expected, analysis.Totals.Cost);
        Assert.Equal(expected, Assert.Single(analysis.Employees, x => x.EmployeeId == employee.Id && x.RequestCount > 0).Cost);
    }

    [Fact]
    public async Task UnlistedAndWithdrawnRates_RemainUnknownAfterLaterRefresh()
    {
        await using var db = Database();
        var catalog = new ModelsDevCatalog(db);
        var profile = new LlmProviderProfile { Id = Guid.NewGuid(), BaseUrl = Base };
        db.Add(profile);
        var org = Guid.NewGuid();
        await catalog.ImportAsync("deepseek", Shard(""" "other":{} """), Start, default);
        var unpriced = Call(org, profile.Id, Start.AddMinutes(1));
        db.Add(unpriced); await db.SaveChangesAsync();
        await catalog.ImportAsync("deepseek", Shard(Model(4)), Start.AddMinutes(2), default);
        var preview = Assert.Single(await catalog.WithPricesAsync(Base, [new("flash", null)], default));
        Assert.Equal(4m, preview.ListPrice!.OutputUsdPerMillion);
        Assert.Null(Assert.Single(await catalog.WithPricesAsync("https://proxy.example", [new("flash", null)], default)).ListPrice);
        var priced = Call(org, profile.Id, Start.AddMinutes(3)); db.Add(priced); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => catalog.ImportAsync("deepseek", Shard(""), Start.AddMinutes(4), default));
        await catalog.ImportAsync("deepseek", Shard(""" "other":{} """), Start.AddMinutes(5), default);
        await catalog.ImportAsync("deepseek", Shard(Model(99)), Start.AddMinutes(4), default);
        var removed = Call(org, profile.Id, Start.AddMinutes(6)); db.Add(removed);
        unpriced.ReportedInputTokens = 90_000;
        await db.SaveChangesAsync();
        Assert.Null(unpriced.EstimatedCostHighUsd);
        Assert.Null(removed.EstimatedCostHighUsd);
        Assert.Null(Assert.Single(await catalog.WithPricesAsync(Base, [new("flash", null)], default)).ListPrice);
        Assert.Equal(new InferenceCostSummary(.265m, .265m, 1, 2), InferenceMeasurements.Cost(await db.AgentRunLogs.ToListAsync()));
    }

    [Theory]
    [InlineData(2, 0.26, 0.52)]
    [InlineData(18, 0.26, 0.26)]
    public void TimeWindowAndUnknownHoliday_ProduceAuditableRange(int hour, double low, double high)
    {
        const string json = """
            {"text":{"input":{"price":2},"output":{"price":3}},"multipliers":[{"factor":2,
            "when":{"utc_hours":{"gte":"01:00","lt":"04:00"},"not":{"holiday":{"equals":"CN"}}}}]}
            """;
        var call = Call(Guid.NewGuid(), Guid.NewGuid(), Start.AddYears(2).AddHours(hour - Start.Hour));
        var estimate = ModelsDevTariff.Read(json)!.Estimate(call);
        Assert.Equal((decimal)low, estimate.Low); Assert.Equal((decimal)high, estimate.High);
    }

    [Fact]
    public void MissingUsageAndUnsupportedUnitsDifferFromAnExplicitZeroRate()
    {
        Assert.Null(ModelsDevTariff.Read("""{"text":{"input":{"price":2}}}"""));
        Assert.Null(ModelsDevTariff.Read("""{"text":{"input":{"unit":"character","price":1},"output":{"price":1}}}"""));
        var free = ModelsDevTariff.Read("""{"text":{"input":{"price":0},"output":{"price":0}}}""")!;
        var call = Call(Guid.NewGuid(), Guid.NewGuid(), Start);
        Assert.Equal(0m, free.Estimate(call).High);
        call.ReportedOutputTokens = null;
        Assert.Null(free.Estimate(call).High);
    }

    [Fact]
    public void LongContextTierAndMissingCacheMeterUseThePublishedRates()
    {
        var tariff = ModelsDevTariff.Read("""
            {"text":{"input":{"price":1,"cache":{"read":0.2},"overrides":[
            {"when":{"context":{"gt":200000}},"price":3,"cache":{"read":1}}]},"output":{"price":4}}}
            """)!;
        var call = Call(Guid.NewGuid(), Guid.NewGuid(), Start);
        call.ReportedInputTokens = 300_000;
        call.TokenCachedInputCount = null;
        var cost = tariff.Estimate(call);
        Assert.Equal(.38m, cost.Low);
        Assert.Equal(.98m, cost.High);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    [Fact]
    public async Task HistoricalTariffCannotBeOverwritten()
    {
        await using var db = Database();
        await new ModelsDevCatalog(db).ImportAsync("deepseek", Shard(Model(4)), Start, default);
        (await db.ModelPrices.SingleAsync()).TariffJson = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("BoundedText", true, "text request")]
    [InlineData("NeedsMaximum", true, "maximum charge is missing")]
    [InlineData("Owned", false, "$0 provider charge")]
    [InlineData("NeedsMaximum", false, "Check the selected model")]
    public async Task AgentSpendingExplainsTheCurrentAccount(string state, bool hasPrice, string message)
    {
        var model = new ModelDescriptor("flash", null) {
            FundingStatus = state, ListPrice = hasPrice ? new ModelListPrice(2, 4, .5m, true, Start) : null,
            MaximumChargeUsd = state == "BoundedText" ? .79m : null
        };
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<AgentSpendingRow>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Model"] = model, ["Saved"] = true }))).ToHtmlString());
        Assert.Contains(message, html);
        if (state == "BoundedText") Assert.Contains("$0.79", html);
        if (state == "NeedsMaximum")
        {
            Assert.Contains("flash", html);
            Assert.Contains("When a spending limit applies", html);
            Assert.DoesNotContain(hasPrice ? "No listed price" : "has a listed price", html);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProviderPreviewRendersListedAndUnknownPrices(bool listed)
    {
        var model = new ModelDescriptor("flash", null)
        {
            ListPrice = listed ? new ModelListPrice(2, 4, .5m, true, Start) : null,
            PriceStatus = listed ? "Listed" : "NoListedRate"
        };
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<ModelPriceCaption>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Model"] = model }))).ToHtmlString());
        if (listed)
        {
            Assert.Contains("Models.dev", html);
            Assert.Contains("USD per million text tokens", html);
            Assert.Contains("2026-11-30", html);
        }
        else
        {
            Assert.Contains("No listed text rate", html);
            Assert.DoesNotContain("$0", html);
        }
    }
}
