using CSweet.Agent.SDK;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Communications;
using Microsoft.EntityFrameworkCore;
using CSweet.Infrastructure.Persistence;
using System.Text.Json;
using AgentCoordinationSession = CSweet.Domain.Communications.AgentCoordinationSession;

namespace CSweet.Infrastructure.Core;

public sealed partial class ProjectHealthService
{
    private const string TechnicalPlanningAction = "Track the planning retry against the retained request. " +
        "Preserve the approved scope and checkpoints. Escalate persistent technical failures through the reporting manager to the CEO.";
    private const string PlanningHandoffSummary = "The Technical Director mistook the approved source documents for a review of an individual feature. The Producer needs the planning result before creating the affected work tickets.";
    private const string PlanningHandoffAction = "The team can retry the saved request once the corrected Technical Director update is active. The approved documents can stay as they are.";
    internal static bool IsPlanningGeneratorDiagnostic(string? text) => text is not null &&
        (text.Contains("[csweet.planning.generator]", StringComparison.Ordinal) ||
         text.Contains("Progressive planning is blocked;", StringComparison.Ordinal) ||
         text.Contains("Progressive planning retained the existing scope but could not advance: The delivered outline does not match its retained scope digest.", StringComparison.Ordinal) ||
         text.Contains("Technical planning could not produce a valid proposal after ", StringComparison.Ordinal) ||
         text.Contains("Technical planning returned invalid JSON; revise the proposal.", StringComparison.Ordinal));

    private async Task<string?> TechnicalPlanningDiagnosticAsync(ProjectIncident incident, CancellationToken token) =>
        (await TechnicalPlanningFailureAsync(incident, token))?.Diagnostic;

    private sealed record PlanningFailure(string Diagnostic, Guid? SessionId, bool IsHandoff = false);

    private static PlanningFailure? ReadPlanningFailure(AgentCoordinationSession? session)
    {
        if (session?.Status != AgentCoordinationStatus.Blocked) return null;
        if (PlanningHandoffRecovery.FindLegacyRejection(session) is not null)
            return new(PlanningHandoffRecovery.LegacyDiagnostic, session.Id, IsHandoff: true);
        return IsPlanningGeneratorDiagnostic(session.FinalSummary) ? new(session.FinalSummary!, session.Id) : null;
    }

    private async Task<PlanningFailure?> TechnicalPlanningFailureAsync(ProjectIncident incident, CancellationToken token)
    {
        if (IncidentSource(incident.Fingerprint, "coordination") is { } id)
        {
            var session = await db.AgentCoordinationSessions.AsNoTracking().Include(x => x.Turns).SingleOrDefaultAsync(x => x.Id == id &&
                x.OrganizationId == incident.OrganizationId && x.WorkstreamId == incident.WorkstreamId, token);
            return ReadPlanningFailure(session);
        }
        var ticketId = incident.AffectedWorkItemId ?? IncidentSource(incident.Fingerprint, "ticket");
        if (ticketId is not { } taskId) return null;
        var task = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == taskId &&
            x.OrganizationId == incident.OrganizationId, token);
        if (task is null || db.HealthProjectForTask(task) != incident.WorkstreamId || task.Status != WorkTaskStatus.Blocked) return null;
        var direct = IsPlanningGeneratorDiagnostic(task.BlockReason) ? new PlanningFailure(task.BlockReason!, null) : null;
        // Recover the old Producer's misleading conflict description only for its exact
        // planning cycle, project, board and initiating employee. Unrelated failures cannot classify it.
        string? fingerprint = null;
        try
        {
            using var context = JsonDocument.Parse(task.PersonalWorkContextJson ?? "{}");
            if (context.RootElement.ValueKind == JsonValueKind.Object && context.RootElement.TryGetProperty("sourceFingerprint", out var value) &&
                value.ValueKind == JsonValueKind.String) fingerprint = value.GetString();
        }
        catch (JsonException) { return direct; }
        var boardId = CSweetDbContext.ReadGuidProperty(task.PersonalWorkContextJson, "boardId");
        if (fingerprint is null || boardId is null || task.AssignedEmployeeId is null) return direct;
        var matches = await db.AgentCoordinationSessions.AsNoTracking().Include(x => x.Turns).Where(x => x.OrganizationId == incident.OrganizationId &&
            x.WorkstreamId == incident.WorkstreamId && x.SourceKind == "Board" && x.SourceBoardId == boardId &&
            x.InitiatorOrganizationUserId == task.AssignedEmployeeId && x.Status == AgentCoordinationStatus.Blocked &&
            x.Turns.Any(t => t.SpeakerOrganizationUserId == x.InitiatorOrganizationUserId && t.ArtifactKey == fingerprint &&
                t.ArtifactType == "video-game.production.planning-cycle.v1"))
            .OrderByDescending(x => x.UpdatedAt).Take(2).ToArrayAsync(token);
        return (matches.Length == 1 ? ReadPlanningFailure(matches[0]) : null) ?? direct;
    }

    private static IncidentOwnerReport TechnicalPlanningReport(IncidentOwnerReport report, PlanningFailure failure) => report with {
        Title = failure.IsHandoff ? "C-Sweet technical issue: planning handoff stopped" : "C-Sweet technical issue: planning generator failed",
        Summary = failure.IsHandoff ? PlanningHandoffSummary :
            "This attempt could not generate or validate its planning output. Approved scope and previously validated pages are retained.",
        Recovery = "A successful replacement proposal has not yet been confirmed.",
        NextStep = failure.IsHandoff ? PlanningHandoffAction : "The planning owner can retry from saved scope and track the result. No creative decision is requested.",
        RequiresOwnerInput = false, OwnerInputReason = null, Options = [], RecommendedOptionId = "" };

    private static bool RetainTechnicalPlanningDiagnosis(ProjectIncident incident, string diagnostic)
    {
        var handoff = diagnostic == PlanningHandoffRecovery.LegacyDiagnostic;
        var cause = handoff ? "C-Sweet technical issue: the approved planning documents were treated as a feature review. " + diagnostic :
            "C-Sweet technical issue: planning generation or validation failed. " + ProjectHealthReader.Safe(diagnostic);
        var changed = incident.LikelyCause != cause;
        incident.LikelyCause = cause;
        incident.RecommendedAction = handoff ? PlanningHandoffAction : TechnicalPlanningAction;
        if (!incident.Facts.Contains(diagnostic, StringComparison.Ordinal))
            incident.Facts = ProjectHealthReader.Safe(incident.Facts + "\nSpecialist diagnostic: " + diagnostic);
        return changed;
    }
}
