using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using DecisionStatuses = CSweet.WorkManagement.Contracts.DecisionStatuses;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Analytics;
using CSweet.Infrastructure.Persistence;
using WorkPlanningEvidence = CSweet.WorkManagement.Contracts.WorkPlanningEvidence;
using WorkPlanningIncrement = CSweet.WorkManagement.Contracts.WorkPlanningIncrement;
using WorkPlanningDeferral = CSweet.WorkManagement.Contracts.WorkPlanningDeferral;
using WorkDraftHistory = CSweet.WorkManagement.Contracts.WorkDraftHistory;
using WorkFlowTeamMetrics = CSweet.WorkManagement.Contracts.WorkFlowTeamMetrics;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Measurements only. No model calls, recommendations, mutations or inferred execution grants.</summary>
internal static class WorkPlanningEvidenceReader
{
    private const int SampleLimit = 64;

    internal static async Task<WorkPlanningEvidence> ReadAsync(CSweetDbContext db, WorkBoard board,
        DateTimeOffset start, DateTimeOffset end, WorkSprint? active, WorkFlowTeamMetrics team,
        IReadOnlyList<WorkTask> items, IReadOnlyList<WorkItemExecution> executions,
        IReadOnlyList<WorkStageExecution> stages, IReadOnlySet<Guid> blockedTickets, CancellationToken ct)
    {
        var open = items.Where(i => i.IsExecutable && i.ArchivedAt == null &&
            i.Status is not (WorkTaskStatus.Completed or WorkTaskStatus.Cancelled) &&
            (active == null || i.SprintId == active.Id)).ToList();
        var queued = open.Where(i => i.Status is WorkTaskStatus.Assigned or WorkTaskStatus.Ready && !blockedTickets.Contains(i.Id))
            .Select(i => i.Id).ToArray();
        var completed = items.Where(i => i.Status == WorkTaskStatus.Completed).Select(i => i.Id).ToHashSet();
        // External or unavailable prerequisites are unknown. Never read across board boundaries.
        var edges = await db.WorkItemDependencies.AsNoTracking().Where(x => queued.Contains(x.WorkItemId))
            .Select(x => new { x.WorkItemId, x.DependsOnWorkItemId }).ToListAsync(ct);
        var waiting = edges.Where(x => !completed.Contains(x.DependsOnWorkItemId)).Select(x => x.WorkItemId).Distinct().Count();
        var durations = executions.Where(x => x.Status == WorkItemExecutionStatus.Completed &&
            x.CompletedAt >= start && x.CompletedAt <= end && x.CompletedAt >= x.CreatedAt)
            .Select(x => (x.CompletedAt!.Value - x.CreatedAt).TotalSeconds).Order().ToArray();
        var busy = stages.Where(s => s.Status is WorkStageExecutionStatus.Running or WorkStageExecutionStatus.Dispatching)
            .Select(s => s.OrganizationUserId ?? s.AgentInstallationId).Where(id => id != null).Distinct().Count();
        var decisions = db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == board.OrganizationId &&
            d.WorkstreamId == board.WorkstreamId && d.CreatedAt <= end);
        var changed = board.WorkstreamId == null ? 0 : await decisions.CountAsync(d =>
            d.SupersedesDecisionId != null && d.Status == DecisionStatuses.Decided && d.UpdatedAt >= start && d.UpdatedAt <= end, ct);
        var pending = board.WorkstreamId == null ? 0 : await decisions.CountAsync(d =>
            d.Status == DecisionStatuses.Pending && d.SupersededByDecisionId == null, ct);

