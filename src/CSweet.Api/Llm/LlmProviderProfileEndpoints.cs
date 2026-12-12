using CSweet.Application.Setup;
using CSweet.Infrastructure.Setup;
using CSweet.AI.Providers;
using CSweet.Application.Llm;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;

namespace CSweet.Api.Llm;

public static class LlmProviderProfileEndpoints
{
    public static IEndpointRouteBuilder MapLlmProviderProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/llm-provider-profiles");

        var migration = group.MapGroup("/agent-migration").RequireAuthorization("PluginAdministration");
        migration.MapGet("", async (AgentInstallationConfigurationService configurations, CancellationToken ct) =>
            Results.Ok(await configurations.ListMigrationCandidatesAsync(ct)));
        migration.MapPost("", async (MigrateAgentProvidersRequest request,
            AgentInstallationConfigurationService configurations, CancellationToken ct) =>
        {
            try { return Results.Ok(await configurations.MigrateProvidersAsync(request, ct)); }
            catch (AgentConfigurationConflictException ex) { return Results.Conflict(new { message = ex.Message }); }
            catch (AgentInstallationException ex) { return Results.BadRequest(new { message = ex.Message }); }
        });
        group.MapGet("/usage/summary", async (
            ILlmTokenUsageService usageService,
            CancellationToken cancellationToken) =>
        {
            return Results.Ok(await usageService.GetSummaryAsync(cancellationToken));
        });

        group.MapPost("", async (
            CreateLlmProviderProfileRequest request,
            ILlmProviderProfileService providerService,
            CancellationToken cancellationToken) =>
        {
            var result = await providerService.CreateAsync(request, cancellationToken);
            return result.Succeeded
                ? Results.Created($"/api/llm-provider-profiles/{result.Profile!.Id}", result.Profile)
                : Results.BadRequest(result);
        });

