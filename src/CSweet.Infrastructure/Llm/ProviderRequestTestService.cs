using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.AI.Providers;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CSweet.Infrastructure.Llm;

public sealed class ProviderRequestTestService(CSweetDbContext db, HttpClient http, ILlmProviderSecretStore secrets, IConfiguration config)
{
    public const string Invocation = "provider-request-test";
    private readonly InferenceBudgetService finance = new(db, config);
    private sealed record Reviewed(LlmProviderProfile Profile, ModelPriceVersion Price, decimal Maximum);

    public async Task<List<ProviderTestProject>> ProjectsAsync(Guid org, Guid actor, CancellationToken ct)
    {
        await InferenceBudgetService.RequireTestCeoAsync(db, org, actor, ct);
        return await db.Workstreams.BusinessProjects().AsNoTracking().Where(x => x.OrganizationId == org &&
            x.Status != Domain.Core.WorkstreamStatus.Completed && x.Status != Domain.Core.WorkstreamStatus.Cancelled && x.Status != Domain.Core.WorkstreamStatus.Blocked)
            .OrderBy(x => x.Name).Select(x => new ProviderTestProject(x.Id, x.Name)).ToListAsync(ct);
    }

    private async Task<Reviewed> ReviewAsync(Guid org, Guid actor, Guid provider, CancellationToken ct)
    {
        await InferenceBudgetService.RequireTestCeoAsync(db, org, actor, ct);
        var profile = await db.LlmProviderProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == provider, ct);
        if (profile == null || !DeepSeekTestTariff.Direct(profile)) throw new InvalidOperationException("Choose an enabled direct DeepSeek account.");
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        if (!await db.ModelPriceRefreshes.AnyAsync(x => x.Provider == "deepseek" && x.CheckedAt >= cutoff, ct))
            throw new InvalidOperationException("A recent Models.dev price check is required.");
        var price = await db.ModelPrices.AsNoTracking().Where(x => x.Provider == "deepseek" && x.Model == profile.DefaultChatModel && x.ObservedAt <= DateTimeOffset.UtcNow)
            .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("The selected model has no listed price.");
        using var response = await http.GetAsync(DeepSeekTestTariff.PricingUrl, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("DeepSeek’s pricing page is unavailable. Try again later.");
        var maximum = DeepSeekTestTariff.Maximum(price.Model, price.TariffJson, await response.Content.ReadAsStringAsync(ct));
        return new(profile, price, maximum);
    }

    public async Task<ProviderTestQuote> QuoteAsync(Guid org, Guid actor, Guid project, Guid provider, CancellationToken ct)
    {
        var terms = await ReviewAsync(org, actor, provider, ct);
        return await finance.TestQuoteAsync(org, actor, project, terms.Profile, terms.Price, terms.Maximum, ct);
    }

    public async Task<bool> PlanAsync(Guid org, Guid actor, Guid project, Guid provider, ProviderTestPlan plan, CancellationToken ct)
    {
        var terms = await ReviewAsync(org, actor, provider, ct);
        await finance.SetTestPlanAsync(org, actor, project, terms.Profile, terms.Price, terms.Maximum, plan, ct);
        return true;
    }

