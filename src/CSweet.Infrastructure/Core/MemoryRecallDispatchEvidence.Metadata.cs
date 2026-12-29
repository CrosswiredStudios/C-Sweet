using System.Text.Json;
using CSweet.Application.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Infrastructure.Communications;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class MemoryRecallDispatchEvidence
{
    internal sealed record MentionInput(Guid Id, Guid PersonId, string Hash);
    internal sealed record AttachmentInput(Guid Id, Guid AssetId, string Hash);
    internal sealed record AuxiliaryEvidence(int Version, Guid SenderId, string SenderHash, MentionInput[] Mentions,
        AttachmentInput[] Attachments, string ContextHash, string AttachmentsHash, string? WorkContextHash, string? WorkstreamSourceHash)
    {
        public Guid[]? StatusProjects { get; init; }
        public Guid[]? StatusBoards { get; init; }
    }
    private sealed record FrozenMetadata(PreparedChatMetadata Metadata, AuxiliaryEvidence Evidence);

    private static string MetadataHash<T>(T value) => Hash(JsonSerializer.Serialize(value, Json));
    private static string ContextHash(IReadOnlyDictionary<string, string> values) => MetadataHash(
        new SortedDictionary<string, string>(values.ToDictionary(x => x.Key, x => x.Value), StringComparer.Ordinal));

    private async Task<FrozenMetadata> CaptureMetadataAsync(Binding binding, CancellationToken token, AuxiliaryEvidence? retained = null)
    {
        var conversation = await db.CoreConversations.AsNoTracking().SingleAsync(x => x.Id == binding.ConversationId, token);
        var message = await db.CoreConversationMessages.AsNoTracking().SingleAsync(x => x.Id == binding.MessageId, token);
        var mentions = await db.ConversationMessageMentions.AsNoTracking().Where(x => x.MessageId == binding.MessageId)
            .OrderBy(x => x.Offset).ThenBy(x => x.Id).Take(101).ToArrayAsync(token);
        var attachments = await db.ConversationMessageAttachments.AsNoTracking().Where(x => x.MessageId == binding.MessageId)
            .OrderBy(x => x.Id).Take(33).ToArrayAsync(token);
        if (mentions.Length > 100 || attachments.Length > 32 ||
            mentions.Any(x => x.OrganizationId != binding.OrganizationId || x.ConversationId != binding.ConversationId ||
                x.Offset < 0 || x.Length < 1 || (long)x.Offset + x.Length > message.Content.Length) ||
            attachments.Any(x => x.OrganizationId != binding.OrganizationId || x.ConversationId != binding.ConversationId ||
                x.SizeBytes < 0 || !Digest(x.Sha256))) throw Denied();
        var peopleIds = mentions.Select(x => x.MentionedOrganizationUserId).Append(binding.HumanId).Distinct().ToArray();
        var people = await db.CoreOrganizationUsers.AsNoTracking().Include(x => x.Role).Where(x => peopleIds.Contains(x.Id) &&
            x.OrganizationId == binding.OrganizationId && x.IsActive && x.ArchivedAt == null).ToDictionaryAsync(x => x.Id, token);
        if (people.Count != peopleIds.Length || people.Values.Any(x => x.Role is { } role && role.OrganizationId != binding.OrganizationId)) throw Denied();
        string PersonHash(OrganizationUser person) => MetadataHash(new { person.Id, person.OrganizationId, person.DisplayName,
            person.EmployeeType, person.RoleId, RoleName = person.Role?.Name, person.Revision, person.IsActive, person.ArchivedAt });
        var sender = people[binding.HumanId];
        var renderedSender = new PreparedChatSender(sender.Id, sender.DisplayName, sender.EmployeeType.ToString(), sender.Role?.Name);
        var renderedMentions = mentions.Select(x => new PreparedChatMention(x.MentionedOrganizationUserId,
            people[x.MentionedOrganizationUserId].DisplayName, people[x.MentionedOrganizationUserId].EmployeeType.ToString(), x.Offset, x.Length)).ToArray();
        var mentionInputs = mentions.Select(x => new MentionInput(x.Id, x.MentionedOrganizationUserId,
            MetadataHash(new { x.Id, x.OrganizationId, x.ConversationId, x.MessageId, x.MentionedOrganizationUserId,
                x.Offset, x.Length, x.DisplayText, x.RecipientWasParticipant, x.CreatedAt, PersonHash = PersonHash(people[x.MentionedOrganizationUserId]) }))).ToArray();
        var assetIds = attachments.Select(x => x.MediaAssetId).Distinct().ToArray();
        var assets = await db.MediaAssets.AsNoTracking().Where(x => assetIds.Contains(x.Id) && x.OrganizationId == binding.OrganizationId)
            .ToDictionaryAsync(x => x.Id, token);
        if (assets.Count != assetIds.Length) throw Denied();
        var attachmentInputs = attachments.Select(x =>
        {
            var asset = assets[x.MediaAssetId];
            if (x.Sha256 != asset.Sha256 || x.SizeBytes != asset.SizeBytes || x.ContentType != asset.ContentType) throw Denied();
            return new AttachmentInput(x.Id, x.MediaAssetId, MetadataHash(new { x.Id, x.OrganizationId, x.ConversationId, x.MessageId,
                x.MediaAssetId, x.FileName, x.ContentType, x.SizeBytes, x.Sha256, x.CreatedAt,
                Asset = new { asset.Id, asset.OrganizationId, asset.CreatingAgentInstallationId, asset.GenAiJobId, asset.WorkstreamId,
                    asset.TeamId, asset.ArtifactId, asset.WorkItemId, asset.BuildId, ProvenanceHash = Hash(asset.ProvenanceJson),
                    asset.FileName, asset.ContentType, asset.SizeBytes, asset.Sha256, asset.StorageKey, asset.CreatedAt } }));
        }).ToArray();
        var renderedAttachments = attachments.Select(x => new PreparedChatAttachment(x.Id, x.MessageId, x.FileName,
            x.ContentType, x.SizeBytes, x.Sha256, x.MediaAssetId)).ToArray();
        var context = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["messageId"] = binding.MessageId.ToString("D"), ["mentionsJson"] = JsonSerializer.Serialize(renderedMentions, Json),
            ["senderOrganizationUserId"] = sender.Id.ToString("D"), ["senderDisplayName"] = sender.DisplayName,
            ["senderEmployeeType"] = sender.EmployeeType.ToString(), ["senderRole"] = sender.Role?.Name ?? "",
            ["currentUserMessage"] = message.Content,
            ["senderIsReportingAncestor"] = await IsReportingAncestorAsync(binding, token) ? "true" : "false"
        };
        var delegation = await db.TrackedDelegations.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == binding.OrganizationId && x.ExecutionMessageId == binding.MessageId, token);
        if (delegation is not null)
        {
            if (delegation.RecipientId != binding.EmployeeId || delegation.CoordinatorId != binding.HumanId ||
                delegation.Status is "Completed" or "Declined" or "AttentionRequired") throw Denied();
            var source = await db.CoreConversationMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == delegation.SourceMessageId &&
                x.Conversation!.OrganizationId == binding.OrganizationId && x.Conversation.ArchivedAt == null, token);
            var sourceHash = source is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(source.Content, Json))));
            if (sourceHash != delegation.SourceChecksum ||
                source?.SenderOrganizationUserId is not { } instructionAuthor ||
                !await db.CoreOrganizationUsers.AnyAsync(x => x.Id == instructionAuthor && x.OrganizationId == binding.OrganizationId && x.IsActive && x.ArchivedAt == null, token) ||
                !await db.ConversationParticipants.AnyAsync(x => x.ConversationId == delegation.ReportingConversationId && x.OrganizationUserId == instructionAuthor && x.LeftAt == null, token) ||
                !await db.ConversationParticipants.AnyAsync(x => x.ConversationId == delegation.ReportingConversationId &&
                    x.OrganizationUserId == delegation.CoordinatorId && x.LeftAt == null, token)) throw Denied();
            if (delegation.IsDirective && (context["senderIsReportingAncestor"] != "true" ||
                instructionAuthor != delegation.CoordinatorId && !await IsReportingAncestorAsync(
                    binding with { HumanId = instructionAuthor, EmployeeId = delegation.CoordinatorId }, token))) throw Denied();
            context["delegationId"] = delegation.Id.ToString("D");
            context["senderIsReportingAncestor"] = delegation.IsDirective && context["senderIsReportingAncestor"] == "true" ? "true" : "false";
        }
        AgentWorkContext? workContext = null; string? workstreamHash = null;
        Guid? sourceWorkstreamId = conversation.WorkstreamId;
        // Keep the original eligible set on replay. New projects or boards must not invalidate an unrelated queued chat.
        CSweet.Agent.SDK.ProjectStatusContext? status = null;
        var statusRequest = message.SourceProvider == CommunicationProviderKeys.ProjectStatusRequest;
        if (statusRequest || retained?.StatusProjects is not null || retained is null &&
            message.SourceProvider is CommunicationProviderKeys.InApp or "InApp" && delegation is null &&
            mentions.Length == 0 && attachments.Length == 0 && conversation.Kind == ConversationKind.DirectHumanAgent)
        {
            status = await ProjectStatusService.ReadScopeAsync(db, sender, conversation.Id, binding.EmployeeId, message,
                retained?.StatusProjects, retained?.StatusBoards, token);
            if (statusRequest) sourceWorkstreamId = status?.Projects.Single().Id ?? throw Denied();
            if (status != null) context[CSweet.Agent.SDK.ProjectStatusContext.ContextKey] = JsonSerializer.Serialize(status, Json);
        }
        if (message.SourceProvider == CSweet.Infrastructure.Communications.DecisionFollowUpService.Provider)
        {
            var inquiry = await CSweet.Infrastructure.Communications.DecisionInquiryEvidence.ReadAsync(db, binding.OrganizationId,
                message, binding.EmployeeId, token) ?? throw Denied();
            context[CSweet.Agent.SDK.DecisionInquiryContext.ContextKey] = JsonSerializer.Serialize(inquiry, Json);
        }
        // Bind recovery routing to the persisted answer/turn, never a user-written message prefix.
        var resolutionTurnIds = await ProjectHealthService.ResolutionTurnLineageAsync(db, binding.OrganizationId, binding.TurnId, binding.EmployeeId, token);
        var incidentDecision = await db.ExecutiveDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == binding.OrganizationId && x.NextChatTurnId != null && resolutionTurnIds.Contains(x.NextChatTurnId.Value) &&
            x.ConversationId == binding.ConversationId && x.Status == ExecutiveDecisionStatus.Answered, token);
        if (incidentDecision is not null)
        {
            using var decisionOptions = JsonDocument.Parse(incidentDecision.OptionsJson);
            if (decisionOptions.RootElement.ValueKind == JsonValueKind.Object && decisionOptions.RootElement.TryGetProperty("incident", out var choice) &&
                choice.ValueKind == JsonValueKind.Object)
            {
                context["incidentResolutionDecisionId"] = incidentDecision.Id.ToString("D");
                if (!choice.TryGetProperty("incidentId", out var incidentId) || !incidentId.TryGetGuid(out var parsedIncidentId)) throw Denied();
                var incident = await db.ProjectIncidents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == parsedIncidentId && x.OrganizationId == binding.OrganizationId, token)
                    ?? throw Denied();
                sourceWorkstreamId = incident.WorkstreamId;
            }
        }
        if (sourceWorkstreamId is { } workstreamId)
        {
            var stream = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workstreamId && x.OrganizationId == binding.OrganizationId, token)
                ?? throw Denied();
            workContext = new(binding.OrganizationId, workstreamId, conversation.TeamId, null, null, null, null,
                binding.TurnId, binding.MessageId, stream.ProfileKey);
            // Current canonical identity accompanies historical recall; a display-name edit does
            // not move or rewrite any employee/case memory. These values are receipt-bound below.
            context["projectId"] = stream.Id.ToString("D");
            context["projectName"] = stream.Name;
            workstreamHash = MetadataHash(new { stream.Id, stream.OrganizationId, stream.ProfileKey, stream.ProfileVersion,
                stream.ProfileDefinitionDigest, stream.Revision, stream.Name, stream.AccountableManagerOrganizationUserId, stream.Status, conversation.TeamId });
        }
        var metadata = new PreparedChatMetadata(renderedSender, renderedMentions, renderedAttachments, context, workContext);
        var evidence = new AuxiliaryEvidence(1, sender.Id, PersonHash(sender), mentionInputs, attachmentInputs,
            ContextHash(context), AttachmentMetadataHash(renderedAttachments), workContext is null ? null : MetadataHash(workContext), workstreamHash)
        {
            StatusProjects = status?.Projects.Select(p => p.Id).ToArray(),
            StatusBoards = status?.Projects.SelectMany(p => p.BoardIds).ToArray()
        };
        if (!ValidAuxiliary(binding, evidence) || System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(metadata, Json)) > 131072) throw Denied();
        return new(metadata, evidence);
    }

    private async Task<bool> IsReportingAncestorAsync(Binding binding, CancellationToken token)
    {
        if (binding.EmployeeId == binding.HumanId) return false;
        var seen = new HashSet<Guid>(); var current = binding.EmployeeId;
        for (var depth = 0; depth < 32 && seen.Add(current); depth++)
        {
            var employee = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == current &&
                x.OrganizationId == binding.OrganizationId && x.IsActive && x.ArchivedAt == null, token);
            if (employee is null) return false;
            if (current == binding.HumanId) return true;
            if (employee.ReportsToOrganizationUserId is not { } manager) return false;
            current = manager;
        }
        return false;
    }

    private static bool ValidAuxiliary(Binding binding, AuxiliaryEvidence? auxiliary) => auxiliary is { Version: 1, Mentions.Length: <= 100, Attachments.Length: <= 32 } &&
        auxiliary.SenderId == binding.HumanId && Digest(auxiliary.SenderHash) && Digest(auxiliary.ContextHash) && Digest(auxiliary.AttachmentsHash) &&
        (auxiliary.WorkContextHash is null ? auxiliary.WorkstreamSourceHash is null : Digest(auxiliary.WorkContextHash) && Digest(auxiliary.WorkstreamSourceHash)) &&
        auxiliary.Mentions.All(x => x is not null && x.Id != Guid.Empty && x.PersonId != Guid.Empty && Digest(x.Hash)) &&
        auxiliary.Attachments.All(x => x is not null && x.Id != Guid.Empty && x.AssetId != Guid.Empty && Digest(x.Hash)) &&
        auxiliary.Mentions.Select(x => x.Id).Distinct().Count() == auxiliary.Mentions.Length &&
        auxiliary.Attachments.Select(x => x.Id).Distinct().Count() == auxiliary.Attachments.Length;

    // Keep the existing receipt digest stable. Asset identity was already frozen separately
    // in AttachmentInput and must match the same attachment in the dispatched event.
    private static string AttachmentMetadataHash(PreparedChatAttachment[] files) =>
        MetadataHash(files.Select(x => new { x.Id, x.MessageId, x.FileName, x.ContentType, x.SizeBytes, x.Sha256 }).ToArray());

    private static bool MatchesAttachments(JsonElement data, AuxiliaryEvidence evidence)
    {
        var files = data.Deserialize<PreparedChatAttachment[]>(ErasureJson);
        return files is not null && files.Length == evidence.Attachments.Length &&
            files.Zip(evidence.Attachments).All(pair => pair.First is not null &&
                pair.First.Id == pair.Second.Id && pair.First.MediaAssetId == pair.Second.AssetId) &&
            AttachmentMetadataHash(files) == evidence.AttachmentsHash;
    }

    private static void ValidateMetadataPayload(Binding binding, AuxiliaryEvidence auxiliary, JsonElement payload)
    {
        if (!payload.TryGetProperty("userId", out var sender) || sender.GetString() != binding.HumanId.ToString("D") ||
            !payload.TryGetProperty("conversationId", out var conversation) || conversation.GetString() != binding.ConversationId.ToString("D") ||
            !payload.TryGetProperty("turnId", out var turn) || turn.GetGuid() != binding.TurnId ||
            !payload.TryGetProperty("attempt", out var attempt) || attempt.GetInt32() != binding.Attempt ||
            !payload.TryGetProperty("messageId", out var message) || message.GetGuid() != binding.MessageId ||
            !payload.TryGetProperty("context", out var context) ||
            ContextHash(context.Deserialize<Dictionary<string, string>>(ErasureJson) ?? throw Denied()) != auxiliary.ContextHash ||
            !payload.TryGetProperty("attachments", out var attachments) ||
            !MatchesAttachments(attachments, auxiliary) ||
            !payload.TryGetProperty("workContext", out var work) ||
            (work.ValueKind == JsonValueKind.Null ? null : MetadataHash(work.Deserialize<AgentWorkContext>(ErasureJson) ?? throw Denied())) != auxiliary.WorkContextHash)
            throw Denied();
    }
}
