using System.Text.Json;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Llm;

public sealed class ModelsDevRefreshWorker(IServiceScopeFactory scopes, IHttpClientFactory clients, TimeProvider clock,
    ILogger<ModelsDevRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var client = clients.CreateClient(nameof(ModelsDevRefreshWorker));
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var provider in ModelsDevCatalog.Providers)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                    var now = clock.GetUtcNow();
                    if (await db.ModelPriceRefreshes.AnyAsync(x => x.Provider == provider && x.CheckedAt > now.AddDays(-1), stoppingToken)) continue;
                    using var response = await client.GetAsync($"https://models.dev/experimental/v2.0/providers/{provider}.json", stoppingToken);
                    response.EnsureSuccessStatusCode();
                    using var content = await response.Content.ReadAsStreamAsync(stoppingToken);
                    using var shard = await JsonDocument.ParseAsync(content, cancellationToken: stoppingToken);
                    await new ModelsDevCatalog(db).ImportAsync(provider, shard.RootElement, clock.GetUtcNow(), stoppingToken, requestedAt: now);
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(error, "Could not update Models.dev prices for {Provider}", provider);
                }
            }
            await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken);
        }
    }
}
