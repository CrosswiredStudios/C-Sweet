using CSweet.AI.Providers;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Setup;

namespace CSweet.Infrastructure.Llm;

public sealed class LlmProviderProfileService : ILlmProviderProfileService
{
    private readonly CSweetDbContext _dbContext;
    private readonly ILlmProviderSecretStore _secretStore;
    private readonly ILlmConnectionTester _connectionTester;

    public LlmProviderProfileService(
        CSweetDbContext dbContext,
        ILlmProviderSecretStore secretStore,
        ILlmConnectionTester connectionTester)
    {
        _dbContext = dbContext;
        _secretStore = secretStore;
        _connectionTester = connectionTester;
    }

    public async Task<LlmProviderProfileActionResponse> CreateAsync(
        CreateLlmProviderProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginDefaultMutationAsync(cancellationToken);
        if (ReasoningCapabilityResolver.Validate(request.ProviderType, request.Reasoning) is { } error)
            return Failure("invalid_reasoning", error);
        var validationFailure = Validate(request.Name, request.BaseUrl, request.MaximumConcurrentRequests);
        if (validationFailure is not null)
        {
            return validationFailure;
        }

        var now = DateTimeOffset.UtcNow;
        var profileId = Guid.NewGuid();
        string? apiKeySecretName = null;

        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            apiKeySecretName = $"llm-provider-profiles/{profileId}/api-key";
            await _secretStore.StoreAsync(apiKeySecretName, request.ApiKey, cancellationToken);
        }

        var profile = new LlmProviderProfile
        {
            Id = profileId,
            Name = request.Name.Trim(),
            ProviderType = request.ProviderType,
            BaseUrl = request.BaseUrl.Trim(),
            ApiKeySecretName = apiKeySecretName,
            DefaultChatModel = request.DefaultChatModel.Trim(),
            ReasoningSettingsJson = request.Reasoning == null ? null : System.Text.Json.JsonSerializer.Serialize(request.Reasoning),
            DefaultEmbeddingModel = string.IsNullOrWhiteSpace(request.DefaultEmbeddingModel)
                ? null
                : request.DefaultEmbeddingModel.Trim(),
            ContextWindowTokens = request.ContextWindowTokens,
            MaxOutputTokens = request.MaxOutputTokens,
            MaximumConcurrentRequests = request.MaximumConcurrentRequests,
            SupportsStreaming = request.SupportsStreaming,
            SupportsToolCalling = request.SupportsToolCalling,
            SupportsStructuredOutput = request.SupportsStructuredOutput,
            SupportsVision = request.SupportsVision,
            IsEnabled = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        _dbContext.LlmProviderProfiles.Add(profile);
        _dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            EventType = "llm_provider_profile.created",
            EntityType = nameof(LlmProviderProfile),
            EntityId = profile.Id,
            Summary = $"LLM provider profile created: {profile.Name}",
            CreatedAt = now
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return new LlmProviderProfileActionResponse(true, null, null, profile.ToResponse());
    }

