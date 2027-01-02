using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.AI.Providers;
using CSweet.Application.Communications;
using CSweet.Application.GenAi;
using CSweet.Contracts.Communications;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed partial class PlatformLlmCapabilityHandlerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Provider_transport_failure_reaches_the_caller_with_its_retry_disposition(bool refused)
    {
        var failure = await ReadProviderFailureAsync(refused);
        Assert.Equal(refused, failure.Retryable);
        Assert.Equal(refused ? "llm.provider_unavailable" : "llm.request_failed", failure.FailureCode);
        Assert.DoesNotContain("private endpoint", failure.Error);
        if (refused) Assert.Contains("refused the connection", failure.Error);
    }

    internal static async Task<CapabilityResult> ReadProviderFailureAsync(bool refused)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        Exception cause = refused
            ? new HttpRequestException("private endpoint", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused))
            : new InvalidOperationException("invalid input");
        var error = new System.ClientModel.ClientResultException("private endpoint", response: null, innerException: cause);
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(new ThrowingAfterUsageChatClient(false, error)),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance);
        return Assert.Single(await ReadAsync(db, handler, providerId), r => !r.Succeeded);
    }

    [Theory]
    [InlineData("llm.tool_protocol")]
    [InlineData("llm.response_invalid")]
    public async Task Shared_response_contract_failure_keeps_its_code_and_usage_at_the_agent_boundary(string code)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        var handler = new PlatformLlmCapabilityHandler(db,
            new StreamingProviderFactory(new ThrowingAfterUsageChatClient(false, new CSweet.Infrastructure.Llm.LlmResponseContractException(code))),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance);
        var results = await ReadAsync(db, handler, providerId);
        var failure = Assert.Single(results, x => !x.Succeeded);
        Assert.Equal(code, failure.FailureCode);
        Assert.False(failure.Retryable);
        Assert.Contains("one corrective request", failure.Error);
        var log = await db.AgentRunLogs.SingleAsync();
        Assert.Equal("Failed", log.Status);
        Assert.Equal(8, log.ReportedInputTokens);
        Assert.Equal(3, log.ReportedOutputTokens);
    }
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1024, 0, false)]
    [InlineData(0, 1024, false)]
    public async Task StreamAsync_SizeLimitsAreOptional(int byteLimit, int characterLimit, bool accepted)
    {
        Assert.Equal(0, new PlatformLlmJobOptions().MaximumMessageCharacters);
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        var client = new StreamingChatClient();
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(client),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance,
            new() { MaximumRequestBytes = byteLimit, MaximumMessageCharacters = characterLimit });
        var session = new AgentSession(Guid.NewGuid().ToString("N"), "test-agent", Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal), 1));
        var request = new RequestCapability
        {
            RequestId = "large-request", Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(new
            {
                providerProfileId = providerId,
                messages = new[] { new { role = "user", text = new string('x', 5 * 1024 * 1024) } }
            })
        };
        var results = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var result in handler.StreamAsync(session, request, default)) results.Add(result);
        if (accepted)
        {
            Assert.NotEmpty(results);
            Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
            Assert.NotNull(client.ReceivedOptions);
        }
        else
        {
            var failure = Assert.Single(results);
            Assert.False(failure.Succeeded);
            Assert.Contains(byteLimit > 0 ? "1024-byte payload limit" : "message characters: 5242880/1024", failure.Error);
            Assert.Null(client.ReceivedOptions);
        }
    }

    [Fact]
    public async Task StreamAsync_Reports_which_broker_context_limit_was_exceeded()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        var client = new StreamingChatClient();
        var limits = new PlatformLlmJobOptions
        {
            MaximumMessageCharacters = 10,
            MaximumRequestBytes = 1024
        };
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(client),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance, limits);
        var session = new AgentSession(Guid.NewGuid().ToString("N"), "test-agent", Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal), 1));
        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"), Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new
            {
                providerProfileId = providerId,
                messages = new[] { new { role = "user", text = new string('x', 11) } }
            }, JsonOptions))
        };

        var results = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var result in handler.StreamAsync(session, request, CancellationToken.None)) results.Add(result);

        var failure = Assert.Single(results);
        Assert.False(failure.Succeeded);
        Assert.Contains("message characters: 11/10", failure.Error);
        Assert.Contains("Compact the conversation", failure.Error);
        Assert.Null(client.ReceivedOptions);
    }

    [Theory]
    [InlineData(128000, 8192, null, 128000)]
    [InlineData(4096, 4097, 96000, 96000)]
    [InlineData(null, 32768, null, 128000)]
    [InlineData(128000, 2048, 8192, 8192)]
    [InlineData(4096, 16384, 128000, 128000)]
    [InlineData(128000, -1, 32000, 32000)]
    [InlineData(null, 0, 32000, 32000)]
    [InlineData(4096, null, 160000, 160000)]
    [InlineData(128000, 200000, 2000, 2000)]
    [InlineData(4096, null, null, 128000)]
    [InlineData(128000, 8192, 0, -1)]
    [InlineData(128000, 8192, 256000, -1)]
    public async Task StreamAsync_UsesConfiguredModelCapacityRegardlessOfLegacyTaskOrProviderCaps(
        int? configured, int? requested, int? agentOutput, int effective)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        (await db.LlmProviderProfiles.SingleAsync()).MaxOutputTokens = configured;
        await db.SaveChangesAsync();
        var client = new StreamingChatClient();
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(client),
            new AgentEmployeeIdentityResolver(db), new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [], new TestMediaAssetService(), NullLogger<PlatformLlmCapabilityHandler>.Instance);
        var session = new AgentSession(Guid.NewGuid().ToString("N"), "test-agent", Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal), 1));
        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"), Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new
            {
                providerProfileId = providerId, messages = new[] { new { role = "user", text = "Hello" } },
                maxOutputTokens = requested
            }, JsonOptions))
        };
        var results = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        if (agentOutput.HasValue)
        {
            db.AgentInstallationConfigurations.Add(new AgentInstallationConfiguration
            {
                Id = Guid.NewGuid(), AgentInstallationId = Guid.Parse(session.InstallationId),
                SettingsJson = JsonSerializer.Serialize(new { maxContextWindowTokens = 256000, maxOutputTokens = agentOutput })
            });
            await db.SaveChangesAsync();
        }
        await foreach (var result in handler.StreamAsync(session, request, CancellationToken.None)) results.Add(result);
        if (effective == -1)
        {
            var failure = Assert.Single(results);
            Assert.False(failure.Succeeded);
            Assert.Contains("agent configuration", failure.Error);
            Assert.Null(client.ReceivedOptions);
            return;
        }
        Assert.NotEmpty(results);
        Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
        Assert.NotNull(client.ReceivedOptions);
        Assert.Equal(effective, client.ReceivedOptions.MaxOutputTokens);
        var run = Assert.Single(await db.AgentRunLogs.ToListAsync());
        using var inference = JsonDocument.Parse(run.InferenceSettingsJson!);
        Assert.Equal(effective, inference.RootElement.GetProperty("MaxOutputTokens").GetInt32());
        Assert.Equal(256000, inference.RootElement.GetProperty("MaxContextWindowTokens").GetInt32());
        Assert.Equal(request.Payload.Length, inference.RootElement.GetProperty("RequestBytes").GetInt32());
    }

    [Fact]
    public Task StreamAsync_ResolvesVerifiedOpaqueAttachmentAndDeniesForgedDigest() =>
        CheckAttachmentAsync(Encoding.UTF8.GetBytes("# Reference\n\nA clockwork ocean world."),"world.md","text/markdown","creative-pitch");

    private sealed class FramingFixtureAttribute : FactAttribute
    {
        public FramingFixtureAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")==null)
                Skip="Set CSWEET_EXPORT_FIXTURES to a directory containing image-to-video.mp4.";
        }
    }

    [FramingFixture]
    public async Task StreamAsync_FramingOnlySendsSixVerifiedImagesAndRejectsForgedVideo()
    {
        var clip=Path.Combine(Environment.GetEnvironmentVariable("CSWEET_EXPORT_FIXTURES")!,"image-to-video.mp4");
        await CheckAttachmentAsync(await File.ReadAllBytesAsync(clip),"clip.mp4","video/mp4","video-framing");
    }

    private static async Task CheckAttachmentAsync(byte[] bytes,string fileName,string contentType,string invocationKind)
    {
        await using var db = new CSweetDbContext(
            new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var providerId = await AddProviderAsync(db);
        var organizationId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = employeeId, OrganizationId = organizationId, AgentInstallationId = installationId,
            DisplayName = "Creative Director", EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor, IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        db.CoreConversations.Add(new Conversation
        {
            Id = conversationId, OrganizationId = organizationId,
            InitiatedByOrganizationUserId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        db.ConversationParticipants.Add(new ConversationParticipant
        {
            Id = Guid.NewGuid(), ConversationId = conversationId, OrganizationUserId = employeeId,
            Role = ConversationParticipantRole.Member, JoinedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var resolver = new TestAttachmentResolver(
            attachmentId,
            new CommunicationMessageAttachmentResponse(
                attachmentId, messageId, fileName, contentType, bytes.Length, digest),
            conversationId,
            bytes);
        var client = new StreamingChatClient();
        var handler = new PlatformLlmCapabilityHandler(
            db, new StreamingProviderFactory(client), new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()), [resolver],
            new TestMediaAssetService(),
            NullLogger<PlatformLlmCapabilityHandler>.Instance);
        var session = new AgentSession(
            Guid.NewGuid().ToString("N"), "creative-director", installationId.ToString("D"),
            organizationId.ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(
                new HashSet<string>(), new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal), 1));

        RequestCapability CreateRequest(string suppliedDigest) => new()
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new
            {
                providerProfileId = providerId,
                model = "test-model",
                messages = new[] { new { role = "user", contents = new[] { new
                {
                    kind = "media_reference", attachmentId, messageId, conversationId,
                    fileName, contentType,
                    sizeBytes = bytes.Length, sha256 = suppliedDigest
                } } } },
                telemetry = new { conversationId, chatTurnId = Guid.NewGuid(), invocationKind }
            }, JsonOptions))
        };

        var accepted = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var result in handler.StreamAsync(session, CreateRequest(digest), CancellationToken.None))
            accepted.Add(result);
        Assert.True(resolver.ResolutionCount > 0);
        Assert.All(accepted, result => Assert.True(result.Succeeded, result.Error));

        if (invocationKind=="video-framing")
        {
            var samples=client.ReceivedMessages.SelectMany(m=>m.Contents).OfType<DataContent>().ToArray();
            Assert.Equal(6,samples.Length);
            Assert.All(samples,image=>Assert.Equal("image/jpeg",image.MediaType));
        }

        var denied = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var result in handler.StreamAsync(session, CreateRequest(new string('0', 64)), CancellationToken.None))
            denied.Add(result);
        var failure = Assert.Single(denied);
        Assert.False(failure.Succeeded);
        Assert.Contains("metadata verification", failure.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StreamAsync_ForwardsInterleavedProviderUpdatesInExactOrder()
    {
        await using var db = new CSweetDbContext(
            new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var providerId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var chatTurnId = Guid.NewGuid();
        db.LlmProviderProfiles.Add(new LlmProviderProfile
        {
            Id = providerId,
            Name = "Test provider",
            ProviderType = LlmProviderType.LmStudio,
            BaseUrl = "http://localhost:1234/v1",
            DefaultChatModel = "test-model",
            IsEnabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = employeeId,
            OrganizationId = organizationId,
            AgentInstallationId = installationId,
            DisplayName = "Test employee",
            EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var chatClient = new StreamingChatClient();
        var handler = new PlatformLlmCapabilityHandler(
            db,
            new StreamingProviderFactory(chatClient),
            new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [],
            new TestMediaAssetService(),
            NullLogger<PlatformLlmCapabilityHandler>.Instance);
        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new
            {
                providerProfileId = providerId,
                model = "test-model",
                messages = new[]
                {
                    new { role = "system", text = "Follow the agent's creative-direction policy." },
                    new { role = "user", text = "<memory_context>remembered</memory_context>Hello" }
                },
                instructions = "Be concise.",
                temperature = 0.2f,
                maxOutputTokens = 640,
                responseSchema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { summary = new { type = "string" } }, required = new[] { "summary" }, additionalProperties = false }),
                responseSchemaName = "technical_review",
                tools = new[]
                {
                    new
                    {
                        name = "lookup",
                        description = "Look up a value.",
                        jsonSchema = JsonSerializer.SerializeToElement(new { type = "object" })
                    }
                },
                telemetry = new
                {
                    conversationId,
                    chatTurnId,
                    invocationKind = "tool-followup",
                    invocationSequence = 2,
                    memoryCharacterCount = 10
                }
            }, JsonOptions))
        };
        var session = new AgentSession(
            Guid.NewGuid().ToString("N"),
            "test-agent",
            installationId.ToString("D"),
            organizationId.ToString("D"),
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(
                new HashSet<string>(),
                new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal),
                Revision: 1));

        var results = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var streamedResult in handler.StreamAsync(session, request, CancellationToken.None))
            results.Add(streamedResult);

        Assert.Equal(7, results.Count);
        Assert.Equal(Enumerable.Range(0, results.Count), results.Select(result => result.Sequence));
        Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
        Assert.All(results.Take(results.Count - 1), result => Assert.True(result.HasMore));
        Assert.False(results[^1].HasMore);
        var chunks = results.Select(result =>
        {
            using var document = JsonDocument.Parse(result.Payload.ToByteArray());
            return document.RootElement.Clone();
        }).ToList();
        Assert.Equal(
            ["reasoning", "text", "function_call", "function_result", "text"],
            chunks.SelectMany(chunk => chunk.TryGetProperty("contents", out var contents) && contents.ValueKind == JsonValueKind.Array
                    ? contents.EnumerateArray().ToArray()
                    : [])
                .Select(content => content.GetProperty("kind").GetString()));
        Assert.Equal("Considering the lookup. ", chunks[0].GetProperty("contents")[0].GetProperty("text").GetString());
        Assert.Equal("encrypted-roundtrip-only", chunks[0].GetProperty("contents")[0].GetProperty("protectedData").GetString());
        Assert.Equal("Hello world", string.Concat(chunks.Select(chunk =>
            chunk.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null)));
        Assert.Equal(12, chunks[^2].GetProperty("inputTokenCount").GetInt64());
        Assert.Equal(34, chunks[^2].GetProperty("outputTokenCount").GetInt64());

        var runLog = Assert.Single(await db.AgentRunLogs.AsNoTracking().ToListAsync());
        Assert.Equal(organizationId, runLog.OrganizationId);
        Assert.Equal(employeeId, runLog.EmployeeId);
        Assert.Equal(installationId, runLog.AgentInstallationId);
        Assert.Equal("test-agent", runLog.AgentKey);
        Assert.Equal(providerId, runLog.ProviderProfileId);
        Assert.Equal("test-model", runLog.Model);
        Assert.Equal("Completed", runLog.Status);
        Assert.Equal(12, runLog.TokenInputCount);
        Assert.Equal(34, runLog.TokenOutputCount);
        Assert.Equal(conversationId, runLog.ConversationId);
        Assert.Equal(chatTurnId, runLog.ChatTurnId);
        Assert.Equal("tool-followup", runLog.InvocationKind);
        Assert.Equal(2, runLog.InvocationSequence);
        Assert.Equal(10, runLog.PromptMemoryCharacters);
        Assert.True(runLog.PromptMessageCharacters > 0);
        Assert.True(runLog.PromptInstructionCharacters > 0);
        Assert.True(runLog.PromptToolCharacters > 0);
        Assert.Equal(5, runLog.TokenCachedInputCount);
        Assert.DoesNotContain(chatClient.ReceivedMessages, message => message.Role == ChatRole.System);
        Assert.Contains("Follow the agent's creative-direction policy.", chatClient.ReceivedOptions?.Instructions,
            StringComparison.Ordinal);
        Assert.Contains("Be concise.", chatClient.ReceivedOptions?.Instructions, StringComparison.Ordinal);
        Assert.Contains("short action label", chatClient.ReceivedOptions?.Instructions, StringComparison.Ordinal);
        Assert.Contains(CSweet.Application.WorkManagement.ForecastDrivenPlanning.Instructions,
            chatClient.ReceivedOptions?.Instructions, StringComparison.Ordinal);
        Assert.Equal(0.2f, chatClient.ReceivedOptions?.Temperature);
        Assert.Null(chatClient.ReceivedOptions?.ResponseFormat);
        Assert.Contains("For the final answer, return only JSON that conforms to this schema:", chatClient.ReceivedOptions?.Instructions);
        Assert.Contains("\"required\":[\"summary\"]", chatClient.ReceivedOptions?.Instructions);
        Assert.Equal("lookup", Assert.IsAssignableFrom<AIFunctionDeclaration>(Assert.Single(chatClient.ReceivedOptions!.Tools!)).Name);
        Assert.Equal(128000, chatClient.ReceivedOptions?.MaxOutputTokens);

        var globalUsage = await new LlmTokenUsageService(db).GetSummaryAsync();
        var agentUsage = Assert.Single(globalUsage.Agents, x => x.AgentKey == "test-agent");
        Assert.Equal(46, agentUsage.Usage.TotalTokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamAsync_PersistsPartialUsageWhenProviderStreamFails(bool temporary)
    {
        await using var db = new CSweetDbContext(
            new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var providerId = await AddProviderAsync(db);
        var handler = new PlatformLlmCapabilityHandler(
            db,
            new StreamingProviderFactory(new ThrowingAfterUsageChatClient(temporary)),
            new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [],
            new TestMediaAssetService(),
            NullLogger<PlatformLlmCapabilityHandler>.Instance);

        var results = await ReadAsync(db, handler, providerId);

        Assert.Equal(2, results.Count);
        Assert.True(results[0].Succeeded);
        Assert.True(results[0].HasMore);
        Assert.False(results[1].Succeeded);
        Assert.False(results[1].HasMore);
        Assert.Equal(temporary, results[1].Retryable);
        var log = Assert.Single(await db.AgentRunLogs.AsNoTracking().ToListAsync());
        Assert.Equal("Failed", log.Status);
        Assert.Equal(8, log.TokenInputCount);
        Assert.Equal(3, log.TokenOutputCount);
    }

    [Fact]
    public async Task StreamAsync_RequiresEvidenceBeforeAcknowledgingInference()
    {
        var interceptor = new ThrowingRunLogSaveInterceptor();
        await using var db = new CSweetDbContext(
            new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(interceptor)
                .Options);
        var providerId = await AddProviderAsync(db);
        interceptor.Enabled = true;
        var handler = new PlatformLlmCapabilityHandler(
            db,
            new StreamingProviderFactory(),
            new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()),
            [],
            new TestMediaAssetService(),
            NullLogger<PlatformLlmCapabilityHandler>.Instance);

        var results = await ReadAsync(db, handler, providerId);

        Assert.Equal(7, results.Count);
        Assert.All(results.SkipLast(1), result => Assert.True(result.Succeeded));
        Assert.False(results[^1].Succeeded);
        Assert.Equal("llm.audit_persistence_failed", results[^1].FailureCode);
        Assert.Empty(await db.AgentRunLogs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task StreamAsync_BenchmarkCannotBypassAssignedModelUsingProviderDefault()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var provider = await AddProviderAsync(db); var org = Guid.NewGuid();
        var definition = new CSweet.Domain.Analytics.BenchmarkDefinition { Id = Guid.NewGuid(),
            BlueprintJson = JsonSerializer.Serialize(new CSweet.Contracts.Analytics.BenchmarkBlueprint("Pinned", "Goal", [],
                [new("Variant", new(provider, "assigned-model"), new Dictionary<string, CSweet.Contracts.Analytics.BenchmarkModel>())], [], []), JsonOptions) };
        var campaign = new CSweet.Domain.Analytics.BenchmarkCampaign { Id = Guid.NewGuid(), DefinitionId = definition.Id };
        db.BenchmarkDefinitions.Add(definition); db.BenchmarkCampaigns.Add(campaign);
        db.BenchmarkTrials.Add(new() { Id = Guid.NewGuid(), CampaignId = campaign.Id, OrganizationId = org, Status = "Running" });
        await db.SaveChangesAsync();
        var handler = new PlatformLlmCapabilityHandler(db, new StreamingProviderFactory(), new AgentEmployeeIdentityResolver(db),
            new AgentInstallationConfigurationService(db, new TestAuditEventWriter()), [], new TestMediaAssetService(),
            NullLogger<PlatformLlmCapabilityHandler>.Instance);
        var result = Assert.Single(await ReadAsync(db, handler, provider, org));
        Assert.False(result.Succeeded);
        Assert.Contains("variant", result.Error);
        Assert.Empty(await db.AgentRunLogs.ToListAsync());
    }

    internal static async Task<Guid> AddProviderAsync(CSweetDbContext db)
    {
        var providerId = Guid.NewGuid();
        db.LlmProviderProfiles.Add(new LlmProviderProfile
        {
            Id = providerId,
            Name = "Test provider",
            ProviderType = LlmProviderType.LmStudio,
            BaseUrl = "http://localhost:1234/v1",
            DefaultChatModel = "test-model",
            IsEnabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return providerId;
    }

    private static async Task<IReadOnlyList<CapabilityResult>> ReadAsync(
        CSweetDbContext db, PlatformLlmCapabilityHandler handler,
        Guid providerId, Guid? organizationId = null, Func<CapabilityResult, Task>? observeResult = null, int messageCount = 1)
    {
        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Capability = PlatformCapabilities.LlmChatStream,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new
            {
                providerProfileId = providerId,
                model = "test-model",
                messages = Enumerable.Range(0, messageCount).Select(_ => new { role = "user", text = "Hello" }).ToArray()
            }, JsonOptions))
        };
        var session = new AgentSession(
            Guid.NewGuid().ToString("N"),
            "test-agent",
            Guid.NewGuid().ToString("D"),
            (organizationId ?? Guid.NewGuid()).ToString("D"),
            Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"),
            new AuthorizedAgentGrant(
                new HashSet<string>(),
                new HashSet<string>(),
                new HashSet<string>([PlatformCapabilities.LlmChatStream], StringComparer.Ordinal),
                Revision: 1));
        var results = new List<CapabilityResult>();
        await SeedDispatchAuthorityAsync(db, session);
        await foreach (var result in handler.StreamAsync(session, request, CancellationToken.None))
        {
            results.Add(result);
            if (observeResult is not null) await observeResult(result);
        }
        return results;
    }

    internal static async Task SeedDispatchAuthorityAsync(CSweetDbContext db, AgentSession session)
    {
        var installationId = Guid.Parse(session.InstallationId);
        var installation = await db.AgentInstallations.Include(x => x.Grant).SingleOrDefaultAsync(x => x.Id == installationId);
        if (installation is null)
        {
            installation = new AgentInstallation { Id = installationId, BusinessId = session.BusinessId, IsEnabled = true };
            db.AgentInstallations.Add(installation);
        }
        if (installation.Grant is null)
            installation.Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installationId,
                GrantRevision = session.Grant.Revision, RequiredCapabilitiesJson = JsonSerializer.Serialize(session.Grant.RequestedCapabilities) };
        var runtimeId = Guid.Parse(session.RuntimeInstanceId);
        if (!await db.AgentRuntimeInstances.AnyAsync(x => x.Id == runtimeId))
        {
            var runtime = new AgentRuntimeInstance { Id = runtimeId, AgentInstallationId = installationId, TickId = Guid.Parse(session.TickId),
                RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddHours(1) };
            runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow);
            runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow);
            runtime.TransitionTo(AgentRuntimeStatus.Running, DateTimeOffset.UtcNow);
            db.AgentRuntimeInstances.Add(runtime);
        }
        await db.SaveChangesAsync();
    }

    internal sealed class StreamingProviderFactory(IChatClient? client = null) : ILlmProviderFactory
    {
        private readonly IChatClient _client = client ?? new StreamingChatClient();

        public Task<IChatClient> CreateChatClientAsync(
            Guid providerProfileId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_client);

        public Task<IChatClient> CreateChatClientAsync(
            Guid providerProfileId,
            string? model,
            CancellationToken cancellationToken = default) =>
            CreateChatClientAsync(providerProfileId, cancellationToken);
    }

    private sealed class TestAttachmentResolver(
        Guid attachmentId,
        CommunicationMessageAttachmentResponse descriptor,
        Guid conversationId,
        byte[] bytes) : IConversationAttachmentSourceResolver
    {
        public string Source => "test";
        public int ResolutionCount { get; private set; }

        public Task<ResolvedConversationAttachment?> ResolveAsync(
            Guid organizationId,
            Guid requestedAttachmentId,
            CancellationToken cancellationToken = default)
        {
            if (requestedAttachmentId != attachmentId)
                return Task.FromResult<ResolvedConversationAttachment?>(null);
            ResolutionCount++;
            return Task.FromResult<ResolvedConversationAttachment?>(new(
                descriptor, conversationId, Guid.NewGuid(), new MemoryStream(bytes, writable: false)));
        }
    }

    private sealed class StreamingChatClient : IChatClient
    {
        public IReadOnlyList<ChatMessage> ReceivedMessages { get; private set; } = [];
        public ChatOptions? ReceivedOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Hello world")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ReceivedMessages = messages.ToList();
            ReceivedOptions = options;
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [new TextReasoningContent("Considering the lookup. ") { ProtectedData = "encrypted-roundtrip-only" }]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("Hello ")]);
            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [new FunctionCallContent("call-1", "lookup", new Dictionary<string, object?> { ["key"] = "value" })]);
            yield return new ChatResponseUpdate(ChatRole.Tool,
                [new FunctionResultContent("call-1", JsonSerializer.SerializeToElement(new { value = 42 }))]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("world")]);
            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [new UsageContent(new UsageDetails
                {
                    InputTokenCount = 12,
                    OutputTokenCount = 34,
                    AdditionalCounts = new AdditionalPropertiesDictionary<long>
                    {
                        ["input_cached_tokens"] = 5
                    }
                })]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingAfterUsageChatClient(bool temporary, Exception? failure = null) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [new UsageContent(new UsageDetails { InputTokenCount = 8, OutputTokenCount = 3 })]);
            if (failure is not null) throw failure;
            if (temporary) throw new HttpRequestException("Provider disconnected.");
            throw new InvalidOperationException("Provider stream failed.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingRunLogSaveInterceptor : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context?.ChangeTracker.Entries<AgentRunLog>()
                    .Any(x => x.State == EntityState.Added) == true)
            {
                throw new InvalidOperationException("Telemetry store unavailable.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    internal sealed class TestMediaAssetService : IMediaAssetService
    {
        public Task<MediaAssetResponse> SaveUploadAsync(Guid organizationId, string fileName, string contentType,
            Stream content, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaAssetResponse?> GetAsync(Guid id, Guid organizationId,
            CancellationToken cancellationToken = default) => Task.FromResult<MediaAssetResponse?>(null);

        public Task<(MediaAssetResponse Asset, Stream Content)?> OpenReadAsync(Guid id, Guid organizationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<(MediaAssetResponse Asset, Stream Content)?>(null);

        public Task DeleteAsync(Guid id, Guid organizationId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