        group.MapPost("/discover-local", async (
            ILocalLlmProviderDiscoveryService discoveryService,
            CancellationToken cancellationToken) =>
        {
            return Results.Ok(await discoveryService.DiscoverAsync(cancellationToken));
        });

        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdateLlmProviderProfileRequest request,
            ILlmProviderProfileService providerService,
            CSweet.Infrastructure.Persistence.CSweetDbContext db,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var result = await providerService.UpdateAsync(id, request, cancellationToken);
            if (result.Succeeded && request.IsEnabled)
                await new InferenceBudgetService(db, configuration).RecoverProviderWaitsAsync(id, DateTimeOffset.UtcNow, cancellationToken);
            return result.Succeeded
                ? Results.Ok(result)
                : ToProviderActionError(result);
        });

        group.MapDelete("/{id:guid}", async (
            Guid id,
            ILlmProviderProfileService providerService,
            CancellationToken cancellationToken) =>
        {
            var result = await providerService.DeleteAsync(id, cancellationToken);
            return result.Succeeded
                ? Results.Ok(result)
                : ToProviderActionError(result);
        });

        group.MapPost("/model-catalog/reasoning", async (InspectReasoningRequest request,
            CSweet.Infrastructure.Persistence.CSweetDbContext db, ILlmProviderSecretStore secrets,
            OpenAiCompatibleProviderClient client, CancellationToken token) =>
        {
            if (request.Connection == null || string.IsNullOrWhiteSpace(request.Model) ||
                !TryCreateProviderPreview(request.Connection, out var profile, out _)) return Results.BadRequest();
            var key = request.Connection.ApiKey;
            if (request.ProfileId is Guid id && string.IsNullOrEmpty(key))
            {
                var saved = await db.LlmProviderProfiles.FindAsync([id], token);
                if (saved == null || saved.ProviderType != profile.ProviderType ||
                    saved.BaseUrl != profile.BaseUrl) return Results.BadRequest();
                if (saved.ApiKeySecretName is { } name) key = await secrets.GetAsync(name, token);
            }
            try
            {
                var result = await client.InspectReasoningAsync(profile, request.Model, key ?? "", token);
                return result == null ? Results.NoContent() : Results.Ok(result);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
            {
                return Results.NoContent();
            }
        }).RequireAuthorization("PluginAdministration");

        group.MapPost("/model-catalog/preview", async (
            PreviewModelCatalogRequest request,
            OpenAiCompatibleProviderClient providerClient,
            ModelsDevCatalog prices,
            CancellationToken cancellationToken) =>
        {
            if (!TryCreateProviderPreview(request, out var profile, out var validationResponse))
            {
                return Results.Ok(validationResponse);
            }

            try
            {
                var apiKey = request.ApiKey ?? string.Empty;
                var (baseUrl, models) = await providerClient.DiscoverApiBaseAsync(profile, apiKey, cancellationToken);
                return Results.Ok(new PreviewModelCatalogResponse(
                    true,
                    null,
                    models.Count == 0
                        ? "Connected, but the provider did not return any models."
                        : $"Found {models.Count} model(s).",
                    await prices.WithFundingAsync(baseUrl, null, models, cancellationToken, profile.ProviderType))
                    { ResolvedBaseUrl = baseUrl });
            }
            catch (LlmProviderHttpException ex)
            {
                return Results.Ok(new PreviewModelCatalogResponse(
                    false,
                    "provider_http_error",
                    ex.Message,
                    []));
            }
            catch (UriFormatException)
            {
                return Results.Ok(new PreviewModelCatalogResponse(
                    false,
                    "invalid_base_url",
                    "Enter a valid HTTP or HTTPS base URL.",
                    []));
            }
            catch (HttpRequestException)
            {
                return Results.Ok(new PreviewModelCatalogResponse(
                    false,
                    "provider_unreachable",
                    "Could not connect to the provider at this base URL.",
                    []));
            }
            catch (TaskCanceledException)
            {
                return Results.Ok(new PreviewModelCatalogResponse(
                    false,
                    "provider_timeout",
                    "Timed out while connecting to the provider.",
                    []));
            }
        });

        group.MapGet("", async (
            ILlmProviderProfileService providerService,
            CancellationToken cancellationToken) =>
        {
            return Results.Ok(await providerService.ListAsync(cancellationToken));
        });

        group.MapGet("/{id:guid}", async (
            Guid id,
            ILlmProviderProfileService providerService,
            CancellationToken cancellationToken) =>
        {
            var profile = await providerService.GetAsync(id, cancellationToken);
            return profile is null ? Results.NotFound() : Results.Ok(profile);
        });

        group.MapGet("/{id:guid}/models", async (
            Guid id,
            ILlmProviderProfileService providerService,
            IModelCatalogClient modelCatalogClient,
            ModelsDevCatalog prices,
            CancellationToken cancellationToken) =>
        {
            var profile = await providerService.GetAsync(id, cancellationToken);
            if (profile is null)
            {
                return Results.NotFound();
            }

            try
            {
                var models = await modelCatalogClient.ListModelsAsync(id, cancellationToken);
                return Results.Ok(new PreviewModelCatalogResponse(
                    true,
                    null,
                    models.Count == 0
                        ? "Connected, but the provider did not return any models."
                        : $"Found {models.Count} model(s).",
                    await prices.WithFundingAsync(profile.BaseUrl, id, models, cancellationToken)));
            }
            catch (LlmProviderHttpException ex)
            {
                return Results.Ok(new PreviewModelCatalogResponse(false, "provider_http_error", ex.Message, []));
            }
            catch (HttpRequestException)
            {
                return Results.Ok(new PreviewModelCatalogResponse(false, "provider_unreachable", "Could not connect to this provider.", []));
            }
            catch (TaskCanceledException)
            {
                return Results.Ok(new PreviewModelCatalogResponse(false, "provider_timeout", "Timed out while loading models.", []));
            }
        });

        group.MapPost("/{id:guid}/test", async (
            Guid id,
            ILlmProviderProfileService providerService,
            CancellationToken cancellationToken) =>
        {
            var result = await providerService.TestAsync(id, cancellationToken);
            return result.FailureMessage == "Provider profile was not found."
                ? Results.NotFound(result)
                : Results.Ok(result);
        });

        return endpoints;
    }

    private static IResult ToProviderActionError(LlmProviderProfileActionResponse result)
    {
        return result.ErrorCode switch
        {
            "provider_profile_not_found" => Results.NotFound(result),
            "default_provider_replacement_required" => Results.Conflict(result),
            _ => Results.BadRequest(result)
        };
    }

    private static bool TryCreateProviderPreview(
        PreviewModelCatalogRequest request,
        out LlmProviderProfile profile,
        out PreviewModelCatalogResponse response)
    {
        profile = new LlmProviderProfile();

        if (!Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            response = new PreviewModelCatalogResponse(
                false,
                "invalid_base_url",
                "Enter a valid HTTP or HTTPS base URL.",
                []);
            return false;
        }

        if (!request.ProviderType.UsesOpenAiCompatibleApi())
        {
            response = new PreviewModelCatalogResponse(
                false,
                "unsupported_provider_type",
                "Model discovery is available for OpenAI-compatible providers.",
                []);
            return false;
        }

        profile = new LlmProviderProfile
        {
            Id = Guid.NewGuid(),
            Name = "Provider preview",
            ProviderType = request.ProviderType,
            BaseUrl = request.BaseUrl.Trim(),
            DefaultChatModel = string.Empty,
            IsEnabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        response = new PreviewModelCatalogResponse(true, null, null, []);
        return true;
    }

}
