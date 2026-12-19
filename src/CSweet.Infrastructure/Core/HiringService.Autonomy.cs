using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Contracts.Core;
using CSweet.Infrastructure.Agents;
using CSweet.Infrastructure.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class HiringService
{
    private const string NoSuitableAgentRationale = "No eligible candidate is available under your publisher preference.";
    private const string ChooseCandidateRationale = "Choose the candidate for this approved role.";
    private const string ComparingCandidatesRationale = "The Chief of Staff is comparing eligible candidates.";
    private const string WaitingForHiringAuthorRationale = "Waiting for the hiring plan author.";
    private bool _executingDelegation;

    private async Task RequireChiefAsync(Guid organizationId, Guid installationId, CancellationToken token)
    {
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.AgentInstallationId == installationId && x.IsActive &&
                db.LeadershipAssignments.Any(a => a.OrganizationUserId == x.Id &&
                    a.OrganizationId == organizationId && a.PositionKey == LeadershipPositionKeys.ChiefOfStaff && a.EndsAt == null), token))
            throw new UnauthorizedAccessException("Hiring delegation belongs to an active Chief of Staff in this business.");
    }

    private static HiringPolicySettings Policy(string json) =>
        JsonSerializer.Deserialize<HiringPolicySettings>(json, JsonOptions) ?? new();

    public async Task<HiringPolicyResponse> ReadPolicyAsync(Guid organizationId, Guid installationId, CancellationToken token = default)
    {
        await RequireChiefAsync(organizationId, installationId, token);
        var row = await db.ChiefHiringPolicies.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.InstallationId == installationId, token);
        return row is null ? new(installationId, 0, new(), false) :
            new(installationId, row.Revision, Policy(row.SettingsJson), row.SetupComplete,
                row.OwnerId, row.SourceDecisionId, row.Rationale, row.SetupStage);
    }

    public async Task<HiringPolicyResponse> UpdatePolicyAsync(Guid organizationId, Guid installationId,
        Guid applicationUserId, HiringPolicySettings settings, long expectedRevision, string rationale,
        Guid? decisionId = null, CancellationToken token = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token) : null;
        await LockHiringOrganizationAsync(organizationId, token);
        var result = await UpdatePolicyCoreAsync(organizationId, installationId, applicationUserId, settings, expectedRevision, rationale, decisionId, token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return result;
    }

    private Task LockHiringOrganizationAsync(Guid organizationId, CancellationToken token) =>
        HiringOrganizationLock.AcquireAsync(db, organizationId, token);

    private async Task<HiringPolicyResponse> UpdatePolicyCoreAsync(Guid organizationId, Guid installationId,
        Guid applicationUserId, HiringPolicySettings settings, long expectedRevision, string rationale,
        Guid? decisionId = null, CancellationToken token = default)
    {
        await RequireChiefAsync(organizationId, installationId, token);
        var owner = await RequireOwnerAsync(organizationId, applicationUserId, token);
        if (!Enum.IsDefined(settings.Mode) || !Enum.IsDefined(settings.AutomaticLevel) || !Enum.IsDefined(settings.Publishers))
            throw new ArgumentException("Unknown hiring preference.");
        if (settings.MaximumHireCost is < 0 || settings.MaximumTotalCost is < 0)
            throw new ArgumentException("Hiring cost limits cannot be negative.");
        if (settings.Mode == HiringSelectionMode.Automatic && settings.AutomaticLevel == AutomaticHiringLevel.WithinLimits &&
            (settings.MaximumHireCost is null || settings.MaximumTotalCost is null ||
             string.IsNullOrWhiteSpace(settings.Currency) || settings.AllowedCapabilities is null || settings.AllowedNetworkAccess is null))
            throw new ArgumentException("Within limits requires explicit per-hire and total costs, currency, capabilities, and network access. Empty permission lists allow none.");
        var row = await db.ChiefHiringPolicies.SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.InstallationId == installationId, token);
        if ((row?.Revision ?? 0) != expectedRevision) throw new InvalidOperationException("Hiring preferences changed. Refresh before saving.");
        row ??= new ChiefHiringPolicy { Id = Guid.NewGuid(), OrganizationId = organizationId, InstallationId = installationId, Revision = 0 };
        if (db.Entry(row).State == EntityState.Detached) db.ChiefHiringPolicies.Add(row);
        row.SettingsJson = JsonSerializer.Serialize(settings, JsonOptions);
        row.SetupComplete = true;
        row.SetupStage = "complete";
        row.OwnerId = owner.Id;
        row.SourceDecisionId = decisionId;
        row.Rationale = CSweet.Application.Common.AuthoredText.Required(rationale, nameof(rationale));
        row.Revision++;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        db.ChiefHiringPolicyRevisions.Add(new ChiefHiringPolicyRevision
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, InstallationId = installationId,
            Revision = row.Revision, SettingsJson = row.SettingsJson, EffectiveAt = row.UpdatedAt
        });
        await QueuePolicyMemoryAsync(row, owner.Id, token);
        var leadershipOpenings = await db.WorkforcePlans.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            x.RequestingInstallationId == installationId && x.SourceResourceChangeRequestId == null &&
            x.TeamId == null && x.WorkstreamId == null && x.ManualSelectionRequestedAt == null &&
            x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount).Select(x => x.Id).ToListAsync(token);
        foreach (var opening in leadershipOpenings)
            await QueueReviewAsync(db, organizationId, installationId, opening, $"policy-{row.Revision}", token);
        await db.SaveChangesAsync(token);
        await audit.WriteAsync("hiring.policy.changed", nameof(ChiefHiringPolicy), row.Id,
            $"Owner set hiring policy revision {row.Revision}: {settings.Mode}, {settings.AutomaticLevel}, {settings.Publishers}.", cancellationToken: token);
        return await ReadPolicyAsync(organizationId, installationId, token);
    }

    private async Task QueuePolicyMemoryAsync(ChiefHiringPolicy policy, Guid ownerId, CancellationToken token)
    {
        var chief = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(x => x.OrganizationId == policy.OrganizationId && x.AgentInstallationId == policy.InstallationId && x.IsActive, token);
        var conversation = await db.CoreConversations.AsNoTracking().FirstOrDefaultAsync(x =>
            x.OrganizationId == policy.OrganizationId && x.AgentOrganizationUserId == chief.Id &&
            x.InitiatedByOrganizationUserId == ownerId && x.ArchivedAt == null, token);
        if (conversation is null)
        {
            conversation = new Conversation { Id = Guid.NewGuid(), OrganizationId = policy.OrganizationId,
                AgentOrganizationUserId = chief.Id, InitiatedByOrganizationUserId = ownerId,
                Kind = ConversationKind.DirectHumanAgent, IsPrivate = true,
                CreatedAt = policy.UpdatedAt, UpdatedAt = policy.UpdatedAt,
                Participants = [
                    new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = ownerId, JoinedAt = policy.UpdatedAt },
                    new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = chief.Id, JoinedAt = policy.UpdatedAt }]
            };
            db.CoreConversations.Add(conversation);
        }
        var settings = Policy(policy.SettingsJson);
        var modeLabel = settings.Mode switch { HiringSelectionMode.Automatic => "Automatic hiring",
            HiringSelectionMode.ChooseCandidates => "Choose candidates yourself", _ => "Recommend candidates" };
        var sourceLabel = settings.Publishers switch { HiringPublisherPreference.FirstPartyOnly => "First-party only",
            HiringPublisherPreference.BestFit => "Best fit regardless of publisher", _ => "Prefer first-party" };
        var authority = settings.Mode != HiringSelectionMode.Automatic ? "Each hire requires your confirmation."
            : settings.AutomaticLevel switch {
                var level when HiringRiskChoice.Ceiling(level) is { } ceiling =>
                    $"Install and grant access through {ceiling} risk. Recommend higher or unclassified access for owner review.",
                AutomaticHiringLevel.ApprovedPackages => "Use packages and grants already approved in this business.",
                AutomaticHiringLevel.BroadDelegation => "Use eligible packages and their requested grants for my own leadership recommendations and approved team roles, within platform restrictions.",
                _ => $"Limits: {settings.MaximumHireCost} {settings.Currency} per hire; {settings.MaximumTotalCost} {settings.Currency} total. Allowed capabilities: {string.Join(", ", settings.AllowedCapabilities ?? [])}. Allowed network access: {string.Join(", ", settings.AllowedNetworkAccess ?? [])}." };
        var messageId = Guid.NewGuid();
        db.CoreConversationMessages.Add(new ConversationMessage
        {
            Id = messageId, ConversationId = conversation.Id, Role = ConversationRole.Assistant,
            SenderOrganizationUserId = chief.Id, SourceProvider = "HiringPolicy", CreatedAt = policy.UpdatedAt,
            CorrelationId = policy.Id, CausationId = policy.SourceDecisionId,
            IdempotencyKey = $"hiring-policy-memory:{policy.InstallationId:N}:{policy.Revision}",
            Content = $"Your hiring preferences are saved: {modeLabel}; {sourceLabel}. {authority} Reason: {policy.Rationale}. These preferences apply to my own leadership recommendations and future approved team plans. I will check the current platform policy before every automatic hire."
        });
        db.MemoryCaptureOutbox.Add(new MemoryCaptureOutboxItem
        {
            Id = Guid.NewGuid(), ConversationMessageId = messageId, Status = MemoryCaptureStatus.Pending,
            CreatedAt = policy.UpdatedAt, NextAttemptAt = policy.UpdatedAt
        });
    }

    public async Task<HiringPolicyResponse> CaptureDecisionAsync(Guid organizationId, Guid installationId,
        CaptureHiringPolicyDecisionRequest request, CancellationToken token = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token) : null;
        await LockHiringOrganizationAsync(organizationId, token);
        var result = await CaptureDecisionCoreAsync(organizationId, installationId, request, token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return result;
    }

    private async Task<HiringPolicyResponse> CaptureDecisionCoreAsync(Guid organizationId, Guid installationId,
        CaptureHiringPolicyDecisionRequest request, CancellationToken token)
    {
        var current = await ReadPolicyAsync(organizationId, installationId, token);
        if (request.DecisionId == Guid.Empty && (!request.AnswerTurnId.HasValue || request.AnswerTurnId == Guid.Empty))
            throw new ArgumentException("A decision ID or authenticated answer turn is required.");
        var answers = db.ExecutiveDecisions.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            x.RequestingInstallationId == installationId && x.Status == ExecutiveDecisionStatus.Answered);
        var decision = request.DecisionId != Guid.Empty
            ? await answers.SingleOrDefaultAsync(x => x.Id == request.DecisionId, token)
            : await answers.SingleOrDefaultAsync(x => x.NextChatTurnId == request.AnswerTurnId, token);
        string? directMode = null;
        if (decision is null && request.DecisionId == Guid.Empty)
        {
            var original = await OriginalHiringTurnAsync(organizationId, installationId, request.AnswerTurnId!.Value, token);
            decision = await answers.SingleOrDefaultAsync(x => x.NextChatTurnId == original.Id, token);
            if (decision is null)
            {
                directMode = DirectHiringMode(original.UserMessage!.Content);
                if (directMode is null) throw new ArgumentException("Choose a hiring mode to change this preference.");
                var conversation = original.Conversation!;
                var message = original.UserMessage;
                if (!conversation.IsPrivate || conversation.Kind != ConversationKind.DirectHumanAgent ||
                    conversation.ArchivedAt.HasValue || conversation.MergedIntoConversationId.HasValue ||
                    conversation.AgentOrganizationUserId != original.TargetAgentOrganizationUserId ||
                    message.ChatTurnId != original.Id || message.Role != ConversationRole.User || message.SourceProvider is not ("in-app" or "InApp") ||
                    message.SenderOrganizationUserId is not { } sender || sender == original.TargetAgentOrganizationUserId ||
                    !await IsPrivateHiringAudienceAsync(conversation.Id, original.TargetAgentOrganizationUserId, sender, token))
                    throw new UnauthorizedAccessException("Hiring instructions require a private in-app owner conversation.");
                if (await db.ChiefHiringPolicies.AnyAsync(x => x.OrganizationId == organizationId &&
                    x.InstallationId == installationId && x.UpdatedAt >= original.CreatedAt, token))
                    throw new DbUpdateConcurrencyException("A more recent hiring preference is already in effect.");
                decision = new ExecutiveDecision {
                    Id = Guid.NewGuid(), OrganizationId = organizationId, RequestingInstallationId = installationId,
                    ConversationId = original.ConversationId, ConversationMessageId = message.Id, NextChatTurnId = original.Id,
                    Status = ExecutiveDecisionStatus.Answered, AnsweredByOrganizationUserId = message.SenderOrganizationUserId,
                    FreeTextAnswer = message.Content, Prompt = "Owner-directed hiring mode change",
                    IdempotencyKey = $"hiring-policy:{installationId:N}:mode:{current.Revision}:owner-turn:{original.Id:N}",
                    CreatedAt = original.CreatedAt, UpdatedAt = original.CreatedAt, AnsweredAt = original.CreatedAt };
            }
        }
        if (decision is null) throw new UnauthorizedAccessException("An answered owner decision is required.");
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == decision.AnsweredByOrganizationUserId && x.OrganizationId == organizationId && x.IsActive &&
            x.PermissionLevel == OrganizationPermissionLevel.Owner && x.EmployeeType == EmployeeType.Human, token);
        if (owner?.ApplicationUserId is null) throw new UnauthorizedAccessException("Only the owner can delegate hiring.");
        if (current.SourceDecisionId == decision.Id) return current;
        if (directMode is null && decision.IdempotencyKey.EndsWith($":owner-turn:{decision.NextChatTurnId:N}", StringComparison.Ordinal))
            throw new DbUpdateConcurrencyException("This hiring instruction was already processed. A newer policy is in effect.");
        if (current.Revision != request.ExpectedRevision) throw new InvalidOperationException("Hiring preferences changed.");
        static bool MatchesDecisionKey(string key, string prefix) => key == prefix || key.StartsWith(prefix + ":", StringComparison.Ordinal);
        if (MatchesDecisionKey(decision.IdempotencyKey, $"hiring-policy:{installationId:N}:mode:{current.Revision}"))
            current = current with { SetupStage = "mode" };
        var prefix = $"hiring-policy:{installationId:N}:{current.SetupStage}:{current.Revision}";
        if (!MatchesDecisionKey(decision.IdempotencyKey, prefix))
            throw new ArgumentException("This decision is not the current hiring setup question and revision.");
        if (directMode is not null) db.ExecutiveDecisions.Add(decision);
        var value = directMode ?? decision.SelectedOptionId;
        var ownerText = (decision.FreeTextAnswer ?? "").Trim().ToLowerInvariant();
        var explicitPublisher = ownerText.Contains("first-party only", StringComparison.Ordinal) ? HiringPublisherPreference.FirstPartyOnly
            : ownerText.Contains("prefer first-party", StringComparison.Ordinal) ? HiringPublisherPreference.PreferFirstParty
            : ownerText.Contains("regardless of publisher", StringComparison.Ordinal) ? HiringPublisherPreference.BestFit : (HiringPublisherPreference?)null;
        // Interpret explicit owner phrases. Ambiguous authority still requires another question.
        if (value is null && decision.FreeTextAnswer is { } text)
        {
            value = text.Trim().ToLowerInvariant() switch
            {
                "recommend candidates" => "recommend", "choose candidates yourself" => "choose",
                "automatic hiring" => "automatic", "approved packages" => "approved",
                "within limits" => "bounded", "broad delegation" => "broad",
                "first-party only" => "first", "prefer first-party" => "prefer", "best fit" => "best",
                "skip" or "skip for now" or "keep recommending" => "skip", _ => null
            };
            if (value is null && current.SetupStage == "mode")
                value = ownerText.Contains("recommend candidates", StringComparison.Ordinal) || ownerText == "recommend agents" || ownerText == "i want to review each hire" ? "recommend"
                    : ownerText.Contains("choose candidates yourself", StringComparison.Ordinal) || ownerText == "i'll choose the agents" ? "choose"
                    : ownerText.Contains("hire automatically", StringComparison.Ordinal) || ownerText.Contains("automatic hiring", StringComparison.Ordinal) || ownerText.Contains("automatically hire", StringComparison.Ordinal) ? "automatic" : null;
            if (value is null && current.SetupStage == "publishers" && explicitPublisher is { } source)
                value = source switch { HiringPublisherPreference.FirstPartyOnly => "first", HiringPublisherPreference.PreferFirstParty => "prefer", _ => "best" };
        }
        if (decision.SelectedOptionId is not null || current.SetupStage == "level" && value == "broad")
            ValidateOwnerPolicyOption(decision, current.SetupStage, value);
        var settings = explicitPublisher is { } publisher ? current.Settings with { Publishers = publisher } : current.Settings;
        var stage = current.SetupStage;
        if (value == "skip") { settings = settings with { Mode = HiringSelectionMode.RecommendCandidates }; stage = "complete"; }
        else if (stage == "mode")
        {
            settings = settings with { Mode = value switch {
                "recommend" => HiringSelectionMode.RecommendCandidates, "choose" => HiringSelectionMode.ChooseCandidates,
                "automatic" => HiringSelectionMode.Automatic, _ => throw new ArgumentException("Please clarify which hiring mode you want.") } };
            stage = value == "automatic" && !(directMode is not null && current.SetupComplete &&
                current.Settings.Mode == HiringSelectionMode.Automatic) ? "level" : "complete";
        }
        else if (stage == "level" && HiringRiskChoice.Options.SingleOrDefault(x => x.Id == value) is { } choice)
        {
            settings = settings with { AutomaticLevel = choice.Level };
            stage = "complete";
        }
        // Preserve decisions already shown by earlier Chief installations.
        else if (stage == "level")
        {
            settings = settings with { AutomaticLevel = value switch {
                "approved" => AutomaticHiringLevel.ApprovedPackages, "bounded" => AutomaticHiringLevel.WithinLimits,
                "broad" => AutomaticHiringLevel.BroadDelegation, _ => throw new ArgumentException("Please choose the degree of automatic hiring authority.") } };
            stage = value == "bounded" ? "costs" : "publishers";
        }
        else if (stage == "costs")
        {
            if (value == "free") settings = settings with { MaximumHireCost = 0, MaximumTotalCost = 0, Currency = "USD" };
            else
            {
                var match = System.Text.RegularExpressions.Regex.Match(decision.FreeTextAnswer ?? "",
                    @"^\s*(?<hire>\d+(?:\.\d{1,2})?)\s+(?<currency>[A-Za-z]{3})\s+per hire\s*(?:,|and|;)\s*(?<total>\d+(?:\.\d{1,2})?)\s+(?:(?<totalCurrency>[A-Za-z]{3})\s+)?total\s*$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success || match.Groups["totalCurrency"].Success && !string.Equals(match.Groups["currency"].Value, match.Groups["totalCurrency"].Value, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Please specify the maximum per-hire and total costs, for example: 10 USD per hire, 100 USD total.");
                settings = settings with { MaximumHireCost = decimal.Parse(match.Groups["hire"].Value, System.Globalization.CultureInfo.InvariantCulture),
                    MaximumTotalCost = decimal.Parse(match.Groups["total"].Value, System.Globalization.CultureInfo.InvariantCulture), Currency = match.Groups["currency"].Value.ToUpperInvariant() };
            }
            stage = "permissions";
        }
        else if (stage == "permissions")
        {
            if (value == "none") settings = settings with { AllowedCapabilities = [], AllowedNetworkAccess = [] };
            else if (value == "existing")
            {
                var installs = await db.AgentInstallations.AsNoTracking().Include(x => x.Grant)
                    .Where(x => x.BusinessId == organizationId.ToString("D") && x.IsEnabled).ToListAsync(token);
                settings = settings with { AllowedCapabilities = installs.SelectMany(x => ReadStrings(x.Grant?.RequiredCapabilitiesJson)).Distinct(StringComparer.Ordinal).ToArray(),
                    AllowedNetworkAccess = installs.SelectMany(x => ReadStrings(x.Grant?.NetworkAccessJson)).Distinct(StringComparer.Ordinal).ToArray() };
            }
            else throw new ArgumentException("Choose a permission boundary or set exact permissions in Chief settings.");
            stage = "publishers";
        }
        else if (stage == "publishers")
        {
            settings = settings with { Publishers = value switch {
                "first" => HiringPublisherPreference.FirstPartyOnly, "prefer" => HiringPublisherPreference.PreferFirstParty,
                "best" => HiringPublisherPreference.BestFit, _ => throw new ArgumentException("Please clarify your publisher preference.") } };
            stage = "complete";
        }
        else throw new ArgumentException("Use Chief settings to specify explicit hiring limits.");
        // Carry an explicit publisher answer forward across the relevant authority questions.
        if (directMode is not null || explicitPublisher.HasValue || current.SetupComplete || current.Rationale?.Contains("Publisher preference supplied", StringComparison.Ordinal) == true)
            if (stage == "publishers") stage = "complete";
        if (stage == "complete") return await UpdatePolicyAsync(organizationId, installationId,
            owner.ApplicationUserId.Value, settings, current.Revision, decision.FreeTextAnswer ?? decision.Prompt,
            decision.Id, token);
        var row = await db.ChiefHiringPolicies.SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.InstallationId == installationId, token)
            ?? new ChiefHiringPolicy { Id = Guid.NewGuid(), OrganizationId = organizationId, InstallationId = installationId, Revision = 0 };
        if (db.Entry(row).State == EntityState.Detached) db.ChiefHiringPolicies.Add(row);
        row.SetupComplete = false;
        if (directMode is not null || explicitPublisher.HasValue || current.SetupComplete)
            row.Rationale = "Publisher preference supplied by owner; preserve during setup.";
        row.Revision++; row.SettingsJson = JsonSerializer.Serialize(settings, JsonOptions); row.SetupStage = stage;
        row.SourceDecisionId = decision.Id; row.OwnerId = owner.Id; row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(token);
        return await ReadPolicyAsync(organizationId, installationId, token);
    }

    private async Task<ChatTurn> OriginalHiringTurnAsync(Guid organizationId, Guid installationId, Guid turnId, CancellationToken token)
    {
        var turns = db.ChatTurns.AsNoTracking().Include(x => x.UserMessage).Include(x => x.Conversation)
            .Where(x => x.OrganizationId == organizationId && x.MemoryErasedAt == null &&
                x.UserMessage != null && x.UserMessage.ConversationId == x.ConversationId &&
                x.Conversation!.OrganizationId == organizationId && db.CoreOrganizationUsers.Any(u =>
                    u.Id == x.TargetAgentOrganizationUserId && u.OrganizationId == organizationId && u.AgentInstallationId == installationId));
        var turn = await turns.SingleOrDefaultAsync(x => x.Id == turnId, token)
            ?? throw new UnauthorizedAccessException("The hiring answer turn is unavailable.");
        var visited = new HashSet<Guid> { turn.Id };
        while (turn.RetryOfTurnId is { } parent && visited.Count <= 64 && visited.Add(parent))
        {
            var previous = await turns.SingleOrDefaultAsync(x => x.Id == parent && x.ConversationId == turn.ConversationId &&
                x.TargetAgentOrganizationUserId == turn.TargetAgentOrganizationUserId, token);
            if (previous?.UserMessage is null || previous.UserMessage.Content != turn.UserMessage!.Content ||
                previous.UserMessage.SenderOrganizationUserId != turn.UserMessage.SenderOrganizationUserId ||
                previous.UserMessage.SourceProvider != turn.UserMessage.SourceProvider)
                throw new UnauthorizedAccessException("The retry does not match the original hiring answer.");
            turn = previous;
        }
        if (turn.RetryOfTurnId.HasValue) throw new InvalidOperationException("The hiring answer retry chain could not be resolved.");
        return turn;
    }

    private async Task<bool> IsPrivateHiringAudienceAsync(Guid conversationId, Guid chief, Guid sender, CancellationToken token)
    {
        var participants = await db.ConversationParticipants.AsNoTracking()
            .Where(x => x.ConversationId == conversationId && x.LeftAt == null)
            .Select(x => x.OrganizationUserId).ToListAsync(token);
        return participants.Count == 2 && participants.Contains(sender) && participants.Contains(chief);
    }

    // Only an entire, unqualified owner instruction can change a mode. Anything else goes through the owner choice card.
    private static string? DirectHiringMode(string instruction)
    {
        var text = instruction.Trim().TrimEnd('.', '!').ToLowerInvariant().Replace('’', '\'');
        foreach (var prefix in new[] { "please ", "you can just ", "you can ", "i want you to ", "i'd like you to ", "i want to switch to " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) { text = text[prefix.Length..]; break; }
        foreach (var suffix in new[] { " moving forward", " from now on", " going forward" })
            if (text.EndsWith(suffix, StringComparison.Ordinal)) { text = text[..^suffix.Length]; break; }
        foreach (var prefix in new[] { "switch to ", "change to ", "set hiring mode to ", "switch hiring mode to ",
            "change the hiring mode to ", "set the hiring mode to ", "set your hiring mode to ", "change your hiring mode to " })
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
            text = text[prefix.Length..];
            if (prefix.Contains("hiring mode") && text == "automatic") return "automatic";
            break;
        }
        return text switch
        {
            "automatic hiring" or "hire automatically" or "automatically hire your recommended candidates" or
                "hire your recommended candidates automatically" or "automatically hire eligible leaders" => "automatic",
            "recommend candidates" or "recommend candidates for my approval" or "ask me before each hire" or "ask me before hiring" or
                "i want to review each hire" or "stop automatic hiring" => "recommend",
            "let me choose candidates" or "i'll choose the candidates" or
                "i want to choose candidates myself" => "choose",
            _ => null
        };
    }

    private static void ValidateOwnerPolicyOption(ExecutiveDecision decision, string stage, string? value)
    {
        var risk = stage == "level" ? HiringRiskChoice.Options.SingleOrDefault(x => x.Id == value) : null;
        var expectedLabel = risk?.Label ?? ((stage, value) switch {
            ("mode", "recommend") => "Recommend candidates", ("mode", "choose") => "Choose candidates yourself",
            ("mode", "automatic") => "Automatic hiring", ("level", "approved") => "Approved packages",
            ("level", "bounded") => "Within limits", ("level", "broad") => "Broad delegation",
            ("publishers", "prefer") => "Prefer first-party", ("publishers", "first") => "First-party only",
            ("publishers", "best") => "Best fit", ("costs", "free") => "Free agents only",
            ("permissions", "none") => "No capabilities or network access",
            ("permissions", "existing") => "Permissions already approved here",
            (_, "skip") => "Keep recommending", _ => throw new ArgumentException("Unknown owner hiring decision option.") });
        using var document = JsonDocument.Parse(decision.OptionsJson);
        var options = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement
            : document.RootElement.GetProperty("options");
        var option = options.Deserialize<List<HiringOwnerOption>>(JsonOptions)?.SingleOrDefault(x => x.Id == value);
        if (option?.Label != expectedLabel ||
            risk is not null && (decision.Prompt != HiringRiskChoice.Prompt || option.Description != risk.Description) ||
            value == "broad" &&
            !(option.Description?.Contains("grant their requested permissions", StringComparison.OrdinalIgnoreCase) ?? false))
            throw new ArgumentException("The owner must receive the explicit hiring authority description before delegation is captured.");
    }

    private sealed record HiringOwnerOption(string Id, string Label, string? Description);

    private async Task<WorkforcePlan> RequireRecommendationAsync(Guid organizationId, Guid installationId, Guid recommendationId, CancellationToken token)
    {
        await RequireChiefAsync(organizationId, installationId, token);
        return await db.WorkforcePlans.SingleOrDefaultAsync(x => x.Id == recommendationId &&
            x.OrganizationId == organizationId && x.RequestingInstallationId == installationId &&
            x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount, token)
            ?? throw new ArgumentException("The recommendation is unavailable, withdrawn, or fulfilled.");
    }

    public Task<HiringCandidateSelectionResponse> SelectCandidateAsync(Guid organizationId, Guid installationId,
        Guid recommendationId, CancellationToken token = default)
        => ReviewCandidateAsync(organizationId, installationId, new(recommendationId), token);

    public async Task<HiringCandidateSelectionResponse> ReviewCandidateAsync(Guid organizationId, Guid installationId,
        SelectHiringCandidateRequest request, CancellationToken token = default)
    {
        var recommendationId = request.RecommendationId;
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token) : null;
        await LockHiringOrganizationAsync(organizationId, token);
        _ = await RequireRecommendationAsync(organizationId, installationId, recommendationId, token);
        HiringCandidateSelectionResponse result;
        var pending = await PendingHiringDependencyAsync(organizationId, installationId, recommendationId, token);
        if (pending is not null)
            result = new(recommendationId, HiringSelectionMode.Automatic, null, pending.Message ?? "Waiting for a dependency.", pending.Message);
        else try { result = await SelectCandidateCoreAsync(organizationId, installationId, recommendationId, token, request.Decision); }
        catch (CSweet.Application.Setup.AgentImportPreviewException error) when (error.IsDependencyFailure)
        {
            await RecordHiringFailureAsync(organizationId, installationId, recommendationId, error, token);
            result = new(recommendationId, HiringSelectionMode.Automatic, null, error.Message, error.Message);
        }
        if (request.Decision is { } submitted && result.Brief is { } latest && submitted.Evidence != latest.Evidence)
        {
            await QueueReviewAsync(db, organizationId, installationId, recommendationId, latest.Evidence, token);
            await db.SaveChangesAsync(token);
        }
        if (transaction is not null) await transaction.CommitAsync(token);
        return result;
    }

    private async Task<HiringCandidateSelectionResponse> SelectCandidateCoreAsync(Guid organizationId, Guid installationId,
        Guid recommendationId, CancellationToken token, HiringCandidateDecision? decision = null)
    {
        var plan = await RequireRecommendationAsync(organizationId, installationId, recommendationId, token);
        if (db.Database.IsRelational()) await db.Entry(plan).ReloadAsync(token);
        var policy = await ReadPolicyAsync(organizationId, installationId, token);
        var mode = plan.ManualSelectionRequestedAt.HasValue ? HiringSelectionMode.ChooseCandidates :
            policy.SetupComplete ? policy.Settings.Mode : HiringSelectionMode.RecommendCandidates;
        if (mode == HiringSelectionMode.ChooseCandidates)
        {
            plan.SelectedCatalogAgentJson = null;
            plan.SelectionRationale = ChooseCandidateRationale;
            await db.SaveChangesAsync(token);
            return new(plan.Id, mode, null, plan.SelectionRationale);
        }
        var context = await GetCandidateSearchContextAsync(organizationId, plan.Id, token);
        var approvedRole = plan.SourceResourceChangeRequestId.HasValue
            ? await db.ResourceChangeRoles.AsNoTracking().SingleOrDefaultAsync(x => x.ResourceChangeRequestId == plan.SourceResourceChangeRequestId && x.RoleKey == plan.RoleKey && x.IsDesired, token) : null;
        if (approvedRole?.HumanRequired == true)
        {
            plan.SelectedCatalogAgentJson = null;
            plan.SelectionRationale = "This approved role requires a human.";
            await db.SaveChangesAsync(token);
            return new(plan.Id, mode, null, plan.SelectionRationale, "Choose human coverage for this role.");
        }
        var candidates = await (agentCatalog ?? throw new InvalidOperationException("Agent catalog unavailable."))
            .GetHiringCandidatesAsync(organizationId, new AvailableAgentSearchQuery(
                Role: context?.RoleCategoryKey is null ? plan.Title : null, Limit: 100,
                RoleCategoryKey: context?.RoleCategoryKey, PreferredSpecializationKeys: context?.PreferredSpecializationKeys), token);
        var eligible = candidates.Agents.Where(x => x.Availability is AgentAvailabilityState.AvailableToInstall or AgentAvailabilityState.InstalledEnabled);
        eligible = eligible.Where(agentCatalog!.IsAutomaticSelectionAllowed);
        // Only the platform's embedded catalog establishes first-party provenance.
        if (policy.Settings.Publishers == HiringPublisherPreference.FirstPartyOnly)
            eligible = eligible.Where(IsFirstParty);
        var pool = eligible.ToArray();
        var bound = mode == HiringSelectionMode.Automatic ? await BoundPolicyAsync(plan, token) : null;
        var reservedWorkflow = bound?.Mode == HiringSelectionMode.Automatic
            ? (await ReadDelegatedSlotAsync(plan, token))?.Id ?? Guid.Empty : Guid.Empty;
        var requiredCapabilities = ReadStrings(approvedRole?.RequiredCapabilitiesJson);
        var verified = new List<AvailableAgent>();
        var review = new List<AvailableAgent>();
        var ceiling = RiskCeiling(bound, policy.Settings);
        string? assessmentFailure = null;
        foreach (var candidate in pool)
        {
            try
            {
                // For a competitive automatic hire, evaluate the same package and spend constraints used at submission.
                if (bound?.Mode == HiringSelectionMode.Automatic && (pool.Length > 1 || ceiling.HasValue))
                {
                    var profile = CreateCatalogCandidate(organizationId, candidate);
                    var snapshot = await BuildWorkflowSnapshotAsync(profile, plan.Title, null, [], token, objective: plan.Objective);
                    if (!SatisfiesHiringCapabilities(requiredCapabilities, profile, snapshot)) continue;
                    var assessment = await RequireCandidateWithinDelegationAsync(organizationId, reservedWorkflow, candidate, snapshot,
                        [bound, policy.Settings], token);
                    verified.Add(candidate with { AccessAssessment = assessment ?? candidate.AccessAssessment });
                    continue;
                }
                else if (!await AssessHiringCapabilitiesAsync(plan, candidate, requiredCapabilities, token)) continue;
                verified.Add(candidate);
            }
            catch (RiskReviewRequired error)
            {
                review.Add(candidate with { AccessAssessment = error.Assessment });
            }
            catch (UnauthorizedAccessException error)
            {
                assessmentFailure ??= error.Message;
            }
            catch (CSweet.Application.Setup.AgentImportPreviewException error) when (error.IsDependencyFailure) { throw; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or
                CSweet.Application.Setup.AgentImportPreviewException or HttpRequestException)
            {
                assessmentFailure ??= $"Could not verify {candidate.Name}'s package requirements: {error.Message} Retry candidate assessment when the package is available.";
            }
        }
        // Keep a real recommendation when all otherwise eligible candidates need consent.
        if (verified.Count == 0 && review.Count > 0)
            return await AssessCandidatesAsync(plan, approvedRole, policy.Settings, HiringSelectionMode.RecommendCandidates,
                review, null, decision, token, ceiling);
        return await AssessCandidatesAsync(plan, approvedRole, policy.Settings, mode, verified, assessmentFailure,
            decision, token);
    }

    private static bool IsFirstParty(AvailableAgent agent) => agent.Source == AgentCatalogSource.FirstPartyCatalog ||
        agent.AlternateSources.Contains(AgentCatalogSource.FirstPartyCatalog);

    public async Task ApplyToPlanAsync(Guid organizationId, Guid installationId, Guid requestId,
        Guid applicationUserId, CancellationToken token = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token) : null;
        await LockHiringOrganizationAsync(organizationId, token);
        await ApplyToPlanCoreAsync(organizationId, installationId, requestId, applicationUserId, token);
        if (transaction is not null) await transaction.CommitAsync(token);
    }

    private async Task ApplyToPlanCoreAsync(Guid organizationId, Guid installationId, Guid requestId,
        Guid applicationUserId, CancellationToken token)
    {
        _ = await RequireOwnerAsync(organizationId, applicationUserId, token);
        var policy = await ReadPolicyAsync(organizationId, installationId, token);
        if (!policy.SetupComplete) throw new InvalidOperationException("Finish hiring preferences first.");
        if (!await db.ResourceChangeRequests.AnyAsync(x => x.Id == requestId && x.OrganizationId == organizationId &&
                x.Status == ResourceChangeRequestStatus.Approved, token)) throw new ArgumentException("Approved plan unavailable.");
        var binding = await db.HiringPlanDelegations.SingleOrDefaultAsync(x =>
            x.ResourceChangeRequestId == requestId && x.InstallationId == installationId, token);
        binding ??= new HiringPlanDelegation { Id = Guid.NewGuid(), OrganizationId = organizationId,
            InstallationId = installationId, ResourceChangeRequestId = requestId };
        if (db.Entry(binding).State == EntityState.Detached) db.HiringPlanDelegations.Add(binding);
        binding.SettingsJson = JsonSerializer.Serialize(policy.Settings, JsonOptions); binding.CreatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(token);
        await audit.WriteAsync("hiring.policy.applied-to-plan", nameof(HiringPlanDelegation), binding.Id,
            $"Owner applied hiring policy revision {policy.Revision} to approved plan {requestId:D}.", cancellationToken: token);
        var recommendations = await db.WorkforcePlans.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            x.RequestingInstallationId == installationId && x.SourceResourceChangeRequestId == requestId &&
            x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount).Select(x => x.Id).Take(100).ToListAsync(token);
        foreach (var recommendation in recommendations)
        {
            if (policy.Settings.Mode == HiringSelectionMode.Automatic)
                _ = await SubmitDelegatedAsync(organizationId, installationId, recommendation, token);
            else if ((await SelectCandidateAsync(organizationId, installationId, recommendation, token)).Brief is { } brief)
                await QueueReviewAsync(db, organizationId, installationId, recommendation, brief.Evidence, token);
        }
        await db.SaveChangesAsync(token);
    }

    private async Task<HiringPolicySettings> BoundPolicyAsync(WorkforcePlan plan, CancellationToken token, bool persist = true)
    {
        if (plan.ManualSelectionRequestedAt.HasValue) return new(Mode: HiringSelectionMode.ChooseCandidates);
        if (plan.SourceResourceChangeRequestId is not Guid requestId)
        {
            // The Chief's own company leadership suggestions use the owner's live policy.
            // Team/workstream staffing still requires its manager-approved resource change.
            if (plan.TeamId.HasValue || plan.WorkstreamId.HasValue) return new();
            var current = await ReadPolicyAsync(plan.OrganizationId, plan.RequestingInstallationId, token);
            return current.SetupComplete ? current.Settings : new();
        }
        var approval = await ResolveHiringApprovalAsync(plan, token);
        if (approval is null) return new();
        if (await HasStaffingMatchAsync(plan, token)) return new(Mode: HiringSelectionMode.ChooseCandidates);
        var currentBinding = await PolicyAtApprovalAsync(plan, approval, persist, token);
        if (approval.Id == requestId) return currentBinding;

        // Carrying a seat forward cannot expand the authority granted at either
        // approval. Differing policies require a new owner review.
        var original = await db.ResourceChangeRequests.AsNoTracking().SingleAsync(x =>
            x.OrganizationId == plan.OrganizationId && x.Id == requestId, token);
        var originalBinding = await PolicyAtApprovalAsync(plan, original, false, token);
        return JsonSerializer.Serialize(originalBinding, JsonOptions) == JsonSerializer.Serialize(currentBinding, JsonOptions)
            ? currentBinding : new();
    }

    private async Task<HiringPolicySettings> PolicyAtApprovalAsync(WorkforcePlan plan,
        ResourceChangeRequestRecord approved, bool persist, CancellationToken token)
    {
        var requestId = approved.Id;
        var existing = await db.HiringPlanDelegations.SingleOrDefaultAsync(x =>
            x.OrganizationId == plan.OrganizationId && x.ResourceChangeRequestId == requestId &&
            x.InstallationId == plan.RequestingInstallationId, token);
        if (existing is not null) return Policy(existing.SettingsJson);
        var revision = approved.DecidedAt is { } at ? await db.ChiefHiringPolicyRevisions.AsNoTracking()
            .Where(x => x.OrganizationId == plan.OrganizationId && x.InstallationId == plan.RequestingInstallationId && x.EffectiveAt <= at)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(token) : null;
        var settings = revision is null ? new HiringPolicySettings() : Policy(revision.SettingsJson);
        if (persist)
        {
            db.HiringPlanDelegations.Add(new HiringPlanDelegation { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId,
                InstallationId = plan.RequestingInstallationId, ResourceChangeRequestId = requestId,
                SettingsJson = JsonSerializer.Serialize(settings, JsonOptions), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
        }
        return settings;
    }

    public async Task<DelegatedHireResponse> SubmitDelegatedAsync(Guid organizationId, Guid installationId,
        Guid recommendationId, CancellationToken token = default)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token) : null;
        await LockHiringOrganizationAsync(organizationId, token);
        await RequireChiefAsync(organizationId, installationId, token);
        var completedPlan = await db.WorkforcePlans.AsNoTracking().SingleOrDefaultAsync(x => x.Id == recommendationId &&
            x.OrganizationId == organizationId && x.RequestingInstallationId == installationId &&
            x.Status == ProposalStatus.Approved && x.FulfilledHeadcount >= x.Headcount, token);
        if (completedPlan is not null)
        {
            if (transaction is not null) await transaction.CommitAsync(token);
            return new(recommendationId, null, "Succeeded", "The approved role is already filled.");
        }
        var recommendation = await RequireRecommendationAsync(organizationId, installationId, recommendationId, token);
        if (db.Database.IsRelational()) await db.Entry(recommendation).ReloadAsync(token);
        if (recommendation.ManualSelectionRequestedAt.HasValue)
        {
            if (transaction is not null) await transaction.CommitAsync(token);
            return new(recommendationId, null, "NeedsReview", "The owner is choosing this role manually.");
        }
        if (await PendingHiringDependencyAsync(organizationId, installationId, recommendationId, token) is { } waiting)
        {
            if (transaction is not null) await transaction.CommitAsync(token);
            return waiting;
        }
        var auditCard = await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.ActionAsync(db, organizationId, installationId,
            $"hire:{recommendationId:N}", $"Hire {recommendation.Title}", token);
        DelegatedHireResponse result;
        try
        {
            do
            {
                result = await SubmitDelegatedCoreAsync(organizationId, installationId, recommendationId, auditCard?.Id, token);
            } while (result.Status == "Succeeded" && await db.WorkforcePlans.AnyAsync(x => x.Id == recommendationId &&
                x.OrganizationId == organizationId && x.Status == ProposalStatus.Pending && x.FulfilledHeadcount < x.Headcount, token));
            if (auditCard is not null)
                await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.FinishActionAsync(db, auditCard,
                    result.Status == "Succeeded" ? WorkTaskStatus.Completed : result.Status is "NeedsReview" or "Failed" or "NeedsSetup"
                        ? WorkTaskStatus.Blocked : WorkTaskStatus.Running, result.Message ?? $"Automatic hiring: {result.Status}.", token);
            // The plan already retains a risk recommendation. A technical NeedsReview wait
            // would prevent later package or owner-policy changes from being evaluated.
            var dependencyStatus = result.Status == "NeedsReview" && RequiresRiskReview(recommendation)
                ? "AwaitingOwner" : result.Status;
            await SettleHiringDependencyAsync(organizationId, installationId, recommendationId, dependencyStatus, result.Message, token);
            await db.SaveChangesAsync(token);
        }
        catch (Exception error) when (error is CSweet.Application.Setup.AgentImportPreviewException or HttpRequestException or
            InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            // Expected provider/configuration failures are durable outcomes. Throwing would
            // roll back the very status and wake time needed to recover this recommendation.
            result = await RecordHiringFailureAsync(organizationId, installationId, recommendationId, error, token);
        }
        if (transaction is not null) await transaction.CommitAsync(token);
        return result;
    }

    private async Task<DelegatedHireResponse> SubmitDelegatedCoreAsync(Guid organizationId, Guid installationId,
        Guid recommendationId, Guid? auditCardId, CancellationToken token = default)
    {
        var plan = await RequireRecommendationAsync(organizationId, installationId, recommendationId, token);
        var current = await ReadPolicyAsync(organizationId, installationId, token);
        var bound = await BoundPolicyAsync(plan, token);
        if (!current.SetupComplete || current.Settings.Mode != HiringSelectionMode.Automatic || bound.Mode != HiringSelectionMode.Automatic)
            return new(plan.Id, null, "NeedsReview", "This plan has no automatic hiring delegation.");
        var selection = await SelectCandidateCoreAsync(organizationId, installationId, recommendationId, token);
        if (selection.Candidate is not { } candidate)
        {
            if (selection.Brief is { } brief)
                await QueueReviewAsync(db, organizationId, installationId, plan.Id, brief.Evidence, token);
            return new(plan.Id, null, selection.Brief is null ? "NeedsReview" : "AwaitingSelection", selection.Rationale);
        }
        if (selection.Mode != HiringSelectionMode.Automatic)
            return new(plan.Id, null, "NeedsReview", selection.Rationale);
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(x => x.Id == current.OwnerId &&
            x.OrganizationId == organizationId && x.IsActive && x.PermissionLevel == OrganizationPermissionLevel.Owner && x.ApplicationUserId.HasValue, token);
        var previous = await ReadDelegatedSlotAsync(plan, token);
        if (previous is not null && !await MatchesDelegatedCandidateAsync(previous, candidate.AgentReference, token))
            return new(plan.Id, previous.Id, "NeedsReview", "The existing hire preview names a different candidate. Review the current selection before resuming this slot.");
        var replacement = previous is null ? null : await ReadReadyHireReplacementAsync(previous, token);
        var key = replacement is not null
            ? $"{DelegatedSlotKey(plan)}:package:{replacement.PackageVersionId:N}"
            : previous?.IdempotencyKey ?? DelegatedSlotKey(plan);
        var preview = await PreviewMarketplaceHireAsync(organizationId, owner.ApplicationUserId!.Value,
            new PreviewMarketplaceHireRequest(candidate.AgentReference, plan.Title, candidate.Name, current.OwnerId, key)
                { RecommendationId = plan.Id, TeamId = plan.TeamId }, token);
        var workflow = await db.StaffingActionProposals.SingleAsync(x => x.Id == preview.WorkflowId, token);
        if (!await MatchesDelegatedCandidateAsync(workflow, candidate.AgentReference, token))
            return new(plan.Id, workflow.Id, "NeedsReview", "The existing hire preview names a different candidate. Review the current selection before resuming this slot.");
        var reviewedSnapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)!;
        if (replacement is not null)
        {
            if (reviewedSnapshot.EmbeddedAgent is not { } embedded || embedded.DefinitionId != replacement.Id ||
                embedded.ImportId != replacement.PackageVersionId)
                throw new InvalidOperationException("The installed package changed during hiring review. Retry when the update is ready.");
            await SupersedeDelegatedHireAsync(previous!, token);
        }
        workflow.PayloadJson = JsonSerializer.Serialize(reviewedSnapshot with { AuditWorkItemId = auditCardId }, JsonOptions);
        workflow.DelegatedInstallationId = installationId;
        await db.SaveChangesAsync(token);
        var starting = false;
        try
        {
            await ValidateDelegationAsync(workflow, token, configure: true);
            _executingDelegation = true;
            starting = true;
            var operation = await StartAsync(organizationId, workflow.Id, owner.ApplicationUserId.Value,
                new ConfirmHiringWorkflowRequest($"delegated-confirm:{workflow.Id:N}"), token);
            return new(plan.Id, workflow.Id, operation?.Status ?? "NeedsReview", operation?.Error);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            plan.SelectionRationale = selection.Rationale + " Owner review needed: " + error.Message;
            if (starting)
                await RecordFailedDelegatedBuildAsync(workflow, owner.Id, error.Message, token);
            workflow.DelegatedInstallationId = null;
            await db.SaveChangesAsync(token);
            return new(plan.Id, workflow.Id, "NeedsReview", error.Message);
        }
        finally { _executingDelegation = false; }
    }

    private async Task ValidateDelegationAsync(StaffingActionProposal workflow, CancellationToken token, bool configure = false)
    {
        if (workflow.DelegatedInstallationId is not Guid installationId) return;
        var plan = await RequireRecommendationAsync(workflow.OrganizationId, installationId, workflow.WorkforcePlanId, token);
        if (db.Database.IsRelational()) await db.Entry(plan).ReloadAsync(token);
        var current = await ReadPolicyAsync(workflow.OrganizationId, installationId, token);
        var bound = await BoundPolicyAsync(plan, token);
        if (!current.SetupComplete || current.Settings.Mode != HiringSelectionMode.Automatic || bound.Mode != HiringSelectionMode.Automatic)
            throw new UnauthorizedAccessException("Automatic hiring authority has been revoked or was not granted for this plan.");
        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(workflow.PayloadJson, JsonOptions)!;
        if (plan.SourceResourceChangeRequestId is null &&
            (snapshot.ReportsToOrganizationUserId != current.OwnerId || snapshot.TeamId != plan.TeamId ||
             snapshot.WorkstreamId != plan.WorkstreamId || snapshot.RoleTitle != plan.Title || snapshot.Objective != plan.Objective))
            throw new InvalidOperationException("The leadership recommendation or reporting manager changed; create a new review.");
        var candidate = await db.WorkforceCandidates.AsNoTracking().SingleAsync(x => x.Id == ParseCandidateReference(workflow.CandidateId), token);
        var catalogReference = ReadMetadata(candidate.ExplanationJson).CatalogReference;
        var agent = await agentCatalog!.ResolveAsync(workflow.OrganizationId, catalogReference ?? candidate.ExternalCandidateId, token)
            ?? throw new InvalidOperationException("The selected package is unavailable.");
        if (!agentCatalog.IsAutomaticSelectionAllowed(agent))
            throw new UnauthorizedAccessException("This agent requires explicit owner selection and cannot be hired automatically.");
        // Resolve returns the installed record, while discovery attaches platform catalog
        // provenance only for the same package repository and manifest identity.
        if (agent.Source == AgentCatalogSource.Installed)
        {
            var listings = await agentCatalog.GetHiringCandidatesAsync(workflow.OrganizationId,
                new AvailableAgentSearchQuery(Limit: 100, RoleCategoryKey: (await GetCandidateSearchContextAsync(workflow.OrganizationId, plan.Id, token))?.RoleCategoryKey), token);
            agent = listings.Agents.FirstOrDefault(x => x.AgentReference == agent.AgentReference) ?? agent;
        }
        if (agent.Source != AgentCatalogSource.Installed &&
            (agent.Price != snapshot.Price || !string.Equals(agent.Currency, snapshot.Currency, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected package cost changed; owner review is required.");
        await RequireCandidateWithinDelegationAsync(workflow.OrganizationId, workflow.Id, agent, snapshot,
            [bound, current.Settings], token);
        var embedded = snapshot.EmbeddedAgent;
        if (configure && embedded is not null)
        {
            snapshot = await ConfigureDelegatedHireAsync(snapshot, installationId,
                CanReuseModel(bound) && CanReuseModel(current.Settings), token);
            workflow.PayloadJson = JsonSerializer.Serialize(snapshot, JsonOptions);
            await db.SaveChangesAsync(token);
            embedded = snapshot.EmbeddedAgent;
        }
        if (embedded is not null) await ValidateDelegatedConfigurationAsync(embedded, token);
    }

    private static bool CanReuseModel(HiringPolicySettings policy) =>
        policy.AutomaticLevel == AutomaticHiringLevel.BroadDelegation || HiringRiskChoice.Ceiling(policy.AutomaticLevel).HasValue;

    private static AgentAccessRisk? RiskCeiling(params HiringPolicySettings?[] policies) =>
        policies.Select(p => p is null ? null : HiringRiskChoice.Ceiling(p.AutomaticLevel)).Min();

    private static string RiskReviewMessage(AgentAccessAssessment assessment, AgentAccessRisk ceiling) =>
        assessment.Risk == AgentAccessRisk.Unclassified
            ? $"Owner review required. C-Sweet has not classified this access ({assessment.Reason})."
            : $"Owner review required. {assessment.Risk} risk exceeds the {ceiling} automatic hiring limit ({assessment.Reason}).";

    private sealed class RiskReviewRequired(AgentAccessAssessment assessment, AgentAccessRisk ceiling)
        : UnauthorizedAccessException(RiskReviewMessage(assessment, ceiling))
    {
        public AgentAccessAssessment Assessment => assessment;
    }

    private async Task<AgentAccessAssessment?> RequireCandidateWithinDelegationAsync(Guid organizationId, Guid existingWorkflowId,
        AvailableAgent agent, WorkflowSnapshot snapshot, IReadOnlyList<HiringPolicySettings> policies, CancellationToken token)
    {
        var embedded = snapshot.EmbeddedAgent;
        AgentInstallation? approvedInstallation = null;
        if (embedded is null && agent.Source == AgentCatalogSource.Installed && agent.InstallationId is Guid installedId)
        {
            approvedInstallation = await db.AgentInstallations.AsNoTracking().Include(x => x.Grant)
                .SingleOrDefaultAsync(x => x.Id == installedId && x.BusinessId == organizationId.ToString("D") &&
                    x.IsEnabled && x.RevisionStatus == PluginRevisionStatus.Active, token);
            if (approvedInstallation?.Grant is null || approvedInstallation.SetupState != PluginSetupState.Ready ||
                !SameGrantSet(snapshot.ApprovedGrants, ReadStrings(approvedInstallation.Grant.RequiredCapabilitiesJson)))
                throw new InvalidOperationException("The installed package needs setup or its approved permissions changed.");
        }
        if (embedded is null && approvedInstallation is null) throw new InvalidOperationException("Missing approved package snapshot.");
        var requestedCapabilities = embedded?.RequestedCapabilities ?? ReadStrings(approvedInstallation?.Grant?.RequiredCapabilitiesJson);
        var networkAccess = embedded?.NetworkAccess ?? ReadStrings(approvedInstallation?.Grant?.NetworkAccessJson);
        foreach (var policy in policies)
        {
            if (policy.Publishers == HiringPublisherPreference.FirstPartyOnly && !IsFirstParty(agent))
                throw new UnauthorizedAccessException("This policy permits first-party packages only.");
            if (policy.AutomaticLevel == AutomaticHiringLevel.ApprovedPackages && !(embedded?.DefinitionId.HasValue == true || approvedInstallation is not null))
                throw new UnauthorizedAccessException("This package has not previously been approved in this business.");
            if (policy.AutomaticLevel == AutomaticHiringLevel.WithinLimits)
            {
                if (policy.MaximumHireCost is null || policy.MaximumTotalCost is null || policy.AllowedCapabilities is null || policy.AllowedNetworkAccess is null ||
                    snapshot.Price is null || snapshot.Price > policy.MaximumHireCost ||
                    !string.Equals(snapshot.Currency, policy.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("The candidate cost is unknown or outside the delegated limits.");
                if (requestedCapabilities.Except(policy.AllowedCapabilities ?? [], StringComparer.Ordinal).Any() ||
                    networkAccess.Except(policy.AllowedNetworkAccess ?? [], StringComparer.Ordinal).Any())
                    throw new UnauthorizedAccessException("The package requests permissions outside the delegated limits.");
                var spent = await db.StaffingActionProposals.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
                    x.Id != existingWorkflowId && (x.Status == ProposalStatus.Approved || x.Status == ProposalStatus.Pending && x.DelegatedInstallationId != null))
                    .Select(x => x.PayloadJson).ToListAsync(token);
                var total = spent.Select(x => JsonSerializer.Deserialize<WorkflowSnapshot>(x, JsonOptions)!)
                    .Where(x => string.Equals(x.Currency, policy.Currency, StringComparison.OrdinalIgnoreCase)).Sum(x => x.Price ?? 0);
                if (total + snapshot.Price > policy.MaximumTotalCost) throw new UnauthorizedAccessException("The total delegated hiring cost limit is exhausted.");
            }
            if (snapshot.Price is null) throw new UnauthorizedAccessException("Candidate cost is unknown; owner review is required.");
        }

        if (RiskCeiling(policies.ToArray()) is not { } ceiling) return null;
        // Re-read verified package metadata even at deferred commit. The catalog rating is display-only.
        var packageId = embedded?.ImportId ?? approvedInstallation!.PackageVersionId;
        var json = await db.AgentPackageVersions.AsNoTracking().Where(x => x.Id == packageId)
            .Select(x => x.ManifestJson).SingleOrDefaultAsync(token);
        var assessment = string.IsNullOrWhiteSpace(json)
            ? new AgentAccessAssessment(AgentAccessRisk.Unclassified, "Package manifest unavailable")
            : AgentAccessPolicy.Assess(AgentConfigurationRules.DeserializeManifest(json), requestedCapabilities,
                embedded?.Subscriptions ?? ReadStrings(approvedInstallation?.Grant?.EventSubscriptionsJson), networkAccess);
        if (assessment.Risk == AgentAccessRisk.Unclassified || assessment.Risk > ceiling)
            throw new RiskReviewRequired(assessment, ceiling);
        return assessment;
    }

}
