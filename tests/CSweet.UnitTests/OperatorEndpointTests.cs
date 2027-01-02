using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Api.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CSweet.UnitTests;

public sealed class OperatorEndpointTests
{
    private readonly Guid org = Guid.NewGuid();
    private readonly Guid member = Guid.NewGuid();
    private readonly DefaultHttpContext http = new();
    private readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection().Build();

    public OperatorEndpointTests()
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        config["CSweet:Operator:OrganizationId"] = org.ToString();
        config["CSweet:Operator:MemberId"] = member.ToString();
        config["CSweet:Operator:ExpiresAt"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        config["CSweet:Operator:TokenSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        http.Connection.RemoteIpAddress = IPAddress.IPv6Loopback;
        http.Request.Scheme = "https";
        http.Request.Headers.Authorization = "Bearer " + secret;
    }

    private static CSweetDbContext Database() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Route_is_development_only_and_requires_its_own_credential(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration.AddConfiguration(config);
        builder.Services.AddSingleton(_ => Database());
        await using var app = builder.Build();
        app.MapOperatorEndpoints();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).ToList();
        if (environment == "Production")
        {
            Assert.Empty(endpoints);
            return;
        }
        var route = Assert.IsType<RouteEndpoint>(Assert.Single(endpoints));
        Assert.Equal("/api/operator/v1/projects", route.RoutePattern.RawText);
        Assert.NotNull(route.Metadata.GetMetadata<IAllowAnonymous>());
        Assert.Equal("GET", Assert.Single(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
        http.RequestServices = app.Services;
        http.Request.Method = "GET";
        var authorization = http.Request.Headers.Authorization;
        http.Request.Headers.Remove("Authorization");
        await route.RequestDelegate!(http);
        Assert.Equal(401, http.Response.StatusCode);

        var db = app.Services.GetRequiredService<CSweetDbContext>();
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = member, OrganizationId = org, ApplicationUserId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();
        var request = new DefaultHttpContext { RequestServices = app.Services };
        request.Connection.RemoteIpAddress = IPAddress.Loopback;
        request.Request.Scheme = "https";
        request.Request.Method = "GET";
        request.Request.Headers.Authorization = authorization;
        using var body = new MemoryStream();
        request.Response.Body = body;
        await route.RequestDelegate!(request);
        Assert.Equal(200, request.Response.StatusCode);
        using var page = JsonDocument.Parse(body.ToArray());
        Assert.Equal(org, page.RootElement.GetProperty("organizationId").GetGuid());
        Assert.Empty(page.RootElement.GetProperty("projects").EnumerateArray());
    }

    [Theory]
    [InlineData("expired", 404)]
    [InlineData("disabled", 404)]
    [InlineData("remote", 404)]
    [InlineData("http", 404)]
    [InlineData("missing", 401)]
    [InlineData("wrong", 401)]
    [InlineData("oversized", 400)]
    [InlineData("unknown-member", 403)]
    public async Task Rejects_invalid_access(string scenario, int status)
    {
        await using var db = Database();
        switch (scenario)
        {
            case "expired": config["CSweet:Operator:ExpiresAt"] = DateTimeOffset.UnixEpoch.ToString("O"); break;
            case "disabled": config["CSweet:Operator:TokenSha256"] = null; break;
            case "remote": http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1"); break;
            case "http": http.Request.Scheme = "http"; break;
            case "missing": http.Request.Headers.Remove("Authorization"); break;
            case "wrong": http.Request.Headers.Authorization = "Bearer " + new string('0', 64); break;
        }
        var result = await OperatorEndpoints.ListProjectsAsync(http, config, db, default, limit: scenario == "oversized" ? 51 : 20);
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    [Fact]
    public async Task Pages_only_visible_projects_and_rechecks_membership()
    {
        await using var db = Database();
        var user = new OrganizationUser { Id = member, OrganizationId = org, ApplicationUserId = Guid.NewGuid() };
        db.CoreOrganizationUsers.Add(user);
        Workstream Project(string name) => new() { Id = Guid.NewGuid(), OrganizationId = org,
            AccountableManagerOrganizationUserId = member, Name = name, Outcome = "private" };
        var hidden = Project("hidden");
        hidden.AccountableManagerOrganizationUserId = null;
        var foreign = Project("foreign");
        foreign.OrganizationId = Guid.NewGuid();
        var first = Project("one");
        var second = Project("two");
        db.Workstreams.AddRange(first, second, hidden, foreign);
        db.WorkstreamDecisions.Add(new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = org,
            WorkstreamId = first.Id, Summary = "private" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        async Task<JsonElement> Page(Guid? cursor = null)
        {
            var result = await OperatorEndpoints.ListProjectsAsync(http, config, db, default, cursor, 1);
            return JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value, JsonSerializerOptions.Web);
        }
        var a = await Page();
        var b = await Page(a.GetProperty("nextCursor").GetGuid());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("nextCursor").ValueKind);
        var rows = new[] { a, b }.Select(p => Assert.Single(p.GetProperty("projects").EnumerateArray())).ToList();
        Assert.Equal(new[] { "one", "two" }, rows.Select(p => p.GetProperty("name").GetString()).Order());
        Assert.Equal(1, rows.Single(p => p.GetProperty("id").GetGuid() == first.Id).GetProperty("pendingDecisions").GetInt32());
        Assert.DoesNotContain("private", a.ToString() + b.ToString());
        Assert.Empty(db.ChangeTracker.Entries());

        db.Attach(user);
        user.IsActive = false;
        await db.SaveChangesAsync();
        var denied = await OperatorEndpoints.ListProjectsAsync(http, config, db, default);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(denied).StatusCode);
    }
}