    public async Task<LlmProviderProfileActionResponse> UpdateAsync(
        Guid providerProfileId,
        UpdateLlmProviderProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginDefaultMutationAsync(cancellationToken);
        if (ReasoningCapabilityResolver.Validate(request.ProviderType, request.Reasoning) is { } error)
            return Failure("invalid_reasoning", error);
        var validationFailure = Validate(request.Name, request.BaseUrl, request.MaximumConcurrentRequests);
        if (validationFailure is not null)
        {
            return validationFailure;
        }

        var profile = await _dbContext.LlmProviderProfiles
            .SingleOrDefaultAsync(x => x.Id == providerProfileId, cancellationToken);

        if (profile is null)
        {
            return Failure("provider_profile_not_found", "Provider profile was not found.");
        }

        if (!request.IsEnabled && await RequiresReplacementAsync(profile.Id, cancellationToken))
            return Failure("default_provider_replacement_required", "Select another enabled default provider and model before disabling this provider.");
        if (profile.IsEnabled && string.IsNullOrWhiteSpace(request.DefaultChatModel) &&
            await _dbContext.SystemConfigurations.AnyAsync(x => x.DefaultChatProviderId == profile.Id, cancellationToken))
            return Failure("default_model_required", "Choose a model for the default provider before saving.");

        var engineChanged = profile.ProviderType != request.ProviderType;
        var connectionChanged =
            profile.ProviderType != request.ProviderType ||
            !string.Equals(profile.BaseUrl, request.BaseUrl.Trim(), StringComparison.Ordinal) ||
            !string.Equals(profile.DefaultChatModel, request.DefaultChatModel.Trim(), StringComparison.Ordinal) ||
            !string.Equals(profile.DefaultEmbeddingModel, NormalizeOptional(request.DefaultEmbeddingModel), StringComparison.Ordinal) ||
            request.ReplaceApiKey;

        var previousSecret = profile.ApiKeySecretName;
        if (request.ReplaceApiKey)
        {
            if (string.IsNullOrWhiteSpace(request.ApiKey))
            {
                profile.ApiKeySecretName = null;
            }
            else
            {
                // A replacement credential may belong to a different billing account. Supplier terms bind to the saved reference.
                profile.ApiKeySecretName = $"llm-provider-profiles/{profile.Id}/api-key-{Guid.NewGuid():N}";
                await _secretStore.StoreAsync(profile.ApiKeySecretName, request.ApiKey, cancellationToken);
            }
        }

        var now = DateTimeOffset.UtcNow;
        profile.Name = request.Name.Trim();
        profile.ProviderType = request.ProviderType;
        profile.BaseUrl = request.BaseUrl.Trim();
        profile.DefaultChatModel = request.DefaultChatModel.Trim();
        if (request.Reasoning != null)
            profile.ReasoningSettingsJson = System.Text.Json.JsonSerializer.Serialize(request.Reasoning);
        else if (engineChanged)
            profile.ReasoningSettingsJson = null;
        profile.DefaultEmbeddingModel = NormalizeOptional(request.DefaultEmbeddingModel);
        profile.ContextWindowTokens = request.ContextWindowTokens;
        profile.MaxOutputTokens = request.MaxOutputTokens;
        if (request.MaximumConcurrentRequests is { } maximumConcurrentRequests)
            profile.MaximumConcurrentRequests = maximumConcurrentRequests;
        profile.SupportsStreaming = request.SupportsStreaming;
        profile.SupportsToolCalling = request.SupportsToolCalling;
        profile.SupportsStructuredOutput = request.SupportsStructuredOutput;
        profile.SupportsVision = request.SupportsVision;
        profile.IsEnabled = request.IsEnabled;
        profile.UpdatedAt = now;

        if (connectionChanged)
        {
            profile.LastSuccessfulConnectionAt = null;
        }

        if (!profile.IsEnabled)
        {
            await ClearDefaultReferencesAsync(profile.Id, cancellationToken);
        }

        _dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            EventType = "llm_provider_profile.updated",
            EntityType = nameof(LlmProviderProfile),
            EntityId = profile.Id,
            Summary = $"LLM provider profile updated: {profile.Name}",
            CreatedAt = now
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (connectionChanged && await _dbContext.SystemConfigurations.AnyAsync(x => x.DefaultChatProviderId == profile.Id, cancellationToken))
            await WakePendingHiringAsync(profile.Id, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        if (request.ReplaceApiKey && previousSecret != null && previousSecret != profile.ApiKeySecretName &&
            (transaction is not null || _dbContext.Database.CurrentTransaction == null))
            await _secretStore.DeleteAsync(previousSecret, CancellationToken.None);

        return new LlmProviderProfileActionResponse(true, null, null, profile.ToResponse());
    }

    public async Task<LlmProviderProfileActionResponse> DeleteAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginDefaultMutationAsync(cancellationToken);
        var profile = await _dbContext.LlmProviderProfiles
            .SingleOrDefaultAsync(x => x.Id == providerProfileId, cancellationToken);

        if (profile is null)
        {
            return Failure("provider_profile_not_found", "Provider profile was not found.");
        }

        if (await RequiresReplacementAsync(profile.Id, cancellationToken))
            return Failure("default_provider_replacement_required", "Select another enabled default provider and model before deleting this provider.");

        var now = DateTimeOffset.UtcNow;
        await ClearDefaultReferencesAsync(profile.Id, cancellationToken);

        if (!string.IsNullOrWhiteSpace(profile.ApiKeySecretName))
        {
            await _secretStore.DeleteAsync(profile.ApiKeySecretName, cancellationToken);
        }

        var tests = await _dbContext.ModelCapabilityTests
            .Where(x => x.ProviderProfileId == profile.Id)
            .ToListAsync(cancellationToken);

        _dbContext.ModelCapabilityTests.RemoveRange(tests);
        _dbContext.LlmProviderProfiles.Remove(profile);
        _dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            EventType = "llm_provider_profile.deleted",
            EntityType = nameof(LlmProviderProfile),
            EntityId = profile.Id,
            Summary = $"LLM provider profile deleted: {profile.Name}",
            CreatedAt = now
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return new LlmProviderProfileActionResponse(true, null, "Provider profile deleted.");
    }

    public async Task<IReadOnlyList<LlmProviderProfileResponse>> ListAsync(CancellationToken cancellationToken = default)
    {
        var profiles = await _dbContext.LlmProviderProfiles
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

        return profiles.Select(x => x.ToResponse()).ToList();
    }

