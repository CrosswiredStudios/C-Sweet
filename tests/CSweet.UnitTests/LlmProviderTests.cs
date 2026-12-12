using System.Net;
using System.Text.Json;
using CSweet.AI.Providers;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.Configuration;

namespace CSweet.UnitTests;

public partial class LlmProviderTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("", "/v1", "/v1/models")]
    [InlineData("", "", "/v1/models,/models")]
    [InlineData("/proxy/custom", "/proxy/custom", "/proxy/custom/models")]
    public async Task CustomProviderDiscoveryRoutesChiefReplyToSelectedApiBase(
        string enteredPath, string apiPath, string expectedDiscovery)
    {
        const string origin = "http://studio.test:8000";
        using var fixture = new PlatformLlmCapabilityHandlerTests.FirstSpendFixture();
        var profile = fixture.Paid;
        profile.ProviderType = LlmProviderType.Custom;
        profile.BaseUrl = origin + enteredPath;
        var requests = new List<string>();
        using var http = new HttpClient(new StubHttpMessageHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            // Basalt serves the catalogue at both paths even though chat requires /v1.
            return Task.FromResult(path == "/models" || path == apiPath + "/models"
                ? JsonResponse(new { data = new[] { new { id = profile.DefaultChatModel } } })
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        var catalog = await new OpenAiCompatibleProviderClient(http).DiscoverApiBaseAsync(profile, "", default);
        Assert.Equal(expectedDiscovery.Split(','), requests);
        Assert.Equal(profile.DefaultChatModel, Assert.Single(catalog.Models).Id);
        profile.BaseUrl = catalog.BaseUrl;

        await fixture.InitializeAsync(verified: false, explicitZeroLimits: false, chiefOfStaff: true);
        var job = await fixture.StartAsync(CSweet.Api.Chat.AgentChatEvents.UserMessageReceivedEvent);
        Assert.Equal(origin + apiPath + "/chat/completions", Assert.Single(fixture.Requests).AbsoluteUri);
        await using var db = fixture.Open();
        Assert.Equal(AgentWorkStatus.Completed, (await db.AgentWorkItems.SingleAsync(w => w.Id == job)).Status);
        Assert.Equal("Completed", (await db.AgentRunLogs.SingleAsync(r => r.AgentWorkItemId == job)).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task InvalidConcurrencyIsRejectedOnCreateAndUpdate(int concurrency)
    {
        await using var db = CreateDbContext();
        var profile = await AddProfileAsync(db);
        var service = new LlmProviderProfileService(db, new InMemoryLlmProviderSecretStore(),
            CreateTester(db, CreateReadyHandler()));
        var created = await service.CreateAsync(new("Invalid", LlmProviderType.Vllm, "http://fake-provider/v1",
            null, "model", null, null, null, true, false, false, false, concurrency));
        var updated = await service.UpdateAsync(profile.Id, new("Invalid", profile.ProviderType, profile.BaseUrl,
            null, false, profile.DefaultChatModel, null, null, null, true, false, false, false, true, concurrency));
        Assert.False(created.Succeeded);
        Assert.False(updated.Succeeded);
        Assert.Equal("validation_error", created.ErrorCode);
        Assert.Equal("validation_error", updated.ErrorCode);
        Assert.Equal(4, (await db.LlmProviderProfiles.SingleAsync()).MaximumConcurrentRequests);
    }

    [Fact]
    public async Task ReasoningMappingRoundTripsAndRejectsUnrecognizedWireFields()
    {
        await using var db = CreateDbContext();
        var service = new LlmProviderProfileService(db, new InMemoryLlmProviderSecretStore(),
            CreateTester(db, CreateReadyHandler()));
        var mapping = new ModelReasoningSettings("alias", "high", new("reasoning_effort", ["low", "high"]));
        var created = await service.CreateAsync(new("vLLM", LlmProviderType.Vllm, "http://fake-provider/v1",
            null, "alias", null, null, null, true, false, false, false, Reasoning: new("low", [mapping])));
        Assert.True(created.Succeeded);
        db.ChangeTracker.Clear();
        var request = new UpdateLlmProviderProfileRequest("vLLM", LlmProviderType.Vllm, "http://fake-provider/v1",
            null, false, "alias", null, null, null, true, false, false, false, true);
        var updated = await service.UpdateAsync(created.Profile!.Id, request);
        Assert.Equal("high", updated.Profile!.Reasoning!.For("alias")!.DefaultEffort);
        var invalid = await service.UpdateAsync(created.Profile.Id, request with
        {
            Reasoning = new(null, [mapping with { Mapping = new("model", ["high"]) }])
        });
        Assert.False(invalid.Succeeded);
        Assert.Equal("low", ProviderReasoningSettings.Read(await db.LlmProviderProfiles.SingleAsync()).DefaultEffort);
    }

    [Fact]
    public async Task ConcurrencyDefaultsToFourAndSavedOverrideSurvivesOlderUpdates()
    {
        await using var db = CreateDbContext();
        var service = new LlmProviderProfileService(db, new InMemoryLlmProviderSecretStore(),
            CreateTester(db, CreateReadyHandler()));
        var created = await service.CreateAsync(new("vLLM", LlmProviderType.Vllm, "http://fake-provider/v1",
            null, "model", null, null, null, true, false, false, false));
        Assert.True(created.Succeeded);
        Assert.Equal(4, created.Profile!.MaximumConcurrentRequests);
        var profile = await db.LlmProviderProfiles.SingleAsync();
        var lastConnected = DateTimeOffset.UtcNow;
        profile.LastSuccessfulConnectionAt = lastConnected;
        await db.SaveChangesAsync();
        var request = new UpdateLlmProviderProfileRequest(profile.Name, profile.ProviderType, profile.BaseUrl,
            null, false, profile.DefaultChatModel, null, null, null, true, false, false, false, true,
            MaximumConcurrentRequests: 2);
        var updated = await service.UpdateAsync(profile.Id, request);
        Assert.True(updated.Succeeded);
        Assert.Equal(2, updated.Profile!.MaximumConcurrentRequests);
        Assert.Equal(lastConnected, updated.Profile.LastSuccessfulConnectionAt);
        await service.UpdateAsync(profile.Id, request with { MaximumConcurrentRequests = null });
        db.ChangeTracker.Clear();
        Assert.Equal(2, (await service.GetAsync(profile.Id))!.MaximumConcurrentRequests);
        Assert.Equal(2, (await service.ListAsync()).Single().MaximumConcurrentRequests);
    }

    [Fact]
    public void LmStudioPreset_ReturnsExpectedDefaults()
    {
        var preset = LlmProviderPresets.LmStudioLocalhost();

        Assert.Equal("Local LM Studio", preset.Name);
        Assert.Equal(LlmProviderType.LmStudio, preset.ProviderType);
        Assert.Equal("http://localhost:1234/v1", preset.BaseUrl);
        Assert.Equal("lm-studio", preset.ApiKeyPlaceholder);
        Assert.True(preset.SupportsStreaming);
        Assert.False(preset.SupportsToolCalling);
        Assert.False(preset.SupportsStructuredOutput);
        Assert.False(preset.SupportsVision);
    }

    [Theory]
    [InlineData(LlmProviderType.LmStudio)]
    [InlineData(LlmProviderType.UnslothStudio)]
    [InlineData(LlmProviderType.Ollama)]
    [InlineData(LlmProviderType.Vllm)]
    [InlineData(LlmProviderType.OpenAi)]
    [InlineData(LlmProviderType.GoogleGemini)]
    [InlineData(LlmProviderType.OpenRouter)]
    [InlineData(LlmProviderType.Groq)]
    [InlineData(LlmProviderType.TogetherAi)]
    [InlineData(LlmProviderType.MetaMuse)]
    [InlineData(LlmProviderType.DeepSeek)]
    [InlineData(LlmProviderType.Custom)]
    public void SupportedSetupProvider_UsesOpenAiCompatibleApi(LlmProviderType providerType)
    {
        Assert.True(providerType.UsesOpenAiCompatibleApi());
    }

    [Fact]
    public void LocalProviderPresets_ReturnExpectedEndpoints()
    {
        var presets = LlmProviderPresets.AllLocalhost();

        Assert.Collection(
            presets,
            preset => AssertPreset(preset, LlmProviderType.LmStudio, "http://localhost:1234/v1", "lm-studio"),
            preset => AssertPreset(preset, LlmProviderType.UnslothStudio, "http://localhost:8888/v1", "unsloth"),
            preset => AssertPreset(preset, LlmProviderType.Ollama, "http://localhost:11434/v1", "ollama"),
            preset => AssertPreset(preset, LlmProviderType.Vllm, "http://localhost:8000/v1", "vllm"));
    }

    private static void AssertPreset(
        LlmProviderPreset preset,
        LlmProviderType providerType,
        string baseUrl,
        string apiKey)
    {
        Assert.Equal(providerType, preset.ProviderType);
        Assert.Equal(baseUrl, preset.BaseUrl);
        Assert.Equal(apiKey, preset.ApiKeyPlaceholder);
        Assert.True(preset.SupportsStreaming);
        Assert.False(preset.SupportsToolCalling);
        Assert.False(preset.SupportsStructuredOutput);
        Assert.False(preset.SupportsVision);
    }

    [Fact]
    public async Task CreateProviderProfile_InvalidBaseUrl_IsRejected()
    {
        await using var dbContext = CreateDbContext();
        var tester = CreateTester(dbContext, CreateReadyHandler());
        var service = new LlmProviderProfileService(dbContext, new InMemoryLlmProviderSecretStore(), tester);

        var result = await service.CreateAsync(new CreateLlmProviderProfileRequest(
            "Local LM Studio",
            LlmProviderType.LmStudio,
            "not-a-url",
            null,
            "local-model",
            null,
            null,
            null,
            SupportsStreaming: true,
            SupportsToolCalling: false,
            SupportsStructuredOutput: false,
            SupportsVision: false));

        Assert.False(result.Succeeded);
        Assert.Equal("invalid_base_url", result.ErrorCode);
    }

    [Fact]
    public async Task CreateProviderProfile_DoesNotRequireDefaultChatModel()
    {
        await using var dbContext = CreateDbContext();
        var tester = CreateTester(dbContext, CreateReadyHandler());
        var service = new LlmProviderProfileService(dbContext, new InMemoryLlmProviderSecretStore(), tester);

        var result = await service.CreateAsync(new CreateLlmProviderProfileRequest(
            "Local LM Studio",
            LlmProviderType.LmStudio,
            "http://localhost:1234/v1",
            null,
            string.Empty,
            null,
            null,
            null,
            SupportsStreaming: false,
            SupportsToolCalling: false,
            SupportsStructuredOutput: false,
            SupportsVision: false));

        Assert.True(result.Succeeded);
        Assert.Equal(string.Empty, result.Profile?.DefaultChatModel);
    }

    [Fact]
    public async Task UpdateProviderProfile_ReplacesApiKeyAndClearsLastSuccessfulConnection()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext);
        profile.ApiKeySecretName = $"llm-provider-profiles/{profile.Id}/api-key";
        profile.LastSuccessfulConnectionAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync();

        var secretStore = new InMemoryLlmProviderSecretStore();
        var originalBillingAccount = profile.ApiKeySecretName;
        await secretStore.StoreAsync(originalBillingAccount, "old-key");
        var tester = CreateTester(dbContext, CreateReadyHandler());
        var service = new LlmProviderProfileService(dbContext, secretStore, tester);

        var result = await service.UpdateAsync(profile.Id, new UpdateLlmProviderProfileRequest(
            "Updated Provider",
            LlmProviderType.OpenAiCompatible,
            "http://fake-provider/v2",
            "new-key",
            ReplaceApiKey: true,
            "new-model",
            null,
            null,
            null,
            SupportsStreaming: true,
            SupportsToolCalling: true,
            SupportsStructuredOutput: true,
            SupportsVision: false,
            IsEnabled: true));

        var updated = await dbContext.LlmProviderProfiles.SingleAsync(x => x.Id == profile.Id);

        Assert.True(result.Succeeded);
        Assert.Equal("Updated Provider", updated.Name);
        Assert.Equal("new-model", updated.DefaultChatModel);
        Assert.Null(updated.LastSuccessfulConnectionAt);
        Assert.NotEqual(originalBillingAccount, profile.ApiKeySecretName);
        Assert.Null(await secretStore.GetAsync(originalBillingAccount));
        Assert.Equal("new-key", await secretStore.GetAsync(profile.ApiKeySecretName));
    }

    [Fact]
    public async Task DeleteProviderProfile_ClearsDefaultReferencesAndRemovesCapabilityTests()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext);
        var now = DateTimeOffset.UtcNow;
        dbContext.SystemConfigurations.Add(new SystemConfiguration
        {
            Id = Guid.NewGuid(),
            DefaultChatProviderId = profile.Id,
            DefaultEmbeddingProviderId = profile.Id,
            CreatedAt = now,
            UpdatedAt = now
        });
        dbContext.ModelCapabilityTests.Add(new ModelCapabilityTest
        {
            Id = Guid.NewGuid(),
            ProviderProfileId = profile.Id,
            ConnectionSucceeded = true,
            ChatSucceeded = true,
            TestedAt = now
        });
        await dbContext.SaveChangesAsync();

        var secretStore = new InMemoryLlmProviderSecretStore();
        profile.ApiKeySecretName = $"llm-provider-profiles/{profile.Id}/api-key";
        await secretStore.StoreAsync(profile.ApiKeySecretName, "delete-me");
        await dbContext.SaveChangesAsync();

        var tester = CreateTester(dbContext, CreateReadyHandler());
        var service = new LlmProviderProfileService(dbContext, secretStore, tester);

        var result = await service.DeleteAsync(profile.Id);
        var configuration = await dbContext.SystemConfigurations.SingleAsync();

        Assert.True(result.Succeeded);
        Assert.Empty(dbContext.LlmProviderProfiles);
        Assert.Empty(dbContext.ModelCapabilityTests);
        Assert.Null(configuration.DefaultChatProviderId);
        Assert.Null(configuration.DefaultEmbeddingProviderId);
        Assert.Null(await secretStore.GetAsync(profile.ApiKeySecretName));
    }

    [Fact]
    public async Task UsageSummary_AggregatesTokenWindowsAndBreakdowns()
    {
        await using var dbContext = CreateDbContext();
        var firstProvider = await AddProfileAsync(dbContext);
        var secondProvider = await AddProfileAsync(dbContext);
        var now = DateTimeOffset.UtcNow;

        var chatTurnId = Guid.NewGuid();
        var chatLog = CreateAgentRunLog(firstProvider.Id, "agent-a", now.AddHours(-12), 100, 50);
        chatLog.ChatTurnId = chatTurnId;
        chatLog.ConversationId = Guid.NewGuid();
        chatLog.InvocationKind = "primary";
        chatLog.InvocationSequence = 1;
        chatLog.TokenCachedInputCount = 25;
        chatLog.PromptMemoryCharacters = 400;
        chatLog.UsageAdditionalCountsJson = "{\"context_applied_output_tokens\":124662,\"context_requested_output_tokens\":128000}";
        var contextFailure = CreateAgentRunLog(firstProvider.Id, "agent-a", now.AddDays(-3), 30, 20);
        contextFailure.Status = "Failed";
        contextFailure.FailureMessage = CSweet.Infrastructure.Setup.AgentWorkFailure.ContextLengthMessage;
        dbContext.AgentRunLogs.AddRange(
            chatLog,
            contextFailure,
            CreateAgentRunLog(secondProvider.Id, "agent-b", now.AddDays(-10), 10, 5),
            CreateAgentRunLog(firstProvider.Id, "agent-c", now.AddDays(-31), 999, 999));
        await dbContext.SaveChangesAsync();

        var service = new LlmTokenUsageService(dbContext);
        var summary = await service.GetSummaryAsync();

        Assert.Equal(1, summary.Last24Hours.RequestCount);
        Assert.Equal(150, summary.Last24Hours.TotalTokens);
        Assert.Equal(2, summary.Last7Days.RequestCount);
        Assert.Equal(200, summary.Last7Days.TotalTokens);
        Assert.Equal(3, summary.Last30Days.RequestCount);
        Assert.Equal(215, summary.Last30Days.TotalTokens);
        Assert.Equal(25, summary.Last30Days.CachedInputTokens);
        Assert.Equal(100L, summary.Last30Days.PeakInputTokens);
        Assert.Equal(1, summary.Last30Days.ContextAdjustments);
        Assert.Equal(1, summary.Last30Days.ContextFailures);
        Assert.Equal(0, summary.Last24Hours.ContextFailures);
        var turn = Assert.Single(summary.RecentChatTurns);
        Assert.Equal(chatTurnId, turn.ChatTurnId);
        Assert.Equal(1, turn.ModelCallCount);
        Assert.Equal(400, turn.MemoryCharacters);
        Assert.Equal(1, turn.CallsByPurpose["primary"]);

        Assert.Equal(200, summary.Providers.Single(provider => provider.ProviderProfileId == firstProvider.Id).Usage.TotalTokens);
        Assert.Equal(15, summary.Providers.Single(provider => provider.ProviderProfileId == secondProvider.Id).Usage.TotalTokens);
        Assert.Equal(200, summary.Agents.Single(agent => agent.AgentKey == "agent-a").Usage.TotalTokens);
        Assert.Equal(15, summary.Agents.Single(agent => agent.AgentKey == "agent-b").Usage.TotalTokens);
    }

    [Fact]
    public async Task ChatTest_MarksSuccess_WhenResponseIsReady()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext);
        var tester = CreateTester(dbContext, CreateReadyHandler());

        var result = await tester.TestAsync(profile.Id);

        Assert.True(result.ConnectionSucceeded);
        Assert.True(result.ChatSucceeded);
        Assert.True(result.StreamingSucceeded);
        Assert.Null(result.FailureMessage);
        Assert.NotNull((await dbContext.LlmProviderProfiles.SingleAsync()).LastSuccessfulConnectionAt);
    }

    [Fact]
    public async Task ChatTest_MarksFailure_OnTimeout()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext);
        var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            return JsonResponse(new { data = Array.Empty<object>() });
        });

        var tester = CreateTester(dbContext, handler, TimeSpan.FromMilliseconds(20));

        var result = await tester.TestAsync(profile.Id);

        Assert.False(result.ConnectionSucceeded);
        Assert.False(result.ChatSucceeded);
        Assert.Equal("Timeout.", result.FailureMessage);
    }

    [Fact]
    public async Task ChatTest_UsesReasoningFriendlyCompletionBudget()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext, supportsStreaming: false);
        int? requestedMaxTokens = null;
        var handler = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase) == true)
            {
                return JsonResponse(new { data = new[] { new { id = "local-model" } } });
            }

            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            using var document = JsonDocument.Parse(body);
            requestedMaxTokens = document.RootElement.GetProperty("max_tokens").GetInt32();

            return ChatResponse("READY");
        });
        var tester = CreateTester(dbContext, handler);

        var result = await tester.TestAsync(profile.Id);

        Assert.True(result.ChatSucceeded);
        Assert.True(requestedMaxTokens >= 128);
    }

    [Fact]
    public async Task StructuredOutputTest_FailsGracefully_WhenResponseIsNotJson()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext, supportsStructuredOutput: true);
        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync();

            if (request.RequestUri?.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase) == true)
            {
                return JsonResponse(new { data = new[] { new { id = "local-model" } } });
            }

            if (body.Contains("exact shape", StringComparison.OrdinalIgnoreCase))
            {
                return ChatResponse("not-json");
            }

            return ChatResponse("READY");
        });

        var tester = CreateTester(dbContext, handler);

        var result = await tester.TestAsync(profile.Id);

        Assert.True(result.ChatSucceeded);
        Assert.False(result.StructuredOutputSucceeded);
        Assert.Null(result.FailureMessage);
    }

    [Fact]
    public async Task OptionalStreamingTimeout_DoesNotFailRequiredChatTest()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext);
        var handler = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase) == true)
            {
                return JsonResponse(new { data = new[] { new { id = "local-model" } } });
            }

            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            if (body.Contains("\"stream\":true", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }

            return ChatResponse("READY");
        });
        var tester = CreateTester(dbContext, handler, TimeSpan.FromMilliseconds(20));

        var result = await tester.TestAsync(profile.Id);

        Assert.True(result.ConnectionSucceeded);
        Assert.True(result.ChatSucceeded);
        Assert.False(result.StreamingSucceeded);
        Assert.Null(result.FailureMessage);
    }

    [Fact]
    public async Task ToolCallingUnsupported_DoesNotFailWholeProviderSetup()
    {
        await using var dbContext = CreateDbContext();
        var profile = await AddProfileAsync(dbContext, supportsToolCalling: true);
        var tester = CreateTester(dbContext, CreateReadyHandler());

        var result = await tester.TestAsync(profile.Id);

        Assert.True(result.ConnectionSucceeded);
        Assert.True(result.ChatSucceeded);
        Assert.False(result.ToolCallingSucceeded);
        Assert.Null(result.FailureMessage);
    }

    [Fact]
    public async Task PaidSetupDiscoversModelsWithoutGeneratingOrChangingConfiguredCapabilities()
    {
        await using var db = CreateDbContext();
        var profile = await AddProfileAsync(db, supportsStreaming: true, supportsToolCalling: true);
        profile.BaseUrl = "https://api.deepseek.com/v1";
        await db.SaveChangesAsync();
        var calls = 0;
        var tester = CreateTester(db, new StubHttpMessageHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/models", request.RequestUri!.AbsolutePath);
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"data":[{"id":"local-model"}]}""") });
        }));
        var result = await tester.TestAsync(profile.Id);
        Assert.Equal(1, calls); Assert.True(result.ConnectionSucceeded); Assert.True(result.GenerationDeferred);
        Assert.False(result.ChatSucceeded); Assert.True(profile.SupportsStreaming); Assert.True(profile.SupportsToolCalling);
        Assert.True((await db.ModelCapabilityTests.SingleAsync()).GenerationDeferred);
    }

    private static LlmConnectionTester CreateTester(
        CSweetDbContext dbContext,
        HttpMessageHandler handler,
        TimeSpan? timeout = null)
    {
        var httpClient = new HttpClient(handler)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(5)
        };

        return new LlmConnectionTester(
            dbContext,
            new InMemoryLlmProviderSecretStore(),
            new OpenAiCompatibleProviderClient(httpClient, new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["CSweet:InferenceBudgets:OwnedEndpoints:0"] = "http://fake-provider/v1" }).Build()));
    }

    private static StubHttpMessageHandler CreateReadyHandler()
    {
        return new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase) == true)
            {
                return Task.FromResult(JsonResponse(new { data = new[] { new { id = "local-model", owned_by = "local" } } }));
            }

            if (request.RequestUri?.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) == true)
            {
                return Task.FromResult(ChatResponse("READY"));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
    }

    private static HttpResponseMessage ChatResponse(string content)
    {
        return JsonResponse(new
        {
            choices = new[]
            {
                new { message = new { role = "assistant", content } }
            }
        });
    }

    private static HttpResponseMessage JsonResponse(object body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json")
        };
    }

    private static async Task<LlmProviderProfile> AddProfileAsync(
        CSweetDbContext dbContext,
        bool supportsStreaming = true,
        bool supportsStructuredOutput = false,
        bool supportsToolCalling = false)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new LlmProviderProfile
        {
            Id = Guid.NewGuid(),
            Name = "Local LM Studio",
            ProviderType = LlmProviderType.LmStudio,
            BaseUrl = "http://fake-provider/v1",
            DefaultChatModel = "local-model",
            SupportsStreaming = supportsStreaming,
            SupportsStructuredOutput = supportsStructuredOutput,
            SupportsToolCalling = supportsToolCalling,
            IsEnabled = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.LlmProviderProfiles.Add(profile);
        await dbContext.SaveChangesAsync();
        return profile;
    }

    private static CSweetDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new CSweetDbContext(options);
    }

    private static AgentRunLog CreateAgentRunLog(
        Guid providerProfileId,
        string agentKey,
        DateTimeOffset startedAt,
        int inputTokens,
        int outputTokens)
    {
        return new AgentRunLog
        {
            Id = Guid.NewGuid(),
            AgentKey = agentKey,
            ProviderProfileId = providerProfileId,
            StartedAt = startedAt,
            CompletedAt = startedAt.AddSeconds(1),
            Status = "Completed",
            PromptHash = Guid.NewGuid().ToString("N"),
            TokenInputCount = inputTokens,
            TokenOutputCount = outputTokens,
            DurationMs = 1000
        };
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return _handler(request, cancellationToken);
        }
    }
}
