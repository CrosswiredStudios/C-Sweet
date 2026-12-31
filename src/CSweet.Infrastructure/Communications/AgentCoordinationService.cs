using CSweet.Infrastructure.WorkManagement;
using CSweet.Infrastructure.Analytics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using CSweet.Agent.SDK;
using CSweet.Application.Communications;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using AgentWorkContext = CSweet.WorkManagement.Contracts.AgentWorkContext;
using Microsoft.EntityFrameworkCore;
using DomainSession = CSweet.Domain.Communications.AgentCoordinationSession;
using DomainStatus = CSweet.Domain.Communications.AgentCoordinationStatus;
using DomainTurn = CSweet.Domain.Communications.AgentCoordinationTurn;

namespace CSweet.Infrastructure.Communications;

public sealed partial class AgentCoordinationService(
    CSweetDbContext db,
    ICommunicationHubService hub,
    AgentWorkInbox inbox,
    CSweet.Application.Setup.IAuditEventWriter? audit = null) : IAgentCoordinationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan TurnDeadline = TimeSpan.FromHours(1);

    public async Task<AgentCoordinationSession> StartAsync(
        Guid organizationId,
        Guid initiatorOrganizationUserId,
        Guid initiatorInstallationId,
        StartAgentCoordinationRequest request,
        CancellationToken cancellationToken = default,
        Guid? initiatorRuntimeId = null)
    {
        ValidateStart(request);
        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"coordination-start:" + organizationId + ":" + request.IdempotencyKey.Trim()},0))", cancellationToken);
        var canonicalSource = await db.CoreConversations.Where(x => x.OrganizationId == organizationId &&
            x.Id == request.SourceConversationId).Select(x => x.MergedIntoConversationId).SingleOrDefaultAsync(cancellationToken);
        if (canonicalSource.HasValue) request = request with { SourceConversationId = canonicalSource.Value };
        var existing = await QuerySession().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.IdempotencyKey == request.IdempotencyKey.Trim(),
            cancellationToken);
        if (existing is not null && (existing.InitiatorOrganizationUserId != initiatorOrganizationUserId ||
            existing.InitiatorInstallationId != initiatorInstallationId || existing.TargetOrganizationUserId != request.TargetOrganizationUserId ||
            existing.SourceMessageId != request.SourceMessageId || existing.SourceConversationId != request.SourceConversationId ||
            existing.SourceChatTurnId != request.SourceChatTurnId))
            throw new UnauthorizedAccessException("This collaboration belongs to another source or participant.");
        if (existing is not null)
        {
            await ReadInquiryAsync(existing, cancellationToken);
            return await MapAsync(existing, cancellationToken);
        }

        var source = await db.ChatTurns.SingleOrDefaultAsync(x =>
            x.Id == request.SourceChatTurnId && x.OrganizationId == organizationId &&
            x.ConversationId == request.SourceConversationId &&
            x.UserMessageId == request.SourceMessageId,
            cancellationToken) ?? throw new InvalidOperationException(
            "The source chat turn does not belong to this organization and conversation.");
        var sourceMessage = await db.CoreConversationMessages.SingleOrDefaultAsync(x =>
            x.Id == request.SourceMessageId &&
            x.ConversationId == request.SourceConversationId,
            cancellationToken) ?? throw new InvalidOperationException(
            "The source coordination message is unavailable.");
        var isInboundSource = source.TargetAgentOrganizationUserId == initiatorOrganizationUserId;
        var isOutboundTargetedSource =
            source.TargetAgentOrganizationUserId == request.TargetOrganizationUserId &&
            sourceMessage.SenderOrganizationUserId == initiatorOrganizationUserId;
        if (request.SourceIntakeId is { } intakeId)
        {
            var intake = await db.ProjectIntakes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == intakeId && x.OrganizationId == organizationId && x.Status == "AwaitingManagerAssistance", cancellationToken)
                ?? throw new InvalidOperationException("The project intake is no longer awaiting manager assistance.");
            if (intake.SourceMessageId != request.SourceMessageId || intake.SourceChatTurnId != request.SourceChatTurnId ||
                !((intake.DeveloperId == initiatorOrganizationUserId && intake.ChiefId == request.TargetOrganizationUserId) ||
                  (intake.ChiefId == initiatorOrganizationUserId && intake.ManagerId == request.TargetOrganizationUserId)))
                throw new UnauthorizedAccessException("This project intake does not authorize this handoff.");
            isInboundSource = true;
        }
        if (!isInboundSource && !isOutboundTargetedSource)
            throw new InvalidOperationException(
                "The source chat turn does not belong to the initiating agent or target the requested collaborator.");

        var inquiry = await DecisionInquiryEvidence.ReadAsync(db, organizationId, sourceMessage, initiatorOrganizationUserId, cancellationToken);
        if (inquiry is not null && (!isInboundSource || !inquiry.Contacts.Any(c => c.EmployeeId == request.TargetOrganizationUserId)))
            throw new UnauthorizedAccessException("This employee is outside the decision's clarification contacts.");
        if (inquiry is not null)
        {
            var target = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(p => p.OrganizationId == organizationId &&
                p.Id == request.TargetOrganizationUserId && p.IsActive, cancellationToken);
            var sharedDocuments = new List<IncidentDocumentReference>();
            foreach (var document in inquiry.Documents)
                if (await DecisionInquiryEvidence.CanReadDocumentAsync(db, organizationId, document.ArtifactId, [target], cancellationToken))
                    sharedDocuments.Add(document);
            var sharedIncident = await ShareableIncidentAsync(inquiry.IncidentId, target, cancellationToken);
            request = request with { WorkContext = null, SourceIntakeId = null,
                Artifact = new("csweet.decision-inquiry.v1", "1.0", inquiry.DecisionId.ToString("N"), 1, true,
                    JsonSerializer.SerializeToElement(new { inquiry.DecisionId, incidentId = sharedIncident, sharedDocuments }, JsonOptions)) };
        }
        var targetInstallationId = await ResolveParticipantsAsync(
            organizationId, initiatorOrganizationUserId, initiatorInstallationId,
            request.TargetOrganizationUserId, cancellationToken);
        var chatAction = await hub.CreateAsync(
            organizationId,
            initiatorOrganizationUserId,
            new CreateCommunicationChatRequest(
                null,
                $"Agent collaboration: {request.Subject.Trim()}",
                true,
                true,
                [request.TargetOrganizationUserId],
                AudienceWorkstreamIds: inquiry is null && request.WorkContext?.WorkstreamId is { } contextWorkstreamId ? [contextWorkstreamId] : null)
            {
                WorkstreamId = request.WorkContext?.WorkstreamId,
                TeamId = request.WorkContext?.TeamId
            },
            cancellationToken);
        var chat = chatAction.Chat ?? throw new InvalidOperationException(chatAction.Message);

        var now = DateTimeOffset.UtcNow;
        var session = new DomainSession
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            WorkstreamId = request.WorkContext?.WorkstreamId,
            TeamId = request.WorkContext?.TeamId,
            ConversationId = chat.Id,
            SourceKind = inquiry is not null ? DecisionInquiryContext.SourceKind : request.SourceIntakeId.HasValue ? "ProjectIntake" : "Chat",
            SourceIntakeId = request.SourceIntakeId,
            SourceConversationId = request.SourceConversationId,
            SourceChatTurnId = request.SourceChatTurnId,
            SourceMessageId = request.SourceMessageId,
            InitiatorOrganizationUserId = initiatorOrganizationUserId,
            InitiatorInstallationId = initiatorInstallationId,
            TargetOrganizationUserId = request.TargetOrganizationUserId,
            TargetInstallationId = targetInstallationId,
            CurrentOrganizationUserId = request.TargetOrganizationUserId,
            Subject = request.Subject.Trim(),
            Objective = request.Objective.Trim(),
            SuccessCriteriaJson = JsonSerializer.Serialize(
                request.SuccessCriteria.Select(x => x.Trim()).ToArray(), JsonOptions),
            Status = DomainStatus.Active,
            Revision = 1,
            NextTurnOrdinal = 1,
            IdempotencyKey = request.IdempotencyKey.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };
        // Link an outbound kickoff before its ordinary message work is handled. The target agent
        // can then recognize that the message is the source of governed coordination instead of
        // producing a second, free-form acknowledgement alongside the structured turn.
        sourceMessage.CoordinationSessionId = session.Id;
        if (source.Status == ChatTurnStatus.Queued)
        {
            // Governed coordination is now the only response path for this request. Completing the
            // ordinary chat turn prevents a second dispatch through the free-form chat handler.
            source.Status = ChatTurnStatus.Completed;
            source.ResponseReadyAt = source.CompletedAt = source.UpdatedAt = now;
            source.LeaseOwner = null;
            source.LeaseUntil = null;
        }
        var initialMessage = AppendMessage(session, initiatorOrganizationUserId,
            request.InitialMessage.Trim(), $"coordination:{session.Id:N}:initial");
        var initialTurn = new DomainTurn
        {
            Id = Guid.NewGuid(), SessionId = session.Id, EventId = Guid.NewGuid(),
            SpeakerOrganizationUserId = initiatorOrganizationUserId,
            ConversationMessageId = initialMessage.Id,
            Ordinal = 0, Disposition = AgentCoordinationDispositions.Continue,
            Content = request.InitialMessage.Trim(),
            IdempotencyKey = $"coordination:{session.Id:N}:initial", CreatedAt = now
        };
        await ValidateProfileArtifactAsync(session, request.Artifact, cancellationToken);
        ApplyArtifact(initialTurn, request.Artifact);
        await CoordinationDocumentSharing.ShareAsync(db, organizationId, initiatorOrganizationUserId,
            initiatorInstallationId, targetInstallationId, request.Artifact, cancellationToken);
        session.Turns.Add(initialTurn);
        db.AgentCoordinationSessions.Add(session);
        if (initiatorRuntimeId is { } runtime)
            await Analytics.PersonalWorkAttribution.BindCoordinationAsync(db, organizationId, initiatorInstallationId,
                runtime, session.Id, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        session.CurrentAgentWorkItemId = await EnqueueTurnAsync(session, targetInstallationId,
            request.TargetOrganizationUserId, cancellationToken);
        initialTurn.AgentWorkItemId = session.CurrentAgentWorkItemId;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    public async Task<AgentCoordinationSession> StartWorkAsync(
        Guid organizationId,
        Guid initiatorOrganizationUserId,
        Guid initiatorInstallationId,
        StartWorkItemCoordinationRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateWorkStart(request);
        var existing = await QuerySession().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.IdempotencyKey == request.IdempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.SourceKind != "WorkItem" ||
                existing.InitiatorOrganizationUserId != initiatorOrganizationUserId ||
                existing.InitiatorInstallationId != initiatorInstallationId ||
                existing.TargetOrganizationUserId != request.TargetOrganizationUserId ||
                existing.SourceBoardId != request.BoardId ||
                existing.SourceWorkItemId != request.ItemId ||
                existing.SourceSprintExecutionId != request.SprintExecutionId ||
                existing.SourceStageExecutionId != request.StageExecutionId ||
                existing.SourceAssignmentRevision != request.AssignmentRevision)
                throw new InvalidOperationException(
                    "The work coordination idempotency key is already bound to a different assignment snapshot.");
            return await MapAsync(existing, cancellationToken);
        }

        var stage = await db.WorkStageExecutions.AsNoTracking()
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.WorkItem)
            .Include(x => x.ItemExecution)!.ThenInclude(x => x!.SprintExecution)
            .SingleOrDefaultAsync(x =>
                x.Id == request.StageExecutionId &&
                x.ItemExecution!.SprintExecutionId == request.SprintExecutionId &&
                x.ItemExecution.WorkItemId == request.ItemId &&
                x.ItemExecution.SprintExecution!.OrganizationId == organizationId &&
                x.ItemExecution.SprintExecution.BoardId == request.BoardId,
                cancellationToken)
            ?? throw new InvalidOperationException("The work coordination source is stale or invalid.");
        var workItem = stage.ItemExecution!.WorkItem!;
        if (workItem.AssignmentRevision != request.AssignmentRevision)
            throw new InvalidOperationException("The work assignment changed before support could start.");
        if (stage.Status is not (WorkStageExecutionStatus.Running or WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed))
            throw new InvalidOperationException("Technical support requires the exact executing, blocked, or failed stage.");

        var board = await db.WorkBoards.AsNoTracking().SingleAsync(x =>
            x.Id == request.BoardId && x.OrganizationId == organizationId, cancellationToken);
        if (!board.TeamId.HasValue)
            throw new InvalidOperationException("Work-sourced coordination requires a team board.");
        var participants = await db.CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.IsActive &&
                (x.Id == initiatorOrganizationUserId || x.Id == request.TargetOrganizationUserId))
            .Include(x => x.Role)
            .Select(x => new
            {
                x.Id, x.AgentInstallationId,
                Role = x.Role == null ? string.Empty : x.Role.Name,
                InTeam = db.TeamMemberships.Any(m => m.OrganizationId == organizationId &&
                    m.TeamId == board.TeamId && m.OrganizationUserId == x.Id && m.EndedAt == null)
            }).ToListAsync(cancellationToken);
        if (participants.Count != 2 || participants.Any(x => !x.InTeam || !x.AgentInstallationId.HasValue))
            throw new UnauthorizedAccessException("Both support participants must be active agents on the work item's team.");
        var initiator = participants.Single(x => x.Id == initiatorOrganizationUserId);
        var target = participants.Single(x => x.Id == request.TargetOrganizationUserId);
        if (initiator.AgentInstallationId != initiatorInstallationId)
            throw new UnauthorizedAccessException("The initiating installation does not match the employee identity.");
        var initiatorIsDeveloper = IsImplementerRole(initiator.Role) &&
            stage.AgentInstallationId == initiatorInstallationId;
        var targetIsDeveloper = IsImplementerRole(target.Role) &&
            stage.AgentInstallationId == target.AgentInstallationId;
        var initiatorIsArchitect = IsTechnicalLeadRole(initiator.Role);
        var targetIsArchitect = IsTechnicalLeadRole(target.Role);
        if (!((initiatorIsDeveloper && targetIsArchitect) ||
              (initiatorIsArchitect && targetIsDeveloper)))
            throw new UnauthorizedAccessException(
                "Work support is limited to the exact assigned Developer and the team's technical lead (Architect or Technical Director).");

        var targetInstallationId = await ResolveParticipantsAsync(
            organizationId, initiatorOrganizationUserId, initiatorInstallationId,
            request.TargetOrganizationUserId, cancellationToken);
        var chatAction = await hub.CreateAsync(
            organizationId, initiatorOrganizationUserId,
            new CreateCommunicationChatRequest(
                null, $"Work support: {request.Subject.Trim()}", true, true,
                [request.TargetOrganizationUserId]), cancellationToken);
        var chat = chatAction.Chat ?? throw new InvalidOperationException(chatAction.Message);

        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var now = DateTimeOffset.UtcNow;
        var session = new DomainSession
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ConversationId = chat.Id,
            SourceKind = "WorkItem", SourceBoardId = request.BoardId,
            SourceWorkItemId = request.ItemId, SourceSprintExecutionId = request.SprintExecutionId,
            SourceStageExecutionId = request.StageExecutionId,
            SourceAssignmentRevision = request.AssignmentRevision, MaximumTurns = 6,
            InitiatorOrganizationUserId = initiatorOrganizationUserId,
            InitiatorInstallationId = initiatorInstallationId,
            TargetOrganizationUserId = request.TargetOrganizationUserId,
            TargetInstallationId = targetInstallationId,
            CurrentOrganizationUserId = request.TargetOrganizationUserId,
            Subject = request.Subject.Trim(), Objective = request.Objective.Trim(),
            SuccessCriteriaJson = JsonSerializer.Serialize(
                request.SuccessCriteria.Select(x => x.Trim()).ToArray(), JsonOptions),
            Status = DomainStatus.Active, Revision = 1, NextTurnOrdinal = 1,
            IdempotencyKey = request.IdempotencyKey.Trim(), CreatedAt = now, UpdatedAt = now
        };
        var initialMessage = AppendMessage(session, initiatorOrganizationUserId,
            request.InitialMessage.Trim(), $"coordination:{session.Id:N}:initial");
        var initialTurn = new DomainTurn
        {
            Id = Guid.NewGuid(), SessionId = session.Id, EventId = Guid.NewGuid(),
            SpeakerOrganizationUserId = initiatorOrganizationUserId,
            ConversationMessageId = initialMessage.Id, Ordinal = 0,
            Disposition = AgentCoordinationDispositions.Continue,
            Content = request.InitialMessage.Trim(),
            IdempotencyKey = $"coordination:{session.Id:N}:initial", CreatedAt = now
        };
        await ValidateProfileArtifactAsync(session, request.Artifact, cancellationToken);
        ApplyArtifact(initialTurn, request.Artifact);
        session.Turns.Add(initialTurn);
        db.AgentCoordinationSessions.Add(session);
        AppendWorkComment(session, "ArchitectureSupportRequested", request.InitialMessage.Trim(), initialTurn.ArtifactDigest);
        await CoordinationDocumentSharing.ShareAsync(db, organizationId, initiatorOrganizationUserId,
            initiatorInstallationId, targetInstallationId, request.Artifact, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        session.CurrentAgentWorkItemId = await EnqueueTurnAsync(
            session, targetInstallationId, request.TargetOrganizationUserId, cancellationToken);
        initialTurn.AgentWorkItemId = session.CurrentAgentWorkItemId;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    public async Task<AgentCoordinationSession> StartBoardAsync(
        Guid organizationId,
        Guid initiatorOrganizationUserId,
        Guid initiatorInstallationId,
        StartBoardCoordinationRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateBoardStart(request);
        var existing = await QuerySession().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.IdempotencyKey == request.IdempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.SourceKind != "Board" || existing.SourceBoardId != request.BoardId ||
                existing.InitiatorOrganizationUserId != initiatorOrganizationUserId ||
                existing.TargetOrganizationUserId != request.TargetOrganizationUserId)
                throw new InvalidOperationException(
                    "The board coordination idempotency key is already bound to another collaboration.");
            return await MapAsync(existing, cancellationToken);
        }

        var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.BoardId && x.OrganizationId == organizationId &&
            x.ArchivedAt == null && x.TeamId != null, cancellationToken)
            ?? throw new InvalidOperationException("Board coordination requires an active team board.");
        var participantIds = new[] { initiatorOrganizationUserId, request.TargetOrganizationUserId };
        var participants = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
                participantIds.Contains(x.Id) && x.OrganizationId == organizationId &&
                x.IsActive && x.AgentInstallationId != null)
            .Select(x => new
            {
                x.Id,
                InstallationId = x.AgentInstallationId!.Value,
                InTeam = db.TeamMemberships.Any(m => m.OrganizationId == organizationId &&
                    m.TeamId == board.TeamId && m.OrganizationUserId == x.Id && m.EndedAt == null)
            }).ToListAsync(cancellationToken);
        if (participants.Count != 2 || participants.Any(x => !x.InTeam) ||
            participants.Single(x => x.Id == initiatorOrganizationUserId).InstallationId != initiatorInstallationId)
            throw new UnauthorizedAccessException(
                "Both board-collaboration participants must be active agents on the board team.");
        if (board.ManagerOrganizationUserId != initiatorOrganizationUserId &&
            board.ManagerOrganizationUserId != request.TargetOrganizationUserId)
            throw new UnauthorizedAccessException(
                "Board coordination must include the accountable board manager.");
        var targetInstallationId = participants.Single(x =>
            x.Id == request.TargetOrganizationUserId).InstallationId;
        var chatAction = await hub.CreateAsync(
            organizationId, initiatorOrganizationUserId,
            new CreateCommunicationChatRequest(
                null, $"Board planning: {request.Subject.Trim()}", true, true,
                [request.TargetOrganizationUserId]), cancellationToken);
        var chat = chatAction.Chat ?? throw new InvalidOperationException(chatAction.Message);

        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var now = DateTimeOffset.UtcNow;
        var session = new DomainSession
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ConversationId = chat.Id,
            SourceKind = "Board", SourceBoardId = request.BoardId, MaximumTurns = 18,
            WorkstreamId = board.WorkstreamId, TeamId = board.TeamId,
            InitiatorOrganizationUserId = initiatorOrganizationUserId,
            InitiatorInstallationId = initiatorInstallationId,
            TargetOrganizationUserId = request.TargetOrganizationUserId,
            TargetInstallationId = targetInstallationId,
            CurrentOrganizationUserId = request.TargetOrganizationUserId,
            Subject = request.Subject.Trim(), Objective = request.Objective.Trim(),
            SuccessCriteriaJson = JsonSerializer.Serialize(
                request.SuccessCriteria.Select(x => x.Trim()).ToArray(), JsonOptions),
            Status = DomainStatus.Active, Revision = 1, NextTurnOrdinal = 1,
            IdempotencyKey = request.IdempotencyKey.Trim(), CreatedAt = now, UpdatedAt = now
        };
        var initialMessage = AppendMessage(session, initiatorOrganizationUserId,
            request.InitialMessage.Trim(), $"coordination:{session.Id:N}:initial");
        var initialTurn = new DomainTurn
        {
            Id = Guid.NewGuid(), SessionId = session.Id, EventId = Guid.NewGuid(),
            SpeakerOrganizationUserId = initiatorOrganizationUserId,
            ConversationMessageId = initialMessage.Id, Ordinal = 0,
            Disposition = AgentCoordinationDispositions.Continue,
            Content = request.InitialMessage.Trim(),
            IdempotencyKey = $"coordination:{session.Id:N}:initial", CreatedAt = now
        };
        await ValidateProfileArtifactAsync(session, request.Artifact, cancellationToken);
        ApplyArtifact(initialTurn, request.Artifact);
        session.Turns.Add(initialTurn);
        db.AgentCoordinationSessions.Add(session);
        await CoordinationDocumentSharing.ShareAsync(db, organizationId, initiatorOrganizationUserId,
            initiatorInstallationId, targetInstallationId, request.Artifact, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        session.CurrentAgentWorkItemId = await EnqueueTurnAsync(
            session, targetInstallationId, request.TargetOrganizationUserId, cancellationToken);
        initialTurn.AgentWorkItemId = session.CurrentAgentWorkItemId;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    public async Task<AgentCoordinationSession> RespondAsync(
        Guid organizationId,
        Guid actorOrganizationUserId,
        Guid actorInstallationId,
        RespondToAgentCoordinationRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateResponse(request);
        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"coordination-reply:" + request.SessionId},0))", cancellationToken);
        var session = await QuerySession().SingleOrDefaultAsync(x =>
            x.Id == request.SessionId && x.OrganizationId == organizationId,
            cancellationToken) ?? throw new KeyNotFoundException("The coordination session was not found.");
        var duplicate = session.Turns.SingleOrDefault(x => x.IdempotencyKey == request.IdempotencyKey.Trim());
        if (duplicate is not null)
        {
            if (duplicate.SpeakerOrganizationUserId != actorOrganizationUserId || InstallationFor(session, actorOrganizationUserId) != actorInstallationId)
                throw new UnauthorizedAccessException("This response belongs to another participant.");
            await ReadInquiryAsync(session, cancellationToken);
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return await MapAsync(session, cancellationToken);
        }
        if (session.Status is not (DomainStatus.Active or DomainStatus.Summarizing))
            throw new InvalidOperationException($"The coordination session is {session.Status}.");
        if (session.Revision != request.ExpectedRevision ||
            session.NextTurnOrdinal != request.ExpectedTurnOrdinal)
            throw new InvalidOperationException("The coordination response is stale or out of order.");
        if (session.CurrentOrganizationUserId != actorOrganizationUserId ||
            InstallationFor(session, actorOrganizationUserId) != actorInstallationId)
            throw new UnauthorizedAccessException("This agent does not own the current coordination turn.");
        if (session.SourceKind == DecisionInquiryContext.SourceKind) await ReadInquiryAsync(session, cancellationToken);
        if (request.Disposition == AgentCoordinationDispositions.Continue && session.IsFinalization)
            throw new InvalidOperationException("A finalization turn cannot continue the session.");
        if (request.Disposition == AgentCoordinationDispositions.Continue &&
            session.MaximumTurns.HasValue && request.ExpectedTurnOrdinal >= session.MaximumTurns.Value)
            throw new InvalidOperationException("The technical-support coordination turn limit was reached.");
        if (request.Disposition == AgentCoordinationDispositions.Continue && session.Turns.Any(x =>
                string.Equals(x.Content.Trim(), request.Content.Trim(), StringComparison.OrdinalIgnoreCase) &&
                SameArtifact(x, request.Artifact)))
            throw new InvalidOperationException("A coordination turn cannot repeat an earlier message exactly.");

        var now = DateTimeOffset.UtcNow;
        var message = AppendMessage(session, actorOrganizationUserId, request.Content.Trim(),
            request.IdempotencyKey.Trim());
        var responseTurn = new DomainTurn
        {
            Id = Guid.NewGuid(), SessionId = session.Id, EventId = Guid.NewGuid(),
            SpeakerOrganizationUserId = actorOrganizationUserId,
            ConversationMessageId = message.Id,
            Ordinal = request.ExpectedTurnOrdinal,
            Disposition = request.Disposition,
            Content = request.Content.Trim(),
            IdempotencyKey = request.IdempotencyKey.Trim(),
            CreatedAt = now
        };
        var responseArtifact = request.Artifact;
        // A specialist using only the native conversation API can return prose. Bind it to
        // the original scoped request after verifying the speaker, revision and disposition.
        if (responseArtifact is null && session.SourceKind == "Board" && actorOrganizationUserId == session.TargetOrganizationUserId &&
            request.Disposition == AgentCoordinationDispositions.Completed && session.Turns.SingleOrDefault(t => t.Ordinal == 0) is { } initial &&
            initial.SpeakerOrganizationUserId == session.InitiatorOrganizationUserId && initial.ArtifactType == WorkContributions.RequestType &&
            initial.ArtifactKey is { } adviceKey)
            responseArtifact = new(WorkContributions.AnswerType, "1.0", adviceKey, 1, true,
                JsonSerializer.SerializeToElement(new WorkContributionAnswer(responseTurn.Content, "", ""), JsonSerializerOptions.Web));
        await ValidateProfileArtifactAsync(session, responseArtifact, cancellationToken);
        ApplyArtifact(responseTurn, responseArtifact);
        await CoordinationDocumentSharing.ShareAsync(db, organizationId, actorOrganizationUserId,
            actorInstallationId, InstallationFor(session, OtherParticipant(session, actorOrganizationUserId)),
            request.Artifact, cancellationToken);
        session.Turns.Add(responseTurn);
        db.AgentCoordinationTurns.Add(responseTurn);
        session.Revision++;
        session.NextTurnOrdinal++;
        session.UpdatedAt = now;
        session.CurrentAgentWorkItemId = null;

        if (session.IsFinalization)
        {
            var terminal = session.Turns.Where(x => x.Ordinal < request.ExpectedTurnOrdinal)
                .OrderByDescending(x => x.Ordinal).First();
            session.Status = terminal.Disposition == AgentCoordinationDispositions.Blocked
                ? DomainStatus.Blocked : DomainStatus.Completed;
            session.FinalSummary = request.Content.Trim();
            session.CurrentOrganizationUserId = null;
            session.CompletedAt = now;
            AppendSourceSummary(session, request.Content.Trim());
            AppendWorkCompletionComment(session, request.Content.Trim());
        }
        else if (request.Disposition == AgentCoordinationDispositions.Continue)
        {
            var nextUserId = OtherParticipant(session, actorOrganizationUserId);
            session.CurrentOrganizationUserId = nextUserId;
            var nextInstallationId = InstallationFor(session, nextUserId);
            await db.SaveChangesAsync(cancellationToken);
            session.CurrentAgentWorkItemId = await EnqueueTurnAsync(
                session, nextInstallationId, nextUserId, cancellationToken);
            responseTurn.AgentWorkItemId = session.CurrentAgentWorkItemId;
        }
        else if (actorOrganizationUserId == session.InitiatorOrganizationUserId)
        {
            session.Status = request.Disposition == AgentCoordinationDispositions.Blocked
                ? DomainStatus.Blocked : DomainStatus.Completed;
            session.FinalSummary = request.Content.Trim();
            session.CurrentOrganizationUserId = null;
            session.CompletedAt = now;
            AppendSourceSummary(session, request.Content.Trim());
            AppendWorkCompletionComment(session, request.Content.Trim());
        }
        else
        {
            session.Status = DomainStatus.Summarizing;
            session.IsFinalization = true;
            session.CurrentOrganizationUserId = session.InitiatorOrganizationUserId;
            await db.SaveChangesAsync(cancellationToken);
            session.CurrentAgentWorkItemId = await EnqueueTurnAsync(
                session, session.InitiatorInstallationId,
                session.InitiatorOrganizationUserId, cancellationToken);
            responseTurn.AgentWorkItemId = session.CurrentAgentWorkItemId;
        }

        var commitments = new WorkItemMutationEngine(db, TimeProvider.System);
        await commitments.RecordCoordinationDiscussionAsync(session, cancellationToken);
        await commitments.WakeCoordinationWaitsAsync(session, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    public async Task<AgentCoordinationSession?> ReadAsync(
        Guid organizationId, Guid actorOrganizationUserId, Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var session = await QuerySession().SingleOrDefaultAsync(x =>
            x.Id == sessionId && x.OrganizationId == organizationId &&
            (x.InitiatorOrganizationUserId == actorOrganizationUserId ||
             x.TargetOrganizationUserId == actorOrganizationUserId), cancellationToken);
        return session is null ? null : await MapAsync(session, cancellationToken);
    }

    public async Task<BoardContributionPage> DiscoverBoardContributionsAsync(Guid organizationId, Guid actorOrganizationUserId,
        BoardContributionQuery query, CancellationToken cancellationToken = default)
    {
        const int pageSize = 16;
        var authorized = await db.WorkBoards.AsNoTracking().AnyAsync(b => b.OrganizationId == organizationId &&
            b.Id == query.BoardId && b.WorkstreamId == query.WorkstreamId && b.TeamId == query.TeamId && b.ArchivedAt == null &&
            db.TeamMemberships.Any(m => m.OrganizationId == organizationId && m.TeamId == query.TeamId &&
                m.OrganizationUserId == actorOrganizationUserId && m.EndedAt == null) &&
            db.CoreOrganizationUsers.Any(u => u.OrganizationId == organizationId && u.Id == actorOrganizationUserId && u.IsActive),
            cancellationToken);
        if (!authorized) throw new UnauthorizedAccessException("Board contribution discovery requires current board team membership.");
        var sessions = db.AgentCoordinationSessions.AsNoTracking().Where(s => s.OrganizationId == organizationId &&
            s.SourceKind == "Board" && s.SourceBoardId == query.BoardId && s.WorkstreamId == query.WorkstreamId &&
            s.TeamId == query.TeamId && s.InitiatorOrganizationUserId == actorOrganizationUserId &&
            s.TargetOrganizationUserId == query.TargetOrganizationUserId && s.Turns.Any(t => t.Ordinal == 0 &&
                t.SpeakerOrganizationUserId == actorOrganizationUserId && t.ArtifactType == query.RequestType && t.ArtifactKey == query.RequestKey));
        if (query.AfterSessionId is Guid after) sessions = sessions.Where(s => s.Id.CompareTo(after) > 0);
        var ids = await sessions.OrderBy(s => s.Id).Select(s => s.Id).Take(pageSize + 1).ToListAsync(cancellationToken);
        return new(ids.Take(pageSize).ToArray(), ids.Count > pageSize ? ids[pageSize - 1] : null);
    }

    public async Task<IReadOnlyList<AgentCoordinationSession>> ListAsync(
        Guid organizationId, Guid actorOrganizationUserId, Guid? chatId, bool activeOnly,
        CancellationToken cancellationToken = default)
    {
        if (chatId.HasValue)
            chatId = await db.CoreConversations.Where(x => x.OrganizationId == organizationId && x.Id == chatId)
                .Select(x => x.MergedIntoConversationId).SingleOrDefaultAsync(cancellationToken) ?? chatId;
        var actorIsActive = await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
            x.Id == actorOrganizationUserId && x.OrganizationId == organizationId && x.IsActive,
            cancellationToken);
        if (!actorIsActive) return [];
        var query = QuerySession().Where(x => x.OrganizationId == organizationId &&
            (x.InitiatorOrganizationUserId == actorOrganizationUserId ||
             x.TargetOrganizationUserId == actorOrganizationUserId));
        if (chatId.HasValue)
            query = query.Where(x => x.ConversationId == chatId || x.SourceConversationId == chatId);
        if (activeOnly)
            query = query.Where(x => x.Status == DomainStatus.Active || x.Status == DomainStatus.Summarizing);
        var sessions = await query.OrderByDescending(x => x.UpdatedAt).ToListAsync(cancellationToken);
        var mapped = new List<AgentCoordinationSession>(sessions.Count);
        foreach (var session in sessions) mapped.Add(await MapAsync(session, cancellationToken));
        return mapped;
    }

    private static readonly AgentRuntimeStatus[] ActiveRuntimeStatuses =
    [
        AgentRuntimeStatus.Queued, AgentRuntimeStatus.Starting, AgentRuntimeStatus.WaitingForMcpSession,
        AgentRuntimeStatus.Running, AgentRuntimeStatus.CompletionReported, AgentRuntimeStatus.Stopping
    ];

    public async Task<int> RecoverTransientFailuresAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var cutoff = now.AddMinutes(-1);
        var sessions = await db.AgentCoordinationSessions.AsNoTracking()
            .Where(x => x.Status == DomainStatus.Failed && x.UpdatedAt <= cutoff &&
                x.FinalSummary != null && (x.FinalSummary.Contains("retryable=true") ||
                    x.SourceKind == "Board" && x.WorkstreamId == null && x.FinalSummary.Contains(InferenceAttributionRecovery.Denial) ||
                    x.FinalSummary.Contains("code=platform.capability.unavailable") ||
                    x.FinalSummary.Contains(AgentWorkInbox.DeadlineElapsedBeforeClaimReason) ||
                    x.FinalSummary.Contains(AgentWorkInbox.InterruptedTurnDeadline) ||
                    x.FinalSummary.Contains(Core.MemoryRuntimeResetRequiredException.SafeMessage) ||
                    x.SourceKind == "Board" && (x.FinalSummary.Contains("exceptionType=AgentModelJsonException") ||
                        x.FinalSummary.Contains("code=llm.response_invalid")) &&
                    x.Turns.Any(t => t.Ordinal == 0 && t.SpeakerOrganizationUserId == x.InitiatorOrganizationUserId &&
                        (t.ArtifactType == WorkContributions.RequestType || t.ArtifactType == ScopedWorkRefinement.RequestType)) &&
                    db.AgentInstallations.Any(i => i.Id == x.TargetInstallationId && i.UpdatedAt > x.UpdatedAt)))
            .OrderBy(x => x.UpdatedAt).ToListAsync(cancellationToken);
        var recovered = 0;
        foreach (var session in sessions)
        {
            var correlation = session.Id.ToString("D");
            var deliveries = await db.AgentWorkItems.AsNoTracking().Where(x =>
                x.SourceType == "agent-coordination" && x.CorrelationId == correlation)
                .OrderByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);
            var failed = deliveries.FirstOrDefault();
            if (failed is null || failed.Status != AgentWorkStatus.DeadLetter) continue;
            var attempts = deliveries.Where(x => x.CausationId == failed.CausationId).Sum(x => x.AttemptCount);
            if (attempts >= 12) continue;
            var remaining = 3;
            if (failed.LastError is AgentWorkInbox.DeadlineElapsedBeforeClaimReason or AgentWorkInbox.InterruptedTurnDeadline)
            {
                remaining = Math.Min(remaining, failed.MaximumAttempts) - failed.AttemptCount;
                if (remaining <= 0 || failed.DeadlineAt > now) continue;
                if (failed.AttemptCount > 0)
                {
                    // Older inboxes also used the pre-claim diagnostic after an expired lease.
                    if (attempts != 1 || deliveries.Count != 1 ||
                        !await InterruptedReadOnlyTurnAsync(session, failed, cancellationToken)) continue;
                }
                else if (failed.LastError != AgentWorkInbox.DeadlineElapsedBeforeClaimReason ||
                    await db.AgentWorkAttempts.AnyAsync(x => x.AgentWorkItemId == failed.Id, cancellationToken) ||
                    !await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == failed.AgentInstallationId &&
                        x.Status == AgentRuntimeStatus.Running && x.McpSessionEstablishedAt != null &&
                        x.MemoryResetRequestedAt == null, cancellationToken)) continue;
                try
                {
                    if (await ResolveParticipantsAsync(session.OrganizationId, session.InitiatorOrganizationUserId,
                        session.InitiatorInstallationId, session.TargetOrganizationUserId, cancellationToken) != session.TargetInstallationId)
                        continue;
                }
                catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException) { continue; }
            }
            else if (failed.LastError == Core.MemoryRuntimeResetRequiredException.SafeMessage)
            {
                // A delivered turn may have mutated durable state. Resume the same speaker
                // and transcript, never replay its lease or reuse the contaminated runtime.
                if (attempts >= 3 || session.UpdatedAt.AddMinutes(Math.Pow(2, Math.Max(0, attempts - 1))) > now)
                    continue;
                var oldRuntime = await db.AgentWorkAttempts.AsNoTracking()
                    .Where(x => x.AgentWorkItemId == failed.Id && x.Error == Core.MemoryRuntimeResetRequiredException.FailureCode)
                    .OrderByDescending(x => x.Attempt).Select(x => x.RuntimeInstanceId).FirstOrDefaultAsync(cancellationToken);
                if (!await db.AgentRuntimeInstances.AnyAsync(x => x.Id == oldRuntime &&
                        x.AgentInstallationId == failed.AgentInstallationId && x.MemoryResetCompletedAt != null &&
                        x.CompletedAt != null && (x.MemoryResetReasonCode == Core.MemoryRuntimeResetRequiredException.RetainedEvidence ||
                            x.MemoryResetReasonCode == Core.MemoryRuntimeResetRequiredException.LegacyEvidence ||
                            x.MemoryResetReasonCode == Core.MemoryRuntimeResetRequiredException.ReceiptCapacity), cancellationToken) ||
                    await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == failed.AgentInstallationId &&
                        x.MemoryResetRequestedAt != null && x.MemoryResetCompletedAt == null, cancellationToken) ||
                    // Any active runtime must be a clean replacement. On-demand installations start one only
                    // once work is pending, so an absent runtime is ready: the next claim starts fresh context.
                    await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == failed.AgentInstallationId &&
                        ActiveRuntimeStatuses.Contains(x.Status) &&
                        (x.Id == oldRuntime || x.MemoryReadEvidenceVersion != AgentRuntimeInstance.CurrentMemoryReadEvidenceVersion),
                        cancellationToken)) continue;
                try
                {
                    await ResolveParticipantsAsync(session.OrganizationId, session.InitiatorOrganizationUserId,
                        session.InitiatorInstallationId, session.TargetOrganizationUserId, cancellationToken);
                }
                catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException) { continue; }
            }
            else if (AgentWorkFailure.IsModelReplyFailure(failed.LastError))
            {
                // A report, a timer and a refreshed installation timestamp cannot establish a
                // corrected implementation. Compare the actual failed call to the installed release.
                var tracker = TrackedCollaboration.Correlation(session.Id);
                if (session.SourceKind != "Board" || failed.AgentInstallationId != session.TargetInstallationId ||
                    !await db.AgentCoordinationTurns.AnyAsync(t => t.SessionId == session.Id && t.Ordinal == 0 &&
                        t.SpeakerOrganizationUserId == session.InitiatorOrganizationUserId && (t.ArtifactType == WorkContributions.RequestType || t.ArtifactType == ScopedWorkRefinement.RequestType), cancellationToken) ||
                    !await db.CoreWorkTasks.AnyAsync(t => t.OrganizationId == session.OrganizationId && t.ArchivedAt == null &&
                        t.AssignedEmployeeId == session.InitiatorOrganizationUserId && t.Status == WorkTaskStatus.Blocked &&
                        t.CorrelationId == tracker, cancellationToken)) continue;
                var previousVersion = await db.AgentRunLogs.AsNoTracking().Where(r => r.OrganizationId == session.OrganizationId &&
                    r.AgentInstallationId == failed.AgentInstallationId && r.AgentWorkItemId == failed.Id)
                    .OrderByDescending(r => r.StartedAt).Select(r => r.AgentPackageVersion).FirstOrDefaultAsync(cancellationToken);
                if (string.IsNullOrEmpty(previousVersion) || !await db.AgentInstallations.AnyAsync(i => i.Id == failed.AgentInstallationId &&
                    i.PackageVersion != null && i.PackageVersion.Version != previousVersion && i.UpdatedAt > session.UpdatedAt, cancellationToken)) continue;
                try
                {
                    var target = await ResolveParticipantsAsync(session.OrganizationId, session.InitiatorOrganizationUserId,
                        session.InitiatorInstallationId, session.TargetOrganizationUserId, cancellationToken);
                    if (target != session.TargetInstallationId) continue;
                }
                catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException) { continue; }
            }
            else if (failed.LastError?.StartsWith(InferenceAttributionRecovery.Denial, StringComparison.Ordinal) == true)
            {
                // Resume the same unanswered turn once. A new revision gets a new
                // delivery ID but keeps the invitation and its causation ID.
                if (attempts != 1 || failed.Name != AgentCoordinationEvents.TurnRequested ||
                    failed.OrganizationId != session.OrganizationId.ToString() ||
                    session.CurrentAgentWorkItemId != null || session.TeamId == null ||
                    !Guid.TryParse(failed.CausationId, out var prior) ||
                    !await db.AgentCoordinationTurns.AnyAsync(t => t.SessionId == session.Id &&
                        t.Id == prior && t.Ordinal == session.NextTurnOrdinal - 1, cancellationToken) ||
                    !await db.WorkBoards.AnyAsync(b => b.Id == session.SourceBoardId && b.OrganizationId == session.OrganizationId &&
                        (b.ManagerOrganizationUserId == session.InitiatorOrganizationUserId ||
                         b.ManagerOrganizationUserId == session.TargetOrganizationUserId), cancellationToken) ||
                    await db.TeamMemberships.Where(m => m.OrganizationId == session.OrganizationId && m.TeamId == session.TeamId &&
                        m.EndedAt == null && (m.OrganizationUserId == session.InitiatorOrganizationUserId ||
                            m.OrganizationUserId == session.TargetOrganizationUserId))
                        .Select(m => m.OrganizationUserId).Distinct().CountAsync(cancellationToken) != 2 ||
                    !await InferenceAttributionRecovery.CanRetryAsync(db, failed, cancellationToken)) continue;
            }
            else if (IsUnavailableInference(failed.LastError) || IsRetryableProviderFailure(failed.LastError))
            {
                // Older SDKs label unavailable inference non-retryable. Reassess it as a
                // bounded availability probe, without treating denied/invalid requests as transient.
                var delay = TimeSpan.FromMinutes(Math.Min(15, Math.Pow(2, Math.Max(0, attempts - 1))));
                if (IsRetryableProviderFailure(failed.LastError) && attempts >= 3 || session.UpdatedAt + delay > now) continue;
                var providerId = await db.AgentRunLogs.AsNoTracking().Where(x =>
                        x.OrganizationId == session.OrganizationId && x.AgentInstallationId == failed.AgentInstallationId &&
                        x.AgentWorkItemId == failed.Id && x.Status == "Failed")
                    .OrderByDescending(x => x.StartedAt).Select(x => (Guid?)x.ProviderProfileId)
                    .FirstOrDefaultAsync(cancellationToken);
                if (providerId is null || !await db.LlmProviderProfiles.AnyAsync(x => x.Id == providerId && x.IsEnabled,
                        cancellationToken)) continue;
            }
            else if (!IsTransientDeliveryFailure(failed.LastError)) continue;
            var installationIds = new[] { session.InitiatorInstallationId, session.TargetInstallationId };
            if (await db.AgentInstallations.CountAsync(x => installationIds.Contains(x.Id) && x.IsEnabled &&
                    x.RevisionStatus == PluginRevisionStatus.Active && x.SetupState == PluginSetupState.Ready,
                    cancellationToken) != 2 ||
                await db.CoreOrganizationUsers.CountAsync(x => x.OrganizationId == session.OrganizationId && x.IsActive &&
                    (x.Id == session.InitiatorOrganizationUserId && x.AgentInstallationId == session.InitiatorInstallationId ||
                     x.Id == session.TargetOrganizationUserId && x.AgentInstallationId == session.TargetInstallationId), cancellationToken) != 2)
                continue;
            await ResumeCoreAsync(session.OrganizationId, session.InitiatorOrganizationUserId, session.InitiatorInstallationId,
                new ResumeAgentCoordinationRequest(session.Id, session.Revision,
                    "Reassess recoverable execution failure after cooldown, preserving the pending speaker and transcript.",
                    $"delivery-recovery:{failed.Id:N}"), remaining, cancellationToken);
            recovered++;
        }
        return recovered;
    }

    private static bool IsUnavailableInference(string? error)
    {
        if (error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) != true) return false;
        var parts = error.Split(';');
        return parts.Contains("code=platform.capability.unavailable", StringComparer.Ordinal) &&
            parts.Contains("capability=platform.llm.chat-stream.v1", StringComparer.Ordinal);
    }

    private static bool IsRetryableProviderFailure(string? error) =>
        error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true &&
        error.Split(';').Contains("code=llm.provider_unavailable", StringComparer.Ordinal) &&
        error.Split(';').Contains("retryable=true", StringComparer.Ordinal) &&
        error.Split(';').Contains("capability=platform.llm.chat-stream.v1", StringComparer.Ordinal);

    internal static bool HasTransientFailure(string? error) => IsTransientDeliveryFailure(error) || IsRetryableProviderFailure(error);

    private static bool IsTransientDeliveryFailure(string? error)
    {
        if (error is null || !error.StartsWith("agent-failure:v1;", StringComparison.Ordinal)) return false;
        var parts = error.Split(';');
        return parts.Contains("retryable=true", StringComparer.Ordinal) && parts.Any(x =>
            x is "code=runtime.transport" or "code=runtime.rate_limited" or "code=runtime.timeout");
    }
    public Task<AgentCoordinationSession> ResumeAsync(
        Guid organizationId,
        Guid actorOrganizationUserId,
        Guid actorInstallationId,
        ResumeAgentCoordinationRequest request,
        CancellationToken cancellationToken = default) =>
        ResumeCoreAsync(organizationId, actorOrganizationUserId, actorInstallationId, request, 3, cancellationToken);

    private async Task<AgentCoordinationSession> ResumeCoreAsync(Guid organizationId, Guid actorOrganizationUserId,
        Guid actorInstallationId, ResumeAgentCoordinationRequest request, int maximumAttempts, CancellationToken cancellationToken)
    {
        if (request.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("Coordination session, recovery reason, and idempotency key are required.");
        if (request.IdempotencyKey.Length > 160)
            throw new ArgumentException("The coordination recovery key is too long.");

        await using var transaction = db.Database.CurrentTransaction is null && db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"coordination-reply:" + request.SessionId},0))", cancellationToken);
        var session = await QuerySession().SingleOrDefaultAsync(x =>
            x.Id == request.SessionId && x.OrganizationId == organizationId,
            cancellationToken) ?? throw new KeyNotFoundException("The coordination session was not found.");
        if (session.InitiatorOrganizationUserId != actorOrganizationUserId ||
            session.InitiatorInstallationId != actorInstallationId)
            throw new UnauthorizedAccessException("Only the initiating agent may resume this coordination session.");
        if (string.Equals(session.LastResumeIdempotencyKey, request.IdempotencyKey, StringComparison.Ordinal))
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return await MapAsync(session, cancellationToken);
        }
        if (session.Revision != request.ExpectedRevision)
            throw new InvalidOperationException("The coordination session changed before it could be resumed.");
        if (session.Status is not (DomainStatus.Failed or DomainStatus.Blocked))
            throw new InvalidOperationException($"The coordination session is {session.Status} and cannot be resumed.");

        // A failed delivery produced no semantic response: retry the failed speaker.
        var failedDelivery = session.Status == DomainStatus.Failed
            ? await db.AgentWorkItems.Where(x => x.SourceType == "agent-coordination" &&
                x.CorrelationId == session.Id.ToString("D") && x.Status == AgentWorkStatus.DeadLetter)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken)
            : null;
        // A blocked board proposal with no artifact needs a fresh specialist response.
        // Replaying the initiator's summarization only repeats the old blocker.
        var blockedTarget = session.Status == DomainStatus.Blocked && session.SourceKind == "Board" &&
            session.Turns.Where(x => x.SpeakerOrganizationUserId == session.TargetOrganizationUserId)
                .OrderByDescending(x => x.Ordinal).FirstOrDefault() is
                { Disposition: AgentCoordinationDispositions.Blocked, ArtifactType: null };
        if (blockedTarget)
        {
            var currentTarget = await ResolveParticipantsAsync(organizationId, actorOrganizationUserId,
                actorInstallationId, session.TargetOrganizationUserId, cancellationToken);
            if (currentTarget != session.TargetInstallationId)
                throw new InvalidOperationException("The coordination target installation changed; start a new authorized collaboration.");
        }
        var retryTarget = failedDelivery?.AgentInstallationId == session.TargetInstallationId || blockedTarget;
        var installationId = retryTarget ? session.TargetInstallationId : session.InitiatorInstallationId;
        var speakerId = retryTarget ? session.TargetOrganizationUserId : session.InitiatorOrganizationUserId;
        var wasFailed = session.Status == DomainStatus.Failed;
        var now = DateTimeOffset.UtcNow;
        if (wasFailed && (failedDelivery?.LastError is AgentWorkInbox.InterruptedTurnDeadline or AgentWorkInbox.DeadlineElapsedBeforeClaimReason ||
            session.SourceKind == "Board" &&
            (failedDelivery?.LastError?.StartsWith(InferenceAttributionRecovery.Denial, StringComparison.Ordinal) == true ||
             AgentWorkFailure.IsModelReplyFailure(session.FinalSummary) &&
             session.Turns.Any(t => t.Ordinal == 0 && t.SpeakerOrganizationUserId == session.InitiatorOrganizationUserId &&
                (t.ArtifactType == WorkContributions.RequestType || t.ArtifactType == ScopedWorkRefinement.RequestType)))))
        {
            var prefix = $"coordination-failed:{session.Id:N}:";
            foreach (var notice in await db.UserNotifications.Where(n => n.OrganizationId == organizationId &&
                n.Category == "CoordinationFailure" && n.DismissedAt == null && n.DeduplicationKey != null &&
                n.DeduplicationKey.StartsWith(prefix)).ToListAsync(cancellationToken))
                notice.DismissedAt = now;
        }
        session.Status = DomainStatus.Active;
        session.Revision++;
        if (!wasFailed) session.IsFinalization = false;
        session.CurrentOrganizationUserId = speakerId;
        session.CurrentAgentWorkItemId = null;
        session.CompletedAt = null;
        session.FinalSummary = null;
        session.LastResumeIdempotencyKey = request.IdempotencyKey.Trim();
        session.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        session.CurrentAgentWorkItemId = await EnqueueTurnAsync(
            session, installationId, speakerId, cancellationToken, request.Reason.Trim(), maximumAttempts);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    public async Task<AgentCoordinationSession> ResumeForManagerAsync(Guid organizationId, Guid actorOrganizationUserId,
        ResumeAgentCoordinationRequest request, CancellationToken cancellationToken = default)
    {
        var authorized = await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.OrganizationId == organizationId &&
            x.Id == actorOrganizationUserId && x.IsActive && x.EmployeeType == EmployeeType.Human &&
            x.PermissionLevel >= OrganizationPermissionLevel.Manager, cancellationToken);
        if (!authorized) throw new UnauthorizedAccessException("An active human manager must request this retry.");
        var session = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == request.SessionId, cancellationToken)
            ?? throw new KeyNotFoundException("The coordination session was not found.");
        await ResolveParticipantsAsync(organizationId, session.InitiatorOrganizationUserId,
            session.InitiatorInstallationId, session.TargetOrganizationUserId, cancellationToken);
        var result = await ResumeAsync(organizationId, session.InitiatorOrganizationUserId,
            session.InitiatorInstallationId, request, cancellationToken);
        if (audit is not null)
            await audit.WriteAsync("communication.coordination.retry.requested", "AgentCoordinationSession", session.Id,
                $"Human manager {actorOrganizationUserId:D} requested retry: {request.Reason}", cancellationToken: cancellationToken);
        return result;
    }
    public async Task<AgentCoordinationSession> CancelAsync(
        Guid organizationId, Guid actorOrganizationUserId, bool actorCanManage,
        CancelAgentCoordinationRequest request,
        CancellationToken cancellationToken = default)
    {
        var isParticipant = await db.AgentCoordinationSessions.AsNoTracking().AnyAsync(x =>
            x.Id == request.SessionId && x.OrganizationId == organizationId &&
            (x.InitiatorOrganizationUserId == actorOrganizationUserId ||
             x.TargetOrganizationUserId == actorOrganizationUserId), cancellationToken);
        if (!actorCanManage && !isParticipant)
            throw new UnauthorizedAccessException("Only a coordination participant or an organization owner or manager may stop agent collaboration.");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new ArgumentException("A cancellation reason is required.");
        var session = await QuerySession().SingleOrDefaultAsync(x =>
            x.Id == request.SessionId && x.OrganizationId == organizationId, cancellationToken)
            ?? throw new KeyNotFoundException("The coordination session was not found.");
        if (session.Status == DomainStatus.Cancelled &&
            session.FinalSummary?.Contains(request.Reason.Trim(), StringComparison.Ordinal) == true)
            return await MapAsync(session, cancellationToken);
        if (session.Revision != request.ExpectedRevision)
            throw new InvalidOperationException("The coordination session changed before it could be cancelled.");
        if (session.Status is not (DomainStatus.Active or DomainStatus.Summarizing))
            return await MapAsync(session, cancellationToken);
        session.Status = DomainStatus.Cancelled;
        session.Revision++;
        session.CurrentOrganizationUserId = null;
        session.CompletedAt = session.UpdatedAt = DateTimeOffset.UtcNow;
        session.FinalSummary = $"Collaboration was stopped by an authorized user: {request.Reason.Trim()}";
        if (session.CurrentAgentWorkItemId.HasValue)
            await inbox.CancelAsync(session.CurrentAgentWorkItemId.Value,
                "The coordination session was cancelled.", cancellationToken);
        session.CurrentAgentWorkItemId = null;
        AppendSourceSummary(session, session.FinalSummary);
        await db.SaveChangesAsync(cancellationToken);
        return await MapAsync(session, cancellationToken);
    }

    private async Task<Guid> EnqueueTurnAsync(
        DomainSession session, Guid installationId, Guid currentUserId,
        CancellationToken cancellationToken, string? recoveryReason = null, int maximumAttempts = 3)
    {
        var request = await BuildTurnRequestAsync(session, currentUserId, cancellationToken);
        if (recoveryReason is not null)
            request = request with { Objective = request.Objective + "\nRecovery request (within existing scope and authority): " + recoveryReason };
        var eventId = Guid.NewGuid();
        if (session.SourceKind == "WorkItem" && session.SourceWorkItemId is not null &&
            session.SourceConversationId is null && session.SourceChatTurnId is null && session.SourceMessageId is null)
        {
            if (request.Self.AgentInstallationId != installationId)
                throw new InvalidOperationException("The native collaboration consumer has changed.");
            return (await inbox.EnqueueCaseCoordinationAsync(session, request, eventId,
                DateTimeOffset.UtcNow.Add(TurnDeadline), cancellationToken)).Id;
        }
        var work = await inbox.EnqueueAsync(
            session.OrganizationId.ToString("D"),
            installationId,
            CSweet.Domain.Setup.AgentWorkKind.Event,
            AgentCoordinationEvents.TurnRequested,
            JsonSerializer.SerializeToElement(request, JsonOptions),
            // A resumed logical turn has the same ordinal but a new session revision and
            // therefore a different payload. Include the revision so recovery never collides
            // with the failed delivery's idempotency record.
            $"coordination:{session.Id:N}:turn:{session.NextTurnOrdinal}:revision:{session.Revision}",
            DateTimeOffset.UtcNow.Add(TurnDeadline),
            correlationId: session.Id.ToString("D"),
            causationId: session.Turns.OrderByDescending(x => x.Ordinal).First().Id.ToString("D"),
            sourceType: "agent-coordination",
            sourceId: eventId.ToString("D"),
            maximumAttempts: maximumAttempts,
            cancellationToken: cancellationToken);
        return work.Id;
    }

    private async Task<AgentCoordinationTurnRequest> BuildTurnRequestAsync(
        DomainSession session, Guid currentUserId, CancellationToken cancellationToken)
    {
        var mapped = await MapAsync(session, cancellationToken);
        var inquiry = await ReadInquiryAsync(session, cancellationToken);
        var self = mapped.Initiator.OrganizationUserId == currentUserId ? mapped.Initiator : mapped.Target;
        var other = mapped.Initiator.OrganizationUserId == currentUserId ? mapped.Target : mapped.Initiator;
        return new AgentCoordinationTurnRequest(
            session.Id, session.Revision, session.NextTurnOrdinal,
            session.Subject, session.Objective, mapped.SuccessCriteria,
            self, other, session.IsFinalization, mapped.Turns)
        {
            SourceKind = mapped.SourceKind,
            InquiryIncidentId = inquiry?.IncidentId,
            InquiryDocuments = inquiry?.Documents,
            WorkSource = mapped.WorkSource,
            BoardSource = mapped.BoardSource,
            MaximumTurns = mapped.MaximumTurns,
            WorkContext = mapped.WorkContext
        };
    }

    private async Task<DecisionInquiryContext?> ReadInquiryAsync(DomainSession session, CancellationToken token)
    {
        if (session.SourceKind != DecisionInquiryContext.SourceKind) return null;
        var source = await db.CoreConversationMessages.AsNoTracking().SingleAsync(m => m.Id == session.SourceMessageId &&
            m.ConversationId == session.SourceConversationId, token);
        var inquiry = await DecisionInquiryEvidence.ReadAsync(db, session.OrganizationId, source, session.InitiatorOrganizationUserId, token)
            ?? throw new UnauthorizedAccessException();
        var original = session.Turns.Single(t => t.Ordinal == 0);
        using var origin = JsonDocument.Parse(original.ArtifactPayloadJson!);
        var documents = origin.RootElement.GetProperty("sharedDocuments").Deserialize<IncidentDocumentReference[]>(JsonOptions) ?? [];
        var incident = origin.RootElement.GetProperty("incidentId").Deserialize<Guid?>();
        var target = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(p => p.OrganizationId == session.OrganizationId && p.Id == session.TargetOrganizationUserId, token);
        if (incident.HasValue && (inquiry.IncidentId != incident || await ShareableIncidentAsync(incident, target, token) != incident) ||
            documents.Except(inquiry.Documents).Any() ||
            !inquiry.Contacts.Any(c => c.EmployeeId == session.TargetOrganizationUserId))
            throw new UnauthorizedAccessException("The evidence or clarification contact is no longer available to this conversation.");
        foreach (var document in documents)
            if (!await DecisionInquiryEvidence.CanReadDocumentAsync(db, session.OrganizationId, document.ArtifactId, [target], token))
                throw new UnauthorizedAccessException("Document access changed during this clarification.");
        return inquiry with { IncidentId = incident, Documents = documents };
    }

    private async Task<Guid?> ShareableIncidentAsync(Guid? id, OrganizationUser target, CancellationToken token)
    {
        if (id is null) return null;
        var incident = await db.ProjectIncidents.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.OrganizationId == target.OrganizationId, token);
        var health = new Core.ProjectHealthService(db, new(db, TimeProvider.System), TimeProvider.System);
        return incident is not null && await health.CanShareDiagnosticsAsync(incident, target, [target], token) ? id : null;
    }

    private ConversationMessage AppendMessage(
        DomainSession session, Guid senderId, string content, string idempotencyKey)
    {
        var message = new ConversationMessage
        {
            Id = Guid.NewGuid(), ConversationId = session.ConversationId,
            CoordinationSessionId = session.Id, SenderOrganizationUserId = senderId,
            Role = ConversationRole.Assistant, Content = content,
            CorrelationId = session.Id, DeliveryIntent = CommunicationDeliveryIntent.Inform,
            SourceProvider = "InApp", IdempotencyKey = idempotencyKey,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.CoreConversationMessages.Add(message);
        return message;
    }

    private void AppendSourceSummary(DomainSession session, string summary)
    {
        if (!session.SourceConversationId.HasValue || session.SourceConversationId == session.ConversationId)
            return;

        db.CoreConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.NewGuid(), ConversationId = session.SourceConversationId.Value,
            CoordinationSessionId = session.Id,
            SenderOrganizationUserId = session.InitiatorOrganizationUserId,
            Role = ConversationRole.Assistant, Content = summary,
            CorrelationId = session.Id, DeliveryIntent = CommunicationDeliveryIntent.Response,
            SourceProvider = "InApp", IdempotencyKey = $"coordination:{session.Id:N}:summary:revision:{session.Revision}",
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    private async Task<Guid> ResolveParticipantsAsync(
        Guid organizationId, Guid initiatorUserId, Guid initiatorInstallationId,
        Guid targetUserId, CancellationToken cancellationToken)
    {
        var users = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
            x.OrganizationId == organizationId && x.IsActive &&
            (x.Id == initiatorUserId || x.Id == targetUserId) &&
            x.EmployeeType == EmployeeType.Agent && x.AgentInstallationId != null)
            .Select(x => new { x.Id, InstallationId = x.AgentInstallationId!.Value })
            .ToListAsync(cancellationToken);
        if (users.Count != 2 || users.Single(x => x.Id == initiatorUserId).InstallationId != initiatorInstallationId)
            throw new InvalidOperationException("Both coordination participants must be active same-organization agents.");
        foreach (var installationId in users.Select(x => x.InstallationId))
        {
            var grantJson = await db.AgentInstallationGrants.AsNoTracking()
                .Where(x => x.AgentInstallationId == installationId)
                .Select(x => x.RequiredCapabilitiesJson).SingleOrDefaultAsync(cancellationToken);
            var grants = JsonSerializer.Deserialize<string[]>(grantJson ?? "[]", JsonOptions) ?? [];
            if (!grants.Contains(CommunicationCapabilities.CoordinationRespond, StringComparer.Ordinal) ||
                !grants.Contains(CommunicationCapabilities.CoordinationRead, StringComparer.Ordinal))
                throw new InvalidOperationException(
                    "Both agents must be granted coordination response and read authority.");
        }
        return users.Single(x => x.Id == targetUserId).InstallationId;
    }

    private async Task<AgentCoordinationSession> MapAsync(
        DomainSession session, CancellationToken cancellationToken)
    {
        var users = await db.CoreOrganizationUsers.AsNoTracking().Where(x =>
            x.Id == session.InitiatorOrganizationUserId || x.Id == session.TargetOrganizationUserId)
            .Include(x => x.Role).ToDictionaryAsync(x => x.Id, cancellationToken);
        AgentCoordinationParticipant Participant(Guid userId, Guid installationId)
        {
            var user = users[userId];
            return new(userId, installationId, user.DisplayName, user.Role?.Name ?? "Agent");
        }
        return new AgentCoordinationSession(
            session.Id, session.ConversationId, session.SourceConversationId ?? Guid.Empty,
            session.SourceChatTurnId ?? Guid.Empty, session.SourceMessageId ?? Guid.Empty,
            Participant(session.InitiatorOrganizationUserId, session.InitiatorInstallationId),
            Participant(session.TargetOrganizationUserId, session.TargetInstallationId),
            session.Subject, session.Objective,
            JsonSerializer.Deserialize<string[]>(session.SuccessCriteriaJson, JsonOptions) ?? [],
            session.Status.ToString(), session.Revision, session.NextTurnOrdinal,
            session.CurrentOrganizationUserId, session.IsFinalization, session.FinalSummary,
            session.CreatedAt, session.UpdatedAt,
            session.Turns.OrderBy(x => x.Ordinal).Select(x => new AgentCoordinationTurn(
                x.Id, x.Ordinal, x.SpeakerOrganizationUserId, x.Disposition, x.Content, x.CreatedAt,
                MapArtifact(x))).ToList())
        {
            SourceKind = session.SourceKind,
            WorkSource = session.SourceKind == "WorkItem" &&
                session.SourceBoardId.HasValue && session.SourceWorkItemId.HasValue &&
                session.SourceSprintExecutionId.HasValue && session.SourceStageExecutionId.HasValue &&
                session.SourceAssignmentRevision.HasValue
                ? new AgentCoordinationWorkSource(
                    session.SourceBoardId.Value, session.SourceWorkItemId.Value,
                    session.SourceSprintExecutionId.Value, session.SourceStageExecutionId.Value,
                    session.SourceAssignmentRevision.Value)
                : null,
            BoardSource = session.SourceKind == "Board" && session.SourceBoardId.HasValue
                ? new AgentCoordinationBoardSource(session.SourceBoardId.Value)
                : null,
            MaximumTurns = session.MaximumTurns,
            WorkContext = session.WorkstreamId.HasValue
                ? new AgentWorkContext(session.OrganizationId, session.WorkstreamId.Value, session.TeamId,
                    session.SourceBoardId, session.SourceWorkItemId, null, null, session.Id, null, null)
                : null
        };
    }

    private IQueryable<DomainSession> QuerySession() =>
        db.AgentCoordinationSessions.Include(x => x.Turns);

    private static Guid OtherParticipant(DomainSession session, Guid actorId) =>
        actorId == session.InitiatorOrganizationUserId
            ? session.TargetOrganizationUserId : session.InitiatorOrganizationUserId;

    private static Guid InstallationFor(DomainSession session, Guid userId) =>
        userId == session.InitiatorOrganizationUserId
            ? session.InitiatorInstallationId : session.TargetInstallationId;

    private static void ValidateStart(StartAgentCoordinationRequest request)
    {
        if (request.TargetOrganizationUserId == Guid.Empty || request.SourceConversationId == Guid.Empty ||
            request.SourceChatTurnId == Guid.Empty || request.SourceMessageId == Guid.Empty)
            throw new ArgumentException("Coordination target and source identities are required.");
        if (string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Objective) ||
            string.IsNullOrWhiteSpace(request.InitialMessage) || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("Coordination subject, objective, initial message, and idempotency key are required.");
        if (request.SuccessCriteria.Count == 0 || request.SuccessCriteria.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("At least one success criterion is required.");
        ValidateArtifact(request.Artifact);
    }

    private static void ValidateWorkStart(StartWorkItemCoordinationRequest request)
    {
        if (request.TargetOrganizationUserId == Guid.Empty || request.BoardId == Guid.Empty ||
            request.ItemId == Guid.Empty || request.SprintExecutionId == Guid.Empty ||
            request.StageExecutionId == Guid.Empty || request.AssignmentRevision <= 0)
            throw new ArgumentException("Work coordination target and source identities are required.");
        if (string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Objective) ||
            string.IsNullOrWhiteSpace(request.InitialMessage) || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            request.SuccessCriteria.Count == 0 || request.SuccessCriteria.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Work coordination content and success criteria are required.");
        ValidateArtifact(request.Artifact);
    }

    private static void ValidateBoardStart(StartBoardCoordinationRequest request)
    {
        if (request.TargetOrganizationUserId == Guid.Empty || request.BoardId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Objective) ||
            string.IsNullOrWhiteSpace(request.InitialMessage) || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            request.SuccessCriteria.Count == 0 || request.SuccessCriteria.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Board coordination target, board, content, and success criteria are required.");
        ValidateArtifact(request.Artifact);
    }

    private void AppendWorkCompletionComment(DomainSession session, string summary)
    {
        if (session.SourceKind != "WorkItem" || !session.SourceWorkItemId.HasValue)
            return;
        var digest = session.Turns.OrderByDescending(x => x.Ordinal)
            .Select(x => x.ArtifactDigest).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        AppendWorkComment(session, "ArchitectureSupportCompleted", summary, digest);
    }

    private void AppendWorkComment(DomainSession session, string kind, string body, string? artifactDigest)
    {
        if (!session.SourceWorkItemId.HasValue)
            return;
        db.WorkItemComments.Add(new WorkItemComment
        {
            Id = Guid.NewGuid(), OrganizationId = session.OrganizationId,
            WorkItemId = session.SourceWorkItemId.Value,
            AuthorKind = GrantSubjectKind.AutomationIdentity,
            AuthorSubjectId = session.Id, AuthorDisplayName = "C-Sweet coordination",
            Body = body, Kind = kind,
            CoordinationSessionId = session.Id, CausationId = session.Id.ToString("D"),
            ArtifactDigest = artifactDigest,
            IdempotencyKey = $"coordination:{session.Id:N}:{kind}:revision:{session.Revision}", CreatedAt = DateTimeOffset.UtcNow
        });
    }

    /// <summary>The team member who gives design guidance: Architect on software teams, Technical Director on game teams.</summary>
    internal static bool IsTechnicalLeadRole(string role) =>
        RoleContains(role, "Architect") || RoleContains(role, "Technical Director");

    /// <summary>The implementing role; the caller still requires the exact stage assignee.</summary>
    internal static bool IsImplementerRole(string role) =>
        RoleContains(role, "Developer") || RoleContains(role, "Engineer");

    private static bool RoleContains(string role, string value) =>
        role.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static void ValidateResponse(RespondToAgentCoordinationRequest request)
    {
        if (request.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(request.Content) ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("Coordination session, content, and idempotency key are required.");
        if (request.Disposition is not (AgentCoordinationDispositions.Continue or
            AgentCoordinationDispositions.Completed or AgentCoordinationDispositions.Blocked))
            throw new ArgumentException("Disposition must be Continue, Completed, or Blocked.");
        ValidateArtifact(request.Artifact);
    }

    private async Task ValidateProfileArtifactAsync(DomainSession session,
        AgentCoordinationArtifactSubmission? artifact, CancellationToken token)
    {
        if (artifact is null) return;
        var definition = await ProfileArtifactMetadata.ReadDefinitionAsync(
            db, session.OrganizationId, session.WorkstreamId, token);
        if (definition is null) return;
        using var profile = JsonDocument.Parse(definition);
        ProfileArtifactMetadata.ValidatePayload(profile.RootElement, artifact.Type, artifact.SchemaVersion, artifact.Payload);
    }

    private static bool SameArtifact(DomainTurn turn, AgentCoordinationArtifactSubmission? artifact)
    {
        // A revised proposal or another page is substantive progress even when its
        // acknowledgement is unchanged. Formatting alone must not bypass loop detection.
        if (artifact is null) return turn.ArtifactType is null;
        return turn.ArtifactType == artifact.Type.Trim() &&
            turn.ArtifactSchemaVersion == artifact.SchemaVersion.Trim() &&
            turn.ArtifactKey == artifact.Key.Trim() &&
            turn.ArtifactPageOrdinal == artifact.PageOrdinal &&
            turn.ArtifactIsFinalPage == artifact.IsFinalPage &&
            turn.ArtifactPayloadJson is not null &&
            System.Text.Json.Nodes.JsonNode.DeepEquals(
                System.Text.Json.Nodes.JsonNode.Parse(turn.ArtifactPayloadJson),
                System.Text.Json.Nodes.JsonNode.Parse(artifact.Payload.GetRawText()));
    }

    private static void ApplyArtifact(DomainTurn turn, AgentCoordinationArtifactSubmission? artifact)
    {
        if (artifact is null) return;
        ValidateArtifact(artifact);
        var payload = artifact.Payload.GetRawText();
        turn.ArtifactType = artifact.Type.Trim();
        turn.ArtifactSchemaVersion = artifact.SchemaVersion.Trim();
        turn.ArtifactKey = artifact.Key.Trim();
        turn.ArtifactPageOrdinal = artifact.PageOrdinal;
        turn.ArtifactIsFinalPage = artifact.IsFinalPage;
        turn.ArtifactPayloadJson = payload;
        turn.ArtifactDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static AgentCoordinationArtifact? MapArtifact(DomainTurn turn) =>
        turn.ArtifactType is null || turn.ArtifactSchemaVersion is null || turn.ArtifactKey is null ||
        turn.ArtifactPageOrdinal is null || turn.ArtifactIsFinalPage is null ||
        turn.ArtifactPayloadJson is null || turn.ArtifactDigest is null
            ? null
            : new AgentCoordinationArtifact(
                turn.ArtifactType, turn.ArtifactSchemaVersion, turn.ArtifactKey,
                turn.ArtifactPageOrdinal.Value, turn.ArtifactIsFinalPage.Value,
                JsonDocument.Parse(turn.ArtifactPayloadJson).RootElement.Clone(), turn.ArtifactDigest);

    private static void ValidateArtifact(AgentCoordinationArtifactSubmission? artifact)
    {
        if (artifact is null) return;
        if (string.IsNullOrWhiteSpace(artifact.Type) || artifact.Type.Length > 200 ||
            string.IsNullOrWhiteSpace(artifact.SchemaVersion) || artifact.SchemaVersion.Length > 50 ||
            string.IsNullOrWhiteSpace(artifact.Key) || artifact.Key.Length > 500 ||
            artifact.PageOrdinal < 0 || artifact.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new ArgumentException("The coordination artifact metadata is invalid.");
        if (!artifact.FitsPayloadLimit())
            throw new ArgumentException($"A coordination artifact cannot exceed {AgentCoordinationArtifactSubmission.MaximumPayloadBytes} UTF-8 bytes.");
    }
}
