using System.Net;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CSweet.IntegrationTests;

public class CorsPolicyTests
{
    [Fact]
    public async Task DevelopmentCors_AllowsDynamicLocalhostOrigins()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                    services.AddDbContext<CSweetDbContext>(options =>
                        options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
                });
            });

        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/setup/status");
        request.Headers.Add("Origin", "https://localhost:54493");
        request.Headers.Add("Access-Control-Request-Method", "GET");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins));
        Assert.Contains("https://localhost:54493", origins);

        // Fetch only exposes these headers on the actual response, not the OPTIONS preflight.
        using var get = new HttpRequestMessage(HttpMethod.Get, "/api/setup/status");
        get.Headers.Add("Origin", "https://localhost:54493");
        using var actual = await client.SendAsync(get);
        var exposed = actual.Headers.GetValues("Access-Control-Expose-Headers")
            .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)).ToArray();
        Assert.Contains("ETag", exposed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("X-CSweet-Owner-Status", exposed, StringComparer.OrdinalIgnoreCase);
    }
}
