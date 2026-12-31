using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Communications;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    // A board manager can explicitly commission a recommendation on this attempt. Neither
    // a different retry key nor a previous specialist answer can override the latest turn.
    private async Task CheckRetryRecommendationAsync(Guid organization, Guid board, Guid manager,
        WorkStageExecution stage, long assignment, long planning, string retryKey, CancellationToken ct)
    {
        var attempt = stage.Attempts.MaxBy(a => a.Attempt);
        if (attempt is null) return;
        var target = new WorkRetryTarget(stage.Id, attempt.Id, assignment, planning);
        var prefix = target.Prefix();
        var recent = await db.AgentCoordinationSessions.AsNoTracking().Include(s => s.Turns)
            .Where(s => s.OrganizationId == organization && s.SourceKind == "Board" && s.SourceBoardId == board &&
                s.InitiatorOrganizationUserId == manager && s.IdempotencyKey.StartsWith(prefix))
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Take(2).ToListAsync(ct);
        if (recent.Count == 0 && !retryKey.StartsWith("retry-advice:", StringComparison.Ordinal)) return;
        if (recent.Count == 0 || recent.Count > 1 && recent[0].CreatedAt == recent[1].CreatedAt ||
            !SupportsCurrentRetry(recent[0], target, retryKey))
            throw new InvalidOperationException("Wait for the assigned specialist to recommend proceeding on the current attempt.");
    }

    private static bool SupportsCurrentRetry(CSweet.Domain.Communications.AgentCoordinationSession session,
        WorkRetryTarget target, string retryKey)
    {
        if (session.IdempotencyKey != retryKey || session.InitiatorOrganizationUserId == session.TargetOrganizationUserId ||
            session.Status is AgentCoordinationStatus.Failed or AgentCoordinationStatus.Cancelled or AgentCoordinationStatus.Blocked)
            return false;
        var request = session.Turns.SingleOrDefault(t => t.Ordinal == 0);
        var last = session.Turns.Where(t => t.SpeakerOrganizationUserId == session.TargetOrganizationUserId).MaxBy(t => t.Ordinal);
        if (request is not { ArtifactType: WorkContributions.RequestType, ArtifactPayloadJson: { } input } ||
            request.SpeakerOrganizationUserId != session.InitiatorOrganizationUserId || request.ArtifactKey != retryKey ||
            last is not { Disposition: "Completed", ArtifactType: WorkContributions.AnswerType, ArtifactIsFinalPage: true,
                ArtifactPayloadJson: { } reply } || last.ArtifactKey != retryKey || last.Ordinal <= request.Ordinal) return false;
        try
        {
            var proposal = JsonSerializer.Deserialize<WorkContributionRequest>(input, JsonOptions);
            return proposal?.Retry == target && proposal.BoardId == session.SourceBoardId &&
                proposal.WorkstreamId == session.WorkstreamId &&
                WorkRetryTarget.SupportsRetry(JsonSerializer.Deserialize<JsonElement>(reply, JsonOptions));
        }
        catch (JsonException) { return false; }
    }
}
