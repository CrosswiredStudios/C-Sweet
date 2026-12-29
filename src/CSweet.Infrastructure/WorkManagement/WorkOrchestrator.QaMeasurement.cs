using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // Compatibility reader for an old interaction receipt which could mark an
    // incomplete group successful. The receipt can justify collecting evidence,
    // never accepting a verdict, revising the scope or overriding a decision.
    private sealed record InteractionCheck(int? Criterion, string Kind, bool? Satisfied);
    private sealed record InteractionReport(string SourceCommitSha, string BuildSha256, string ScriptSha256,
        bool? Passed, string[] Errors, string? ScriptError, InteractionCheck[] Checks);
    private sealed record ScenarioReceipt(JsonElement[] Blockers);
    private sealed record InteractionState(string Identity, string Commit, string BuildSha256, string ScriptSha256,
        bool Complete, int Run, JsonElement? Repair, string? HarnessError, InteractionReport Report, ScenarioReceipt ScenarioAssessment);
    private sealed record InteractionRecord(string SchemaId, InteractionState Payload);

    private static int? MeasurementGap(W.WorkExecutionOutcomeV1 stop, W.WorkItemPlanningSpecification planning)
    {
        if (stop is not { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
            Evidence: [{ Kind: "commit" } commit], Output.ValueKind: JsonValueKind.Object,
            Diagnostics: [W.WorkExecutionDiagnostics.DecisionRequired, var diagnostic] } ||
            stop.Output.Deserialize<QaSourceReport>(JsonOptions) is not
                { Passed: false, Findings.Length: 0, Criteria.Length: > 0 } report ||
            report.SourceCommitSha != commit.Value || report.Criteria.Length != planning.AcceptanceCriteria.Count) return null;
        int? gap = null;
        for (var i = 0; i < report.Criteria.Length; i++)
        {
            var check = report.Criteria[i];
            if (check == null || check.Criterion != planning.AcceptanceCriteria[i]) return null;
            if (check is { Satisfied: true, Unverifiable: false } && string.IsNullOrWhiteSpace(check.MissingEvidence)) continue;
            if (gap != null || check is not { Satisfied: false, Unverifiable: true } ||
                string.IsNullOrWhiteSpace(check.MissingEvidence) || diagnostic != "Unverifiable: " + check.Criterion ||
                !W.WorkItemVerifications.InteractionCriteria(planning).Contains(i)) return null;
            gap = i;
        }
        return gap;
    }

    private async Task<bool> HasIncompleteMeasurementAsync(W.WorkExecutionAssignment prior,
        W.WorkItemPlanningSpecification planning, Guid installation, string sha, int index, CancellationToken ct)
    {
        var stage = prior.StageExecutionId;
        if (prior.PriorOutcomes.Where(o => o.StageExecutionId == stage).ToArray() is not [var original] ||
            MissingQaJourney(original, planning) != index ||
            !await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == prior.OrganizationId &&
                e.StageExecutionId == stage && e.AttemptId == original.AttemptId &&
                e.IdempotencyKey == $"qa-journey:{stage:N}:{sha}" && e.EventType == "stage.qa-journey.recovered", ct)) return false;

        var prefix = $"qa-checks:{stage:N}:";
        var rows = await db.PluginOperationalStates.AsNoTracking().Where(r => r.OrganizationId == prior.OrganizationId &&
            r.AgentInstallationId == installation && r.Kind == "agent-operating-state" && r.ExternalKey.StartsWith(prefix))
            .OrderBy(r => r.Id).Select(r => new { r.ExternalKey, r.PayloadJson }).Take(2).ToArrayAsync(ct);
        if (rows is not [var row] || JsonSerializer.Deserialize<InteractionRecord>(row.PayloadJson, JsonOptions) is not
            { SchemaId: "video-game.qa-interactions.v1", Payload: { Complete: true, Run: > 0, Repair: null,
                HarnessError: null, Identity.Length: 64, BuildSha256.Length: 64, ScriptSha256.Length: 64,
                ScenarioAssessment.Blockers.Length: 0,
                Report: { Passed: true, Errors.Length: 0, ScriptError: null, Checks.Length: > 0 } report } state } ||
            row.ExternalKey != prefix + state.Identity + ":local" || state.Commit != sha || report.SourceCommitSha != sha ||
            report.BuildSha256 != state.BuildSha256 || report.ScriptSha256 != state.ScriptSha256) return false;
        return report.Checks.All(c => c is { Kind: "assertion", Satisfied: true } ||
                c is { Kind: "inconclusive", Satisfied: false } && c.Criterion == index) &&
            report.Checks.Any(c => c.Kind == "assertion" && c.Criterion == index) &&
            report.Checks.Any(c => c.Kind == "inconclusive");
    }

    private static string MeasurementInstructions(int index) =>
        $"\nOnly one independent browser measurement remains. Reuse verified shared scenarios and other criteria on this exact build. Focus on index {index}. " +
        "The last measurement was inconclusive. Before using the remaining run, inspect the implementation and committed scenarios for the earliest qualifying trigger, including initial conditions. " +
        "Instrument before the first action. For visual feedback compare rendered pixels against a pre-action baseline at the same location on the first response, away from moving objects. " +
        "Keep the input target stationary during that comparison. A click at a new coordinate moves the pointer first. " +
        "Observe synchronous changes at the event boundary and queued changes after their microtask, before another simulation tick. " +
        "Delayed polling, a later recurrence or internal state alone cannot prove a first visible response. " +
        "Cover every clause in one normal-entry session. Preserve contrary results. If the observation is still missing, keep it open.";
}
