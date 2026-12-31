using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.Communications;
using CSweet.Infrastructure.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Wire = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.Core;

public sealed partial class ProjectHealthService
{
    private static Wire.PersonalTodoWorkContext? ContextOf(WorkTask? task)
    {
        if (task?.PersonalWorkContextJson is not { } json) return null;
        try { return JsonSerializer.Deserialize<Wire.PersonalTodoWorkContext>(json, Json); }
        catch (JsonException) { return null; }
    }

    // Only a direct source record can supply a target. A related decision is evidence,
    // never authority to answer that decision through a second channel.
    private async Task<IncidentDecisionTarget?> DecisionTargetAsync(ProjectIncident incident, WorkTask? ticket,
        CancellationToken token)
    {
        if (incident.Status != "Open") return null;
        var source = IncidentSource(incident.Fingerprint, "ticket");
        if (ticket is not null)
        {
            if (source != null && source != ticket.Id || ticket.ArchivedAt.HasValue ||
                ticket.Status is WorkTaskStatus.Cancelled or WorkTaskStatus.Completed ||
                ticket.OrganizationId != incident.OrganizationId || ticket.RequiresApproval ||
                !await db.WorkBoards.AsNoTracking().AnyAsync(b => b.Id == ticket.BoardId &&
                    b.OrganizationId == incident.OrganizationId && b.WorkstreamId == incident.WorkstreamId &&
                    b.Kind != WorkBoardKind.Personal && b.OwnerOrganizationUserId == null && b.ArchivedAt == null, token))
                return null;
            // A native input request, approval or governance question has its own answer path.
            if (ticket.WaitingDependencyJson != null || ContextOf(ticket)?.DecisionId != null) return null;
            if (ticket.WaitingOnOrganizationUserId is Guid person)
            {
                if (string.IsNullOrWhiteSpace(ticket.WaitingReason) ||
                    !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(u => u.Id == person &&
                        u.OrganizationId == incident.OrganizationId && u.EmployeeType == EmployeeType.Human &&
                        u.IsActive && u.ArchivedAt == null, token)) return null;
                return new("work-item", ticket.Id, ticket.Revision, ProjectHealthReader.Safe(ticket.WaitingReason),
                    "owner-direction", person);
            }
            // Managers may ask for clarification about this exact unresolved requirement.
            // They cannot turn a denied operation into an approval or substitute a different task.
            if (ticket.Status is WorkTaskStatus.Failed or WorkTaskStatus.Blocked &&
                !string.IsNullOrWhiteSpace(ticket.BlockReason))
                return new("work-item", ticket.Id, ticket.Revision, ProjectHealthReader.Safe(ticket.BlockReason), "clarification");
            return null;
        }
        if (source.HasValue || incident.AffectedWorkItemId.HasValue) return null;
        if (IncidentSource(incident.Fingerprint, "coordination") is Guid sessionId)
        {
            var session = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(x =>
                x.OrganizationId == incident.OrganizationId && x.WorkstreamId == incident.WorkstreamId &&
                x.Id == sessionId, token);
            if (session is { SourceKind: "Board", SourceBoardId: Guid board, SourceWorkItemId: null,
                    Status: CSweet.Domain.Communications.AgentCoordinationStatus.Blocked } &&
                !string.IsNullOrWhiteSpace(session.Subject) &&
                await db.WorkBoards.AnyAsync(b => b.Id == board && b.WorkstreamId == incident.WorkstreamId &&
                    b.OrganizationId == incident.OrganizationId && b.Kind != WorkBoardKind.Personal && b.ArchivedAt == null, token))
                return new("coordination", session.Id, session.Revision, ProjectHealthReader.Safe(session.Subject), "clarification");
        }
        return null;
    }

    private static bool MatchesTarget(IncidentOwnerReport report, IncidentCurrentState current) =>
        report.SourceHash == current.Hash && current.DecisionTarget is { } target && report.DecisionTarget == target;