    public async Task<LlmProviderProfileResponse?> GetAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken = default)
    {
        var profile = await _dbContext.LlmProviderProfiles
            .SingleOrDefaultAsync(x => x.Id == providerProfileId, cancellationToken);

        return profile?.ToResponse();
    }

    public Task<ModelCapabilityTestResult> TestAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken = default)
    {
        return _connectionTester.TestAsync(providerProfileId, cancellationToken);
    }

    public async Task<LlmProviderProfileActionResponse> SetDefaultChatProviderAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginDefaultMutationAsync(cancellationToken);
        var profile = await _dbContext.LlmProviderProfiles
            .SingleOrDefaultAsync(x => x.Id == providerProfileId, cancellationToken);

        if (profile is null)
        {
            return Failure("provider_profile_not_found", "Provider profile was not found.");
        }

        if (!profile.IsEnabled)
        {
            return Failure("provider_profile_disabled", "Provider profile must be enabled before it can be selected.");
        }

        if (string.IsNullOrWhiteSpace(profile.DefaultChatModel))
            return Failure("default_model_required", "Choose a model for this provider before making it the default.");

        var hasSuccessfulChatTest = await _dbContext.ModelCapabilityTests
            .AnyAsync(x => x.ProviderProfileId == providerProfileId && (x.ChatSucceeded || x.ConnectionSucceeded && x.GenerationDeferred), cancellationToken);

        if (!hasSuccessfulChatTest)
        {
            return Failure("successful_chat_test_required", "Provider profile must have a successful chat capability test.");
        }

        var configuration = await _dbContext.SystemConfigurations
            .OrderBy(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        if (configuration is null)
        {
            configuration = new SystemConfiguration
            {
                Id = Guid.NewGuid(),
                IsFirstRunComplete = false,
                CreatedAt = now,
                UpdatedAt = now
            };

            _dbContext.SystemConfigurations.Add(configuration);
        }

        configuration.DefaultChatProviderId = providerProfileId;
        configuration.UpdatedAt = now;

        _dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            EventType = "setup.default_chat_provider.selected",
            EntityType = nameof(LlmProviderProfile),
            EntityId = providerProfileId,
            Summary = $"Default chat provider selected: {profile.Name}",
            CreatedAt = now
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        await WakePendingHiringAsync(providerProfileId, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return new LlmProviderProfileActionResponse(true, null, null, profile.ToResponse());
    }

    private static LlmProviderProfileActionResponse Failure(string errorCode, string message)
    {
        return new LlmProviderProfileActionResponse(false, errorCode, message);
    }

    private async Task<bool> RequiresReplacementAsync(Guid provider, CancellationToken token) =>
        await _dbContext.SystemConfigurations.AnyAsync(x => x.DefaultChatProviderId == provider, token) &&
        await _dbContext.LlmProviderProfiles.AnyAsync(x => x.Id != provider, token);

    private async Task WakePendingHiringAsync(Guid provider, CancellationToken token)
    {
        // Persist schedule invalidation in the same transaction as the selected pair.
        // It is a wake hint; the Chief and hiring service must recheck current authority.
        var installations = await _dbContext.WorkforcePlans.AsNoTracking().Where(plan => plan.Status == ProposalStatus.Pending &&
                plan.FulfilledHeadcount < plan.Headcount && plan.ManualSelectionRequestedAt == null &&
                _dbContext.CoreOrganizationUsers.Any(chief => chief.OrganizationId == plan.OrganizationId && chief.IsActive &&
                    chief.AgentInstallationId == plan.RequestingInstallationId && _dbContext.LeadershipAssignments.Any(role =>
                        role.OrganizationId == plan.OrganizationId && role.OrganizationUserId == chief.Id && role.EndsAt == null &&
                        role.PositionKey == LeadershipPositionKeys.ChiefOfStaff)))
            .Select(x => x.RequestingInstallationId).Distinct().ToListAsync(token);
        foreach (var page in installations.Chunk(100))
            await new AgentAttentionInvalidationService(_dbContext, TimeProvider.System).InvalidateAsync(page,
                "llm.default-selection-changed", provider, token);
    }

    private async Task<IDbContextTransaction?> BeginDefaultMutationAsync(CancellationToken token)
    {
        var transaction = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction is null
            ? await _dbContext.Database.BeginTransactionAsync(token) : null;
        if (_dbContext.Database.IsNpgsql())
            await _dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('csweet.llm-default-selection', 0))", token);
        return transaction;
    }

    private async Task ClearDefaultReferencesAsync(
        Guid providerProfileId,
        CancellationToken cancellationToken)
    {
        var configurations = await _dbContext.SystemConfigurations
            .Where(x => x.DefaultChatProviderId == providerProfileId || x.DefaultEmbeddingProviderId == providerProfileId)
            .ToListAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        foreach (var configuration in configurations)
        {
            if (configuration.DefaultChatProviderId == providerProfileId)
            {
                configuration.DefaultChatProviderId = null;
            }

            if (configuration.DefaultEmbeddingProviderId == providerProfileId)
            {
                configuration.DefaultEmbeddingProviderId = null;
            }

            configuration.UpdatedAt = now;
        }
    }

    private static LlmProviderProfileActionResponse? Validate(
        string name,
        string baseUrl,
        int? maximumConcurrentRequests)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Failure("validation_error", "Provider name is required.");
        }

        if (!IsValidBaseUrl(baseUrl))
        {
            return Failure("invalid_base_url", "Provider base URL must be an absolute HTTP or HTTPS URL.");
        }

        if (maximumConcurrentRequests is < 1)
        {
            return Failure("validation_error", "Maximum concurrent requests must be at least 1.");
        }

        return null;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static bool IsValidBaseUrl(string baseUrl)
    {
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https";
    }
}
