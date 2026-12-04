using System.Text.Json;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Llm;

public sealed class ModelsDevCatalog(CSweetDbContext db, Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
    DeepSeekAgentPricing? agentPricing = null)
{
    // Resolve the actual biller. A compatible protocol or model name alone is ambiguous.
    private static readonly Dictionary<string, string> ProvidersByHost = new(StringComparer.OrdinalIgnoreCase)
    {
        ["api.deepseek.com"] = "deepseek", ["api.openai.com"] = "openai", ["openrouter.ai"] = "openrouter",
        ["generativelanguage.googleapis.com"] = "google", ["api.groq.com"] = "groq",
        ["api.together.ai"] = "togetherai", ["api.together.xyz"] = "togetherai", ["api.anthropic.com"] = "anthropic"
    };
    internal static bool IsPublicBiller(string baseUrl) => Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        ProvidersByHost.ContainsKey(uri.IdnHost.TrimEnd('.'));
    public static IEnumerable<string> Providers => ProvidersByHost.Values.Distinct();
    public static string? Resolve(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort
            ? ProvidersByHost.GetValueOrDefault(uri.IdnHost) : null;

    public async Task ImportAsync(string provider, JsonElement shard, DateTimeOffset observedAt, CancellationToken ct,
        DateTimeOffset? requestedAt = null)
    {
        if (shard.ValueKind != JsonValueKind.Object || !shard.TryGetProperty("id", out var id) || id.GetString() != provider ||
            !shard.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Object ||
            !models.EnumerateObject().Any()) throw new InvalidDataException($"Invalid Models.dev shard for {provider}.");
        var incoming = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var model in models.EnumerateObject())
        {
            if (model.Value.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(model.Name))
                throw new InvalidDataException("Invalid Models.dev model.");
            if (model.Value.TryGetProperty("cost", out var cost) && cost.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object))
                throw new InvalidDataException("Invalid Models.dev cost object.");
            var tariff = cost.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Serialize(cost) : null;
            incoming.Add(model.Name, tariff);
        }

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({provider}), 19452)", ct);
        var refresh = await db.ModelPriceRefreshes.SingleOrDefaultAsync(x => x.Provider == provider, ct);
        if (refresh?.CheckedAt >= (requestedAt ?? observedAt)) return;
        var latest = await Latest(provider).ToListAsync(ct);
        var previous = latest.ToDictionary(x => x.Model);
        foreach (var model in incoming.Keys.Union(previous.Keys))
        {
            var json = incoming.GetValueOrDefault(model);
            var old = previous.GetValueOrDefault(model)?.TariffJson;
            if (old == json || old is not null && json is not null &&
                JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(old), JsonSerializer.Deserialize<JsonElement>(json))) continue;
            db.ModelPrices.Add(new ModelPriceVersion { Id = Guid.NewGuid(), Provider = provider, Model = model,
                TariffJson = json, ObservedAt = observedAt });
        }
        if (refresh is null) db.ModelPriceRefreshes.Add(new ModelPriceRefresh { Provider = provider, CheckedAt = observedAt });
        else refresh.CheckedAt = observedAt;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private IQueryable<ModelPriceVersion> Latest(string provider) =>
        db.ModelPrices.AsNoTracking().Where(x => x.Provider == provider &&
            !db.ModelPrices.Any(newer => newer.Provider == provider && newer.Model == x.Model && newer.ObservedAt > x.ObservedAt));

    public async Task<IReadOnlyList<ModelDescriptor>> WithFundingAsync(string baseUrl, Guid? profileId, IReadOnlyList<ModelDescriptor> models, CancellationToken ct,
        LlmProviderType previewType = LlmProviderType.Custom)
    {
        var prices = await WithPricesAsync(baseUrl, models, ct);
        var profile = profileId.HasValue ? await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == profileId && x.BaseUrl == baseUrl, ct) : null;
        var owned = InferenceChargeRoute.IsOwned(configuration, profile ?? new LlmProviderProfile { BaseUrl = baseUrl, ProviderType = previewType });
        var enabled = owned || prices.Count == 0 ? [] : await db.LlmProviderProfiles.AsNoTracking().Where(x => x.IsEnabled && x.Id != profileId).OrderBy(x => x.Name).ToListAsync(ct);
        var locals = enabled.Where(x => InferenceBudgetService.LocalCandidate(configuration, x)).Select(x => $"{x.Name} · {x.DefaultChatModel}").ToArray();
        var result = new List<ModelDescriptor>(prices.Count);
        foreach (var model in prices)
        {
            var terms = profile != null && !owned ? InferenceChargeRoute.Find(configuration, profile, model.Id) : null;
            if (!owned && terms == null && profile != null && model.ListPrice != null && agentPricing != null)
                terms = await agentPricing.QuoteAsync(db, profile, model.Id, ct);
            result.Add(model with { Biller = Resolve(baseUrl), MaximumChargeUsd = terms?.MaximumUsd, TermsExpireAt = terms?.ValidUntil, LocalAlternatives = locals,
                FundingStatus = owned ? "Owned" : terms == null ? "NeedsMaximum" : terms.AgentTextOnly ? "BoundedText" : "Bounded" });
        }
        return result;
    }

    public async Task<IReadOnlyList<ModelDescriptor>> WithPricesAsync(string baseUrl, IReadOnlyList<ModelDescriptor> models, CancellationToken ct)
    {
        if (models.Count == 0) return models;
        if (Resolve(baseUrl) is not { } provider)
            return models.Select(x => x with { PriceStatus = "UnsupportedRoute" }).ToList();
        var refresh = await db.ModelPriceRefreshes.AsNoTracking().SingleOrDefaultAsync(x => x.Provider == provider, ct);
        if (refresh is null) return models.Select(x => x with { PriceStatus = "CatalogPending" }).ToList();
        var names = models.Select(x => x.Id).Distinct().ToArray();
        var prices = await Latest(provider).Where(x => names.Contains(x.Model)).ToDictionaryAsync(x => x.Model, ct);
        return models.Select(x =>
        {
            var version = prices.GetValueOrDefault(x.Id);
            var json = version?.TariffJson;
            var price = ModelsDevTariff.Read(json)?.Preview(refresh.CheckedAt);
            return x with { ListPrice = price, RateObservedAt = version?.ObservedAt, PriceStatus = price is not null ? "Listed" : json is null ? "NoListedRate" : "UnsupportedRate" };
        }).ToList();
    }
}
