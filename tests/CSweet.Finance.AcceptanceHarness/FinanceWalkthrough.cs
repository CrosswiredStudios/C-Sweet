using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CSweet.AI.Providers;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.UI.Services;
using CSweet.UnitTests;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MudBlazor.Services;
using Fixture = CSweet.UnitTests.PlatformLlmCapabilityHandlerTests.FirstSpendFixture;

namespace CSweet.Finance.AcceptanceHarness;

internal static class FinanceWalkthrough
{
    public static async Task Main(string[] args)
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.StartAsync("Draft the launch brief");
        await fixture.StartAsync("Prepare the team update");
        await using var api = new WebApplicationFactory<CSweet.Api.Llm.ModelsDevRefreshWorker>().WithWebHostBuilder(host =>
        {
            host.UseContentRoot(Path.GetFullPath("../../../../../src/CSweet.Api", AppContext.BaseDirectory));
            host.UseEnvironment("Testing");
            host.ConfigureAppConfiguration((_, config) => config.AddConfiguration(fixture.Config));
            host.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                services.AddDbContext<CSweetDbContext>(fixture.Configure);
                services.RemoveAll<OpenAiCompatibleProviderClient>();
                services.AddScoped(_ => new OpenAiCompatibleProviderClient(new HttpClient(new Discovery()), fixture.Config));
                services.AddSingleton(fixture);
                services.AddAuthentication(o => { o.DefaultAuthenticateScheme = "Fixture"; o.DefaultChallengeScheme = "Fixture"; })
                    .AddScheme<AuthenticationSchemeOptions, FixtureIdentity>("Fixture", _ => { });
                foreach (var registration in services.Where(s => s.ServiceType == typeof(IHostedService) && s.ImplementationType?.IsSubclassOf(typeof(BackgroundService)) == true).ToArray())
                    services.Remove(registration);
            });
        });
        using (var scope = api.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ILlmProviderSecretStore>().StoreAsync(fixture.Paid.ApiKeySecretName!, "synthetic-fixture");
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 5298));
        builder.WebHost.UseStaticWebAssets();
        builder.Services.AddSingleton(fixture);
        builder.Services.AddScoped(_ => api.CreateDefaultClient(new DispatchAfterDecision(fixture)));
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddMudServices();
        builder.Services.AddCSweetApiClients();
        var app = builder.Build();
        app.UseStaticFiles();
        app.UseAntiforgery();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        await app.RunAsync();
    }

    private sealed class Discovery : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get || !request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { data = new[] {
                new { id = request.RequestUri.Host == "office.invalid" ? "office-local" : "budget-test" } } }) });
        }
    }

    // Simulate the worker receiving its wake after a committed approval. The agent claims a fresh lease through the normal inbox.
    private sealed class DispatchAfterDecision(Fixture fixture) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (request.Method == HttpMethod.Post && response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath.Contains("/inference-budgets/requests/"))
                await fixture.RunNextAsync();
            return response;
        }
    }

    private sealed class FixtureIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, Fixture fixture)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, fixture.User.ToString())], Scheme.Name)), Scheme.Name)));
    }
}
