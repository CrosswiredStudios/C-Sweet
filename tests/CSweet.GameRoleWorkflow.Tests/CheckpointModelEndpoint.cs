using System.Text;
using System.Text.Json;
using CSweet.AI.Providers;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.UnitTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.GameRoleWorkflow.Tests;

// Registers an ephemeral installation and runs its unmodified SDK request through the app's broker.
internal sealed class CheckpointModelEndpoint(string model, AgentSession session, PlatformLlmCapabilityHandler handler)
{
    public string Model => model;

    public static async Task<CheckpointModelEndpoint> OpenAsync(CSweetDbContext db, AgentCoordinationParticipant actor,
        Guid organization, Guid providerId, string settingsPrefix = "CSWEET_STACK_CHECKPOINT", bool preserveConfiguration = false)
    {
        var url = Environment.GetEnvironmentVariable(settingsPrefix + "_URL");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new InvalidOperationException("Supply an HTTP(S) API base URL without credentials, query or fragment.");
        var model = Environment.GetEnvironmentVariable(settingsPrefix + "_MODEL");
        if (string.IsNullOrWhiteSpace(model)) throw new InvalidOperationException("Select a model ID.");
        var budgetText = Environment.GetEnvironmentVariable(settingsPrefix + "_OUTPUT_TOKENS");
        if (!int.TryParse(budgetText, out var budget) || budget < 1 || budget >= AgentTokenBudget.DefaultContextTokens)
            throw new InvalidOperationException($"Select an output budget between 1 and {AgentTokenBudget.DefaultContextTokens - 1}.");

        var secrets = new InMemoryLlmProviderSecretStore();
        var profile = new LlmProviderProfile { Id = providerId, Name = "Checkpoint", ProviderType = LlmProviderType.OpenAiCompatible,
            BaseUrl = endpoint.AbsoluteUri, DefaultChatModel = model, IsEnabled = true, SupportsStreaming = true, SupportsStructuredOutput = true };
        if (Environment.GetEnvironmentVariable(settingsPrefix + "_KEY_VARIABLE") is { Length: > 0 } variable)
        {
            var key = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Selected API key environment variable is empty.");
            profile.ApiKeySecretName = "checkpoint-key";
            await secrets.StoreAsync(profile.ApiKeySecretName, key);
        }

        var installation = await db.AgentInstallations.Include(i => i.Grant).Include(i => i.PackageVersion)
            .SingleAsync(i => i.Id == actor.AgentInstallationId);
        var package = installation.PackageVersion ?? throw new InvalidOperationException("Missing checkpoint agent package.");
        using var manifest = JsonDocument.Parse(package.ManifestJson);
        var required = manifest.RootElement.GetProperty("requires").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToHashSet();
        Assert.Contains(PlatformCapabilities.LlmChatStream, required);
        if (preserveConfiguration)
        {
            var actual = JsonSerializer.Deserialize<string[]>(installation.Grant!.RequiredCapabilitiesJson)!;
            Assert.True(required.IsSubsetOf(actual));
            var configuration = await db.AgentInstallationConfigurations.SingleAsync(c => c.AgentInstallationId == installation.Id);
            var fields = JsonSerializer.Deserialize<JsonElement>(configuration.SettingsJson);
            Assert.Equal(providerId, fields.GetProperty("llmProviderId").GetGuid());
            Assert.Equal(model, fields.GetProperty("llmModel").GetString());
        }
        else installation.Grant!.RequiredCapabilitiesJson = JsonSerializer.Serialize(required);
        var now = DateTimeOffset.UtcNow;
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installation.Id, QueuedAt = now };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, now);
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, now);
        runtime.TransitionTo(AgentRuntimeStatus.Running, now);
        if (!await db.LlmProviderProfiles.AnyAsync(p => p.Id == providerId)) db.Add(profile);
        db.Add(runtime);
        if (!preserveConfiguration)
            db.Add(new AgentInstallationConfiguration { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
                SettingsJson = JsonSerializer.Serialize(new { llmProviderId = providerId, llmModel = model, maxOutputTokens = budget }) });
        await db.SaveChangesAsync();

        var session = new AgentSession("checkpoint", package.AgentId, installation.Id.ToString(), organization.ToString(),
            runtime.Id.ToString(), runtime.TickId.ToString(), new(new HashSet<string>(), new HashSet<string>(), required, installation.Grant.GrantRevision));
        var factory = new OpenAiCompatibleLlmProviderFactory(db, secrets, NullLogger<OpenAiCompatibleLlmProviderFactory>.Instance);
        return Create(db, model, session, factory);
    }

    public static async Task<CheckpointModelEndpoint> OpenScriptedAsync(CSweetDbContext db, AgentCoordinationParticipant actor,
        Guid organization, Guid providerId, string model, IChatClient client)
    {
        var session = new AgentSession("checkpoint", "test-agent", actor.AgentInstallationId.ToString(), organization.ToString(),
            Guid.NewGuid().ToString(), Guid.NewGuid().ToString(),
            new(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { PlatformCapabilities.LlmChatStream }, 1));
        db.LlmProviderProfiles.Add(new LlmProviderProfile { Id = providerId, Name = "Scripted checkpoint", ProviderType = LlmProviderType.OpenAiCompatible,
            BaseUrl = "https://provider.invalid/v1/", DefaultChatModel = model, IsEnabled = true, SupportsStreaming = true });
        await PlatformLlmCapabilityHandlerTests.SeedDispatchAuthorityAsync(db, session);
        return Create(db, model, session, new ScriptedProvider(client));
    }

    private static CheckpointModelEndpoint Create(CSweetDbContext db, string model, AgentSession session, ILlmProviderFactory factory)
    {
        var assets = new MediaAssetService(db, new FileMediaAssetStore(new ConfigurationBuilder().Build(), Options.Create(new MediaAssetStorageOptions())));
        var handler = new PlatformLlmCapabilityHandler(db, factory, new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()), [], assets, NullLogger<PlatformLlmCapabilityHandler>.Instance);
        return new(model, session, handler);
    }

    public async Task<string> GenerateTextAsync(JsonElement payload, CancellationToken token, TimeSpan? generationLimit = null)
    {
        Assert.Equal(Model, payload.GetProperty("model").GetString());
        var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(payload)) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(generationLimit ?? TimeSpan.FromMinutes(3));
        var text = new StringBuilder();
        await foreach (var chunk in handler.StreamAsync(session, request, timeout.Token))
        {
            Assert.True(chunk.Succeeded, $"{chunk.FailureCode}: {chunk.Error}");
            var json = JsonSerializer.Deserialize<JsonElement>(chunk.Payload.Span);
            if (json.TryGetProperty("text", out var delta)) text.Append(delta.GetString());
        }
        return text.ToString();
    }

    private sealed class ScriptedProvider(IChatClient client) : ILlmProviderFactory
    {
        public Task<IChatClient> CreateChatClientAsync(Guid providerProfileId, CancellationToken cancellationToken = default) => Task.FromResult(client);

        public Task<IChatClient> CreateChatClientAsync(Guid providerProfileId, string? model, CancellationToken cancellationToken = default) => Task.FromResult(client);
    }
}
