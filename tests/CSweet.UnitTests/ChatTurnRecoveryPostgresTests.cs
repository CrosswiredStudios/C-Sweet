using System.Reflection;
using Sdk = CSweet.Agent.SDK;
using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Application.Core;
using CSweet.Application.Setup;
using CSweet.Api.Chat;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed partial class AgentMemoryServiceTests
{
    [MemoryPostgresFact]
    public async Task RuntimeWaiting_PostgresDeferralSurvivesReconnectAndConcurrentCancellation()
    {
        await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
        var turn = await SeedRecallTurnAsync(fixture);
        await using var workerDb = fixture.Context();
        await workerDb.ChatTurns.Where(x => x.Id == turn.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, ChatTurnStatus.Queued).SetProperty(x => x.Attempt, 0));
        var turns = new ChatTurnService(workerDb);
        Assert.Equal(turn.Id, await turns.ClaimNextAsync("before-restart"));
        var attempt = (await workerDb.ChatTurns.SingleAsync(x => x.Id == turn.Id)).Attempt;
        await turns.DeferForRuntimeAsync(turn.Id, TimeSpan.FromMinutes(1));
        await using var replacementDb = fixture.Context();
        var replacement = new ChatTurnService(replacementDb);
        Assert.Null(await replacement.ClaimNextAsync("after-restart"));
        await replacementDb.ChatTurns.Where(x => x.Id == turn.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.Equal(turn.Id, await replacement.ClaimNextAsync("after-restart"));
        Assert.Equal(attempt, (await replacementDb.ChatTurns.SingleAsync(x => x.Id == turn.Id)).Attempt);
        await replacementDb.ChatTurns.Where(x => x.Id == turn.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ChatTurnStatus.Cancelled));
        // The original worker still tracks a nonterminal snapshot.
        await turns.DeferForRuntimeAsync(turn.Id, TimeSpan.FromMinutes(1));
        Assert.Equal(ChatTurnStatus.Cancelled, (await workerDb.ChatTurns.SingleAsync(x => x.Id == turn.Id)).Status);
    }

    [MemoryPostgresFact]
    public async Task ChatAndBackgroundMemoryTraceWriters_DoNotCollideOnStaleTurns()
    {
        await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
        var turn = await SeedRecallTurnAsync(fixture);
        await using var chatDb = fixture.Context();
        await using var memoryDb = fixture.Context();
        await chatDb.ChatTurns.SingleAsync(x => x.Id == turn.Id);
        await memoryDb.ChatTurns.SingleAsync(x => x.Id == turn.Id);
        var memory = fixture.Service(memoryDb, new UsageProviderFactory());
        var append = typeof(AgentMemoryService).GetMethod("AppendTurnMemoryTraceAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await ((Task)append.Invoke(memory, [turn.Id, "enrichment.completed", "completed", "Enriched", "Done", CancellationToken.None])!);
        await memoryDb.SaveChangesAsync();
        var chat = new ChatTurnService(chatDb);
        await chat.TraceAsync(turn.Id, "draft", "draft.delta", "running", "First pitch");
        await Task.WhenAll(
            chat.TraceAsync(turn.Id, "output", "final.commit", "completed", "Saved"),
            new ChatTurnService(memoryDb).TraceAsync(turn.Id, "memory", "capture.completed", "completed", "Captured"));
        // An unrelated later tracked update must not restore the stale sequence counter.
        memoryDb.ChatTurns.Local.Single(x => x.Id == turn.Id).PartialResponse = "saved response";
        await memoryDb.SaveChangesAsync();
        await using var verify = fixture.Context();
        var sequences = await verify.ChatTurnTraceEvents.Where(x => x.ChatTurnId == turn.Id)
            .OrderBy(x => x.Sequence).Select(x => x.Sequence).ToArrayAsync();
        Assert.Equal(new long[] { 0, 1, 2, 3 }, sequences);
        Assert.Equal(4, (await verify.ChatTurns.SingleAsync(x => x.Id == turn.Id)).NextTraceSequence);
    }

    [MemoryPostgresFact]
    public async Task RecoveredChat_DeliversCompletedDispatchFinalResponseWithoutNewWork()
    {
        await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
        var turn = await SeedRecallTurnAsync(fixture);
        var (_, existing) = await SeedBrokerReadLeaseAsync(fixture);
        var protection = new EphemeralDataProtectionProvider();
        var protector = protection.CreateProtector("CSweet.AgentWorkInbox.v1");
        const string response = "I created revision 1 of the game pitch and submitted it for your review.";
        await using (var db = fixture.Context())
        {
            var work = await db.AgentWorkItems.SingleAsync(x => x.Id == existing.Id);
            work.SourceType = "chat-turn";
            work.SourceId = turn.Id.ToString("D");
            work.IdempotencyKey = $"chat-turn:{turn.Id:D}:attempt:1";
            work.Status = AgentWorkStatus.Completed;
            work.CompletedAt = DateTimeOffset.UtcNow;
            work.ProtectedResult = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(new AgentWorkCompletion(true, null, null)));
            var attempt = await db.AgentWorkAttempts.SingleAsync(x => x.AgentWorkItemId == work.Id);
            attempt.FinishedAt = DateTimeOffset.UtcNow;
            for (var sequence = 1; sequence <= 100; sequence++)
            {
                var draft = new AssistantResponseChunk(turn.ConversationId.ToString("D"), sequence, "draft", false,
                    TurnId: turn.Id, Kind: "draft.delta", Attempt: 1);
                var draftBytes = JsonSerializer.SerializeToUtf8Bytes(draft, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                db.AgentWorkProgress.Add(new AgentWorkProgress { Id = Guid.NewGuid(), AgentWorkItemId = work.Id,
                    AgentWorkAttemptId = attempt.Id, Sequence = sequence, ProtectedValue = protector.Protect(draftBytes),
                    SizeBytes = draftBytes.Length, OccurredAt = DateTimeOffset.UtcNow });
            }
            var chunk = new AssistantResponseChunk(turn.ConversationId.ToString("D"), 101, response, true,
                TurnId: turn.Id, Kind: "final.commit", Attempt: 1);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(chunk, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            db.AgentWorkProgress.Add(new AgentWorkProgress { Id = Guid.NewGuid(), AgentWorkItemId = work.Id,
                AgentWorkAttemptId = attempt.Id, Sequence = 101, ProtectedValue = protector.Protect(bytes),
                SizeBytes = bytes.Length, OccurredAt = DateTimeOffset.UtcNow });
            var current = await db.ChatTurns.SingleAsync(x => x.Id == turn.Id);
            current.Status = ChatTurnStatus.Running;
            current.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        using var provider = RecoveryServices(fixture, protection);
        var worker = new ChatTurnWorker(provider.GetRequiredService<IServiceScopeFactory>(), new ChatStreamRouter(),
            new ChatTurnEventRouter(), Options.Create(new ChatTurnOptions()), NullLogger<ChatTurnWorker>.Instance);
        var owner = (string)typeof(ChatTurnWorker).GetField("_leaseOwner", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        await using (var scope = provider.CreateAsyncScope())
        {
            var turns = scope.ServiceProvider.GetRequiredService<IChatTurnService>();
            Assert.Equal(turn.Id, await turns.ClaimNextAsync(owner));
            await worker.ProcessAsync(scope.ServiceProvider, turn.Id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        }
        await using var verify = fixture.Context();
        var completed = await verify.ChatTurns.SingleAsync(x => x.Id == turn.Id);
        Assert.Equal(ChatTurnStatus.Completed, completed.Status);
        Assert.Equal(1, completed.Attempt);
        Assert.Equal(response, (await verify.CoreConversationMessages.SingleAsync(x => x.Id == completed.AssistantMessageId)).Content);
        Assert.Equal(existing.Id, (await verify.AgentWorkItems.SingleAsync(x => x.SourceId == turn.Id.ToString("D"))).Id);
    }

    [MemoryPostgresFact, Trait("Category", "AgentHarness")]
    public async Task BudgetWaitReleasesActiveChatWorkerAndApprovalReclaimsOriginalDispatch()
    {
        await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
        var turn = await SeedRecallTurnAsync(fixture);
        var (session, bootstrap) = await SeedBrokerReadLeaseAsync(fixture);
        var protection = new EphemeralDataProtectionProvider();
        using var provider = RecoveryServices(fixture, protection);
        using var worker = new ChatTurnWorker(provider.GetRequiredService<IServiceScopeFactory>(), new ChatStreamRouter(),
            new ChatTurnEventRouter(), Options.Create(new ChatTurnOptions()), NullLogger<ChatTurnWorker>.Instance);
        var owner = (string)typeof(ChatTurnWorker).GetField("_leaseOwner", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        await using var scope = provider.CreateAsyncScope();
        var turns = scope.ServiceProvider.GetRequiredService<IChatTurnService>();
        await using var db = fixture.Context();
        await db.AgentWorkItems.Where(x => x.Id == bootstrap.Id).ExecuteDeleteAsync();
        var prepared = await fixture.Service(db, new UsageProviderFactory()).PrepareTurnRecallAsync(turn.Id, includeMemory: false);
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var work = await inbox.EnqueueAsync(session.BusinessId, fixture.InstallationId, AgentWorkKind.Event,
            AgentChatEvents.UserMessageReceivedEvent, RecallPayload(prepared, turn), $"chat-turn:{turn.Id:D}:attempt:1",
            DateTimeOffset.UtcNow.AddMinutes(5), sourceType: "chat-turn", sourceId: turn.Id.ToString("D"),
            memoryRecallReceiptJson: prepared.ReceiptJson);
        var current = await db.ChatTurns.SingleAsync(x => x.Id == turn.Id);
        current.Status = ChatTurnStatus.Running;
        current.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        // The approved work deadline can outlive the original chat timeout.
        current.CreatedAt = DateTimeOffset.UtcNow.AddHours(-1);
        work.DeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5);
        await db.SaveChangesAsync();
        Assert.Equal(turn.Id, await turns.ClaimNextAsync(owner));
        work.Status = AgentWorkStatus.WaitingForBudget;
        work.BudgetWaitStartedAt = DateTimeOffset.UtcNow;
        work.BudgetWaitMaximumUsd = .79m;
        work.BudgetInterruptionCount = 1;
        await db.SaveChangesAsync();
        await worker.ProcessAsync(scope.ServiceProvider, turn.Id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await db.Entry(current).ReloadAsync();
        Assert.Equal(ChatTurnStatus.Queued, current.Status);
        Assert.Null(current.LeaseOwner);
        Assert.Null(current.AssistantMessageId);
        current.LeaseUntil = DateTimeOffset.UtcNow.AddSeconds(-1);
        var otherChat = new Conversation { Id = Guid.NewGuid(), OrganizationId = fixture.OrganizationId,
            AgentOrganizationUserId = fixture.EmployeeId, InitiatedByOrganizationUserId = fixture.HumanId };
        db.CoreConversations.Add(otherChat);
        await db.SaveChangesAsync();
        var another = await new ChatTurnService(db).StartAsync(fixture.OrganizationId, otherChat.Id, "Review the budget");
        await using var replacement = fixture.Context();
        var restarted = new ChatTurnService(replacement);
        Assert.Equal(another!.Turn.Id, await restarted.ClaimNextAsync("new-worker"));
        Assert.Null(await restarted.ClaimNextAsync("new-worker"));
        await CSweet.Infrastructure.Llm.InferenceBudgetService.ResumeAsync(db, fixture.OrganizationId, null, .99m, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        Assert.Equal(turn.Id, await restarted.ClaimNextAsync(owner));
        Assert.Equal(1, (await replacement.ChatTurns.SingleAsync(x => x.Id == turn.Id)).Attempt);
        var delivery = DeliverySession(session);
        var lease = await inbox.ClaimAsync(delivery, default);
        Assert.NotNull(lease);
        Assert.Equal(work.Id, lease.WorkId);
        var platform = new CSweet.Agent.SDK.AgentTestRuntime();
        var host = new AgentTestHost(new FundedChatEmployee(), platform, businessId: session.BusinessId, installationId: session.InstallationId);
        var result = await host.DeliverEventAsync(lease.Name, lease.Payload, lease.WorkId);
        Assert.True(result.Succeeded);
        var redelivered = new CSweet.Agent.SDK.AgentTestRuntime();
        var fresh = new AgentTestHost(new FundedChatEmployee(), redelivered, businessId: session.BusinessId, installationId: session.InstallationId);
        Assert.True((await fresh.DeliverEventAsync(lease.Name, lease.Payload, lease.WorkId)).Succeeded);
        foreach (var source in new[] { platform, redelivered })
        {
            long number = 0;
            foreach (var entry in source.Progress)
                await inbox.AppendProgressAsync(delivery, lease.WorkId, lease.Attempt, lease.LeaseToken, ++number, entry, default);
        }
        var progress = await inbox.ReadProgressAfterAsync(lease.WorkId, 0, default);
        var checkpoint = Assert.Single(progress, x => x.Checkpoint != null).Checkpoint!;
        Assert.Equal("thinking", checkpoint.Reasoning);
        Assert.Equal("corrected", checkpoint.Draft);
        Assert.Equal("discard", Assert.Single(checkpoint.PreviousDrafts));
        Assert.Equal(3, progress.Count); // checkpoint, draft reset, terminal commit
        await inbox.CompleteAsync(delivery, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, null, null), default);
        await using var replay = provider.CreateAsyncScope();
        await worker.ProcessAsync(replay.ServiceProvider, turn.Id, default).WaitAsync(TimeSpan.FromSeconds(15));
        await db.Entry(current).ReloadAsync();
        Assert.Equal(ChatTurnStatus.Completed, current.Status);
        Assert.Single(await db.ChatTurnTraceEvents.Where(x => x.ChatTurnId == turn.Id && x.EventType == "chat.text").ToListAsync());
        Assert.False(await db.ChatTurnTraceEvents.AnyAsync(x => x.ChatTurnId == turn.Id && x.EventType.EndsWith(".delta")));
        var history = await replay.ServiceProvider.GetRequiredService<IChatTurnService>().ListEventsAsync(fixture.OrganizationId, turn.Id);
        var saved = Assert.Single(history, x => x.EventType == "chat.text").Details!.Value;
        Assert.Equal("thinking", saved.GetProperty("reasoning").GetString());
        Assert.Equal("corrected", saved.GetProperty("draft").GetString());
        Assert.Equal("discard", saved.GetProperty("previousDrafts")[0].GetString());
        Assert.Equal("Receipt saved.", (await db.CoreConversationMessages.SingleAsync(x => x.Id == current.AssistantMessageId)).Content);
        Assert.Null(await inbox.ClaimAsync(delivery, default));

        // Simulate losing the worker after committing the reply but before completing the turn.
        var messageId = current.AssistantMessageId;
        current.Status = ChatTurnStatus.FinalizingMemory;
        current.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await using var afterCommit = provider.CreateAsyncScope();
        var recovery = afterCommit.ServiceProvider.GetRequiredService<IChatTurnService>();
        Assert.Equal(turn.Id, await recovery.ClaimNextAsync(owner));
        await worker.ProcessAsync(afterCommit.ServiceProvider, turn.Id, default);
        await db.Entry(current).ReloadAsync();
        Assert.Equal(messageId, current.AssistantMessageId);
        Assert.Equal(ChatTurnStatus.CompletedWithWarnings, current.Status);
        Assert.Equal(1, await db.CoreConversationMessages.CountAsync(x => x.ChatTurnId == turn.Id && x.Role == ConversationRole.Assistant));
        Assert.Equal(1, await db.MemoryCaptureOutbox.CountAsync(x => x.ConversationMessageId == messageId));
        Assert.Null(await inbox.ClaimAsync(delivery, default));
    }

    private sealed class MediaChatWorker : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.media";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(Sdk.AgentEventEnvelope envelope, Sdk.AgentRuntimeContext context,
            CancellationToken token)
        {
            var message = envelope.Data.Deserialize<Sdk.CommunicationMessageReceivedEvent>(JsonSerializerOptions.Web)!;
            await context.ReportProgressAsync(new { stage = "queueing" }, token);
            await using var stream = context.CreateTurnStream(message.ConversationId, message.TurnId, message.Attempt);
            await stream.CommitAsync("Queued.", token);
        }
    }

    [MemoryPostgresFact, Trait("Category", "AgentHarness")]
    public async Task Media_chat_final_commit_survives_work_progress()
    {
        await using var fixture = await DurabilityFixture.CreateAsync(postgres: true);
        var turn = await SeedRecallTurnAsync(fixture);
        var (session, bootstrap) = await SeedBrokerReadLeaseAsync(fixture);
        var protection = new EphemeralDataProtectionProvider();
        await using var db = fixture.Context();
        await db.AgentWorkItems.Where(x => x.Id == bootstrap.Id).ExecuteDeleteAsync();
        var prepared = await fixture.Service(db, new UsageProviderFactory()).PrepareTurnRecallAsync(turn.Id, includeMemory: false);
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var work = await inbox.EnqueueAsync(session.BusinessId, fixture.InstallationId, AgentWorkKind.Event,
            AgentChatEvents.UserMessageReceivedEvent, RecallPayload(prepared, turn), $"chat-turn:{turn.Id:D}:attempt:1",
            DateTimeOffset.UtcNow.AddMinutes(5), sourceType: "chat-turn", sourceId: turn.Id.ToString("D"),
            memoryRecallReceiptJson: prepared.ReceiptJson);
        var delivery = DeliverySession(session);
        var lease = await inbox.ClaimAsync(delivery, default);
        Assert.NotNull(lease);
        Assert.Equal(work.Id, lease.WorkId);
        var platform = new Sdk.AgentTestRuntime();
        var host = new AgentTestHost(new MediaChatWorker(), platform, businessId: session.BusinessId, installationId: session.InstallationId);
        Assert.True((await host.DeliverEventAsync(lease.Name, lease.Payload, lease.WorkId)).Succeeded);
        long sequence = 0;
        foreach (var payload in platform.Progress)
        {
            // AgentRuntimeWorker.LeaseProgressReporter uses the CLR casing of the SDK event.
            var value = payload.TryGetProperty("kind", out _)
                ? JsonSerializer.SerializeToElement(payload.Deserialize<Sdk.AgentTurnStreamEvent>(JsonSerializerOptions.Web))
                : payload;
            await inbox.AppendProgressAsync(delivery, work.Id, lease.Attempt, lease.LeaseToken, ++sequence, value, default);
        }
        await using var replacement = fixture.Context();
        var records = await new AgentWorkInbox(replacement, protection, TimeProvider.System)
            .ReadProgressAfterAsync(work.Id, 0, default);
        var final = records.Last();
        Assert.Null(final.Checkpoint);
        var answer = final.Value.Deserialize<Sdk.AgentTurnStreamEvent>(JsonSerializerOptions.Web)!;
        Assert.True(answer.IsFinal);
        Assert.Equal("Queued.", answer.Delta);
    }

    private sealed class FundedChatEmployee : CSweet.Agent.SDK.CSweetAgentBase
    {
        public override string AgentId => "memory.test";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(CSweet.Agent.SDK.AgentEventEnvelope envelope, CSweet.Agent.SDK.AgentRuntimeContext context, CancellationToken ct)
        {
            var message = envelope.Data.Deserialize<UserMessageReceived>(JsonSerializerOptions.Web)!;
            var seq = 0;
            foreach (var (kind, text) in new[] { ("reasoning.delta", "think"), ("reasoning.delta", "ing"),
                ("draft.delta", "discard"), ("draft.reset", ""), ("draft.delta", "corrected") })
                await context.ReportProgressAsync(new AssistantResponseChunk(message.ConversationId, ++seq, text, false,
                    TurnId: message.TurnId, Kind: kind, Attempt: message.Attempt), ct);
            await context.ReportProgressAsync(new AssistantResponseChunk(message.ConversationId, ++seq, "Receipt saved.", true,
                TurnId: message.TurnId, Kind: "final.commit", Attempt: message.Attempt), ct);
        }
    }

    private static ServiceProvider RecoveryServices(DurabilityFixture fixture, IDataProtectionProvider protection)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => fixture.Context());
        services.AddScoped<IChatTurnService>(p => new ChatTurnService(p.GetRequiredService<CSweetDbContext>(), chatProtection: protection));
        services.AddScoped<IConversationService>(p => new ConversationService(p.GetRequiredService<CSweetDbContext>()));
        services.AddScoped<IAgentMemoryService>(p => fixture.Service(p.GetRequiredService<CSweetDbContext>(), new UsageProviderFactory()));
        services.AddScoped<AgentWorkInbox>(p => new AgentWorkInbox(p.GetRequiredService<CSweetDbContext>(), protection, TimeProvider.System));
        services.AddSingleton<IAgentInstallationConfigurationService>(new StaticInstallationConfigurationService(fixture.InstallationId, fixture.ProviderId, "test-model"));
        services.AddSingleton<IAgentInteractiveRuntimeService>(new OfflineRecoveryRuntime());
        services.AddSingleton<IAuditEventWriter>(new ResetMessageAudit());
        return services.BuildServiceProvider();
    }

    private sealed class OfflineRecoveryRuntime : IAgentInteractiveRuntimeService
    {
        public Task<CSweet.Contracts.Agents.AgentRuntimeReadinessResponse> EnsureReadyAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Completed durable work must recover without requiring a running agent.");
        public Task<CSweet.Contracts.Agents.AgentRuntimeReadinessResponse> GetStatusAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Completed durable work must recover without requiring a running agent.");
    }
}
