using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Api.Chat;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using CSweet.Memory;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Sdk = CSweet.Agent.SDK;

namespace CSweet.UnitTests;

public sealed partial class AgentMemoryServiceTests
{
    private sealed class MemoryPromptReceiver : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.memory-receiver";
        public override string Version => "1.0.0";
        public List<Sdk.CommunicationMessageReceivedEvent> Messages { get; } = [];

        public override Task HandleEventAsync(Sdk.AgentEventEnvelope envelope, Sdk.AgentRuntimeContext context,
            CancellationToken token)
        {
            Messages.Add(envelope.Data.Deserialize<Sdk.CommunicationMessageReceivedEvent>(JsonSerializerOptions.Web)!);
            return Task.CompletedTask;
        }
    }

    // The test asserts transport integrity and the controls. Test-MemoryBaseline also grades
    // the observed noise so that a known quality failure never becomes an expected answer.
    [MemoryPostgresFact, Trait("Category", "AgentHarness")]
    public async Task MemoryBaselineLaunchReachesCallbackWithAndWithoutOptionalRecall()
    {
        using var stream = typeof(AgentMemoryServiceTests).Assembly
            .GetManifestResourceStream("MemoryChallenges.employee-retrieval-v3.json")!;
        using var reader = new StreamReader(stream);
        var bytes = Encoding.UTF8.GetBytes(await reader.ReadToEndAsync());
        var datasetHash = Convert.ToHexString(SHA256.HashData(bytes));
        using var dataset = JsonDocument.Parse(bytes);
        var question = dataset.RootElement.GetProperty("Questions").EnumerateArray()
            .Single(q => q.GetProperty("Id").GetString() == "eval-launch-audience");
        var query = question.GetProperty("Query").GetString()!;
        var key = question.GetProperty("Required").EnumerateArray().Single().GetString();
        var answer = dataset.RootElement.GetProperty("Evidence").EnumerateArray()
            .Single(e => e.GetProperty("Key").GetString() == key).GetProperty("Text").GetString()!;
        const string noise = "printer toner";
        var rows = new List<object>();
        var directory = Environment.GetEnvironmentVariable("CSWEET_MEMORY_CHALLENGE_RESULTS");
        foreach (var enabled in new[] { false, true })
        {
            await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
            await using var db = fixture.Context();
            var service = fixture.Service(db, new UsageProviderFactory());
            var first = await db.CoreConversationMessages.SingleAsync();
            var now = DateTimeOffset.UtcNow;
            var message = new ConversationMessage
            {
                Id = Guid.NewGuid(), ConversationId = first.ConversationId, Role = ConversationRole.User,
                SenderOrganizationUserId = fixture.HumanId, Content = query, CreatedAt = now
            };
            var turn = new ChatTurn
            {
                Id = Guid.NewGuid(), OrganizationId = fixture.OrganizationId, ConversationId = message.ConversationId,
                UserMessageId = message.Id, TargetAgentOrganizationUserId = fixture.EmployeeId,
                Attempt = 1, Status = ChatTurnStatus.RecallingMemory, CreatedAt = now, UpdatedAt = now
            };
            db.Add(message);
            db.ChatTurns.Add(turn);
            (await db.AgentInstallations.SingleAsync()).SetupState = PluginSetupState.Ready;
            await db.SaveChangesAsync();
            // Same-project distractors from the 1,000-row store exercise, isolated from warehouse noise.
            for (var i = 0; i <= 100; i++)
            {
                var id = Guid.NewGuid();
                var text = i == 0 ? answer :
                    $"LANTERN-63 project meeting {(i - 1) * 10} discussed snack orders and {noise} deliveries.";
                var at = now.AddMinutes(-10).AddSeconds(i);
                await fixture.Store.AppendEpisodeAsync(new MemoryEpisode(id, fixture.Partition, MemoryScope.User,
                    text, "text/plain", new MemorySource("user", id.ToString()), "checksum", at, at, id.ToString(),
                    Sensitivity: MemorySensitivity.Personal));
            }

            // The baseline script runs this test alone because Npgsql activities are process-wide.
            var commands = 0;
            using var counter = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
                ActivityStarted = a => { if (a.Kind == ActivityKind.Client) Interlocked.Increment(ref commands); }
            };
            if (directory is not null) ActivitySource.AddActivityListener(counter);
            var start = Stopwatch.GetTimestamp();
            var prepared = await service.PrepareTurnRecallAsync(turn.Id, includeMemory: enabled);
            var elapsed = Stopwatch.GetElapsedTime(start);
            var calls = commands;
            if (directory is not null) Assert.True(calls > 0);

            var payload = new UserMessageReceived(fixture.ProviderId, turn.ConversationId.ToString(),
                fixture.HumanId.ToString(), prepared.AgentPrompt, prepared.Metadata!.Context, turn.Id,
                turn.Attempt, turn.UserMessageId)
            {
                CurrentMessageContent = prepared.CurrentMessageContent, Attachments = prepared.Metadata.Attachments,
                WorkContext = prepared.Metadata.WorkContext
            };
            var wire = JsonSerializer.SerializeToElement(payload, MemoryRecallDispatchEvidence.Json);
            var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
            var work = await inbox.EnqueueAsync(fixture.OrganizationId.ToString(), fixture.InstallationId,
                AgentWorkKind.Event, AgentChatEvents.UserMessageReceivedEvent, wire, $"chat-turn:{turn.Id}",
                now.AddMinutes(10), correlationId: turn.Id.ToString(), causationId: message.Id.ToString(),
                sourceType: "chat-turn", sourceId: turn.Id.ToString(), memoryRecallReceiptJson: prepared.ReceiptJson);
            var persisted = await db.AgentWorkItems.AsNoTracking().SingleAsync();
            Assert.Equal(work.Id, persisted.Id);
            MemoryRecallDispatchEvidence.ValidatePromptPayload(prepared.ReceiptJson, wire);
            await new MemoryRecallDispatchEvidence(db).AuthorizeWorkAsync(persisted, fixture.EmployeeId.ToString("D"), default);
            var receiver = new MemoryPromptReceiver();
            var identity = new Sdk.AgentIdentity(fixture.EmployeeId.ToString("D"), "Receiver", null, null, null,
                [], null, null, null);
            var host = new AgentTestHost(receiver, new Sdk.AgentTestRuntime(), identity,
                fixture.OrganizationId.ToString("D"), fixture.InstallationId.ToString("D"));
            var result = await host.DeliverEventAsync(work.Name, wire, work.Id);
            Assert.True(result.Succeeded, result.Error);
            var received = Assert.Single(receiver.Messages);
            Assert.Equal(message.Id, received.MessageId);
            Assert.Equal(prepared.AgentPrompt, received.Message);
            Assert.Contains(query, received.Message);
            var requiredCopies = received.Message.Split(answer).Length - 1;
            var distractorCopies = received.Message.Split(noise).Length - 1;
            if (enabled) Assert.True(requiredCopies >= 1);
            else
            {
                Assert.Equal(0, requiredCopies);
                Assert.Equal(0, distractorCopies);
            }
            rows.Add(new
            {
                datasetHash, mode = enabled ? "current" : "off", requiredCopies, distractorCopies,
                commands = calls, prepareMilliseconds = elapsed.TotalMilliseconds,
                memoryCharacters = prepared.Context?.Length ?? 0, promptCharacters = received.Message.Length
            });
        }
        if (directory is not null)
            await File.WriteAllTextAsync(Path.Combine(directory, "launch-callback.json"), JsonSerializer.Serialize(rows));
    }
}