    internal async Task<bool> CurrentAuthorityAsync(ProjectIncident incident, Guid reporterId, CancellationToken token)
    {
        var recipient = incident.CurrentRecipientId;
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x => x.Id == recipient &&
                x.OrganizationId == incident.OrganizationId && x.EmployeeType == EmployeeType.Human && x.IsActive &&
                x.ArchivedAt == null && x.PermissionLevel >= OrganizationPermissionLevel.Manager, token) ||
            !await CanReadAsync(incident.OrganizationId, recipient, incident.WorkstreamId, incident, token) ||
            !await CanReadAsync(incident.OrganizationId, reporterId, incident.WorkstreamId, incident, token)) return false;
        var reporter = await db.CoreOrganizationUsers.AsNoTracking().Include(x => x.AgentInstallation)!.ThenInclude(x => x!.Grant)
            .SingleOrDefaultAsync(x => x.Id == reporterId && x.OrganizationId == incident.OrganizationId &&
                x.IsActive && x.ArchivedAt == null, token);
        if (reporter?.AgentInstallation is not { IsEnabled: true, RevisionStatus: PluginRevisionStatus.Active, Grant: { } grant }) return false;
        var capabilities = Deserialize<string>(grant.RequiredCapabilitiesJson);
        return capabilities.Contains(ProjectHealthCapabilities.Presentation) && capabilities.Contains(ProjectHealthCapabilities.Resolution);
    }

    // A reminder already assessed by its monitoring manager waits on the project's
    // evidence checks. This also recognizes the state persisted by older releases.
    private static readonly System.Linq.Expressions.Expression<Func<ProjectIncident, bool>> MonitoringReminder =
        x => x.Status == "Open" && x.AffectedWorkItemId != null && x.CurrentRecipientId == x.ProducerEmployeeId &&
             x.Disposition == IncidentDispositions.Investigating && x.EscalateAt == null && x.ReviewAt == null;
    private static readonly Func<ProjectIncident, bool> IsMonitoringReminder = MonitoringReminder.Compile();

    // A personal reminder is never evidence that the owner has a decision to make.
    private async Task<bool> ReviewReminderAsync(ProjectIncident incident, CancellationToken token)
    {
        if (incident.Status != "Open" || incident.AffectedWorkItemId is not Guid id ||
            !await db.CoreWorkTasks.AsNoTracking().AnyAsync(t => t.Id == id && t.OrganizationId == incident.OrganizationId &&
                t.Board != null && t.Board.Kind == WorkBoardKind.Personal &&
                t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled, token)) return false;
        var manager = incident.ProducerEmployeeId;
        if (!await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(u => u.Id == manager && u.IsActive &&
                u.OrganizationId == incident.OrganizationId && u.AgentInstallationId != null, token)) return false;
        await WithdrawIncidentAttentionAsync(incident, token);
        var handoff = incident.CurrentRecipientId != manager;
        incident.CurrentRecipientId = manager;
        incident.Disposition = IncidentDispositions.Investigating;
        incident.ReviewAt = null;
        incident.EscalateAt = handoff ? clock.GetUtcNow().Add(Threshold) : null;
        incident.MissingEvidence = "Check whether the reminder tracks an accepted result or needs a separate follow-up. Verify the original work link.";
        incident.RecommendedAction = "Check the linked work and keep any independent review assigned. Do not repeat completed work.";
        incident.Revision++;
        // The incoming assessment can itself say Escalate. Only a change of
        // responsibility warrants another delivery, regardless of that wording.
        await NotifyAsync(incident, token, wakeAgent: handoff);
        return true;
    }

    private async Task<bool> HasAnsweredReportAsync(ProjectIncident incident, CancellationToken token)
    {
        var key = $"incident-choice:{incident.Id:N}:{incident.ReportRevision}:{incident.CurrentRecipientId:N}";
        return await db.ExecutiveDecisions.AsNoTracking().AnyAsync(x => x.OrganizationId == incident.OrganizationId &&
            x.Status == ExecutiveDecisionStatus.Answered && x.IdempotencyKey == key, token);
    }

    private async Task<bool> CurrentAppliedDirectionAsync(ProjectIncident incident, Guid actor,
        IncidentDecisionChoice binding, CancellationToken token) =>
        incident.Status == "Open" && incident.ReporterOrganizationUserId == actor &&
        incident.ReportRevision == binding.ReportRevision + 1 && incident.ResolutionOutcome != null &&
        OwnerReport(incident) is { RequiresOwnerInput: false } applied &&
        applied.SourceHash == (await CurrentIncidentStateAsync(incident, token)).Hash &&
        await CurrentAuthorityAsync(incident, actor, token) && await HasCurrentIncidentFailureAsync(incident, token);

    // An applied answer has no menu. Only a separate, still assigned commitment
    // created by the original turn may record further work against that direction.
    private async Task<bool> CanRecordFollowUpAsync(ProjectIncident incident, Guid actor, ExecutiveDecision decision,
        IncidentDecisionChoice binding, string key, CancellationToken token)
    {
        var parts = key.Split(':');
        if (parts.Length != 4 || parts[0] != "resolution-followup" ||
            parts[1] != decision.Id.ToString("N") || !Guid.TryParseExact(parts[2], "N", out var itemId) ||
            !long.TryParse(parts[3], out var revision) || decision.NextChatTurnId is not Guid turn ||
            ExecutiveDecisionService.RecordedIncidentOutcome(decision) == null ||
            !await CurrentAppliedDirectionAsync(incident, actor, binding, token)) return false;
        var correlation = $"{ManagerIncidentCoordinator.PersonalCommitmentPrefix}{decision.Id:N}:{turn:N}";
        var item = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == itemId &&
            x.OrganizationId == incident.OrganizationId && x.AssignedEmployeeId == actor && x.Revision == revision &&
            x.ArchivedAt == null && x.Status != WorkTaskStatus.Completed && x.Status != WorkTaskStatus.Cancelled &&
            x.Board != null && x.Board.Kind == WorkBoardKind.Personal && x.Board.OwnerOrganizationUserId == actor &&
            x.Board.ArchivedAt == null && x.CorrelationId == correlation && x.SourceConversationId == decision.ConversationId &&
            db.ChatTurns.Any(t => t.Id == turn && t.OrganizationId == incident.OrganizationId &&
                t.TargetAgentOrganizationUserId == actor && t.UserMessageId == x.SourceMessageId), token);
        return ContextOf(item)?.WorkstreamId == incident.WorkstreamId;
    }

    private static IncidentOwnerReport ManagerReview(string hash) =>
        new("The team needs to check the affected work",
            "The team could not confirm which part of the work needs a decision. No action is needed from you.",
            "The original problem is still tracked.",
            "The manager will check the source and link any missing requirement before asking for a decision.",
            [], "", hash) { RequiresOwnerInput = false };
}
