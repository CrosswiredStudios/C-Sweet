using System.Text.Json;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using CSweet.Application.Core;
using CSweet.Contracts.Core;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using Microsoft.Extensions.Options;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed class ChatTurnService(CSweetDbContext db, IOptions<MediaAssetStorageOptions>? mediaOptions = null,
    IDataProtectionProvider? chatProtection = null) : IChatTurnService
{
    private static readonly TimeSpan InitialLeaseDuration = TimeSpan.FromMinutes(3);
    private static readonly HashSet<ChatTurnStatus> ActiveStatuses =
    [ChatTurnStatus.Queued, ChatTurnStatus.RecallingMemory, ChatTurnStatus.Dispatching, ChatTurnStatus.Running, ChatTurnStatus.FinalizingMemory];
    private static readonly HashSet<ChatTurnStatus> TerminalStatuses =
    [ChatTurnStatus.Completed, ChatTurnStatus.CompletedWithWarnings, ChatTurnStatus.Failed, ChatTurnStatus.Cancelled];

    public async Task<ChatTurnStartResponse?> StartAsync(Guid organizationId, Guid conversationId, string message, Guid? retryOfTurnId = null, CancellationToken cancellationToken = default)
    {
        var target = await db.CoreConversations
            .Where(x => x.Id == conversationId && x.OrganizationId == organizationId)
            .Select(x => x.AgentOrganizationUserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (!target.HasValue) return null;
        return await StartCoreAsync(organizationId, conversationId, target.Value, message, null, "InApp", null, null, null, retryOfTurnId, cancellationToken);
    }

    public Task<ChatTurnStartResponse?> StartForAgentAsync(
        Guid organizationId, Guid conversationId, Guid targetAgentOrganizationUserId, string message,
        Guid? senderOrganizationUserId = null, string sourceProvider = "InApp", string? sourceChannelExternalId = null,
        string? idempotencyKey = null, IReadOnlyList<Guid>? attachmentMediaAssetIds = null,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(organizationId, conversationId, targetAgentOrganizationUserId, message, senderOrganizationUserId,
            sourceProvider, sourceChannelExternalId, idempotencyKey, attachmentMediaAssetIds, null, cancellationToken);

    private async Task<ChatTurnStartResponse?> StartCoreAsync(
        Guid organizationId, Guid conversationId, Guid targetAgentOrganizationUserId, string message,
        Guid? senderOrganizationUserId, string sourceProvider, string? sourceChannelExternalId,
        string? idempotencyKey, IReadOnlyList<Guid>? attachmentMediaAssetIds, Guid? retryOfTurnId,
        CancellationToken cancellationToken)
    {
        var assetIds = (attachmentMediaAssetIds ?? []).Distinct().ToList();
        if (sourceProvider != "Benchmark" && (senderOrganizationUserId is null ||
                await db.CoreOrganizationUsers.AnyAsync(x => x.Id == senderOrganizationUserId && x.EmployeeType == EmployeeType.Human, cancellationToken)) &&
            !await CSweet.Infrastructure.Analytics.BenchmarkHumanPolicy.AllowsAsync(db, organizationId, false, cancellationToken))
            throw new InvalidOperationException("This benchmark does not allow human intervention during delivery.");
        if (string.IsNullOrWhiteSpace(message) && assetIds.Count == 0) return null;
        var projectStatus = sourceProvider == CommunicationProviderKeys.ProjectStatusRequest;
        await using var statusLock = projectStatus && senderOrganizationUserId.HasValue
            ? await DirectConversationCreationLock.AcquireAsync(db, organizationId,
                [senderOrganizationUserId.Value, targetAgentOrganizationUserId], cancellationToken) : null;
        var assets = await LoadAttachmentAssetsAsync(organizationId, assetIds, cancellationToken);
        var conversation = await db.CoreConversations.SingleOrDefaultAsync(
            x => x.Id == conversationId && x.OrganizationId == organizationId, cancellationToken);
        if (conversation is null) return null;
        if (!await db.CoreOrganizationUsers.AnyAsync(x => x.Id == targetAgentOrganizationUserId &&
            x.OrganizationId == organizationId && x.EmployeeType == EmployeeType.Agent && x.IsActive, cancellationToken)) return null;
        if (projectStatus)
        {
            if (idempotencyKey != null)
            {
                var prior = await db.ChatTurns.AsNoTracking().Include(t => t.UserMessage).SingleOrDefaultAsync(t =>
                    t.OrganizationId == organizationId && t.ConversationId == conversationId &&
                    t.TargetAgentOrganizationUserId == targetAgentOrganizationUserId &&
                    t.UserMessage!.SenderOrganizationUserId == senderOrganizationUserId &&
                    t.UserMessage.SourceProvider == sourceProvider && t.UserMessage.SourceChannelExternalId == sourceChannelExternalId &&
                    t.UserMessage.IdempotencyKey == idempotencyKey, cancellationToken);
                if (prior != null) return new(ToResponse(prior), prior.UserMessage!.ToResponse());
            }
            await ProjectStatusService.CheckRequestAsync(db, organizationId, conversationId, targetAgentOrganizationUserId,
                senderOrganizationUserId, sourceChannelExternalId, cancellationToken);
        }
        if (idempotencyKey is not null && await db.CoreConversationMessages.AnyAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken)) return null;
        if (await db.ChatTurns.AnyAsync(x => x.ConversationId == conversationId &&
            x.TargetAgentOrganizationUserId == targetAgentOrganizationUserId && ActiveStatuses.Contains(x.Status), cancellationToken))
            throw new InvalidOperationException("This employee already has an active turn in the conversation.");

        var now = DateTimeOffset.UtcNow;
        var turnId = Guid.NewGuid();
        var userMessage = new ConversationMessage
        {
            Id = Guid.NewGuid(), ConversationId = conversationId, ChatTurnId = turnId,
            Role = ConversationRole.User, Content = message?.Trim() ?? string.Empty, CreatedAt = now,
            SenderOrganizationUserId = senderOrganizationUserId,
            CorrelationId = Guid.NewGuid(), DeliveryIntent = CommunicationDeliveryIntent.RequestResponse,
            SourceProvider = sourceProvider, SourceChannelExternalId = sourceChannelExternalId,
            IdempotencyKey = idempotencyKey
        };
        foreach (var asset in assets)
            userMessage.Attachments.Add(new ConversationMessageAttachment
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, ConversationId = conversationId,
                MessageId = userMessage.Id, MediaAssetId = asset.Id, FileName = asset.FileName,
                ContentType = asset.ContentType, SizeBytes = asset.SizeBytes, Sha256 = asset.Sha256,
                CreatedAt = now
            });
        var turn = new ChatTurn
        {
            Id = turnId, OrganizationId = organizationId, ConversationId = conversationId,
            TargetAgentOrganizationUserId = targetAgentOrganizationUserId,
            UserMessageId = userMessage.Id, RetryOfTurnId = retryOfTurnId, Status = ChatTurnStatus.Queued,
            CreatedAt = now, UpdatedAt = now, LastActivityAt = now
        };
        conversation.UpdatedAt = now;
        var titleSeed = string.IsNullOrWhiteSpace(userMessage.Content)
            ? assets.First().FileName
            : userMessage.Content;
        conversation.Title ??= titleSeed.Length <= 80 ? titleSeed : titleSeed[..80];
        db.CoreConversationMessages.Add(userMessage);
        db.ChatTurns.Add(turn);
        db.MemoryCaptureOutbox.Add(new MemoryCaptureOutboxItem
        {
            Id = Guid.NewGuid(), ConversationMessageId = userMessage.Id, Status = MemoryCaptureStatus.Pending,
            CreatedAt = now, NextAttemptAt = now
        });
        if (projectStatus) NotifyProjectStatus(turn);
        await db.SaveChangesAsync(cancellationToken);
        if (statusLock != null) await statusLock.CommitAsync(cancellationToken);
        return new ChatTurnStartResponse(ToResponse(turn), userMessage.ToResponse());
    }

    public async Task<ChatTurnResponse?> GetAsync(Guid organizationId, Guid turnId, CancellationToken cancellationToken = default) =>
        await db.ChatTurns.Where(x => x.Id == turnId && x.OrganizationId == organizationId)
            .Select(x => ToResponse(x)).SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ChatTurnResponse>> ListForConversationAsync(
        Guid organizationId,
        Guid conversationId,
        CancellationToken cancellationToken = default) =>
        await db.ChatTurns
            .Where(x => x.OrganizationId == organizationId && x.ConversationId == conversationId)
            .OrderBy(x => x.CreatedAt)
            .Select(x => ToResponse(x))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ChatTurnTraceEventResponse>> ListEventsAsync(Guid organizationId, Guid turnId, long afterSequence = -1, CancellationToken cancellationToken = default)
    {
        var rows = await db.ChatTurnTraceEvents.AsNoTracking().Where(x => x.ChatTurnId == turnId &&
            x.ChatTurn!.OrganizationId == organizationId && x.Sequence > afterSequence).OrderBy(x => x.Sequence).ToListAsync(cancellationToken);
        var events = new List<ChatTurnTraceEventResponse>();
        foreach (var trace in rows)
        {
            var response = ToResponse(trace);
            if (trace.EventType == "chat.text")
            {
                if (!Guid.TryParse(trace.DetailsJson?.Trim('"'), out var checkpointId)) continue;
                var row = await db.AgentWorkProgress.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checkpointId &&
                    x.AgentWorkItem!.SourceType == "chat-turn" && x.AgentWorkItem.SourceId == turnId.ToString() &&
                    x.AgentWorkItem.OrganizationId == organizationId.ToString(), cancellationToken);
                var protection = chatProtection ?? db.AuditProtection;
                if (row == null || protection == null || row.Id != ChatTextCheckpoint.Key(row.AgentWorkAttemptId)) continue;
                var body = protection.CreateProtector("CSweet.AgentWorkInbox.v1").Unprotect(row.ProtectedValue);
                var checkpoint = JsonSerializer.Deserialize<ChatTextCheckpoint>(body, JsonSerializerOptions.Web)!;
                response = response with { Details = JsonSerializer.SerializeToElement(checkpoint.Presentation()) };
            }
            events.Add(response);
        }
        return events;
    }

    public async Task<bool> CancelAsync(Guid organizationId, Guid turnId, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleOrDefaultAsync(x => x.Id == turnId && x.OrganizationId == organizationId, cancellationToken);
        if (turn is null || !ActiveStatuses.Contains(turn.Status)) return false;
        turn.Status = ChatTurnStatus.Cancelled;
        await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleChatAsync(db, turn, cancellationToken);
        turn.CompletedAt = turn.UpdatedAt = DateTimeOffset.UtcNow;
        turn.LeaseOwner = null; turn.LeaseUntil = null;
        await CancelPendingDecisionsAsync(turnId, cancellationToken);
        await CancelPendingActionsAsync(turnId, cancellationToken);
        await NotifyFollowUpAsync(turn, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<ChatTurnStartResponse?> RetryAsync(Guid organizationId, Guid turnId, CancellationToken cancellationToken = default)
    {
        var original = await db.ChatTurns.Include(x => x.UserMessage).ThenInclude(x => x!.Attachments)
            .SingleOrDefaultAsync(x => x.Id == turnId && x.OrganizationId == organizationId, cancellationToken);
        if (original is null || original.Status is not (ChatTurnStatus.Failed or ChatTurnStatus.Cancelled or ChatTurnStatus.CompletedWithWarnings)) return null;
        return await StartCoreAsync(organizationId, original.ConversationId, original.TargetAgentOrganizationUserId,
            original.UserMessage!.Content, original.UserMessage.SenderOrganizationUserId,
            original.UserMessage.SourceProvider, original.UserMessage.SourceChannelExternalId,
            null, original.UserMessage.Attachments.Select(x => x.MediaAssetId).ToList(), original.Id, cancellationToken);
    }

    private async Task<List<Domain.Setup.MediaAsset>> LoadAttachmentAssetsAsync(
        Guid organizationId,
        IReadOnlyList<Guid> assetIds,
        CancellationToken cancellationToken)
    {
        if (assetIds.Count > 8)
            throw new InvalidOperationException("A message can contain at most 8 attachments.");
        var assets = await db.MediaAssets.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && assetIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        if (assets.Count != assetIds.Count)
            throw new InvalidOperationException("One or more attachments are unavailable to this organization.");
        MediaAttachmentPolicy.Validate(assets.Select(x => (x.ContentType, x.SizeBytes)),
            mediaOptions?.Value.MaximumFileSizeBytes ?? new MediaAssetStorageOptions().MaximumFileSizeBytes);
        return assetIds.Select(id => assets.Single(x => x.Id == id)).ToList();
    }

    public async Task<Guid?> ClaimNextAsync(string leaseOwner, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var turn = await db.ChatTurns.Where(x => (x.Status == ChatTurnStatus.Queued && (x.LeaseUntil == null || x.LeaseUntil < now)) ||
                (ActiveStatuses.Contains(x.Status) && x.LeaseUntil < now))
            .Where(x => !db.AgentWorkItems.Any(work => work.Status == AgentWorkStatus.WaitingForBudget &&
                work.SourceType == "chat-turn" && work.SourceId == x.Id.ToString() &&
                work.OrganizationId == x.OrganizationId.ToString() &&
                work.IdempotencyKey == "chat-turn:" + x.Id.ToString() + ":attempt:" + x.Attempt.ToString()))
            // Waiting on one employee must not let a later reply overtake it in the same chat.
            .Where(x => !db.ChatTurns.Any(earlier => earlier.ConversationId == x.ConversationId &&
                earlier.TargetAgentOrganizationUserId == x.TargetAgentOrganizationUserId &&
                earlier.CreatedAt < x.CreatedAt && ActiveStatuses.Contains(earlier.Status)))
            .OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (turn is null) return null;
        turn.LeaseOwner = leaseOwner;
        var recovering = turn.Status != ChatTurnStatus.Queued;
        turn.LeaseUntil = now.Add(InitialLeaseDuration);
        var existingDispatch = await db.AgentWorkItems.AsNoTracking().AnyAsync(x =>
            x.OrganizationId == turn.OrganizationId.ToString("D") && x.SourceType == "chat-turn" &&
            x.SourceId == turn.Id.ToString("D") &&
            x.IdempotencyKey == $"chat-turn:{turn.Id:D}:attempt:{turn.Attempt}", cancellationToken);
        // Recover the original durable dispatch, including its final progress, instead of
        // issuing a new side-effecting request because the response relay lost its lease.
        if (turn.AssistantMessageId != null)
        {
            turn.Status = ChatTurnStatus.FinalizingMemory;
            await db.SaveChangesAsync(cancellationToken);
            return turn.Id;
        }
        if (turn.Attempt == 0 || (recovering && !existingDispatch)) turn.Attempt++;
        if (recovering || existingDispatch)
        {
            turn.PartialResponse = string.Empty;
            turn.FirstOutputAt = null;
            turn.ErrorCode = null;
            turn.ErrorMessage = null;
        }
        turn.Status = ChatTurnStatus.RecallingMemory;
        turn.StartedAt ??= now;
        turn.LastActivityAt = turn.UpdatedAt = now;
        turn.LeaseUntil = now.Add(InitialLeaseDuration);
        await db.SaveChangesAsync(cancellationToken);
        return turn.Id;
    }

    public async Task DeferForRuntimeAsync(Guid turnId, TimeSpan retryDelay, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var nextCheck = now.Add(retryDelay > TimeSpan.Zero ? retryDelay : TimeSpan.FromSeconds(1));
        if (db.Database.IsRelational())
        {
            // The status predicate fences a cancellation committed concurrently with startup.
            await db.ChatTurns.Where(x => x.Id == turnId && !TerminalStatuses.Contains(x.Status))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, ChatTurnStatus.Queued)
                    .SetProperty(x => x.LeaseOwner, (string?)null)
                    .SetProperty(x => x.LeaseUntil, (DateTimeOffset?)nextCheck)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            var tracked = db.ChatTurns.Local.FirstOrDefault(x => x.Id == turnId);
            if (tracked is not null) await db.Entry(tracked).ReloadAsync(cancellationToken);
            return;
        }
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        // Cancellation and completed responses must never be reopened by a readiness check.
        await db.Entry(turn).ReloadAsync(cancellationToken);
        if (TerminalStatuses.Contains(turn.Status)) return;
        turn.Status = ChatTurnStatus.Queued;
        turn.LeaseOwner = null;
        turn.LeaseUntil = nextCheck;
        turn.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ChatTurnTraceEventResponse> TraceAsync(Guid turnId, string category, string eventType, string status, string title, string? summary = null, object? details = null, string sensitivity = "Internal", long? durationMs = null, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (details is ChatTextCheckpoint checkpoint)
        {
            var traceId = CSweetDbContext.AuditSourceId($"turn-snapshot:{turnId:D}:{checkpoint.Id:D}");
            var snapshot = await db.ChatTurnTraceEvents.FindAsync([traceId], cancellationToken);
            if (snapshot == null)
            {
                snapshot = new() { Id = traceId, DetailsJson = JsonSerializer.Serialize(checkpoint.Id), ChatTurnId = turnId, Category = category, EventType = "chat.text",
                    Status = status, Title = title, Sensitivity = sensitivity };
                db.ChatTurnTraceEvents.Add(snapshot);
            }
            if (snapshot.ChatTurnId != turnId || turn.MemoryErasedAt != null || TerminalStatuses.Contains(turn.Status))
                throw new InvalidOperationException("Chat checkpoint is no longer current.");
            snapshot.Sequence = await ChatTurnTraceSequence.NextAsync(db, turn, cancellationToken);
            snapshot.OccurredAt = now;
            turn.LastActivityAt = turn.UpdatedAt = now;
            if (checkpoint.Output.Length != 0) turn.FirstOutputAt ??= now;
            await db.SaveChangesAsync(cancellationToken);
            return ToResponse(snapshot) with { Details = JsonSerializer.SerializeToElement(checkpoint.Presentation()) };
        }
        var traceEvent = new ChatTurnTraceEvent
        {
            Id = Guid.NewGuid(), ChatTurnId = turnId, Sequence = await ChatTurnTraceSequence.NextAsync(db, turn, cancellationToken), Category = category,
            EventType = eventType, Status = status, Title = title, Summary = summary,
            DetailsJson = details is null ? null : JsonSerializer.Serialize(details), Sensitivity = sensitivity,
            DurationMs = durationMs, OccurredAt = now
        };
        turn.LastActivityAt = turn.UpdatedAt = now;
        db.ChatTurnTraceEvents.Add(traceEvent);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(traceEvent);
    }

    public async Task SetStatusAsync(Guid turnId, string status, string? errorCode = null, string? errorMessage = null, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        var nextStatus = Enum.Parse<ChatTurnStatus>(status, true);
        if (TerminalStatuses.Contains(turn.Status) && turn.Status != nextStatus)
            return;
        var changed = turn.Status != nextStatus;
        turn.Status = nextStatus;
        turn.ErrorCode = errorCode; turn.ErrorMessage = errorMessage;
        if (nextStatus is ChatTurnStatus.Failed or ChatTurnStatus.Cancelled)
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.SettleChatAsync(db, turn, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        turn.UpdatedAt = now;
        turn.LastActivityAt = now;
        if (turn.Status is ChatTurnStatus.Failed or ChatTurnStatus.Cancelled)
            await CancelPendingDecisionsAsync(turnId, cancellationToken);
        if (turn.Status is ChatTurnStatus.Failed or ChatTurnStatus.Cancelled)
            await CancelPendingActionsAsync(turnId, cancellationToken);
        if (turn.Status is ChatTurnStatus.Failed or ChatTurnStatus.Cancelled)
        {
            turn.CompletedAt = turn.UpdatedAt;
            await HiringService.WakeAfterHiringAnswerAsync(db, turn, cancellationToken);
            if (changed) await NotifyFollowUpAsync(turn, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task CancelPendingDecisionsAsync(Guid turnId, CancellationToken cancellationToken)
    {
        var pending = await db.ExecutiveDecisions.Where(x => x.ChatTurnId == turnId &&
            x.Status == ExecutiveDecisionStatus.Pending).ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        foreach (var decision in pending)
        {
            decision.Status = ExecutiveDecisionStatus.Cancelled;
            decision.UpdatedAt = now;
        }
    }

    private async Task CancelPendingActionsAsync(Guid turnId, CancellationToken cancellationToken)
    {
        var pending = await db.SuggestedUserActions.Where(x => x.ChatTurnId == turnId &&
            x.ConversationMessageId == null &&
            x.Status == CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending).ToListAsync(cancellationToken);
        foreach (var action in pending)
            action.Status = CSweet.Contracts.Communications.SuggestedUserActionStatuses.Cancelled;
    }

    public async Task AppendOutputAsync(Guid turnId, string delta, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        if (TerminalStatuses.Contains(turn.Status))
            return;
        turn.PartialResponse += delta;
        var now = DateTimeOffset.UtcNow;
        turn.FirstOutputAt ??= now;
        turn.LastActivityAt = now;
        turn.UpdatedAt = now;
        turn.LeaseUntil = now.AddMinutes(1);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task ReplaceOutputAsync(Guid turnId, string content, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        if (TerminalStatuses.Contains(turn.Status))
            return;
        turn.PartialResponse = content;
        var now = DateTimeOffset.UtcNow;
        if (!string.IsNullOrEmpty(content)) turn.FirstOutputAt ??= now;
        turn.LastActivityAt = turn.UpdatedAt = now;
        turn.LeaseUntil = now.AddMinutes(1);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task CompleteAsync(Guid turnId, Guid assistantMessageId, bool memoryWarning, CancellationToken cancellationToken = default)
    {
        var turn = await db.ChatTurns.SingleAsync(x => x.Id == turnId, cancellationToken);
        if (TerminalStatuses.Contains(turn.Status))
            return;
        var now = DateTimeOffset.UtcNow;
        turn.AssistantMessageId = assistantMessageId;
        turn.Status = memoryWarning ? ChatTurnStatus.CompletedWithWarnings : ChatTurnStatus.Completed;
        turn.ResponseReadyAt = turn.CompletedAt = turn.UpdatedAt = now;
        turn.LeaseOwner = null; turn.LeaseUntil = null;
        var pendingActions = await db.SuggestedUserActions
            .Where(x => x.ChatTurnId == turnId && x.ConversationMessageId == null &&
                        (x.Status == CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending ||
                         x.Status == CSweet.Contracts.Communications.SuggestedUserActionStatuses.Completed))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        foreach (var action in pendingActions)
        {
            await SuggestedUserActionMaterializer.MaterializeAsync(
                db,
                action,
                turnId,
                turnId,
                DateTimeOffset.UtcNow,
                cancellationToken);
        }
        await AttachSubmittedArtifactsAsync(turn, assistantMessageId, cancellationToken);
        await HiringService.WakeAfterHiringAnswerAsync(db, turn, cancellationToken);
        await NotifyFollowUpAsync(turn, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task NotifyFollowUpAsync(ChatTurn turn, CancellationToken token)
    {
        var source = await db.CoreConversationMessages.Where(m => m.Id == turn.UserMessageId ||
            m.Id == turn.AssistantMessageId).Select(m => m.SourceProvider).ToArrayAsync(token);
        if (source.Contains(DecisionFollowUpService.Provider))
            db.QueueCommunicationEvent(turn.OrganizationId, turn.ConversationId,
                Contracts.Communications.CommunicationEvents.DecisionFollowUpUpdated,
                new { chatId = turn.ConversationId, turnId = turn.Id });
        if (source.Contains(CommunicationProviderKeys.ProjectStatusRequest) || source.Contains(CommunicationProviderKeys.ProjectStatusReply))
            NotifyProjectStatus(turn);
    }

    private void NotifyProjectStatus(ChatTurn turn) => db.QueueCommunicationEvent(turn.OrganizationId, turn.ConversationId,
        Contracts.Communications.CommunicationEvents.ProjectStatusUpdated, new { chatId = turn.ConversationId, turnId = turn.Id });

    private async Task AttachSubmittedArtifactsAsync(
        ChatTurn turn,
        Guid assistantMessageId,
        CancellationToken cancellationToken)
    {
        var revisions = await db.ArtifactRevisions.AsNoTracking()
            .Where(x => x.OrganizationId == turn.OrganizationId &&
                x.CreatedByOrganizationUserId == turn.TargetAgentOrganizationUserId &&
                x.CreatedAt >= turn.CreatedAt &&
                x.SubmittedAt != null &&
                x.Artifact!.OriginConversationId == turn.ConversationId &&
                x.Artifact.LatestRevisionId == x.Id)
            .Select(x => new { x.ArtifactId, RevisionId = x.Id })
            .ToListAsync(cancellationToken);
        if (revisions.Count == 0) return;

        var existingArtifactIds = await db.ConversationMessageArtifacts.AsNoTracking()
            .Where(x => x.MessageId == assistantMessageId)
            .Select(x => x.ArtifactId)
            .ToListAsync(cancellationToken);
        foreach (var revision in revisions.Where(x => !existingArtifactIds.Contains(x.ArtifactId)))
            db.ConversationMessageArtifacts.Add(new ConversationMessageArtifact
            {
                Id = Guid.NewGuid(),
                OrganizationId = turn.OrganizationId,
                ConversationId = turn.ConversationId,
                MessageId = assistantMessageId,
                ArtifactId = revision.ArtifactId,
                RevisionId = revision.RevisionId,
                CreatedAt = DateTimeOffset.UtcNow
            });
    }

    private static ChatTurnResponse ToResponse(ChatTurn x) => new(
        x.Id, x.OrganizationId, x.ConversationId, x.UserMessageId, x.AssistantMessageId,
        x.Status.ToString(), x.Attempt, x.PartialResponse, x.ErrorCode, x.ErrorMessage,
        x.CreatedAt, x.StartedAt, x.FirstOutputAt, x.ResponseReadyAt, x.CompletedAt, x.NextTraceSequence - 1)
    {
        TargetAgentOrganizationUserId = x.TargetAgentOrganizationUserId
    };

    private static ChatTurnTraceEventResponse ToResponse(ChatTurnTraceEvent x)
    {
        JsonElement? details = null;
        if (!string.IsNullOrWhiteSpace(x.DetailsJson)) details = JsonSerializer.Deserialize<JsonElement>(x.DetailsJson);
        return new(x.Id, x.ChatTurnId, x.Sequence, x.Category, x.EventType, x.Status, x.Title,
            x.Summary, details, x.Sensitivity, x.DurationMs, x.OccurredAt);
    }
}
