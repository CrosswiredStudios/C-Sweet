using CSweet.Agent.SDK;
using CSweet.Application.Communications;
using CSweet.Application.Core;
using CSweet.Contracts.Core;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Communications;

public sealed class ProjectStatusCooldownException(DateTimeOffset nextRequestAt)
    : InvalidOperationException("Wait one minute between project status requests.")
{
    public DateTimeOffset NextRequestAt { get; } = nextRequestAt;
}

/// <summary>Project status is a view of the viewer's own direct turns, never a publication grant.</summary>
public sealed class ProjectStatusService(CSweetDbContext db, ICommunicationHubService hub, IChatTurnService turns)
{
    private const string Request = CommunicationProviderKeys.ProjectStatusRequest;
    private const string Reply = CommunicationProviderKeys.ProjectStatusReply;

    private static IQueryable<OrganizationUser> Leads(CSweetDbContext db, Guid org) =>
        db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == org && u.IsActive && u.ArchivedAt == null &&
            u.EmployeeType == EmployeeType.Agent && db.AgentInstallations.Any(i => i.Id == u.AgentInstallationId &&
                i.BusinessId == org.ToString() && i.IsEnabled && i.RevisionStatus == PluginRevisionStatus.Active &&
                i.SetupState == PluginSetupState.Ready));

    private static IQueryable<Conversation> Direct(CSweetDbContext db, OrganizationUser human) =>
        db.CoreConversations.AsNoTracking().Where(c => c.OrganizationId == human.OrganizationId &&
            c.Kind == ConversationKind.DirectHumanAgent && c.IsPrivate && c.ArchivedAt == null && c.MergedIntoConversationId == null &&
            c.Participants.Count(p => p.LeftAt == null) == 2 &&
            c.Participants.Any(p => p.LeftAt == null && p.OrganizationUserId == human.Id) &&
            c.Participants.Any(p => p.LeftAt == null && p.OrganizationUserId == c.AgentOrganizationUserId));

    public async Task<Guid?> RequestAsync(Guid org, Guid project, Guid applicationUser, RequestProjectStatus input, CancellationToken token)
    {
        var human = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u => u.OrganizationId == org &&
            u.ApplicationUserId == applicationUser && u.IsActive && u.ArchivedAt == null && u.EmployeeType == EmployeeType.Human, token);
        if (human is null || input.RequestId == Guid.Empty || !await Leads(db, org).AnyAsync(u => u.Id == input.ManagerId, token))
            return null;
        var name = await ArtifactDocumentService.AccessibleProjects(db, human).Where(p => p.Id == project &&
            p.AccountableManagerOrganizationUserId == input.ManagerId).Select(p => p.Name).SingleOrDefaultAsync(token);
        if (name is null) return null;
        var room = await Direct(db, human).Where(c => c.AgentOrganizationUserId == input.ManagerId)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(token);
        room ??= (await hub.CreateAsync(org, human.Id, new(null, null, true, true, [input.ManagerId]), token)).Chat?.Id;
        if (room is null) return null;
        var started = await turns.StartForAgentAsync(org, room.Value, input.ManagerId,
            $"How is {name} going? Please give me one short sentence on progress and the most important blocker or next step.",
            human.Id, Request, project.ToString("D"), $"project-status:{human.Id:N}:{project:N}:{input.RequestId:N}",
            cancellationToken: token);
        return started?.Turn.Id;
    }

    // Also called for retries from Communications. The caller holds the participant lock through SaveChanges.
    internal static async Task CheckRequestAsync(CSweetDbContext db, Guid org, Guid chat, Guid lead, Guid? sender,
        string? channel, CancellationToken token)
    {
        var human = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == sender &&
            u.OrganizationId == org && u.IsActive && u.ArchivedAt == null && u.EmployeeType == EmployeeType.Human, token);
        if (human is null || !Guid.TryParseExact(channel, "D", out var project) ||
            !await Direct(db, human).AnyAsync(c => c.Id == chat && c.AgentOrganizationUserId == lead, token) ||
            !await Leads(db, org).AnyAsync(u => u.Id == lead, token) ||
            !await ArtifactDocumentService.AccessibleProjects(db, human).AnyAsync(p => p.Id == project &&
                p.AccountableManagerOrganizationUserId == lead, token))
            throw new InvalidOperationException("The manager or project is unavailable.");
        var last = await db.ChatTurns.AsNoTracking().Where(t => t.OrganizationId == org && t.ConversationId == chat &&
            t.TargetAgentOrganizationUserId == lead && t.UserMessage!.SenderOrganizationUserId == sender &&
            (t.UserMessage.SourceProvider == Request && t.UserMessage.SourceChannelExternalId == channel ||
             t.AssistantMessage!.SourceProvider == Reply && t.AssistantMessage.SourceChannelExternalId == channel))
            .MaxAsync(t => (DateTimeOffset?)t.CreatedAt, token);
        if (last?.AddMinutes(1) is { } next && next > DateTimeOffset.UtcNow)
            throw new ProjectStatusCooldownException(next);
    }

    internal static async Task<ProjectStatusContext?> ReadScopeAsync(CSweetDbContext db, OrganizationUser human, Guid chat,
        Guid lead, ConversationMessage message, Guid[]? retainedProjects, Guid[]? retainedBoards, CancellationToken token)
    {
        var requested = message.SourceProvider == Request;
        if (human.EmployeeType != EmployeeType.Human || message.SenderOrganizationUserId != human.Id ||
            !await Direct(db, human).AnyAsync(c => c.Id == chat && c.AgentOrganizationUserId == lead, token)) return null;
        var query = ArtifactDocumentService.AccessibleProjects(db, human).Where(p => p.AccountableManagerOrganizationUserId == lead);
        if (requested)
        {
            if (!Guid.TryParseExact(message.SourceChannelExternalId, "D", out var id)) return null;
            query = query.Where(p => p.Id == id);
        }
        if (retainedProjects is not null) query = query.Where(p => retainedProjects.Contains(p.Id));
        var projects = await query.OrderBy(p => p.Id).Select(p => new { p.Id, p.Name }).Take(33).ToArrayAsync(token);
        if (projects.Length is 0 or > 32) return null;
        var ids = projects.Select(p => p.Id).ToArray();
        var boards = db.WorkBoards.AsNoTracking().Where(b => b.OrganizationId == human.OrganizationId &&
            b.WorkstreamId.HasValue && ids.Contains(b.WorkstreamId.Value) && b.ArchivedAt == null && b.Kind == WorkBoardKind.Standard);
        if (retainedBoards is not null) boards = boards.Where(b => retainedBoards.Contains(b.Id));
        var allowed = await ProjectBoardAccess.ReadBoardPermissionsAsync(db, human, token);
        var visible = (await boards.OrderBy(b => b.Id).Select(b => new { b.Id, b.WorkstreamId }).ToArrayAsync(token))
            .Where(b => allowed(b.Id, WorkBoardActions.Read) && allowed(b.Id, WorkItemActions.Read) && allowed(b.Id, WorkSprintActions.Read))
            .ToLookup(b => b.WorkstreamId, b => b.Id);
        return new(requested, projects.Select(p => new ProjectStatusTarget(p.Id, p.Name, visible[p.Id].Take(4).ToArray())).ToArray());
    }

    public static async Task TagReplyAsync(CSweetDbContext db, ChatTurn turn, ConversationMessage message,
        Guid projectId, CancellationToken token)
    {
        var source = turn.UserMessage ?? await db.CoreConversationMessages.SingleAsync(m => m.Id == turn.UserMessageId, token);
        if (source.SourceProvider is not (Request or CommunicationProviderKeys.InApp or "InApp") ||
            source.SourceProvider == Request && source.SourceChannelExternalId != projectId.ToString("D") ||
            source.ConversationId != turn.ConversationId || message.ConversationId != turn.ConversationId ||
            message.Role != ConversationRole.Assistant || message.SenderOrganizationUserId != turn.TargetAgentOrganizationUserId ||
            !ProjectStatusContext.IsSummary(message.Content)) return;
        var human = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u => u.OrganizationId == turn.OrganizationId &&
            u.Id == source.SenderOrganizationUserId && u.IsActive && u.ArchivedAt == null && u.EmployeeType == EmployeeType.Human, token);
        if (human is null || !await Direct(db, human).AnyAsync(c => c.Id == turn.ConversationId &&
                c.AgentOrganizationUserId == turn.TargetAgentOrganizationUserId, token) ||
            !await ArtifactDocumentService.AccessibleProjects(db, human).AnyAsync(p => p.Id == projectId &&
                p.AccountableManagerOrganizationUserId == turn.TargetAgentOrganizationUserId, token)) return;
        message.SourceProvider = Reply;
        message.SourceChannelExternalId = projectId.ToString("D");
    }

    public static async Task PopulateAsync(CSweetDbContext db, OrganizationUser actor, List<ProjectPortfolioItem> projects,
        CancellationToken token)
    {
        if (actor.EmployeeType != EmployeeType.Human || !actor.IsActive || actor.ArchivedAt != null || projects.Count == 0) return;
        var managers = projects.Select(p => p.AccountableManagerOrganizationUserId).OfType<Guid>().ToArray();
        var eligible = await Leads(db, actor.OrganizationId).Where(u => managers.Contains(u.Id)).Select(u => u.Id).ToArrayAsync(token);
        if (eligible.Length == 0) return;
        var channels = projects.Select(p => p.Id.ToString("D")).ToArray();
        var owned = from t in db.ChatTurns.AsNoTracking()
                    join c in Direct(db, actor) on t.ConversationId equals c.Id
                    where t.OrganizationId == actor.OrganizationId && t.TargetAgentOrganizationUserId == c.AgentOrganizationUserId &&
                        eligible.Contains(t.TargetAgentOrganizationUserId) && t.MemoryErasedAt == null &&
                        t.UserMessage!.SenderOrganizationUserId == actor.Id && t.UserMessage.ConversationId == c.Id &&
                        !db.MemorySourceInvalidations.Any(i => i.SourceMessageId == t.UserMessageId)
                    select t;
        // Bound both reads by project. A failed or cancelled refresh never displaces a good answer.
        var requests = await owned.Where(t => t.UserMessage!.SourceProvider == Request &&
                channels.Contains(t.UserMessage.SourceChannelExternalId!))
            .GroupBy(t => new { t.UserMessage!.SourceChannelExternalId, t.TargetAgentOrganizationUserId })
            .Select(g => g.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
                .Select(t => new { t.Id, t.ConversationId, t.CreatedAt, t.Status, t.TargetAgentOrganizationUserId,
                    t.UserMessage!.SourceChannelExternalId }).First()).ToListAsync(token);
        var replies = await owned.Where(t => (t.Status == ChatTurnStatus.Completed || t.Status == ChatTurnStatus.CompletedWithWarnings) &&
                t.ErrorCode == null && t.AssistantMessage!.SourceProvider == Reply && t.AssistantMessage.ChatTurnId == t.Id &&
                t.AssistantMessage.ConversationId == t.ConversationId && t.AssistantMessage.Role == ConversationRole.Assistant &&
                t.AssistantMessage.SenderOrganizationUserId == t.TargetAgentOrganizationUserId &&
                channels.Contains(t.AssistantMessage.SourceChannelExternalId!) &&
                !db.MemorySourceInvalidations.Any(i => i.SourceMessageId == t.AssistantMessageId))
            .GroupBy(t => new { t.AssistantMessage!.SourceChannelExternalId, t.TargetAgentOrganizationUserId })
            .Select(g => g.OrderByDescending(t => t.AssistantMessage!.CreatedAt).ThenByDescending(t => t.AssistantMessage!.Sequence)
                .Select(t => new { t.Id, t.ConversationId, t.CreatedAt, t.TargetAgentOrganizationUserId, t.AssistantMessageId,
                    t.AssistantMessage!.SourceChannelExternalId, t.AssistantMessage.Content, Published = t.AssistantMessage.CreatedAt }).First())
            .ToListAsync(token);
        for (var index = 0; index < projects.Count; index++)
        {
            var project = projects[index];
            if (project.AccountableManagerOrganizationUserId is not Guid manager || !eligible.Contains(manager)) continue;
            var channel = project.Id.ToString("D");
            var request = requests.FirstOrDefault(r => r.SourceChannelExternalId == channel && r.TargetAgentOrganizationUserId == manager);
            var reply = replies.FirstOrDefault(r => r.SourceChannelExternalId == channel && r.TargetAgentOrganizationUserId == manager);
            var pending = request is not null && request.Status is not (ChatTurnStatus.Completed or ChatTurnStatus.CompletedWithWarnings
                or ChatTurnStatus.Cancelled or ChatTurnStatus.Failed);
            var newerRequest = request != null && (reply == null || request.CreatedAt > reply.CreatedAt);
            var latest = project.LatestLeadUpdate;
            var useReply = reply != null && (latest == null || reply.Published > latest.PublishedAt);
            if (useReply) latest = new(new(project.Id, reply!.Content), manager, project.AccountableManagerName ?? "", reply.Published);
            projects[index] = project with
            {
                LatestLeadUpdate = latest,
                StatusChat = new(request?.ConversationId ?? reply?.ConversationId, useReply ? reply!.AssistantMessageId : null,
                    pending, newerRequest && !pending && request!.Status != ChatTurnStatus.Cancelled,
                    (newerRequest ? request!.CreatedAt : reply?.CreatedAt)?.AddMinutes(1))
            };
        }
    }
}
