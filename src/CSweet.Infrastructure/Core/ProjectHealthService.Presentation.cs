using System.Text.RegularExpressions;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class ProjectHealthService
{
    private const string OutdatedReportNotice = "\n\nProject records have changed since this report. Review the current work while the manager refreshes the resolution choices.";
    internal sealed record IncidentPresentation(string Title, string Summary, string Recovery, string NextStep, string Link, string LinkLabel)
    {
        public string Description => $"{Summary}\n\nRecovery: {Recovery}\n\nNext step: {NextStep}";
        public string Markdown => $"**{Title}**\n\n{Summary}\n\n**Recovery:** {Recovery}\n\n**Next step:** {NextStep}\n\n[{LinkLabel}]({Link})";
    }

    // Owner copy is a bounded projection of current operational state. Raw evidence, model
    // chunks and management routing history remain in diagnostics, never in the chat summary.
    internal async Task<IncidentPresentation> PresentAsync(ProjectIncident incident, CancellationToken token)
    {
        var project = await db.Workstreams.AsNoTracking().SingleAsync(x => x.Id == incident.WorkstreamId && x.OrganizationId == incident.OrganizationId, token);
        var projectName = Display(project.Name);
        var link = $"/organizations/{incident.OrganizationId}/projects/{project.Id}";
        var destination = await ResolveWorkItemDestinationAsync(incident, token);
        AgentCoordinationSession? session = null;
        AgentWorkItem? work = null;
        if (IncidentSource(incident.Fingerprint, "coordination") is { } sessionId)
            session = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sessionId &&
                x.OrganizationId == incident.OrganizationId && x.WorkstreamId == project.Id, token);
        if (session is not null)
        {
            var correlation = session.Id.ToString("D");
            work = await db.AgentWorkItems.AsNoTracking().Where(x => x.OrganizationId == incident.OrganizationId.ToString() &&
                x.SourceType == "agent-coordination" && x.CorrelationId == correlation)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(token);
            link = $"/organizations/{incident.OrganizationId}/communications/{session.ConversationId}?perspective={session.InitiatorOrganizationUserId}&collaboration={session.Id}";
        }
        else if (IncidentSource(incident.Fingerprint, "work") is { } workId)
            work = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workId && x.OrganizationId == incident.OrganizationId.ToString(), token);
        else if (IncidentSource(incident.Fingerprint, "chat") is { } sourceTurn)
            work = await db.AgentWorkItems.AsNoTracking().Where(x => x.OrganizationId == incident.OrganizationId.ToString() &&
                x.SourceType == "chat-turn" && x.SourceId == sourceTurn.ToString()).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(token);

        var label = session is null ? "Open project" : "Review collaboration";
        if (incident.Status == "Resolved" && Deserialize<CSweet.Agent.SDK.ProjectDiagnosticEvidence>(incident.EvidenceJson)
            .FirstOrDefault(e => e.Kind == "PlanningReplacement") is { } confirmation)
        {
            var retry = await db.AgentCoordinationSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == confirmation.SourceId &&
                x.OrganizationId == incident.OrganizationId && x.WorkstreamId == project.Id, token);
            if (retry != null)
            {
                link = $"/organizations/{incident.OrganizationId}/communications/{retry.ConversationId}?perspective={retry.InitiatorOrganizationUserId}&collaboration={retry.Id}";
                label = "Review successful retry";
            }
            return new($"{projectName}: planning retry succeeded", "The original attempt stopped. The specialist returned a final proposal on the replacement attempt.",
                "The planning owner can review the returned proposal.", "Sprint approval and execution remain separate steps.", link, label);
        }
        if (incident.Status == "Resolved")
            return new($"{projectName}: blocker cleared", session is null ? "The recorded blocker has cleared." :
                session.Status == AgentCoordinationStatus.Cancelled ? "The affected collaboration was cancelled." : "The affected collaboration completed.",
                "Confirmed from the current work records.", "No action is needed for this incident.", destination?.Link ?? link, destination?.Label ?? label);

        var subject = session is null ? Display(incident.Reason) : Display(session.Subject);
        var summary = session is null ? ProjectHealthReader.Safe(incident.Reason + ". " + incident.Facts.Split('\n').FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))) : $"The collaboration “{subject}” has not completed.";
        var next = session is null ? "Open the project, review the blocked work, and resolve its recorded dependency before retrying." :
            "Open the collaboration, review the failed step, then choose Retry collaboration when its cause is addressed. The existing transcript is preserved.";
        var recovery = "No recovery action has been recorded.";
        if (incident.AffectedWorkItemId is { } affectedId && IncidentSource(incident.Fingerprint, "stage") is null)
        {
            var affected = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == affectedId && x.OrganizationId == incident.OrganizationId, token);
            if (affected is not null && db.HealthProjectForTask(affected) == project.Id)
            {
                summary = $"{Display(affected.Title)} is {affected.Status.ToString().ToLowerInvariant()}. " +
                    ProjectHealthReader.Safe(affected.BlockReason ?? affected.WaitingReason ?? affected.ResultSummary ?? incident.Reason);
                var decisions = await db.WorkstreamDecisions.AsNoTracking().Where(x => x.OrganizationId == incident.OrganizationId &&
                    x.WorkstreamId == project.Id && x.Status != "Superseded" && x.Status != "Cancelled").Select(x => x.Status).Take(20).ToArrayAsync(token);
                if (decisions.Length > 0)
                    summary += $" Related project questions: {decisions.Count(x => x == "Decided")} decided; {decisions.Count(x => x == "Pending")} pending. A recorded decision alone does not confirm that the affected work or accepted document has been updated.";
                next = !string.IsNullOrWhiteSpace(incident.RecommendedAction) && !incident.RecommendedAction.StartsWith("My responsibility", StringComparison.Ordinal) &&
                    !incident.RecommendedAction.StartsWith("Inspect the correlated failure", StringComparison.Ordinal)
                    ? ProjectHealthReader.Safe(incident.RecommendedAction)
                    : "Open the affected item. Have the accountable manager reconcile the recorded direction with the affected work and its accepted documents, then resume only the work whose dependencies are satisfied.";
            }
        }
        if (IncidentSource(incident.Fingerprint, "stage") is { } stageId)
        {
            var stage = await db.WorkStageExecutions.AsNoTracking().Include(x => x.ItemExecution)!.ThenInclude(x => x!.WorkItem)
                .SingleOrDefaultAsync(x => x.Id == stageId && x.ItemExecution != null &&
                    x.ItemExecution.WorkItem != null && x.ItemExecution.WorkItem.OrganizationId == incident.OrganizationId, token);
            if (stage?.ItemExecution?.WorkItem is { } ticket && db.HealthProjectForTask(ticket) == project.Id)
            {
                summary = $"{Display(ticket.Identifier ?? ticket.Title)}: {Display(stage.StageKey)} is {stage.Status.ToString().ToLowerInvariant()}. " +
                    await StageBlockerTextAsync(stage.Id, stage.LastError ?? stage.LastSummary ?? "The stage has not completed.", token);
                if (await DeliveryDependencyStatusAsync(incident, token) is { } dependencyStatus)
                    summary += " " + dependencyStatus.Detail;
                next = stage.LastError == "The author has not delivered an exact artifact revision."
                    ? "The accountable manager needs the author to deliver the exact document revision, then retry its quality review. Approving unrelated work does not clear this blocker."
                    : "Have the accountable manager address the recorded stage blocker, then retry the affected ticket.";
            }
        }
        if (IncidentSource(incident.Fingerprint, "dependency-wait") is { } waitingId)
        {
            var waiting = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == waitingId &&
                x.OrganizationId == incident.OrganizationId, token);
            summary = $"{Display(waiting?.Title ?? "Planning")} still reports waiting although its recorded dependency has cleared.";
            next = "Have the accountable manager re-read staffing and planning, then requeue the existing commitment. Repeating the wait does not confirm progress.";
        }
        if (work is not null)
        {
            var run = await db.AgentRunLogs.AsNoTracking().Where(x => x.OrganizationId == incident.OrganizationId &&
                x.AgentWorkItemId == work.Id && x.ProviderStartedAt != null).OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(token);
            var providerName = run is null ? null : await db.LlmProviderProfiles.AsNoTracking().Where(x => x.Id == run.ProviderProfileId)
                .Select(x => x.Name).SingleOrDefaultAsync(token);
            var provider = providerName is null ? "the model provider" : Display(providerName);
            var code = FailureCode(work.LastError);
            var interrupted = work.LastError == MemoryRuntimeResetRequiredException.SafeMessage;
            if (work.SourceType == "chat-turn" && Guid.TryParse(work.SourceId, out var turnId))
            {
                var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == turnId && x.OrganizationId == incident.OrganizationId, token);
                interrupted |= turn?.ErrorCode == MemoryRuntimeResetRequiredException.FailureCode;
                if (turn is not null) { link = $"/organizations/{incident.OrganizationId}/communications/{turn.ConversationId}"; label = "Review interrupted reply"; }
            }
            if (code is "llm.provider_unavailable" or "llm.request_failed")
            {
                summary = code == "llm.provider_unavailable"
                    ? $"The request to {provider} was interrupted or temporarily unavailable; {subject} is still incomplete."
                    : $"The request to {provider} failed; {subject} is still incomplete. The saved error does not establish the underlying cause.";
                next = session is null ? "Check the provider connection, then retry the affected work." :
                    "Check the provider connection, then open the collaboration and choose Retry collaboration. The existing transcript is preserved.";
            }
            else if (code is "llm.dispatch_denied" or "capability.denied" or "platform.capability.denied")
            {
                summary = "The agent could not use the current provider or permissions. The blocked work has not completed.";
                next = "Review the agent's current provider and approved permissions before retrying the blocked work.";
            }
            else if (interrupted)
            {
                summary = "The agent's reply was interrupted when its memory context changed. The request has not been confirmed complete; actions already saved may still exist.";
                next = "Review the saved documents and approvals in the affected conversation, then retry the interrupted request if work remains. Completed actions are not automatically replayed.";
            }
            var correlation = work.CorrelationId;
            var causation = work.CausationId;
            var attempts = session is null || causation is null ? work.AttemptCount : await db.AgentWorkItems.AsNoTracking().Where(x =>
                x.OrganizationId == work.OrganizationId && x.SourceType == "agent-coordination" && x.CorrelationId == correlation && x.CausationId == causation)
                .SumAsync(x => x.AttemptCount, token);
            var queued = work.Status == AgentWorkStatus.Pending && work.DeadlineAt > clock.GetUtcNow();
            var running = work.Status == AgentWorkStatus.Leased && work.DeadlineAt > clock.GetUtcNow() &&
                await db.AgentWorkAttempts.AnyAsync(x => x.AgentWorkItemId == work.Id && x.Attempt == work.AttemptCount &&
                    x.FinishedAt == null && x.LeaseExpiresAt > clock.GetUtcNow(), token);
            recovery = queued || running
                ? $"An execution attempt is {(running ? "running" : "queued")}; completion is not yet confirmed."
                : $"{attempts} execution attempt(s) recorded; no retry is currently queued.";
            if (queued || running)
                next = "No action is needed while the current attempt runs. This item clears when recovery is confirmed.";
        }
        else if (IncidentSource(incident.Fingerprint, "chat") is { } chatTurnId)
        {
            var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == chatTurnId && x.OrganizationId == incident.OrganizationId, token);
            if (turn is not null)
            {
                link = $"/organizations/{incident.OrganizationId}/communications/{turn.ConversationId}"; label = "Review interrupted reply";
                if (turn.ErrorCode == MemoryRuntimeResetRequiredException.FailureCode)
                {
                    summary = "The agent's reply was interrupted when its memory context changed. Actions already saved may still exist; the request is not confirmed complete.";
                    next = "Review saved documents and approvals before retrying the interrupted request. Completed actions are not automatically replayed.";
                }
            }
        }
        if (incident.Fingerprint == "health-assessment")
        {
            summary = "C-Sweet could not check this project's progress, so its health is currently unknown.";
            next = "Check the AgentHost service error, apply the platform fix, and restart AgentHost. Monitoring will reassess the project automatically.";
        }
        if (incident.ActionReference is not null && work?.Status is not (AgentWorkStatus.Pending or AgentWorkStatus.Leased or AgentWorkStatus.WaitingForBudget))
            recovery = "A manager recorded a recovery action; completion has not yet been confirmed.";
        if (IncidentSource(incident.Fingerprint, "chat") is { } interruptedTurn)
        {
            recovery = (await CurrentChatExecutionAsync(incident, interruptedTurn, token)).Summary;
            next = "The manager will check saved outputs and coordinate any remaining work. Completed actions must not be replayed blindly.";
        }
        if (destination is not null)
        {
            link = destination.Link; label = destination.Label;
            if (next == "Open the project, review the blocked work, and resolve its recorded dependency before retrying.")
                next = "Open the affected item, review its current status and recorded blocker, and address the dependency before retrying.";
        }
        var hasExecutionSource = incident.AffectedWorkItemId is not null || work is not null || session is not null ||
            new[] { "chat", "stage", "ticket", "dependency-wait", "recovery-wait", "coordination", "work" }
                .Any(kind => IncidentSource(incident.Fingerprint, kind) is not null);
        if (hasExecutionSource)
        {
            var execution = await CurrentIncidentExecutionAsync(incident, token);
            recovery = execution.State == "Inactive" && work is not null && recovery.Contains("execution attempt(s) recorded", StringComparison.Ordinal)
                ? recovery + " " + execution.Summary : execution.Summary;
            if (execution.State is "Queued" or "Running")
                next = "The manager will follow the correlated attempt; completion is not confirmed.";
            else if (ClaimsRecoveryExecution(next))
                next = "Open the affected item. The accountable manager must address its recorded blocker before resuming work. No retry is currently confirmed.";
        }
        if (await TechnicalPlanningFailureAsync(incident, token) is { IsHandoff: true })
            return new($"{projectName}: C-Sweet technical issue", PlanningHandoffSummary,
                (await CurrentIncidentExecutionAsync(incident, token)).Summary, PlanningHandoffAction, link, label);
        if (await TechnicalPlanningDiagnosticAsync(incident, token) is not null)
            return new($"{projectName}: C-Sweet technical issue",
                "This planning attempt could not generate or validate its output. " +
                "The planning generator failed. Approved scope and saved planning pages are retained.",
                (await CurrentIncidentExecutionAsync(incident, token)).Summary, TechnicalPlanningAction, link, label);
        if (OwnerReport(incident) is { } ownerReport)
        {
            var current = await CurrentIncidentStateAsync(incident, token);
            try { CSweet.Agent.SDK.ManagerIncidentCoordinator.ValidateReport(ownerReport); }
            catch (ArgumentException)
            {
                // Older installed managers may have saved a wall of diagnostics. Show the
                // shared factual summary while a durable refresh prepares the new report;
                // preserve the stored analysis, decision bindings and prior chat messages.
                ownerReport = CSweet.Agent.SDK.ManagerIncidentCoordinator.FactualFallback(new(Map(incident),
                    new(Deserialize<CSweet.Agent.SDK.ProjectDiagnosticEvidence>(incident.EvidenceJson), null, [])
                    { CurrentState = current }, "presentation")) ?? ownerReport;
            }
            if (ownerReport.SourceHash != current.Hash)
                return new($"{projectName}: manager report is being refreshed",
                    (current.Facts.FirstOrDefault(x => x.Kind is "CurrentWorkItem" or "CurrentCollaboration")?.Detail ??
                        "The project records have changed and the manager is reassessing this incident.") + OutdatedReportNotice,
                    recovery, "The manager is reviewing changed project records. No response to the previous report is needed.", link, label);
            // Execution state is platform-owned. A fresh evidence hash does not verify an
            // LLM's assertion that a retry was queued, started or completed.
            if (work is not null || session is not null || IncidentSource(incident.Fingerprint, "chat") is not null ||
                IncidentSource(incident.Fingerprint, "stage") is not null)
                return new($"{projectName}: recovery status", summary, recovery,
                    ownerReport.RequiresOwnerInput == true ? ownerReport.OwnerInputReason! : next, link, label);
            if (hasExecutionSource)
                return new(ClaimsRecoveryExecution(ownerReport.Title) ? $"{projectName}: recovery status" : ownerReport.Title,
                    ClaimsRecoveryExecution(ownerReport.Summary) ? summary : ownerReport.Summary, recovery,
                    ClaimsRecoveryExecution(ownerReport.Recovery + " " + ownerReport.NextStep) ? next : ownerReport.NextStep, link, label);
            summary = ownerReport.Summary;
            return new(ownerReport.Title, summary, incident.ResolutionOutcome ?? ownerReport.Recovery, ownerReport.NextStep, link, label);
        }
        return new($"{projectName}: work needs attention", summary, incident.ResolutionOutcome ?? recovery, next, link, label);
    }

    private static Guid? IncidentSource(string fingerprint, string kind) => fingerprint.StartsWith(kind + ":", StringComparison.Ordinal) &&
        Guid.TryParse(fingerprint[(kind.Length + 1)..], out var id) ? id : null;

    private static string? FailureCode(string? error) => error?.StartsWith("agent-failure:v1;", StringComparison.Ordinal) == true
        ? error.Split(';').FirstOrDefault(x => x.StartsWith("code=", StringComparison.Ordinal))?[5..] : null;

    private static string Display(string value)
    {
        var plain = Regex.Replace(value, @"[\r\n\t\[\]<>*_`#]", " ").Trim();
        return plain.Length <= 140 ? plain : plain[..137] + "…";
    }

    // Operational status always comes from current execution records. Also remove
    // unsupported status assertions embedded in explanatory prose from older managers.
    private static bool ClaimsRecoveryExecution(string text) => Regex.IsMatch(text,
        @"\b(retr(?:y|ies|ied|ying)|attempt|recovery|planning|build list)\b.{0,100}\b(running|queued|in progress|underway|generating|coordinat(?:ed|ing))\b|\b(corrected|automatic)\s+retry|\bwhile\s+the\s+retry\s+runs\b",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
}
