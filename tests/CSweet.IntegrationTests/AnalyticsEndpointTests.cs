using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Analytics;
using CSweet.Contracts.Core;
using CSweet.Infrastructure.Llm;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CSweet.IntegrationTests;

public sealed class AnalyticsEndpointTests
{
    [Fact]
    public async Task BudgetReview_OnlyTheAppointedCfoCanProposeAndOnlyTheSeparateCeoCanFund()
    {
        await using var factory = CreateFactory();
        var org = Guid.NewGuid(); var ceoLogin = Guid.NewGuid(); var cfoLogin = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ceo = Member(org, ceoLogin, EmployeeType.Human, OrganizationPermissionLevel.Owner, "CEO", now);
        var cfo = Member(org, cfoLogin, EmployeeType.Human, OrganizationPermissionLevel.Contributor, "CFO", now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.AddRange(new Organization { Id = org, Name = "Business" }, ceo, cfo, new LeadershipAssignment { Id = Guid.NewGuid(),
                OrganizationId = org, OrganizationUserId = ceo.Id, StartsAt = now, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer });
            await db.SaveChangesAsync();
        }
        using var owner = factory.CreateClient(); owner.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", ceoLogin.ToString());
        using var finance = factory.CreateClient(); finance.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", cfoLogin.ToString());
        var path = $"/api/core/organizations/{org:D}/inference-budgets";
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync(path)).StatusCode);
        (await owner.PostAsync($"{path}/cfo/{cfo.Id:D}", null)).EnsureSuccessStatusCode();
        Assert.Equal(0, (await owner.GetFromJsonAsync<InferenceBudgetOverview>(path))!.Scopes.Single().CeilingUsd);
        var change = new InferenceBudgetChange(Guid.NewGuid(), null, 12.50m, 0, "Customer brief");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"{path}/proposals", change)).StatusCode);
        (await finance.PostAsJsonAsync($"{path}/proposals", change)).EnsureSuccessStatusCode();
        Assert.Equal(0, (await owner.GetFromJsonAsync<InferenceBudgetOverview>(path))!.Scopes.Single().CeilingUsd);
        var decision = $"{path}/proposals/{change.RequestId:D}/decision";
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.PostAsJsonAsync(decision, new InferenceBudgetDecision(true))).StatusCode);
        (await owner.PostAsJsonAsync(decision, new InferenceBudgetDecision(true))).EnsureSuccessStatusCode();
        Assert.Equal(12.50m, (await owner.GetFromJsonAsync<InferenceBudgetOverview>(path))!.Scopes.Single().CeilingUsd);
    }

    [Fact]
    public async Task PriceReceipts_ReturnHistoricalTokensRateAndAttributionOnlyToOwningBusiness()
    {
        await using var factory = CreateFactory();
        var org = Guid.NewGuid(); var owner = Guid.NewGuid(); var outsider = Guid.NewGuid();
        await SeedAsync(factory, org, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var callId = Guid.NewGuid(); var employeeId = Guid.NewGuid();
        var began = DateTimeOffset.UtcNow.AddHours(-1); var profileId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.Add(new LlmProviderProfile { Id = profileId, BaseUrl = "https://api.deepseek.com" });
            var catalog = new ModelsDevCatalog(db);
            var shard = """{"id":"deepseek","models":{"flash":{"cost":{"text":{"input":{"price":1},"output":{"price":3}}}}}}""";
            await catalog.ImportAsync("deepseek", JsonSerializer.Deserialize<JsonElement>(shard), began.AddMinutes(-1), default);
            db.AddRange(new AgentRunLog { Id = callId, OrganizationId = org, EmployeeId = employeeId, ProviderProfileId = profileId,
                Model = "flash", StartedAt = began, ProviderStartedAt = began, CompletedAt = began.AddSeconds(3), Status = "Completed",
                ReportedInputTokens = 100, ReportedOutputTokens = 20, TokenCachedInputCount = 5, TokenReasoningCount = 3 },
                new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), EmployeeId = employeeId, StartedAt = began });
            await db.SaveChangesAsync();
            await catalog.ImportAsync("deepseek", JsonSerializer.Deserialize<JsonElement>(shard.Replace("\"price\":3", "\"price\":8")), began.AddMinutes(1), default);
        }
        var path = $"/api/organizations/{org}/analytics/efficiency/price-receipts?employeeId={employeeId}";
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", owner.ToString());
        var receipt = Assert.Single((await client.GetFromJsonAsync<List<InferencePriceReceipt>>(path))!);
        Assert.Equal(callId, receipt.CallId); Assert.Equal(employeeId, receipt.EmployeeId);
        Assert.Equal(100, receipt.InputTokens); Assert.Equal(20, receipt.OutputTokens);
        Assert.Equal(5, receipt.CachedInputTokens); Assert.Equal(3, receipt.ReasoningTokens);
        Assert.Equal(.00016m, receipt.HighUsd); Assert.NotNull(receipt.VersionId);
        Assert.Equal("deepseek", receipt.CatalogProvider);
        using var tariff = JsonDocument.Parse(receipt.TariffJson!);
        Assert.Equal(3m, tariff.RootElement.GetProperty("text").GetProperty("output").GetProperty("price").GetDecimal());
        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", outsider.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Csv_DistinguishesUnlinkedUsageFromMeasuredZero_AndExportsCoverage()
    {
        await using var factory = CreateFactory(); var org = Guid.NewGuid(); var owner = Guid.NewGuid();
        await SeedAsync(factory, org, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var unknown = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Title = "Unknown task", Status = WorkTaskStatus.Completed };
            var zero = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, Title = "Measured zero", Status = WorkTaskStatus.Completed };
            db.AddRange(unknown, zero, new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = zero.Id,
                MeasurementKind = "ProviderAttempt", ProviderStartedAt = DateTimeOffset.UtcNow, StartedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow, Status = "Completed", ReportedInputTokens = 0, ReportedOutputTokens = 0 });
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(); client.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", owner.ToString());
        var csv = await client.GetStringAsync($"/api/organizations/{org}/analytics/efficiency/export");
        Assert.Contains("Pending calls,Unknown usage calls,Input reported calls,Output reported calls", csv);
        Assert.Contains("Task,\"Unknown task\",Completed,,,0,0,", csv);
        Assert.Contains("Task,\"Measured zero\",Completed,0,0,1,1,", csv);
    }

    [Fact]
    public async Task EfficiencyAndBenchmarks_EnforceOrganizationAndHostBoundaries()
    {
        await using var factory = CreateFactory();
        var org = Guid.NewGuid(); var owner = Guid.NewGuid(); var manager = Guid.NewGuid();
        var contributor = Guid.NewGuid(); var agent = Guid.NewGuid();
        await SeedAsync(factory, org, owner, manager, contributor, agent);
        foreach (var (user, expected) in new[] { (owner, HttpStatusCode.OK), (manager, HttpStatusCode.OK),
            (contributor, HttpStatusCode.Forbidden), (agent, HttpStatusCode.Forbidden), (Guid.NewGuid(), HttpStatusCode.Forbidden) })
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", user.ToString());
            Assert.Equal(expected, (await client.GetAsync($"/api/organizations/{org}/analytics/efficiency")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/benchmarks")).StatusCode);
            if (expected == HttpStatusCode.OK)
            {
                var csv = await client.GetStringAsync($"/api/organizations/{org}/analytics/efficiency/export");
                Assert.Contains("Lifetime elapsed time ms,Direct active agent ms,Total active agent ms,Timing coverage,Attribution coverage", csv);
                Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/organizations/{org}/analytics/efficiency/activity?from=2026-09-17&to=2026-09-16")).StatusCode);
            }
        }
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/benchmarks")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/organizations/{org}/analytics/efficiency/export")).StatusCode);
    }

    [Fact]
    public async Task Inference_EnforcesManagementMembershipAndValidatesWindow()
    {
        await using var factory = CreateFactory();
        var organizationId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var contributorId = Guid.NewGuid();
        var agentManagerId = Guid.NewGuid();
        await SeedAsync(factory, organizationId, ownerId, managerId, contributorId, agentManagerId);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, organizationId, ownerId, "30d")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, organizationId, managerId, "24h")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(factory, organizationId, contributorId, "7d")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(factory, organizationId, agentManagerId, "7d")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(factory, organizationId, Guid.NewGuid(), "7d")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync(factory, organizationId, ownerId, "all")).StatusCode);

        var anonymous = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/organizations/{organizationId:D}/analytics/inference?window=30d")).StatusCode);
    }

    private static async Task<HttpResponseMessage> GetAsync(
        WebApplicationFactory<Program> factory,
        Guid organizationId,
        Guid userId,
        string window)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Analytics-Test-UserId", userId.ToString("D"));
        return await client.GetAsync(
            $"/api/organizations/{organizationId:D}/analytics/inference?window={window}");
    }

    private static async Task SeedAsync(
        WebApplicationFactory<Program> factory,
        Guid organizationId,
        Guid ownerId,
        Guid managerId,
        Guid contributorId,
        Guid agentManagerId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.SystemConfigurations.Add(new SystemConfiguration
        {
            Id = Guid.NewGuid(), IsFirstRunComplete = true, CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Analytics company", Status = OrganizationStatus.Active,
            CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.AddRange(
            Member(organizationId, ownerId, EmployeeType.Human, OrganizationPermissionLevel.Owner, "Owner", now),
            Member(organizationId, managerId, EmployeeType.Human, OrganizationPermissionLevel.Manager, "Manager", now),
            Member(organizationId, contributorId, EmployeeType.Human, OrganizationPermissionLevel.Contributor, "Contributor", now),
            Member(organizationId, agentManagerId, EmployeeType.Agent, OrganizationPermissionLevel.Manager, "Agent manager", now));
        await db.SaveChangesAsync();
    }

    private static OrganizationUser Member(
        Guid organizationId,
        Guid applicationUserId,
        EmployeeType employeeType,
        OrganizationPermissionLevel permissionLevel,
        string name,
        DateTimeOffset createdAt) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = organizationId,
        ApplicationUserId = applicationUserId,
        DisplayName = name,
        EmployeeType = employeeType,
        PermissionLevel = permissionLevel,
        IsActive = true,
        CreatedAt = createdAt
    };

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var databaseName = Guid.NewGuid().ToString();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                services.AddDbContext<CSweetDbContext>(options => options.UseInMemoryDatabase(databaseName));
                services.AddAuthorization(options => options.AddPolicy("HostAdministration", policy =>
                    policy.RequireAuthenticatedUser().RequireRole(CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole)));
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = AnalyticsAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = AnalyticsAuthenticationHandler.SchemeName;
                    options.DefaultScheme = AnalyticsAuthenticationHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions, AnalyticsAuthenticationHandler>(
                    AnalyticsAuthenticationHandler.SchemeName,
                    _ => { });
            });
        });
    }
}

file sealed class AnalyticsAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AnalyticsTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Analytics-Test-UserId", out var value) ||
            !Guid.TryParse(value, out var id))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString("D"))],
            SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