        var (drafts, provisional, truncated) = await DraftHistoryAsync(db, board, items, start, end, ct);
        var facts = new WorkPlanningEvidence(team.CompletedSprintCount, team.CompletedSprintCount == 0 ? null : team.AverageVelocity,
            durations.Length, Quantile(durations, .5), open.Count, open.Sum(i => i.EstimatePoints ?? 0),
            open.Count(i => i.EstimatePoints == null), queued.Length - waiting, waiting,
            open.Count(i => i.Status is WorkTaskStatus.Running or WorkTaskStatus.WaitingForApproval && !blockedTickets.Contains(i.Id)),
            open.Count(i => i.Status == WorkTaskStatus.Failed || blockedTickets.Contains(i.Id)), busy, team.ScopeChangeCount,
            executions.Count(e => e.Traversal > 0), executions.Count, changed, pending, drafts, provisional, truncated);
        return facts with { Revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(facts))) };
    }

    private sealed record Draft(Guid Id, string Key, bool Provisional, bool Returned, bool Published, bool Deferred, double? Seconds);
    private sealed record Usage(Guid Session, long? Input, long? Output, decimal? Low, decimal? High);

    private static async Task<(WorkDraftHistory All, WorkDraftHistory Provisional, bool Truncated)> DraftHistoryAsync(
        CSweetDbContext db, WorkBoard board, IReadOnlyList<WorkTask> items, DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        // Use only the manager's explicit board summary. Do not expose participant identities, session keys or prose.
        var rows = await (from s in db.AgentCoordinationSessions.AsNoTracking()
            from t in s.Turns
            where s.OrganizationId == board.OrganizationId && s.SourceKind == "Board" && s.SourceBoardId == board.Id &&
                s.WorkstreamId == board.WorkstreamId && s.InitiatorOrganizationUserId == board.ManagerOrganizationUserId &&
                t.Ordinal == 0 && t.SpeakerOrganizationUserId == s.InitiatorOrganizationUserId &&
                t.ArtifactPayloadJson != null && t.ArtifactPayloadJson.Contains("\"boardIncrement\"") &&
                (s.Status == AgentCoordinationStatus.Completed || s.Status == AgentCoordinationStatus.Cancelled ||
                    s.Status == AgentCoordinationStatus.Failed) && (s.CompletedAt ?? s.UpdatedAt) >= start &&
                (s.CompletedAt ?? s.UpdatedAt) <= end
            orderby s.CreatedAt descending, s.Id
            select new { s.Id, s.Status, s.CreatedAt, s.CompletedAt, t.ArtifactPayloadJson,
                Deferred = s.Turns.Any(reply => reply.SpeakerOrganizationUserId == s.TargetOrganizationUserId &&
                    reply.ArtifactType == WorkPlanningDeferral.ArtifactType && reply.ArtifactIsFinalPage == true &&
                    reply.ArtifactKey == t.ArtifactKey && reply.Disposition == "Completed") })
            .Take(SampleLimit + 1).ToListAsync(ct);
        var published = items.Where(i => i.IsExecutable && i.ProposalCoordinationSessionId.HasValue)
            .Select(i => i.ProposalCoordinationSessionId!.Value).ToHashSet();
        var drafts = new List<Draft>();
        foreach (var row in rows.Take(SampleLimit))
        {
            try
            {
                using var doc = JsonDocument.Parse(row.ArtifactPayloadJson!);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("boardIncrement", out var summary) ||
                    summary.Deserialize<WorkPlanningIncrement>(JsonSerializerOptions.Web) is not
                        { Key.Length: > 0 and <= 256, Title.Length: > 0 } increment) continue;
                var deferred = row.Status == AgentCoordinationStatus.Completed && row.Deferred && increment.Provisional == true;
                var returned = row.Status == AgentCoordinationStatus.Completed && !deferred;
                drafts.Add(new(row.Id, increment.Key, increment.Provisional == true, returned,
                    published.Contains(row.Id), deferred, returned && row.CompletedAt >= row.CreatedAt
                        ? (row.CompletedAt.Value - row.CreatedAt).TotalSeconds : null));
            }
            catch (JsonException) { /* Ignore malformed optional summaries from older clients. */ }
        }

        var ids = drafts.Select(x => x.Id).ToArray();
        var usage = ids.Length == 0 ? [] : await (
            from turn in db.AgentCoordinationTurns.AsNoTracking()
            join call in db.AgentRunLogs.AsNoTracking().ProviderCalls() on turn.AgentWorkItemId equals call.AgentWorkItemId
            where ids.Contains(turn.SessionId) && turn.AgentWorkItemId != null &&
                call.OrganizationId == board.OrganizationId && call.CompletedAt != null && call.CompletedAt <= end &&
                call.MemoryErasedAt == null
            select new { turn.SessionId, call.Id, Input = call.ReportedInputTokens ?? call.TokenInputCount,
                Output = call.ReportedOutputTokens ?? call.TokenOutputCount, call.EstimatedCostLowUsd, call.EstimatedCostHighUsd })
            .Distinct().Select(c => new Usage(c.SessionId, c.Input, c.Output, c.EstimatedCostLowUsd, c.EstimatedCostHighUsd))
            .ToListAsync(ct);
        // The draft can still be useful even if it is not yet published. Only count earlier versions
        // of the same increment with a later return, including subsequent non-provisional requests.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var earlier = drafts.Where(d => d.Returned && !seen.Add(d.Key) && !d.Published).Select(d => d.Id).ToHashSet();
        WorkDraftHistory Summary(List<Draft> sample)
        {
            var included = sample.Select(d => d.Id).ToHashSet();
            var calls = usage.Where(c => included.Contains(c.Session)).ToList();
            var metered = calls.Where(c => c.Input.HasValue && c.Output.HasValue).ToList();
            var prior = metered.Where(c => earlier.Contains(c.Session)).ToList();
            var priced = calls.Where(c => c.Low.HasValue && c.High.HasValue).ToList();
            var durations = sample.Where(d => d.Seconds.HasValue).Select(d => d.Seconds!.Value).Order().ToArray();
            return new(sample.Count(d => d.Returned), sample.Count(d => d.Returned && d.Published),
                sample.Count(d => earlier.Contains(d.Id)), sample.Count(d => !d.Returned && !d.Deferred),
                durations.Length, Quantile(durations, .5), Quantile(durations, .75), calls.Count, metered.Count,
                metered.Count == 0 ? null : metered.Sum(c => c.Input!.Value + c.Output!.Value), priced.Count,
                priced.Count == 0 ? null : priced.Sum(c => c.Low), priced.Count == 0 ? null : priced.Sum(c => c.High))
            {
                Deferred = sample.Count(d => d.Deferred),
                EarlierUnpublishedTokens = prior.Count == 0 ? null : prior.Sum(c => c.Input!.Value + c.Output!.Value)
            };
        }
        return (Summary(drafts), Summary(drafts.Where(d => d.Provisional).ToList()), rows.Count > SampleLimit);
    }

    private static decimal? Quantile(double[] values, double fraction)
    {
        if (values.Length == 0) return null;
        var position = (values.Length - 1) * fraction;
        var lower = (int)position;
        return Math.Round((decimal)(values[lower] + (values[(int)Math.Ceiling(position)] - values[lower]) * (position - lower)), 2);
    }
}
