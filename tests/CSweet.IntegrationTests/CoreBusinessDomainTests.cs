using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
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

public class CoreBusinessDomainTests
{
    [Fact]
    public async Task BusinessAffairsHttpChecksTheCurrentOfficerAndNeverCachesSensitiveResponses()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var org = await CreateOrganizationAsync(client);
        var api = $"/api/organizations/{org.Id}/business-affairs";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(api)).StatusCode);
        await AuthorizeOwnerAsync(factory, client, org.Id);
        var account = Guid.Parse(client.DefaultRequestHeaders.GetValues("X-Core-Test-UserId").Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(api)).StatusCode);

        var appointment = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var actor = await db.CoreOrganizationUsers.SingleAsync(x => x.OrganizationId == org.Id && x.ApplicationUserId == account);
            db.LeadershipAssignments.Add(new LeadershipAssignment { Id = appointment, OrganizationId = org.Id,
                OrganizationUserId = actor.Id, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer,
                StartsAt = DateTimeOffset.UtcNow.AddHours(-1) });
            await db.SaveChangesAsync();
        }

        var change = new AffairsChange(0, Guid.NewGuid(), Ein: new("Issued", "12-3456789"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(api + "/changes", change)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(api + "/changes", change)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(api + "/changes",
            change with { Ein = new("Issued", "98-7654321") })).StatusCode);
        var upload = new AffairsChange(1, Guid.NewGuid(), Upload: new("confirmation.pdf", "ein", null, "%PDF-1.5 sample"u8.ToArray()));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(api + "/changes", upload)).StatusCode);
        var view = await client.GetAsync(api);
        Assert.True(view.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.DoesNotContain("123456789", (await view.Content.ReadAsStringAsync()).Replace("-", ""));
        var saved = await view.Content.ReadFromJsonAsync<AffairsWorkspace>();
        Assert.Equal("6789", saved!.EinLastFour);
        var download = $"{api}/originals/{Assert.Single(saved.Documents).Id}";
        var review = new IntakeRequest(saved.Revision, "CP 575 · 12-3456789");
        var suggestions = await client.PostAsJsonAsync(download + "/review", review);
        Assert.True(suggestions.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.DoesNotContain("3456789", await suggestions.Content.ReadAsStringAsync());
        Assert.True((await suggestions.Content.ReadFromJsonAsync<NoticeProposal>())!.EinLetter);
        var export = new PacketRequest(saved.Revision, "accountant");
        var packet = await client.PostAsJsonAsync(api + "/packet", export);
        Assert.Equal(HttpStatusCode.OK, packet.StatusCode);
        Assert.True(packet.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(api + "/packet", export with { Revision = 0 })).StatusCode);
        var revealed = await client.PostAsJsonAsync(api + "/ein/reveal", new { });
        Assert.True(revealed.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("12-3456789", (await revealed.Content.ReadFromJsonAsync<RevealedEin>())!.Number);
        var file = await client.PostAsJsonAsync(download, new { });
        Assert.True(file.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal(upload.Upload!.Content, (await file.Content.ReadFromJsonAsync<AffairsDownload>())!.Content);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            (await db.LeadershipAssignments.SingleAsync(x => x.Id == appointment)).EndsAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(download, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(download + "/review", review)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(api + "/packet", export)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(api + "/ein/reveal", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(api + "/changes", change)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(api + "/reminder",
            new AffairsReminder(saved.Revision, Guid.NewGuid(), 7))).StatusCode);
    }

    [Fact]
    public async Task BusinessAffairsHttpDiagnosticsRequireHostAdministrationAndRevealOnlyChecks()
    {
        const string diagnostics = "/api/administration/business-affairs/test";
        await using var original = CreateFactory();
        // The Testing environment normally bypasses HostAdministration. Exercise the real role boundary.
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<Microsoft.AspNetCore.Authorization.AuthorizationOptions>(o =>
                o.AddPolicy("HostAdministration", p => p.RequireRole(CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole)))));
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        db.SystemConfigurations.Add(new CSweet.Domain.Setup.SystemConfiguration
        {
            Id = Guid.NewGuid(), IsFirstRunComplete = true, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(diagnostics, null)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Core-Test-UserId", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(diagnostics, null)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Core-Test-Admin", "true");
        using var response = await client.PostAsync(diagnostics, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var report = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.All(report.EnumerateObject(), field => Assert.True(field.Value.ValueKind is
            System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False));
    }

    [Fact]
    public async Task CreateOrganization_ReturnsCreated()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var request = new CreateOrganizationRequest(
            "Acme Corp", "Technology", null, null, null, null);

        var response = await client.PostAsJsonAsync("/api/organizations", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var org = await response.Content.ReadFromJsonAsync<OrganizationResponse>();
        Assert.NotNull(org);
        Assert.Equal("Acme Corp", org.Name);
        Assert.Equal("Technology", org.Industry);
    }

    [Fact]
    public async Task CreateOrganization_WithEmptyName_ReturnsBadRequest()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var request = new CreateOrganizationRequest(
            "  ", null, null, null, null, null);

        var response = await client.PostAsJsonAsync("/api/organizations", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<CoreActionResponse>();
        Assert.NotNull(result);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task GetOrganizations_ReturnsList()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var createRequest = new CreateOrganizationRequest(
            "Acme Corp", "Technology", null, null, null, null);
        await client.PostAsJsonAsync("/api/organizations", createRequest);

        var list = await client.GetFromJsonAsync<IReadOnlyList<OrganizationResponse>>("/api/organizations");

        Assert.NotNull(list);
        Assert.Single(list);
        Assert.Equal("Acme Corp", list[0].Name);
    }

    [Fact]
    public async Task CreateRole_ReturnsCreated()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);

        var request = new CreateRoleRequest(
            "Custom Role", "Custom description", "[]", 0);

        var response = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/roles", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var role = await response.Content.ReadFromJsonAsync<RoleResponse>();
        Assert.NotNull(role);
        Assert.Equal("Custom Role", role.Name);
    }

    [Fact]
    public async Task CreateDuplicateRole_ReturnsBadRequest()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);

        var request = new CreateRoleRequest(
            "Custom Role", "Test", "[]", 0);

        var response1 = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/roles", request);
        Assert.Equal(HttpStatusCode.Created, response1.StatusCode);

        var response2 = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/roles", request);
        Assert.Equal(HttpStatusCode.BadRequest, response2.StatusCode);
    }

    [Fact]
    public async Task CreateWorker_ReturnsCreated()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);

        var request = new CreateWorkerRequest(
            "Test Worker", "Test", 0, 0, "[]", null, null, true, false);

        var response = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/workers", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var worker = await response.Content.ReadFromJsonAsync<WorkerResponse>();
        Assert.NotNull(worker);
        Assert.Equal("Test Worker", worker.Name);
    }

    [Fact]
    public async Task CreateTask_ReturnsCreated()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);

        var request = new CreateWorkTaskRequest(
            "Test Task", "Test description", null, null, null, 0, 0, null, false);

        var response = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/tasks", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = await response.Content.ReadFromJsonAsync<WorkTaskResponse>();
        Assert.NotNull(task);
        Assert.Equal("Test Task", task.Title);
    }

    [Fact]
    public async Task CreateArtifact_ReturnsCreated()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);
        await AuthorizeOwnerAsync(factory, client, org.Id);

        var request = new CreateArtifactRequest(
            null, null, 0, "Test Artifact", "Test content", 1, 0);

        var response = await client.PostAsJsonAsync($"/api/core/artifacts/organization/{org.Id}", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var artifact = await response.Content.ReadFromJsonAsync<ArtifactResponse>();
        Assert.NotNull(artifact);
        Assert.Equal("Test Artifact", artifact.Title);
    }

    [Fact]
    public async Task ApproveArtifact_ReturnsOk()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);
        await AuthorizeOwnerAsync(factory, client, org.Id);
        var artifact = await CreateArtifactAsync(client, org);

        var request = new CreateApprovalRequest(2, "Looks good");

        var response = await client.PostAsJsonAsync($"/api/artifacts/{artifact.Id}/approve", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var approval = await response.Content.ReadFromJsonAsync<ApprovalResponse>();
        Assert.NotNull(approval);
        Assert.Equal(2, approval.Status); // Approved
    }

    [Fact]
    public async Task RejectArtifact_ReturnsOk()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        var org = await CreateOrganizationAsync(client);
        await AuthorizeOwnerAsync(factory, client, org.Id);
        var artifact = await CreateArtifactAsync(client, org);

        var request = new CreateApprovalRequest(3, "Needs revision");

        var response = await client.PostAsJsonAsync($"/api/artifacts/{artifact.Id}/reject", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var approval = await response.Content.ReadFromJsonAsync<ApprovalResponse>();
        Assert.NotNull(approval);
        Assert.Equal(3, approval.Status); // Rejected
    }

    [Fact]
    public async Task FullWorkflow_CreateOrg_AddRole_AddWorker_CreateTask_CreateArtifact_Approve()
    {
        await using var factory = CreateFactory();
        var client = factory.CreateClient();

        // 1. Create organization
        var org = await CreateOrganizationAsync(client);
        await AuthorizeOwnerAsync(factory, client, org.Id);

        // 2. Add role (default roles are seeded, but add a custom one)
        var roleRequest = new CreateRoleRequest(
            "Engineering Lead", "Tech lead", "[]", 2);
        var roleResponse = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/roles", roleRequest);
        Assert.Equal(HttpStatusCode.Created, roleResponse.StatusCode);
        var role = await roleResponse.Content.ReadFromJsonAsync<RoleResponse>();
        Assert.NotNull(role);

        // 3. Add worker
        var workerRequest = new CreateWorkerRequest(
            "AI Assistant", "Test worker", 0, 0, "[]", null, null, true, false);
        var workerResponse = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/workers", workerRequest);
        Assert.Equal(HttpStatusCode.Created, workerResponse.StatusCode);
        var worker = await workerResponse.Content.ReadFromJsonAsync<WorkerResponse>();
        Assert.NotNull(worker);

        // 4. Create task
        var taskRequest = new CreateWorkTaskRequest(
            "Build Feature", "Implement new feature", null, role.Id, worker.Id, 0, 1, null, true);
        var taskResponse = await client.PostAsJsonAsync($"/api/organizations/{org.Id}/tasks", taskRequest);
        Assert.Equal(HttpStatusCode.Created, taskResponse.StatusCode);
        var task = await taskResponse.Content.ReadFromJsonAsync<WorkTaskResponse>();
        Assert.NotNull(task);

        // 5. Create artifact
        var artifactRequest = new CreateArtifactRequest(
            task.Id, null, 0, "Feature Spec", "Feature specification content", 1, 1); // Pending
        var artifactResponse = await client.PostAsJsonAsync($"/api/core/artifacts/organization/{org.Id}", artifactRequest);
        Assert.Equal(HttpStatusCode.Created, artifactResponse.StatusCode);
        var artifact = await artifactResponse.Content.ReadFromJsonAsync<ArtifactResponse>();
        Assert.NotNull(artifact);

        // 6. Approve artifact
        var approveRequest = new CreateApprovalRequest(2, "Approved");
        var approveResponse = await client.PostAsJsonAsync($"/api/artifacts/{artifact.Id}/approve", approveRequest);
        Assert.Equal(HttpStatusCode.OK, approveResponse.StatusCode);
        var approval = await approveResponse.Content.ReadFromJsonAsync<ApprovalResponse>();
        Assert.NotNull(approval);
        Assert.Equal(2, approval.Status); // Approved
    }

    [Theory]
    [InlineData(OrganizationPermissionLevel.Owner, true, HttpStatusCode.OK)]
    [InlineData(OrganizationPermissionLevel.Manager, true, HttpStatusCode.OK)]
    [InlineData(OrganizationPermissionLevel.Owner, false, HttpStatusCode.Forbidden)]
    [InlineData(OrganizationPermissionLevel.Contributor, true, HttpStatusCode.Forbidden)]
    public async Task DashboardHiringRequiresAnActiveManagerOrOwner(
        OrganizationPermissionLevel permission, bool active, HttpStatusCode expected)
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var org = await CreateOrganizationAsync(client);
        var userId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.Add(new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org.Id, ApplicationUserId = userId,
                DisplayName = "Reviewer", PermissionLevel = permission, IsActive = active, EmployeeType = EmployeeType.Human });
            await db.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Add("X-Core-Test-UserId", userId.ToString("D"));
        Assert.Equal(expected, (await client.GetAsync($"/api/core/organizations/{org.Id}/dashboard/hiring")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/core/organizations/{Guid.NewGuid()}/dashboard/hiring")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Core-Test-UserId");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/core/organizations/{org.Id}/dashboard/hiring")).StatusCode);
    }

    [Fact]
    public async Task DashboardHiringReturnsOnlyTheCompanysPendingBacklogWithPriorityAndProgress()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var org = await CreateOrganizationAsync(client);
        await AuthorizeOwnerAsync(factory, client, org.Id);
        var firstId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.AddRange(
                new WorkforcePlan { Id = firstId, OrganizationId = org.Id, Title = "Developer", Objective = "Build the product",
                    Priority = 1, Headcount = 3, FulfilledHeadcount = 1, IdempotencyKey = "first" },
                new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = org.Id, Title = "Designer", Priority = 50, IdempotencyKey = "second" },
                new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = org.Id, Title = "Withdrawn", Status = ProposalStatus.Cancelled, IdempotencyKey = "withdrawn" },
                new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = org.Id, Title = "Complete", Status = ProposalStatus.Approved, IdempotencyKey = "complete" },
                new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), Title = "Other company", IdempotencyKey = "other" });
            await db.SaveChangesAsync();
        }
        var response = await client.GetAsync($"/api/core/organizations/{org.Id}/dashboard/hiring");
        response.EnsureSuccessStatusCode();
        var backlog = await response.Content.ReadFromJsonAsync<HiringBacklogResponse>();
        Assert.NotNull(backlog);
        Assert.Equal(2, backlog.Recommendations.Count);
        var first = backlog.Recommendations[0];
        Assert.Equal(firstId, first.Id);
        Assert.Equal(2, first.RemainingHeadcount);
        Assert.Equal(1, first.Priority);
        Assert.Contains($"recommendationId={firstId:D}", first.HiringUrl);
        Assert.Contains($"/organizations/{org.Id:D}/marketplace", first.HiringUrl);
    }

    private static async Task<OrganizationResponse> CreateOrganizationAsync(HttpClient client)
    {
        var request = new CreateOrganizationRequest(
            "Test Corp", "Technology", null, null, null, null);
        var response = await client.PostAsJsonAsync("/api/organizations", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var organization = await response.Content.ReadFromJsonAsync<OrganizationResponse>();
        Assert.NotNull(organization);
        return organization;
    }

    private static async Task<ArtifactResponse> CreateArtifactAsync(HttpClient client, OrganizationResponse org)
    {
        var request = new CreateArtifactRequest(
            null, null, 0, "Test Artifact", "Test content", 1, 1); // Pending
        var response = await client.PostAsJsonAsync($"/api/core/artifacts/organization/{org.Id}", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var artifact = await response.Content.ReadFromJsonAsync<ArtifactResponse>();
        Assert.NotNull(artifact);
        return artifact;
    }

    private static async Task AuthorizeOwnerAsync(WebApplicationFactory<Program> factory, HttpClient client,
        Guid organizationId)
    {
        var applicationUserId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = applicationUserId,
            DisplayName = "Test Owner", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        client.DefaultRequestHeaders.Remove("X-Core-Test-UserId");
        client.DefaultRequestHeaders.Add("X-Core-Test-UserId", applicationUserId.ToString("D"));
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var databaseName = Guid.NewGuid().ToString();

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                    services.AddDbContext<CSweetDbContext>(options =>
                        options.UseInMemoryDatabase(databaseName));
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = CoreTestAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = CoreTestAuthenticationHandler.SchemeName;
                        options.DefaultScheme = CoreTestAuthenticationHandler.SchemeName;
                    }).AddScheme<AuthenticationSchemeOptions, CoreTestAuthenticationHandler>(
                        CoreTestAuthenticationHandler.SchemeName, _ => { });
                });
            });
    }
}

file sealed class CoreTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "CoreBusinessTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Core-Test-UserId", out var value) || !Guid.TryParse(value, out var id))
            return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString("D"))], SchemeName);
        if (Request.Headers["X-Core-Test-Admin"] == "true")
            identity.AddClaim(new Claim(ClaimTypes.Role, CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole));
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
