using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Application.Communications;
using CSweet.Application.Core;
using CSweet.Application.Setup;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Communications;

public sealed partial class ExecutiveDecisionService(
    CSweetDbContext db,
    IChatTurnService turns,
    IAuditEventWriter? audit = null,
    IAgentConfigurationService? configurations = null,
    CSweet.Infrastructure.Setup.AgentWorkRouter? router = null) : IExecutiveDecisionService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ExecutiveDecisionCardResponse> CreateAsync(
        CreateExecutiveDecisionCommand command,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await CSweet.Infrastructure.Core.HiringOrganizationLock.AcquireAsync(db, command.OrganizationId, cancellationToken);
        var idempotencyKey = Required(command.IdempotencyKey, 160, nameof(command.IdempotencyKey));
        var existing = await db.ExecutiveDecisions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RequestingInstallationId == command.RequestingInstallationId &&
                x.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null) return ToCard(existing);

        var prompt = CSweet.Application.Common.AuthoredText.Required(command.Prompt, nameof(command.Prompt));
        var openEnded = command.Options.Count == 0;
        if (command.Options.Count == 1 || (!command.WorkstreamDecisionId.HasValue && command.Options.Count > 4))
            throw new ArgumentException("Supply no options for an open-ended question, or between two and four mutually exclusive options.");
        if (openEnded && (command.ConfigurationChange is not null || command.WorkstreamDecisionId.HasValue || command.TaskMerge is not null))
            throw new ArgumentException("Action decisions require predefined options.");

        var options = command.Options.Select(option => new StoredOption(
                Required(option.Id, 80, "option.id"),
                CSweet.Application.Common.AuthoredText.Required(option.Label, "option.label"),
                CSweet.Application.Common.AuthoredText.Optional(option.Description),
                CSweet.Application.Common.AuthoredText.Optional(option.Impact)))
            .ToList();
        if (options.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != options.Count)
            throw new ArgumentException("Decision option IDs must be unique.");
        var recommendedOptionId = openEnded ? string.Empty : Required(command.RecommendedOptionId, 80, nameof(command.RecommendedOptionId));
        if (openEnded && !string.IsNullOrEmpty(command.RecommendedOptionId))
            throw new ArgumentException("An open-ended question cannot recommend an option.");
        if (!openEnded && !options.Any(x => x.Id == recommendedOptionId))
            throw new ArgumentException("The recommended option must identify one of the supplied options.");

        if (command.ChatTurnId.HasValue == command.ConversationMessageId.HasValue)
            throw new ArgumentException("Attach the decision to exactly one chat turn or conversation message.");
        if (command.ChatTurnId.HasValue)
        {
            var turnIdentity = await (from turn in db.ChatTurns.AsNoTracking()
                join agent in db.CoreOrganizationUsers.AsNoTracking()
                    on turn.TargetAgentOrganizationUserId equals agent.Id
                where turn.Id == command.ChatTurnId && turn.OrganizationId == command.OrganizationId &&
                      turn.ConversationId == command.ConversationId
                select agent.AgentInstallationId)
                .SingleOrDefaultAsync(cancellationToken);
            if (turnIdentity != command.RequestingInstallationId)
                throw new InvalidOperationException("The decision must be attached to the requesting agent's active chat turn.");
        }
        else
        {
            var messageIdentity = await (from message in db.CoreConversationMessages.AsNoTracking()
                join conversation in db.CoreConversations.AsNoTracking()
                    on message.ConversationId equals conversation.Id
                join agent in db.CoreOrganizationUsers.AsNoTracking()
                    on message.SenderOrganizationUserId equals agent.Id
                where message.Id == command.ConversationMessageId &&
                      message.ConversationId == command.ConversationId &&
                      conversation.OrganizationId == command.OrganizationId &&
                      message.Role == ConversationRole.Assistant
                select agent.AgentInstallationId)
                .SingleOrDefaultAsync(cancellationToken);
            if (messageIdentity != command.RequestingInstallationId)
                throw new InvalidOperationException("The decision must be attached to a message sent by the requesting agent.");
        }

        if (command.ConfigurationChange is { } change)
        {
            var view = await ReadConfigurationChoiceAsync(command.OrganizationId, command.RequestingInstallationId, change, cancellationToken);
            var field = view.Fields.Single(x => x.Key == change.Key);
            var currentLabel = field.Options!.Single(x => x.Value == change.CurrentValue).Label;
            var proposedLabel = field.Options!.Single(x => x.Value == change.ProposedValue).Label;
            prompt = $"Current {field.Label}: {currentLabel}. Switch to {proposedLabel}?";
            options = [
                new("apply", $"Switch to {proposedLabel}", null, $"Future work will use {proposedLabel} for {field.Label}."),
                new("leave-unchanged", "Leave unchanged", $"Keep {currentLabel}.", $"Future work will keep using {currentLabel} for {field.Label}.")
            ];
            recommendedOptionId = "apply";
        }

        var linked = await ValidateWorkstreamDecisionAsync(command, cancellationToken);
        await ValidateIncidentChoiceAsync(command, cancellationToken);
        var incidentOutcomes = command.Incident is { } reportBinding
            ? CSweet.Infrastructure.Core.ProjectHealthService.OwnerReport(await db.ProjectIncidents.SingleAsync(x => x.Id == reportBinding.IncidentId &&
                x.OrganizationId == command.OrganizationId, cancellationToken))!.Options.ToDictionary(x => x.Id, x => x.IntendedOutcome)
            : null;
        var now = DateTimeOffset.UtcNow;
        var pending = await db.ExecutiveDecisions
            .Where(x => x.ConversationId == command.ConversationId &&
                x.RequestingInstallationId == command.RequestingInstallationId &&
                x.Status == ExecutiveDecisionStatus.Pending)
            .ToListAsync(cancellationToken);
        var decision = new ExecutiveDecision
        {
            Id = Guid.NewGuid(), OrganizationId = command.OrganizationId, ConversationId = command.ConversationId,
            ChatTurnId = command.ChatTurnId, ConversationMessageId = command.ConversationMessageId,
            RequestingInstallationId = command.RequestingInstallationId,
            Prompt = prompt, OptionsJson = JsonSerializer.Serialize(new StoredDecisionOptions(options, command.ConfigurationChange, linked?.Id, linked?.Revision, command.TaskMerge, command.Incident, incidentOutcomes), JsonOptions),
            RecommendedOptionId = recommendedOptionId, IdempotencyKey = idempotencyKey,
            Status = ExecutiveDecisionStatus.Pending, CreatedAt = now, UpdatedAt = now
        };
        foreach (var previous in pending.Where(x => ReadDecisionOptions(x.OptionsJson).WorkstreamDecisionId == command.WorkstreamDecisionId && ReadDecisionOptions(x.OptionsJson).TaskMerge?.ReviewId == command.TaskMerge?.ReviewId && ReadDecisionOptions(x.OptionsJson).Incident?.IncidentId == command.Incident?.IncidentId))
        {
            previous.Status = ExecutiveDecisionStatus.Superseded;
            previous.SupersededByDecisionId = decision.Id;
            previous.UpdatedAt = now;
        }
        db.ExecutiveDecisions.Add(decision);
        await db.SaveChangesAsync(cancellationToken);
        if (audit is not null)
        {
            var requestingAgent = await db.CoreOrganizationUsers.AsNoTracking()
                .SingleAsync(x => x.OrganizationId == command.OrganizationId &&
                    x.AgentInstallationId == command.RequestingInstallationId, cancellationToken);
            var promptBytes = Encoding.UTF8.GetBytes(prompt);
            await audit.AppendAsync(new AuditEventWriteRequest(
                "communication.user-input.requested",
                "Communication",
                "Outbound",
                "Accepted",
                command.OrganizationId,
                "ExecutiveDecision",
                decision.Id,
                $"{requestingAgent.DisplayName} requested input from the user.",
                JsonSerializer.Serialize(new
                {
                    command.ConversationId,
                    command.ChatTurnId,
                    command.ConversationMessageId,
                    optionCount = options.Count,
                    recommendedOptionId,
                    promptBytes = promptBytes.Length,
                    promptSha256 = Convert.ToHexString(SHA256.HashData(promptBytes))
                }, JsonOptions),
                ExternalRequestId: decision.Id.ToString("D"),
                CorrelationId: (command.ChatTurnId ?? command.ConversationMessageId)!.Value.ToString("D"),
                Actor: new AuditActor(
                    "Agent",
                    true,
                    OrganizationUserId: requestingAgent.Id,
                    DisplayName: requestingAgent.DisplayName,
                    AgentId: requestingAgent.DisplayName,
                    InstallationId: command.RequestingInstallationId),
                Target: new AuditTarget("User", "Conversation participants")),
                cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToCard(decision);
    }

    public async Task<IReadOnlyDictionary<Guid, ExecutiveDecisionCardResponse>> ListForMessagesAsync(
        Guid organizationId,
        Guid conversationId,
        CancellationToken cancellationToken = default, Guid? viewerId = null)
    {
        var decisions = await db.ExecutiveDecisions.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.ConversationId == conversationId &&
                x.Status != ExecutiveDecisionStatus.Cancelled)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        var linked = decisions.Where(x => x.Status == ExecutiveDecisionStatus.Pending)
            .Select(x => ReadDecisionOptions(x.OptionsJson).WorkstreamDecisionId)
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var sources = await db.WorkstreamDecisions.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && linked.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var documents = await DecisionDocumentsAsync(organizationId, viewerId, sources.Values, cancellationToken);
        var result = decisions.GroupBy(x => x.ConversationMessageId ?? x.ChatTurnId!.Value)
            .ToDictionary(group => group.Key, group =>
            {
                var decision = group.First();
                var stored = ReadDecisionOptions(decision.OptionsJson);
                var card = ToCard(decision) with { Documents = documents.GetValueOrDefault(stored.WorkstreamDecisionId ?? Guid.Empty, []) };
                return decision.Status == ExecutiveDecisionStatus.Pending &&
                    stored.WorkstreamDecisionId is { } id &&
                    (!sources.TryGetValue(id, out var source) ||
                     source.Status != CSweet.WorkManagement.Contracts.DecisionStatuses.Pending ||
                     source.Revision != stored.WorkstreamDecisionRevision)
                    ? card with { Status = "Outdated" }
                    : card;
            });
        foreach (var decision in decisions.Where(x => x.Status == ExecutiveDecisionStatus.Pending && ReadDecisionOptions(x.OptionsJson).Incident is not null))
        {
            var binding = ReadDecisionOptions(decision.OptionsJson).Incident!;
            var recipient = await db.ProjectIncidents.Where(x => x.Id == binding.IncidentId && x.OrganizationId == organizationId)
                .Select(x => (Guid?)x.CurrentRecipientId).SingleOrDefaultAsync(cancellationToken);
            var key = decision.ConversationMessageId ?? decision.ChatTurnId!.Value;
            if (result.TryGetValue(key, out var card) && card.Id == decision.Id &&
                (recipient is null || !await CurrentIncidentDecisionAsync(decision, recipient.Value, cancellationToken)))
                result[key] = card with { Status = "Outdated" };
        }
        return result;
    }

    public async Task<AnswerExecutiveDecisionResponse> AnswerAsync(
        Guid organizationId,
        Guid conversationId,
        Guid decisionId,
        Guid actorOrganizationUserId,
        AnswerExecutiveDecisionRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await db.ExecutiveDecisions
            .SingleOrDefaultAsync(x => x.Id == decisionId && x.OrganizationId == organizationId &&
                x.ConversationId == conversationId, cancellationToken);
        if (decision is null) return Failure("decision_not_found", "The decision was not found.");
        var isMember = await db.ConversationParticipants.AsNoTracking().AnyAsync(x =>
            x.ConversationId == conversationId && x.OrganizationUserId == actorOrganizationUserId && x.LeftAt == null,
            cancellationToken);
        if (!isMember) return Failure("not_authorized", "You are not an active member of this chat.");

        var linkedOptions = ReadDecisionOptions(decision.OptionsJson);
        if (await db.ChiefFocusPrompts.AnyAsync(x => x.Id == decision.Id && x.OrganizationId == organizationId, cancellationToken) &&
            !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == actorOrganizationUserId && x.OrganizationId == organizationId &&
                x.IsActive && x.EmployeeType == EmployeeType.Human && x.PermissionLevel == OrganizationPermissionLevel.Owner, cancellationToken))
            return Failure("not_authorized", "Only a current business owner can answer this leadership decision.");
        if (linkedOptions.WorkstreamDecisionId.HasValue && !await db.CoreOrganizationUsers.AnyAsync(x =>
            x.Id == actorOrganizationUserId && x.OrganizationId == organizationId && x.IsActive &&
            x.EmployeeType == EmployeeType.Human && x.PermissionLevel == OrganizationPermissionLevel.Owner, cancellationToken))
            return Failure("not_authorized", "Only a business owner can resolve this project decision.");
        var answerKey = Clean(request.IdempotencyKey, 160);
        if (answerKey is null) return Failure("validation_error", "An idempotency key is required.");
        if (decision.Status == ExecutiveDecisionStatus.Answered)
        {
            if (!string.Equals(decision.AnswerIdempotencyKey, answerKey, StringComparison.Ordinal))
                return Failure("decision_already_answered", "This decision already has an immutable answer.", ToCard(decision));
            var existingTurn = decision.NextChatTurnId.HasValue
                ? await turns.GetAsync(organizationId, decision.NextChatTurnId.Value, cancellationToken)
                : null;
            return new(true, null, "The answer was already submitted.", ToCard(decision), existingTurn);
        }
        if (decision.Status != ExecutiveDecisionStatus.Pending)
            return Failure("decision_not_pending", "This decision is no longer pending.", ToCard(decision));

        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.OrganizationId == organizationId &&
                x.AgentInstallationId == decision.RequestingInstallationId && x.IsActive && x.ArchivedAt == null, cancellationToken))
        {
            decision.Status = ExecutiveDecisionStatus.Cancelled;
            decision.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Failure("decision_not_pending", "The requesting employee is no longer active.", ToCard(decision));
        }

        var storedOptions = ReadDecisionOptions(decision.OptionsJson);
        var options = storedOptions.Options;
        var optionId = Clean(request.OptionId, 80);
        var freeText = CSweet.Application.Common.AuthoredText.Optional(request.SomethingElse);
        if (storedOptions.ConfigurationChange is not null && freeText is not null)
            return Failure("validation_error", "Choose Switch or Leave unchanged for this configuration decision.");
        if ((optionId is null) == (freeText is null))
            return Failure("validation_error", "Choose one option or provide a Something else response.");
        var selected = optionId is null ? null : options.SingleOrDefault(x => x.Id == optionId);
        if (optionId is not null && selected is null)
            return Failure("validation_error", "The selected option is not valid for this decision.");

        if (storedOptions.ConfigurationChange is { } configurationChange)
            return await AnswerConfigurationChoiceAsync(decision, configurationChange, selected!, actorOrganizationUserId, answerKey, cancellationToken);

        var targetAgentId = await db.CoreConversations.AsNoTracking()
            .Where(x => x.Id == conversationId && x.OrganizationId == organizationId && x.ArchivedAt == null)
            .Select(x => x.AgentOrganizationUserId ?? (x.Kind == ConversationKind.DirectHumanAgent
                ? x.Participants.Where(p => p.LeftAt == null && p.OrganizationUser!.IsActive &&
                    p.OrganizationUser.EmployeeType == EmployeeType.Agent && p.OrganizationUser.AgentInstallationId == decision.RequestingInstallationId)
                    .Select(p => (Guid?)p.OrganizationUserId).SingleOrDefault() : null))
            .SingleOrDefaultAsync(cancellationToken);
        if (!targetAgentId.HasValue) return Failure("agent_unavailable", "The agent for this chat is not available.");

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await CSweet.Infrastructure.Core.HiringOrganizationLock.AcquireAsync(db, organizationId, cancellationToken);
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "ExecutiveDecisions" WHERE "Id" = {decision.Id} FOR UPDATE""", cancellationToken);
            await db.Entry(decision).ReloadAsync(cancellationToken);
            if (decision.Status == ExecutiveDecisionStatus.Answered)
            {
                if (decision.AnswerIdempotencyKey != answerKey) return Failure("decision_already_answered", "This decision already has an immutable answer.", ToCard(decision));
                return new(true, null, "The answer was already submitted.", ToCard(decision),
                    decision.NextChatTurnId is { } next ? await turns.GetAsync(organizationId, next, cancellationToken) : null);
            }
            if (decision.Status != ExecutiveDecisionStatus.Pending)
                return Failure("decision_not_pending", "This decision is no longer pending.", ToCard(decision));
        }
        if (storedOptions.Incident is { } incidentChoice)
        {
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "ExecutiveDecisions" WHERE "Id" = {decision.Id} FOR UPDATE""", cancellationToken);
                await db.Entry(decision).ReloadAsync(cancellationToken);
                if (decision.Status == ExecutiveDecisionStatus.Answered)
                {
                    if (decision.AnswerIdempotencyKey != answerKey) return Failure("decision_already_answered", "This decision already has an immutable answer.", ToCard(decision));
                    return new(true, null, "The answer was already submitted.", ToCard(decision),
                        decision.NextChatTurnId is { } next ? await turns.GetAsync(organizationId, next, cancellationToken) : null);
                }
                await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "ProjectIncidents" WHERE "Id" = {incidentChoice.IncidentId} FOR UPDATE""", cancellationToken);
            }
            if (decision.Status != ExecutiveDecisionStatus.Pending || !await CurrentIncidentDecisionAsync(decision, actorOrganizationUserId, cancellationToken))
                return Failure("decision_not_pending", "The blocker changed. Refresh the manager report before choosing a fix.", ToCard(decision) with { Status = "Outdated" });
            if (await db.ChatTurns.AnyAsync(x => x.OrganizationId == organizationId && x.ConversationId == conversationId &&
                x.TargetAgentOrganizationUserId == targetAgentId && (x.Status == ChatTurnStatus.Queued || x.Status == ChatTurnStatus.RecallingMemory ||
                x.Status == ChatTurnStatus.Dispatching || x.Status == ChatTurnStatus.Running || x.Status == ChatTurnStatus.FinalizingMemory), cancellationToken))
                return Failure("agent_busy", "The manager is still finishing the current recovery. Try again after the reply completes.");
        }
        if (storedOptions.TaskMerge is { } taskMerge)
        {
            var mergeFailure = await new CSweet.Infrastructure.SourceControl.TaskDeliveryService(db, TimeProvider.System)
                .ApplyDecisionAsync(organizationId, decision.Id, taskMerge, actorOrganizationUserId,
                    freeText is null ? selected?.Id : "changes", cancellationToken, freeText);
            if (mergeFailure is not null) return Failure("decision_not_pending", mergeFailure);
        }
        var linkedFailure = await ApplyWorkstreamDecisionAsync(decision, storedOptions, actorOrganizationUserId,
            selected?.Id, freeText, cancellationToken);
        if (linkedFailure is not null) return Failure("decision_not_pending", linkedFailure,
            storedOptions.WorkstreamDecisionId.HasValue ? ToCard(decision) with { Status = "Outdated" } : null);
        var now = DateTimeOffset.UtcNow;
        decision.SelectedOptionId = selected?.Id;
        decision.FreeTextAnswer = freeText;
        decision.AnsweredByOrganizationUserId = actorOrganizationUserId;
        decision.AnswerIdempotencyKey = answerKey;
        decision.AnsweredAt = now;
        decision.UpdatedAt = now;
        decision.Status = ExecutiveDecisionStatus.Answered;
        await db.SaveChangesAsync(cancellationToken);

        var answer = selected?.Label ?? freeText!;
        var answerMessage = $"Decision: {decision.Prompt}\nAnswer: {answer}";
        if (storedOptions.Incident is { } incidentAnswer)
        {
            var source = await db.ProjectIncidents.SingleAsync(x => x.Id == incidentAnswer.IncidentId && x.OrganizationId == organizationId, cancellationToken);
            var intendedOutcome = freeText ?? CSweet.Infrastructure.Core.ProjectHealthService.OwnerReport(source)!.Options.Single(x => x.Id == selected!.Id).IntendedOutcome;
            answerMessage += $"\nIntended outcome: {intendedOutcome}";
        }
        var started = await turns.StartForAgentAsync(organizationId, conversationId, targetAgentId.Value,
            answerMessage, actorOrganizationUserId,
            idempotencyKey: $"executive-decision-answer:{decision.Id:N}", cancellationToken: cancellationToken);
        if (started is null) throw new InvalidOperationException("The decision answer could not start the next chat turn.");
        decision.NextChatTurnId = started.Turn.Id;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        if (audit is not null)
        {
            var responder = await db.CoreOrganizationUsers.AsNoTracking()
                .SingleAsync(x => x.Id == actorOrganizationUserId, cancellationToken);
            var targetAgent = await db.CoreOrganizationUsers.AsNoTracking()
                .SingleAsync(x => x.Id == targetAgentId.Value, cancellationToken);
            var answerBytes = Encoding.UTF8.GetBytes(answer);
            await audit.AppendAsync(new AuditEventWriteRequest(
                "communication.user-input.responded",
                "Communication",
                "Outbound",
                "Delivered",
                organizationId,
                "ExecutiveDecision",
                decision.Id,
                $"{responder.DisplayName} responded to {targetAgent.DisplayName}'s request.",
                JsonSerializer.Serialize(new
                {
                    conversationId,
                    decision.ChatTurnId,
                    decision.ConversationMessageId,
                    nextChatTurnId = started.Turn.Id,
                    selectedOptionId = selected?.Id,
                    usedFreeText = freeText is not null,
                    answerBytes = answerBytes.Length,
                    answerSha256 = Convert.ToHexString(SHA256.HashData(answerBytes))
                }, JsonOptions),
                ExternalRequestId: decision.Id.ToString("D"),
                CorrelationId: started.Turn.Id.ToString("D"),
                Actor: new AuditActor(
                    "Human",
                    true,
                    responder.ApplicationUserId,
                    responder.Id,
                    responder.DisplayName),
                Target: new AuditTarget(
                    "Agent",
                    targetAgent.DisplayName,
                    targetAgent.DisplayName,
                    targetAgent.AgentInstallationId)),
                cancellationToken);
        }
        return new(true, null, "Decision submitted.", ToCard(decision), started.Turn);
    }

    public async Task CancelPendingForTurnAsync(Guid chatTurnId, CancellationToken cancellationToken = default)
    {
        var pending = await db.ExecutiveDecisions.Where(x => x.ChatTurnId == chatTurnId &&
            x.Status == ExecutiveDecisionStatus.Pending).ToListAsync(cancellationToken);
        if (pending.Count == 0) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var decision in pending)
        {
            decision.Status = ExecutiveDecisionStatus.Cancelled;
            decision.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static ExecutiveDecisionCardResponse ToCard(ExecutiveDecision decision)
    {
        var stored = ReadDecisionOptions(decision.OptionsJson);
        var options = stored.Options
            .OrderByDescending(x => x.Id == decision.RecommendedOptionId)
            .Select(x => new ExecutiveDecisionOptionResponse(x.Id, x.Label, x.Description,
                x.Id == decision.RecommendedOptionId) { Impact = stored.IncidentIntendedOutcomes?.GetValueOrDefault(x.Id) ?? x.Impact })
            .ToList();
        return new(decision.Id, decision.Prompt, decision.Status.ToString(), options,
            decision.RecommendedOptionId, decision.SelectedOptionId, decision.FreeTextAnswer,
            decision.CreatedAt, decision.AnsweredAt) { AllowFreeText =
                stored.ConfigurationChange is null &&
                (stored.WorkstreamDecisionId is null || options.Any(x => x.Id == "provide-direction")),
                IncidentId = stored.Incident?.IncidentId,
                IncidentReportRevision = stored.Incident?.ReportRevision };
    }

    // Legacy decisions stored a bare options array. New decisions also retain their typed action.
    internal static Guid? LinkedProjectDecision(ExecutiveDecision decision) => ReadDecisionOptions(decision.OptionsJson).WorkstreamDecisionId;

    private static StoredDecisionOptions ReadDecisionOptions(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? new(JsonSerializer.Deserialize<List<StoredOption>>(json, JsonOptions) ?? [], null)
            : JsonSerializer.Deserialize<StoredDecisionOptions>(json, JsonOptions)
                ?? throw new InvalidOperationException("The stored decision is invalid.");
    }

    private sealed record StoredDecisionOptions(List<StoredOption> Options, AgentConfigurationChoice? ConfigurationChange, Guid? WorkstreamDecisionId = null, long? WorkstreamDecisionRevision = null, TaskMergeChoice? TaskMerge = null, IncidentDecisionChoice? Incident = null, Dictionary<string, string>? IncidentIntendedOutcomes = null, string? ResolutionOutcome = null);

    private static string Required(string? value, int maximumLength, string name) =>
        Clean(value, maximumLength) ?? throw new ArgumentException($"{name} is required.");

    private static string? Clean(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = value.Trim();
        if (cleaned.Length > maximumLength) throw new ArgumentException($"Value exceeds {maximumLength} characters.");
        return cleaned;
    }

    private static AnswerExecutiveDecisionResponse Failure(string code, string message,
        ExecutiveDecisionCardResponse? decision = null) => new(false, code, message, decision);

    private sealed record StoredOption(string Id, string Label, string? Description, string? Impact = null);
}
