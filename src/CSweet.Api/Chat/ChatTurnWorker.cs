using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AI.Providers;
using CSweet.Application.Core;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Setup;
using CSweet.Communications.Abstractions;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Api.Chat;

public sealed class ChatTurnWorker(
    IServiceScopeFactory scopeFactory,
    IChatStreamRouter outputRouter,
    IChatTurnEventRouter eventRouter,
    IOptions<ChatTurnOptions> options,
    ILogger<ChatTurnWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Meter Meter = new("CSweet.Application.ChatTurns");
    private static readonly Counter<long> TurnCompletions = Meter.CreateCounter<long>("csweet.chat.turns.completed");
    private static readonly Counter<long> TurnFailures = Meter.CreateCounter<long>("csweet.chat.turns.failed");
    private static readonly Counter<long> DraftResets = Meter.CreateCounter<long>("csweet.chat.turn.stream.draft_resets");
    private static readonly Counter<long> StreamCommits = Meter.CreateCounter<long>("csweet.chat.turn.stream.commits");
    private static readonly Counter<long> StreamFailures = Meter.CreateCounter<long>("csweet.chat.turn.stream.failures");
    private static readonly Counter<long> TraceRedactions = Meter.CreateCounter<long>("csweet.chat.turn.stream.redactions");
    private static readonly Histogram<double> TurnDuration = Meter.CreateHistogram<double>("csweet.chat.turn.duration", "ms");
    private static readonly Histogram<double> FirstOutputLatency = Meter.CreateHistogram<double>("csweet.chat.turn.first_output", "ms");
    private readonly string _leaseOwner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var turns = scope.ServiceProvider.GetRequiredService<IChatTurnService>();
                var turnId = await turns.ClaimNextAsync(_leaseOwner, stoppingToken);
                if (!turnId.HasValue)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, turnId.Value, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Chat turn worker processing pass failed.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    internal async Task ProcessAsync(IServiceProvider services, Guid turnId, CancellationToken stoppingToken)
    {
        var turns = services.GetRequiredService<IChatTurnService>();
        var db = services.GetRequiredService<CSweetDbContext>();
        var memory = services.GetRequiredService<IAgentMemoryService>();
        var conversations = services.GetRequiredService<IConversationService>();
        var runtime = services.GetRequiredService<IAgentInteractiveRuntimeService>();
        var configurations = services.GetRequiredService<IAgentInstallationConfigurationService>();
        var inbox = services.GetRequiredService<AgentWorkInbox>();
        var audit = services.GetRequiredService<IAuditEventWriter>();
        var turn = await db.ChatTurns
            .Include(x => x.UserMessage!).ThenInclude(x => x.Mentions).ThenInclude(x => x.MentionedOrganizationUser)
            .Include(x => x.UserMessage!).ThenInclude(x => x.Attachments)
            .Include(x => x.Conversation)
            .SingleAsync(x => x.Id == turnId, stoppingToken);
        var conversation = turn.Conversation!;
        var userMessage = turn.UserMessage!;

        using var budgetWait = new CancellationTokenSource();
        using var hardTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, budgetWait.Token);
        Task? workPump = null;
        var deferred = false;
        try
        {
            if (turn.AssistantMessageId is Guid saved)
            {
                // A previous worker committed the reply, delivery and memory outbox.
                // Resume finalization only. Pending memory capture has its own worker.
                await turns.CompleteAsync(turnId, saved, memoryWarning: true, stoppingToken);
                return;
            }
            var dispatchKey = $"chat-turn:{turnId:D}:attempt:{turn.Attempt}";
            var existingDispatch = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(x =>
                x.OrganizationId == turn.OrganizationId.ToString("D") && x.SourceType == "chat-turn" &&
                x.SourceId == turnId.ToString("D") && x.IdempotencyKey == dispatchKey, stoppingToken);
            // An approval extends the durable job's deadline by the time it spent waiting.
            var remaining = existingDispatch?.Status switch
            {
                null => RemainingTurnTime(turn.CreatedAt, options.Value.HardTimeout, DateTimeOffset.UtcNow),
                AgentWorkStatus.WaitingForBudget or AgentWorkStatus.Completed => options.Value.HardTimeout,
                _ => existingDispatch.DeadlineAt - DateTimeOffset.UtcNow
            };
            hardTimeout.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            var installationId = await conversations.GetAgentInstallationIdForEmployeeAsync(turn.TargetAgentOrganizationUserId, hardTimeout.Token)
                ?? throw new InvalidOperationException("The agent employee is not linked to an installation.");
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.PrepareChatAsync(db, turn, installationId, hardTimeout.Token);
            // Recover already-dispatched results even while the employee is offline. For new
            // work, check readiness before recalling memory and release the worker while waiting.
            if (existingDispatch is null && !await PrepareRuntimeAsync(runtime, turns, installationId, turnId,
                    options.Value.CapabilityRetryDelay, hardTimeout.Token))
            {
                if (!await db.ChatTurnTraceEvents.AnyAsync(x => x.ChatTurnId == turnId && x.EventType == "runtime.waiting", hardTimeout.Token))
                    await PublishTraceAsync(turns, turnId, "system", "runtime.waiting", "queued", "Waiting for agent startup",
                        "Your reply is saved and will be delivered when the agent finishes starting or restarting.", cancellationToken: hardTimeout.Token);
                deferred = true;
                return;
            }

            await PublishTraceAsync(turns, turnId, "system", turn.Attempt > 1 ? "turn.restarted" : "turn.started", "running", turn.Attempt > 1 ? "Turn restarted" : "Turn started",
                "The durable turn worker accepted this request.", new { turn.Attempt }, cancellationToken: hardTimeout.Token);

            var recallWatch = Stopwatch.StartNew();
            await PublishTraceAsync(turns, turnId, "memory", "recall.started", "running", "Searching memory",
                "Searching relationship, employee, and organization memory namespaces.", cancellationToken: hardTimeout.Token);
            string? recalledMemory;
            PreparedMemoryRecall preparedRecall;
            using (var memoryTimeout = CancellationTokenSource.CreateLinkedTokenSource(hardTimeout.Token))
            {
                memoryTimeout.CancelAfter(options.Value.MemoryOperationTimeout);
                try
                {
                    preparedRecall = await memory.PrepareTurnRecallAsync(turnId, cancellationToken: memoryTimeout.Token);
                    recalledMemory = preparedRecall.Context;
                }
                catch (OperationCanceledException) when (memoryTimeout.IsCancellationRequested && !hardTimeout.IsCancellationRequested)
                {
                    recalledMemory = null;
                    preparedRecall = await memory.PrepareTurnRecallAsync(turnId, includeMemory: false, cancellationToken: hardTimeout.Token);
                    await PublishTraceAsync(turns, turnId, "memory", "recall.bypassed", "warning", "Memory search bypassed",
                        $"Memory did not respond within {options.Value.MemoryOperationTimeout.TotalSeconds:g} seconds. Continuing with the original message.",
                        cancellationToken: hardTimeout.Token);
                }
            }
            recallWatch.Stop();
            await PublishTraceAsync(turns, turnId, "memory", "recall.completed", "completed", "Memory search complete",
                string.IsNullOrWhiteSpace(recalledMemory) ? "No relevant memories were selected." : recalledMemory,
                new
                {
                    selected = !string.IsNullOrWhiteSpace(recalledMemory),
                    characters = recalledMemory?.Length ?? 0,
                    characterBudget = AgentMemoryService.RecallContextCharacterBudget
                }, "Personal", recallWatch.ElapsedMilliseconds, hardTimeout.Token);

            try
            {
                using var memoryTimeout = CancellationTokenSource.CreateLinkedTokenSource(hardTimeout.Token);
                memoryTimeout.CancelAfter(options.Value.MemoryOperationTimeout);
                await memory.CaptureMessageAsync(userMessage.Id, cancellationToken: memoryTimeout.Token);
                await PublishTraceAsync(turns, turnId, "memory", "capture.completed", "completed", "User episode captured",
                    "The original user message was captured without modifying the persisted chat message.", cancellationToken: hardTimeout.Token);
            }
            catch (OperationCanceledException) when (!hardTimeout.IsCancellationRequested)
            {
                await PublishTraceAsync(turns, turnId, "memory", "capture.deferred", "warning", "User capture deferred",
                    "Memory capture timed out. Chat is continuing without waiting for it.", cancellationToken: hardTimeout.Token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await PublishTraceAsync(turns, turnId, "memory", "capture.deferred", "warning", "User capture deferred",
                    exception.Message, cancellationToken: hardTimeout.Token);
            }

            var configuration = await configurations.GetAsync(installationId, hardTimeout.Token);
            var configuredProviderId = GetConfiguredProviderId(configuration);
            var providerId = configuredProviderId.HasValue && await conversations.IsProviderProfileEnabledAsync(configuredProviderId.Value, hardTimeout.Token)
                ? configuredProviderId
                : await conversations.GetDefaultProviderProfileIdAsync(hardTimeout.Token);
            if (!providerId.HasValue) throw new InvalidOperationException("No enabled LLM provider is configured.");

            var output = new System.Text.StringBuilder();
            Guid? terminalResourceChangeRequestId = null;
            Guid? terminalQuestionMessageId = null;
            Guid? statusProjectId = null;
            var bypassMemory = false;
            string? fallbackReason = null;
            var memoryWasRecalled = !string.IsNullOrWhiteSpace(recalledMemory);
            var metadata = preparedRecall.Metadata ?? throw new ProviderDispatchDeniedException();
            var senderOrganizationUserId = metadata.Sender.OrganizationUserId;
            var eventContext = metadata.Context;
            var agentPrompt = preparedRecall.AgentPrompt;
            try
            {
                if (await IsCancelledAsync(db, turnId, hardTimeout.Token))
                    return;

                await turns.SetStatusAsync(turnId, ChatTurnStatus.Dispatching.ToString(), cancellationToken: hardTimeout.Token);
                if (await IsCancelledAsync(db, turnId, hardTimeout.Token))
                    return;
                outputRouter.BindAlias(conversation.Id, turnId);
                var reader = outputRouter.Subscribe(turnId);
                var payload = new UserMessageReceived(
                    providerId.Value,
                    conversation.Id.ToString(),
                    senderOrganizationUserId.ToString(),
                    agentPrompt,
                    eventContext,
                    turnId,
                    turn.Attempt,
                    turn.UserMessageId)
                {
                    CurrentMessageContent = preparedRecall.CurrentMessageContent,
                    Attachments = metadata.Attachments,
                    WorkContext = metadata.WorkContext
                };

                await PublishTraceAsync(turns, turnId, "model", "model.dispatched", "running", "Assistant dispatched",
                    "The request was submitted as durable agent work.", new
                    {
                        providerProfileId = providerId,
                        model = GetConfiguredString(configuration, "llmModel"),
                        installationId
                    }, cancellationToken: hardTimeout.Token);
                // A recovered turn may have already completed its business effects. Reuse its
                // original payload/recall certificate and replay durable progress to the UI.
                if (existingDispatch is not null && existingDispatch.AgentInstallationId != installationId)
                    throw new InvalidOperationException("The employee's installation changed after the chat was dispatched.");
                var work = existingDispatch ?? await inbox.EnqueueAsync(
                    conversation.OrganizationId.ToString("D"),
                    installationId,
                    CSweet.Domain.Setup.AgentWorkKind.Event,
                    AgentChatEvents.UserMessageReceivedEvent,
                    JsonSerializer.SerializeToElement(payload, JsonOptions),
                    dispatchKey,
                    turn.CreatedAt.Add(options.Value.HardTimeout),
                    correlationId: turnId.ToString("D"),
                    causationId: turn.UserMessageId.ToString("D"),
                    sourceType: "chat-turn",
                    sourceId: turnId.ToString("D"),
                    maximumAttempts: 3,
                    cancellationToken: hardTimeout.Token,
                    memoryRecallReceiptJson: preparedRecall.ReceiptJson);
                await turns.SetStatusAsync(turnId, ChatTurnStatus.Running.ToString(), cancellationToken: hardTimeout.Token);
                workPump = PumpAgentWorkAsync(work.Id, turnId, turn.Attempt, hardTimeout, budgetWait);

                await using var chunks = reader.ReadAllAsync(hardTimeout.Token).GetAsyncEnumerator(hardTimeout.Token);
                while (true)
                {
                    if (!await chunks.MoveNextAsync()) break;
                    var chunk = chunks.Current;
                    if (chunk.Attempt != 0 && chunk.Attempt != turn.Attempt) continue;
                    if (await db.ChatTurns.AsNoTracking().AnyAsync(x => x.Id == turnId && x.Status == ChatTurnStatus.Cancelled, hardTimeout.Token))
                        return;
                    if (string.Equals(chunk.Error, "agent_no_response", StringComparison.Ordinal))
                        throw new AgentNoResponseException(chunk.Delta);
                    if (!string.IsNullOrWhiteSpace(chunk.Error))
                    {
                        if (chunk.Error == CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException.Code)
                            throw new CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException();
                        if (chunk.Error == CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException.FailureCode)
                            throw new CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException(
                                CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException.RetainedEvidence);
                        await PublishTraceAsync(turns, turnId, "model", "agent.error", "failed", "Agent reported an error",
                            chunk.Delta,
                            new { kind = chunk.Kind, code = chunk.Error },
                            cancellationToken: hardTimeout.Token);
                        throw new InvalidOperationException(chunk.Delta);
                    }
                    if (TryGetTerminalQuestionMessageId(chunk, out var questionMessageId))
                    {
                        terminalQuestionMessageId = questionMessageId;
                        output.Clear();
                        await turns.ReplaceOutputAsync(turnId, string.Empty, hardTimeout.Token);
                        break;
                    }
                    if (TryGetTerminalResourceChangeRequestId(chunk, out var resourceChangeRequestId))
                    {
                        terminalResourceChangeRequestId = resourceChangeRequestId;
                        await PublishTraceAsync(turns, turnId, "output", "output.durable-approval", "completed",
                            "Hiring plan approval requested",
                            $"The durable approval request {resourceChangeRequestId:D} is the terminal response for this turn.",
                            new { resourceChangeRequestId }, cancellationToken: hardTimeout.Token);
                        break;
                    }
                    if (chunk.Checkpoint is { } checkpoint)
                    {
                        output.Clear().Append(checkpoint.Output);
                        var snapshot = await turns.TraceAsync(turnId, "output", "chat.text", "running", "Agent response",
                            details: checkpoint, sensitivity: NormalizeSensitivity(checkpoint.Sensitivity), cancellationToken: hardTimeout.Token);
                        eventRouter.Publish(snapshot);
                        continue;
                    }
                    if (chunk.Kind == "progress")
                    {
                        await PublishTraceAsync(turns, turnId, "model", "agent.progress", "running", chunk.Delta,
                            details: chunk.Metadata, cancellationToken: hardTimeout.Token);
                        if (chunk.IsFinal) break;
                        continue;
                    }
                    if (chunk.Kind == AgentTurnStreamKinds.ReasoningCompleted)
                    {
                        await PublishTraceAsync(turns, turnId, "reasoning", chunk.Kind, "completed", "Reasoning complete",
                            sensitivity: NormalizeSensitivity(chunk.Sensitivity),
                            cancellationToken: hardTimeout.Token);
                        continue;
                    }
                    if (chunk.Kind is AgentTurnStreamKinds.ActivityStarted or
                        AgentTurnStreamKinds.ActivityCompleted or AgentTurnStreamKinds.ActivityFailed)
                    {
                        var activityStatus = chunk.Kind == AgentTurnStreamKinds.ActivityStarted ? "running" :
                            chunk.Kind == AgentTurnStreamKinds.ActivityCompleted ? "completed" : "failed";
                        var activityDuration = chunk.Metadata is not null &&
                            chunk.Metadata.TryGetValue("durationMs", out var durationValue) &&
                            long.TryParse(durationValue, out var parsedDuration)
                                ? parsedDuration
                                : (long?)null;
                        await PublishTraceAsync(turns, turnId, "activity", chunk.Kind, activityStatus,
                            ChatTraceSanitizer.SanitizeText(chunk.Delta),
                            details: ChatTraceSanitizer.SanitizeMetadata(chunk.Metadata),
                            sensitivity: NormalizeSensitivity(chunk.Sensitivity),
                            durationMs: activityDuration,
                            cancellationToken: hardTimeout.Token);
                        continue;
                    }
                    if (chunk.Kind == AgentTurnStreamKinds.DraftReset)
                    {
                        DraftResets.Add(1);
                        await PublishTraceAsync(turns, turnId, "draft", chunk.Kind, "running",
                            "Draft restarted",
                            ChatTraceSanitizer.SanitizeText(chunk.Delta),
                            sensitivity: NormalizeSensitivity(chunk.Sensitivity),
                            cancellationToken: hardTimeout.Token);
                        continue;
                    }
                    if (chunk.Kind == AgentTurnStreamKinds.FinalCommit)
                    {
                        statusProjectId = StatusProjectId(chunk, eventContext);
                        StreamCommits.Add(1);
                        output.Clear();
                        output.Append(chunk.Delta);
                        await turns.ReplaceOutputAsync(turnId, chunk.Delta, hardTimeout.Token);
                        await PublishTraceAsync(turns, turnId, "output", chunk.Kind, "completed", "Answer committed",
                            ChatTraceSanitizer.SanitizeText(chunk.Delta),
                            new { answer = ChatTraceSanitizer.SanitizeText(chunk.Delta) },
                            sensitivity: NormalizeSensitivity(chunk.Sensitivity),
                            cancellationToken: hardTimeout.Token);
                        break;
                    }
                    if (chunk.IsFinal)
                    {
                        if (output.Length != 0) await turns.ReplaceOutputAsync(turnId, output.ToString(), hardTimeout.Token);
                        break;
                    }
                }
                if (output.Length == 0 && terminalResourceChangeRequestId is null && terminalQuestionMessageId is null)
                    throw new InvalidOperationException("The model provider returned an empty response.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException && output.Length == 0)
            {
                logger.LogWarning(exception, "Agent work failed before producing output for turn {TurnId}.", turnId);
                throw;
            }

            if (await IsCancelledAsync(db, turnId, hardTimeout.Token))
                return;

            var assistantEntity = await CommitReplyAsync(db, turn, conversations, output.ToString(),
                installationId, terminalQuestionMessageId, terminalResourceChangeRequestId, hardTimeout.Token, statusProjectId: statusProjectId);
            if (assistantEntity == null) return;
            await AuditAssistantMessageAsync(
                db, audit, conversation, turn, assistantEntity, hardTimeout.Token);
            await turns.SetStatusAsync(turnId, ChatTurnStatus.FinalizingMemory.ToString(), cancellationToken: hardTimeout.Token);
            var memoryWarning = bypassMemory;
            if (bypassMemory)
            {
                await MarkMemoryCaptureBypassedAsync(db, assistantEntity.Id, "Direct provider fallback responses are excluded from memory.", hardTimeout.Token);
                await PublishTraceAsync(turns, turnId, "memory", "capture.bypassed", "warning", "Memory capture bypassed",
                    "This fallback response was intentionally excluded from memory.", new { reason = fallbackReason }, cancellationToken: hardTimeout.Token);
            }
            else
            {
                try
                {
                    using var memoryTimeout = CancellationTokenSource.CreateLinkedTokenSource(hardTimeout.Token);
                    memoryTimeout.CancelAfter(options.Value.MemoryOperationTimeout);
                    await memory.CaptureMessageAsync(assistantEntity.Id, cancellationToken: memoryTimeout.Token);
                    await PublishTraceAsync(turns, turnId, "memory", "capture.completed", "completed", "Assistant episode captured",
                        "The assistant response was captured and durable enrichment was queued.", cancellationToken: hardTimeout.Token);
                }
                catch (OperationCanceledException) when (!hardTimeout.IsCancellationRequested)
                {
                    memoryWarning = true;
                    await PublishTraceAsync(turns, turnId, "memory", "capture.deferred", "warning", "Assistant capture deferred",
                        "Memory capture timed out and was queued for retry.", cancellationToken: hardTimeout.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    memoryWarning = true;
                    await PublishTraceAsync(turns, turnId, "memory", "capture.deferred", "warning", "Assistant capture deferred",
                        exception.Message, cancellationToken: hardTimeout.Token);
                }
            }

            await PublishTraceAsync(turns, turnId, "system", "turn.completed", memoryWarning ? "warning" : "completed",
                memoryWarning ? "Response completed with a memory warning" : "Turn completed",
                $"Completed in {Math.Max(1, (int)(DateTimeOffset.UtcNow - turn.CreatedAt).TotalSeconds)}s.", cancellationToken: hardTimeout.Token);
            await turns.CompleteAsync(turnId, assistantEntity.Id, memoryWarning, hardTimeout.Token);
            TurnCompletions.Add(1, new KeyValuePair<string, object?>("warning", memoryWarning));
            TurnDuration.Record((DateTimeOffset.UtcNow - turn.CreatedAt).TotalMilliseconds);
            if (turn.FirstOutputAt.HasValue) FirstOutputLatency.Record((turn.FirstOutputAt.Value - turn.CreatedAt).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException) when (budgetWait.IsCancellationRequested)
        {
            await turns.DeferForRuntimeAsync(turnId, TimeSpan.FromSeconds(1), stoppingToken);
            deferred = true;
        }
        catch (OperationCanceledException exception) when (!stoppingToken.IsCancellationRequested)
        {
            await CompleteVisibleFailureAsync(services, turns, db, conversation, turnId, "timeout",
                $"I couldn't complete that request because it exceeded the {options.Value.HardTimeout.TotalMinutes:g}-minute safety limit. Please try again.", CancellationToken.None,
                $"{exception.GetType().Name}: {exception.Message}");
        }
        catch (CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException)
        {
            await CompleteVisibleFailureAsync(services, turns, db, conversation, turnId,
                CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException.Code,
                CSweet.Infrastructure.Core.MemoryRecallDeliveryRejectedException.SafeMessage, CancellationToken.None);
        }
        catch (CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException)
        {
            await CompleteVisibleFailureAsync(services, turns, db, conversation, turnId,
                CSweet.Infrastructure.Core.MemoryRuntimeResetRequiredException.FailureCode,
                "The reply was interrupted because the agent's memory context changed. Documents or approvals already created may still exist. Review them before retrying; completed actions were not replayed.",
                CancellationToken.None);
        }
        catch (AgentNoResponseException exception)
        {
            logger.LogWarning(exception, "Agent produced no response for chat turn {TurnId}.", turnId);
            await CompleteVisibleFailureAsync(services, turns, db, conversation, turnId, "agent_no_response",
                "The agent completed its work without providing a response. Please try again.", CancellationToken.None,
                $"{exception.GetType().Name}: {exception.Message}");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Chat turn {TurnId} failed.", turnId);
            await CompleteVisibleFailureAsync(services, turns, db, conversation, turnId, "turn_failed",
                "The agent couldn't complete that request. Please try again.", CancellationToken.None,
                $"{exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            await hardTimeout.CancelAsync();
            if (workPump is not null)
            {
                try { await workPump; }
                catch (OperationCanceledException) when (hardTimeout.IsCancellationRequested) { }
                catch (Exception exception) { logger.LogWarning(exception, "Chat work progress pump ended for {TurnId}.", turnId); }
            }
            outputRouter.Complete(turnId);
            outputRouter.UnbindAlias(conversation.Id, turnId);
            if (!deferred)
                eventRouter.Complete(turnId);
        }
    }

    internal static async Task<IReadOnlyList<RecentConversationMessage>> LoadRecentConversationAsync(
        CSweetDbContext db,
        ConversationMessage currentMessage,
        CancellationToken cancellationToken = default)
    {
        var recent = await db.CoreConversationMessages.AsNoTracking()
            .Where(x => x.ConversationId == currentMessage.ConversationId &&
                        x.Sequence < currentMessage.Sequence &&
                        x.SourceProvider != CommunicationMessageTypes.SystemAction)
            .OrderByDescending(x => x.Sequence)
            .Take(ChatPromptPolicy.RecentConversationMessageLimit)
            .Select(x => new RecentConversationMessage(
                x.Sequence,
                x.Role == ConversationRole.User ? "user" : "assistant",
                x.Content))
            .ToListAsync(cancellationToken);
        recent.Reverse();
        return recent;
    }

    internal static Guid? StatusProjectId(ChatStreamChunk chunk, IReadOnlyDictionary<string, string> context) =>
        chunk.IsFinal && chunk.Kind == AgentTurnStreamKinds.FinalCommit && chunk.Error is null &&
        chunk.Metadata?.TryGetValue(ProjectStatusContext.ReplyKey, out var key) == true &&
        Guid.TryParse(key, out var projectId) && context.TryGetValue(ProjectStatusContext.ContextKey, out var scopeJson) &&
        JsonSerializer.Deserialize<ProjectStatusContext>(scopeJson, JsonOptions)?.Projects.Any(p => p.Id == projectId) == true
            ? projectId : null;

    internal static bool TryGetTerminalQuestionMessageId(ChatStreamChunk chunk, out Guid messageId)
    {
        messageId = Guid.Empty;
        return chunk.IsFinal && chunk.Kind == "terminal-question-message" && chunk.Metadata is not null &&
            chunk.Metadata.TryGetValue("messageId", out var value) && Guid.TryParse(value, out messageId) && messageId != Guid.Empty;
    }

    internal static Task<ConversationMessage?> ResolveTerminalQuestionMessageAsync(CSweetDbContext db, ChatTurn turn,
        Guid installationId, Guid messageId, CancellationToken token) =>
        db.CoreConversationMessages.SingleOrDefaultAsync(message => message.Id == messageId &&
            message.ConversationId == turn.ConversationId && message.Role == ConversationRole.Assistant &&
            message.SenderOrganizationUserId == turn.TargetAgentOrganizationUserId && message.CreatedAt >= turn.CreatedAt &&
            (message.ChatTurnId == null || message.ChatTurnId == turn.Id) &&
            db.ExecutiveDecisions.Any(decision => decision.ConversationMessageId == message.Id &&
                decision.ConversationId == turn.ConversationId && decision.OrganizationId == turn.OrganizationId &&
                decision.RequestingInstallationId == installationId), token);

    internal static bool TryGetTerminalResourceChangeRequestId(
        ChatStreamChunk chunk,
        out Guid requestId)
    {
        requestId = Guid.Empty;
        return chunk.IsFinal &&
               string.Equals(chunk.Kind, "terminal-resource-change", StringComparison.Ordinal) &&
               chunk.Metadata is not null &&
               chunk.Metadata.TryGetValue("resourceChangeRequestId", out var value) &&
               Guid.TryParse(value, out requestId);
    }

    internal static TimeSpan RemainingTurnTime(
        DateTimeOffset createdAt,
        TimeSpan hardTimeout,
        DateTimeOffset now) => createdAt.Add(hardTimeout) - now;

    internal static async Task<bool> PrepareRuntimeAsync(
        IAgentInteractiveRuntimeService runtime,
        IChatTurnService turns,
        Guid installationId,
        Guid turnId,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        var readiness = await runtime.EnsureReadyAsync(installationId, cancellationToken);
        if (readiness.IsReady) return true;
        if (readiness.IsTerminal)
            throw new InvalidOperationException(readiness.Reason ?? "The agent runtime failed to start.");
        await turns.DeferForRuntimeAsync(turnId, retryDelay, cancellationToken);
        return false;
    }

    private async Task FailAsync(IChatTurnService turns, Guid turnId, string code, string message, CancellationToken cancellationToken)
    {
        StreamFailures.Add(1, new KeyValuePair<string, object?>("code", code));
        await PublishTraceAsync(turns, turnId, "system", "turn.failed", "failed", "Turn failed", message,
            new { code }, cancellationToken: cancellationToken);
        await turns.SetStatusAsync(turnId, ChatTurnStatus.Failed.ToString(), code, message, cancellationToken);
        TurnFailures.Add(1, new KeyValuePair<string, object?>("code", code));
    }

    private async Task PumpAgentWorkAsync(
        Guid workId,
        Guid turnId,
        int attempt,
        CancellationTokenSource turnDeadline,
        CancellationTokenSource budgetWait)
    {
        try { await PumpAgentWorkCoreAsync(workId, turnId, attempt, turnDeadline, budgetWait); }
        catch (OperationCanceledException) when (turnDeadline.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Chat work progress could not be read for {TurnId}.", turnId);
            outputRouter.Publish(turnId, new ChatStreamChunk(
                0, "The agent's work status could not be read. Please retry when the service is available.",
                true, "agent_progress_unavailable", "error", Attempt: attempt));
        }
    }

    private async Task PumpAgentWorkCoreAsync(
        Guid workId,
        Guid turnId,
        int attempt,
        CancellationTokenSource turnDeadline,
        CancellationTokenSource budgetWait)
    {
        var cancellationToken = turnDeadline.Token;
        long sequence = 0;
        Guid? activeAttempt = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var inbox = scope.ServiceProvider.GetRequiredService<AgentWorkInbox>();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var ownedTurn = await db.ChatTurns.AsNoTracking().SingleAsync(x => x.Id == turnId, cancellationToken);
            if (ownedTurn.Attempt != attempt || ownedTurn.LeaseOwner != _leaseOwner || ownedTurn.Status == ChatTurnStatus.Cancelled)
            {
                await inbox.CancelAsync(workId, "The chat turn was cancelled or its lease was superseded.", cancellationToken);
                turnDeadline.Cancel();
                return;
            }
            await db.ChatTurns.Where(x => x.Id == turnId && x.Attempt == attempt && x.LeaseOwner == _leaseOwner)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(1)), cancellationToken);
            var work = await db.AgentWorkItems.AsNoTracking().Where(x => x.Id == workId)
                .Select(x => new { x.Status, x.DeadlineAt }).SingleAsync(cancellationToken);
            if (work.Status == AgentWorkStatus.WaitingForBudget)
            {
                // Release the chat worker so the CFO can answer the funding request.
                await budgetWait.CancelAsync();
                return;
            }
            if (work.Status != AgentWorkStatus.Completed)
            {
                var remaining = work.DeadlineAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) { turnDeadline.Cancel(); return; }
                turnDeadline.CancelAfter(remaining);
            }
            var latest = await db.AgentWorkAttempts.AsNoTracking().Where(x => x.AgentWorkItemId == workId)
                .OrderByDescending(x => x.Attempt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
            if (latest != activeAttempt) { activeAttempt = latest; sequence = 0; }
            var progress = await inbox.ReadProgressAfterAsync(workId, sequence, cancellationToken, activeAttempt);
            foreach (var record in progress)
            {
                sequence = record.Sequence;
                if (record.Checkpoint is { } checkpoint)
                {
                    outputRouter.Publish(turnId, new ChatStreamChunk(checked((int)record.Sequence), "", false,
                        Kind: "chat.text", Attempt: checkpoint.Attempt == 0 ? attempt : checkpoint.Attempt, Checkpoint: checkpoint));
                    continue;
                }
                var chunk = record.Value.Deserialize<AssistantResponseChunk>(JsonOptions);
                if (chunk is null)
                    continue;
                outputRouter.Publish(
                    turnId,
                    new ChatStreamChunk(
                        chunk.Sequence,
                        chunk.Delta,
                        chunk.IsFinal,
                        chunk.Error,
                        chunk.Kind,
                        chunk.Metadata,
                        chunk.Attempt == 0 ? attempt : chunk.Attempt,
                        chunk.Sensitivity));
            }

            // Recovery can have more than one page of saved progress. Drain it before
            // deciding that completed work has no final response.
            if (progress.Count == 100) continue;
            var state = await inbox.ReadStateAsync(workId, cancellationToken);
            if (state.Status == AgentWorkStatus.Completed)
            {
                // A commit may have raced the progress query. Read its final page before deciding.
                if (work.Status != AgentWorkStatus.Completed) continue;
                if (state.Completion is { Succeeded: false })
                    outputRouter.Publish(turnId, new ChatStreamChunk(
                        checked((int)sequence + 1),
                        state.Completion.Error ?? "Agent work failed.",
                        true,
                        "agent_work_failed",
                        "error",
                        Attempt: attempt));
                else if (progress.All(x => x.Checkpoint != null ||
                             x.Value.Deserialize<AssistantResponseChunk>(JsonOptions)?.IsFinal != true))
                    outputRouter.Publish(turnId, new ChatStreamChunk(
                        checked((int)sequence + 1),
                        "The agent completed its work without providing a response.",
                        true,
                        "agent_no_response",
                        "error",
                        Attempt: attempt));
                return;
            }
            if (state.Status is AgentWorkStatus.Cancelled or AgentWorkStatus.DeadLetter)
            {
                outputRouter.Publish(turnId, new ChatStreamChunk(
                    checked((int)sequence + 1),
                    state.Error ?? "Agent work did not complete.",
                    true,
                    state.Completion?.FailureCode ?? state.Status.ToString(),
                    "error",
                    Attempt: attempt));
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }
    }

    private sealed class AgentNoResponseException(string message) : Exception(message);

    private async Task CompleteVisibleFailureAsync(
        IServiceProvider services,
        IChatTurnService turns,
        CSweetDbContext db,
        Conversation conversation,
        Guid turnId,
        string code,
        string message,
        CancellationToken cancellationToken,
        string? detail = null)
    {
        var current = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        if (current.AssistantMessageId is Guid saved)
        {
            await turns.CompleteAsync(turnId, saved, memoryWarning: true, cancellationToken);
            return;
        }
        if (current.Status is ChatTurnStatus.Cancelled or ChatTurnStatus.Completed or
            ChatTurnStatus.CompletedWithWarnings or ChatTurnStatus.Failed)
            return;
        // Failure diagnostics stay durable on the turn (and its trace) while the user only sees the
        // deterministic fallback text. ErrorCode/ErrorMessage are what the turn dialog and support look at first.
        current.ErrorCode = code;
        current.ErrorMessage = Truncate(SanitizeTraceText(detail ?? message), 2_048);
        var separator = string.IsNullOrWhiteSpace(current.PartialResponse) ? string.Empty : "\n\n";
        var delta = separator + message;
        await turns.AppendOutputAsync(turnId, delta, cancellationToken);
        await PublishTraceAsync(turns, turnId, "output", "output.fallback", "warning", "Assistant fallback message",
            delta, new { source = "deterministic_failure_fallback", memoryUsed = false, code, detail = current.ErrorMessage }, cancellationToken: cancellationToken);

        var conversations = services.GetRequiredService<IConversationService>();
        var assistantContent = current.PartialResponse;
        var assistantEntity = await CommitReplyAsync(db, current, conversations, assistantContent, Guid.Empty,
            null, null, cancellationToken, fallback: true);
        if (assistantEntity == null) return;
        await AuditAssistantMessageAsync(
            db,
            services.GetRequiredService<IAuditEventWriter>(),
            conversation,
            current,
            assistantEntity,
            cancellationToken);

        await PublishTraceAsync(turns, turnId, "memory", "capture.bypassed", "warning", "Memory capture bypassed",
            "The deterministic failure response was intentionally excluded from memory.", new { code }, cancellationToken: cancellationToken);
        await PublishTraceAsync(turns, turnId, "system", "turn.completed", "warning", "Turn completed with a fallback message",
            "The normal agent and memory-aware response path did not complete.", new { code, detail = current.ErrorMessage }, cancellationToken: cancellationToken);
        await turns.CompleteAsync(turnId, assistantEntity.Id, memoryWarning: true, cancellationToken);
        TurnFailures.Add(1, new KeyValuePair<string, object?>("code", code));
    }

    private static Task<bool> IsCancelledAsync(
        CSweetDbContext db,
        Guid turnId,
        CancellationToken cancellationToken) =>
        db.ChatTurns.AsNoTracking().AnyAsync(
            x => x.Id == turnId && x.Status == ChatTurnStatus.Cancelled,
            cancellationToken);

    private static async Task MarkMemoryCaptureBypassedAsync(
        CSweetDbContext db,
        Guid messageId,
        string reason,
        CancellationToken cancellationToken)
    {
        var outbox = await db.MemoryCaptureOutbox.SingleOrDefaultAsync(
            x => x.ConversationMessageId == messageId,
            cancellationToken);
        if (outbox is null) return;
        var now = DateTimeOffset.UtcNow;
        outbox.Status = MemoryCaptureStatus.Completed;
        outbox.CompletedAt = now;
        outbox.NextAttemptAt = now;
        outbox.LastError = reason;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<CSweet.Contracts.Core.ChatTurnTraceEventResponse> PublishTraceAsync(
        IChatTurnService turns, Guid turnId, string category, string eventType, string status, string title,
        string? summary = null, object? details = null, string sensitivity = "Internal", long? durationMs = null,
        CancellationToken cancellationToken = default)
    {
        var sanitizedTitle = Truncate(SanitizeTraceText(title), 256);
        var sanitizedSummary = summary is null ? null : Truncate(SanitizeTraceText(summary), 8_192);
        var sanitizedDetails = ChatTraceSanitizer.SanitizeDetails(details);
        var traceEvent = await turns.TraceAsync(
            turnId,
            category,
            eventType,
            status,
            sanitizedTitle,
            sanitizedSummary,
            sanitizedDetails,
            sensitivity,
            durationMs,
            cancellationToken);
        eventRouter.Publish(traceEvent);
        return traceEvent;
    }

    private static string SanitizeTraceText(string value)
    {
        var sanitized = ChatTraceSanitizer.SanitizeText(value);
        if (!string.Equals(value, sanitized, StringComparison.Ordinal)) TraceRedactions.Add(1);
        return sanitized;
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..(maximumLength - 1)] + "…";

    private static string NormalizeSensitivity(string? sensitivity) => sensitivity switch
    {
        "Public" => "Public",
        "Confidential" => "Confidential",
        "Restricted" => "Restricted",
        _ => "Internal"
    };

    private static Guid? GetConfiguredProviderId(AgentInstallationConfigurationSnapshot? configuration) =>
        configuration?.Settings.TryGetValue("llmProviderId", out var value) == true && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id)
            ? id : null;

    private static string? GetConfiguredString(AgentInstallationConfigurationSnapshot? configuration, string key) =>
        configuration?.Settings.TryGetValue(key, out var value) == true && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private async Task<ConversationMessage?> CommitReplyAsync(CSweetDbContext db, ChatTurn turn, IConversationService conversations,
        string output, Guid installationId, Guid? questionId, Guid? approvalId, CancellationToken ct, bool fallback = false,
        Guid? statusProjectId = null)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            // Serialize the final write against cancellation, takeover and duplicate delivery.
            if (transaction != null && await db.ChatTurns.Where(x => x.Id == turn.Id && x.Attempt == turn.Attempt &&
                    x.LeaseOwner == _leaseOwner && x.AssistantMessageId == null && x.MemoryErasedAt == null &&
                    x.Status != ChatTurnStatus.Cancelled)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(1)), ct) != 1)
                return null;
            ConversationMessage message;
            if (questionId.HasValue)
            {
                message = await ResolveTerminalQuestionMessageAsync(db, turn, installationId, questionId.Value, ct)
                    ?? throw new InvalidOperationException("The durable question message could not be resolved for this turn.");
            }
            else if (approvalId.HasValue)
            {
                message = await db.CoreConversationMessages.SingleOrDefaultAsync(x => x.ConversationId == turn.ConversationId &&
                    x.ChatTurnId == turn.Id && x.CorrelationId == approvalId.Value &&
                    x.SourceProvider == ResourceChangeService.MessageSource, ct)
                    ?? throw new InvalidOperationException("The durable hiring-plan approval message could not be resolved for this turn.");
            }
            else
            {
                var reply = await conversations.AppendMessageAsync(turn.ConversationId, ConversationRole.Assistant, output, ct);
                message = await db.CoreConversationMessages.SingleAsync(x => x.Id == reply.Id, ct);
                message.SenderOrganizationUserId = turn.TargetAgentOrganizationUserId;
                if (!fallback && statusProjectId is Guid projectId)
                    await ProjectStatusService.TagReplyAsync(db, turn, message, projectId, ct);
            }
            message.ChatTurnId = turn.Id;
            turn.AssistantMessageId = message.Id;
            await QueueCommunicationReplyAsync(db, turn, turn.UserMessage, message, ct);
            if (fallback)
                await MarkMemoryCaptureBypassedAsync(db, message.Id, "Deterministic failure responses are excluded from memory.", ct);
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return message;
        }
        catch
        {
            // Do not allow a later fallback save to flush rolled-back reply or delivery entities.
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private static async Task QueueCommunicationReplyAsync(CSweetDbContext db, ChatTurn turn, ConversationMessage? userMessage,
        ConversationMessage assistantMessage, CancellationToken cancellationToken)
    {
        userMessage ??= await db.CoreConversationMessages.SingleAsync(x => x.Id == turn.UserMessageId, cancellationToken);
        if (string.IsNullOrWhiteSpace(userMessage.SourceProvider) ||
            userMessage.SourceProvider == CommunicationProviderKeys.DecisionFollowUp ||
            userMessage.SourceProvider == CommunicationProviderKeys.ProjectStatusRequest ||
            string.Equals(userMessage.SourceProvider, "InApp", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(userMessage.SourceChannelExternalId)) return;
        var providerKey = userMessage.SourceProvider.Trim().ToLowerInvariant();
        var connection = await db.CommunicationConnections.SingleOrDefaultAsync(x => x.OrganizationId == turn.OrganizationId &&
            x.ProviderKey == providerKey && x.Status != CommunicationConnectionStatus.Disconnected, cancellationToken);
        if (connection is null) return;
        var replyTo = await db.ExternalMessageReferences.Where(x => x.ConnectionId == connection.Id && x.ConversationMessageId == userMessage.Id)
            .Select(x => x.MessageExternalId).SingleOrDefaultAsync(cancellationToken);
        var persona = await db.CoreOrganizationUsers.Where(x => x.Id == turn.TargetAgentOrganizationUserId)
            .Select(x => x.DisplayName).SingleAsync(cancellationToken);
        var envelope = new OutboundCommunicationEnvelope(Guid.NewGuid(), connection.ProviderKey, connection.WorkspaceExternalId,
            userMessage.SourceChannelExternalId, assistantMessage.Content, null, replyTo, persona, null,
            $"communication-reply:{connection.ProviderKey}:{assistantMessage.Id:D}");
        var now = DateTimeOffset.UtcNow;
        db.CommunicationDeliveries.Add(new CommunicationDelivery
        {
            Id = Guid.NewGuid(), OrganizationId = turn.OrganizationId, ConnectionId = connection.Id,
            OrganizationUserId = turn.TargetAgentOrganizationUserId, ConversationMessageId = assistantMessage.Id,
            Kind = CommunicationDeliveryKind.SendMessage, Status = CommunicationDeliveryStatus.Pending,
            IdempotencyKey = envelope.IdempotencyKey, PayloadJson = JsonSerializer.Serialize(envelope),
            NextAttemptAt = now, CreatedAt = now, UpdatedAt = now
        });
    }

    private static async Task AuditAssistantMessageAsync(
        CSweetDbContext db,
        IAuditEventWriter audit,
        Conversation conversation,
        ChatTurn turn,
        ConversationMessage message,
        CancellationToken cancellationToken)
    {
        var actor = await db.CoreOrganizationUsers.AsNoTracking()
            .SingleAsync(x => x.Id == turn.TargetAgentOrganizationUserId, cancellationToken);
        var recipients = await (
            from participant in db.ConversationParticipants.AsNoTracking()
            join user in db.CoreOrganizationUsers.AsNoTracking()
                on participant.OrganizationUserId equals user.Id
            where participant.ConversationId == conversation.Id &&
                  participant.LeftAt == null &&
                  user.Id != actor.Id
            orderby user.DisplayName
            select new
            {
                user.Id,
                user.DisplayName,
                EmployeeType = user.EmployeeType.ToString(),
                user.AgentInstallationId
            }).ToListAsync(cancellationToken);
        var directRecipient = recipients.Count == 1 ? recipients[0] : null;
        var targetName = directRecipient?.DisplayName ??
            (!string.IsNullOrWhiteSpace(conversation.Title)
                ? $"#{conversation.Title}"
                : $"{recipients.Count} recipients");
        var contentBytes = Encoding.UTF8.GetBytes(message.Content);
        await audit.AppendAsync(new AuditEventWriteRequest(
            "communication.message.sent",
            "Communication",
            "Outbound",
            "Delivered",
            conversation.OrganizationId,
            "ConversationMessage",
            message.Id,
            $"{actor.DisplayName} sent a message to {targetName}.",
            JsonSerializer.Serialize(new
            {
                chatId = conversation.Id,
                chatKind = conversation.Kind.ToString(),
                chatTurnId = turn.Id,
                recipients,
                contentBytes = contentBytes.Length,
                contentSha256 = Convert.ToHexString(SHA256.HashData(contentBytes))
            }, JsonOptions),
            ExternalMessageId: message.Id.ToString("D"),
            CorrelationId: message.CorrelationId.ToString("D"),
            Actor: new AuditActor(
                "Agent",
                true,
                OrganizationUserId: actor.Id,
                DisplayName: actor.DisplayName,
                AgentId: actor.DisplayName,
                InstallationId: actor.AgentInstallationId),
            Target: new AuditTarget(
                directRecipient?.EmployeeType ?? "Conversation",
                targetName,
                directRecipient?.EmployeeType == EmployeeType.Agent.ToString()
                    ? directRecipient.DisplayName
                    : null,
                directRecipient?.AgentInstallationId),
            ContentType: "text/plain"),
            cancellationToken);
    }

}