    public async Task<ProviderTestResult> RunAsync(Guid org, Guid actor, Guid project, Guid provider, ProviderTestApproval approval, CancellationToken ct)
    {
        var terms = await ReviewAsync(org, actor, provider, ct);
        var started = await finance.StartTestAsync(org, actor, project, terms.Profile, terms.Price, terms.Maximum, approval, ct);
        var call = await db.AgentRunLogs.SingleAsync(x => x.Id == approval.RequestId && x.OrganizationId == org && x.EmployeeId == actor, ct);
        if (!started)
        {
            var prior = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org && x.FallbackFromReceiptId == call.Id, ct) ?? call;
            return new(prior.Id, prior.Status, "This request was already recorded.") { HasProviderReceipt = prior.ProviderStartedAt.HasValue };
        }
        var profile = terms.Profile;
        var fallback = new BudgetFallbackAttempt(FallbackModelRequirements.Text);
        using var attempt = fallback.Enter(call.Id);
        // Read the credential through the same saved provider account as normal requests.
        try
        {
            var key = await KeyAsync(profile, ct);
            try
            {
                await finance.ReserveAsync(call.Id, profile, terms.Price.Model,
                    new(terms.Maximum, terms.Price.Id, DateTimeOffset.UtcNow.AddMinutes(2)) { RequireCurrentTariff = true }, ct);
            }
            catch (InferenceBudgetException ex)
            {
                call.CompletedAt = DateTimeOffset.UtcNow;
                call.Status = "WaitingForBudget";
                call.FailureMessage = ex.Message;
                if (fallback.Route is not {} local)
                {
                    await db.SaveChangesAsync(ct);
                    return new(call.Id, call.Status, ex.Message);
                }
                profile = await db.LlmProviderProfiles.AsNoTracking().SingleAsync(x => x.Id == local.Profile, ct);
                if (!InferenceBudgetService.LocalCandidate(config, profile) || local.Fingerprint != ProviderDispatchConfiguration.Fingerprint(profile))
                    throw new InvalidOperationException("The local provider changed. Review the request again.");
                await finance.ValidateLocalRouteAsync(local, org, actor, null, FallbackModelRequirements.Text, ct);
                key = await KeyAsync(profile, ct);
                call = new AgentRunLog { Id = Guid.NewGuid(), OrganizationId = org, EmployeeId = actor, WorkstreamId = project,
                    ProviderProfileId = profile.Id, Model = local.Model, StartedAt = DateTimeOffset.UtcNow, Status = "Pending",
                    MeasurementKind = "ProviderAttempt", AttributionKind = "Project", InvocationKind = Invocation,
                    FallbackFromReceiptId = approval.RequestId, FallbackPreferenceId = local.Preference, ConfigurationDigest = approval.ReviewKey };
                db.AgentRunLogs.Add(call);
            }
            var reservation = call.FallbackFromReceiptId.HasValue ? null : await db.InferenceSpends.AsNoTracking()
                .SingleAsync(x => x.OrganizationId == org && x.RunLogId == call.Id, ct);
            call.ProviderStartedAt = reservation?.ReservedAt ?? DateTimeOffset.UtcNow;
            call.Status = "Running";
            await db.SaveChangesAsync(ct);
            var baseUrl = profile.BaseUrl.TrimEnd('/');
            if (DeepSeekTestTariff.Direct(profile) && new Uri(baseUrl).AbsolutePath == "/") baseUrl += "/v1";
            using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions");
            var body = new Dictionary<string, object> { ["model"] = call.Model!, ["messages"] = new[] { new { role = "user", content = DeepSeekTestTariff.Prompt } },
                ["max_tokens"] = DeepSeekTestTariff.OutputTokens, ["stream"] = false };
            if (DeepSeekTestTariff.Direct(profile)) body["thinking"] = new { type = "disabled" };
            request.Content = JsonContent.Create(body);
            if (key != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Provider returned HTTP {(int)response.StatusCode}. Review its usage evidence before retrying.");
            using var data = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = data.RootElement;
            if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()) || id.GetString()!.Length > 200 ||
                !root.TryGetProperty("model", out var billedModel) || billedModel.GetString() != call.Model ||
                !root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("The provider response could not be matched to this model and request.");
            static int? Count(JsonElement item, string field) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(field, out var n) &&
                n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) && count >= 0 ? count : null;
            var input = Count(usage, "prompt_tokens");
            var output = Count(usage, "completion_tokens");
            var cached = Count(usage, "prompt_cache_hit_tokens") ??
                (usage.TryGetProperty("prompt_tokens_details", out var details) ? Count(details, "cached_tokens") : null);
            var miss = Count(usage, "prompt_cache_miss_tokens");
            var reasoning = usage.TryGetProperty("completion_tokens_details", out var completion) ? Count(completion, "reasoning_tokens") : null;
            if (input == null || output == null || cached > input || reasoning > output ||
                DeepSeekTestTariff.Direct(profile) && (cached == null || miss == null || (long)cached + miss != input ||
                input > DeepSeekTestTariff.ContextTokens || output > DeepSeekTestTariff.OutputTokens))
                throw new InvalidOperationException("The provider returned incomplete or inconsistent usage. The receipt needs review.");
            call.ReportedInputTokens = call.TokenInputCount = input;
            call.ReportedOutputTokens = call.TokenOutputCount = output;
            call.TokenCachedInputCount = cached;
            call.TokenReasoningCount = reasoning;
            var confirmedPrice = true;
            if (reservation != null)
            {
                var settled = await finance.AcceptSupplierReceiptAsync(org, profile.Id, reservation.Id,
                    new(id.GetString()!, call.Model!, input.Value, output.Value, cached, reasoning), ct);
                confirmedPrice = settled.HasValue;
            }
            call.Status = "Completed";
            call.CompletedAt = DateTimeOffset.UtcNow;
            call.DurationMs = (long)(call.CompletedAt.Value - call.ProviderStartedAt.Value).TotalMilliseconds;
            await db.SaveChangesAsync(ct);
            var message = $"{profile.Name} returned its token usage.";
            if (!confirmedPrice) message += " The maximum remains reserved until the final price is confirmed.";
            return new(call.Id, call.Status, message) { HasProviderReceipt = true };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException)
        {
            call.Status = "NeedsReview";
            call.FailureMessage = ex is InvalidOperationException ? ex.Message : "The provider’s final response could not be confirmed.";
            call.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            return new(call.Id, call.Status, call.FailureMessage) { HasProviderReceipt = call.ProviderStartedAt.HasValue };
        }
    }

    private async Task<string?> KeyAsync(LlmProviderProfile profile, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(profile.ApiKeySecretName) ? null : await secrets.GetAsync(profile.ApiKeySecretName, ct);
        if (DeepSeekTestTariff.Direct(profile) && string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("This provider needs a saved API key.");
        return key;
    }
}
