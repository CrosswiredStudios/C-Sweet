using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // Completed work products are input to their explicitly declared direct dependents.
    internal Task<IReadOnlyList<Shared.WorkExecutionEvidence>> DependencyDocumentsAsync(
        Guid organizationId, WorkBoard board, WorkTask item, CancellationToken token, bool includeCode = false) =>
        ReadDependencyEvidenceAsync(db, organizationId, board,
            item.Dependencies.Select(x => x.DependsOnWorkItemId).Distinct().Order().ToArray(), token, includeCode);

    internal static async Task<IReadOnlyList<Shared.WorkExecutionEvidence>> ReadDependencyEvidenceAsync(
        CSweetDbContext db, Guid organizationId, WorkBoard board, Guid[] dependencyIds, CancellationToken token, bool includeCode,
        bool includeQualityReceipts = false)
    {
        var evidence = new List<Shared.WorkExecutionEvidence>();
        foreach (var dependencyId in dependencyIds)
        {
            var dependency = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == dependencyId && x.OrganizationId == organizationId && x.BoardId == board.Id &&
                x.Status == WorkTaskStatus.Completed && x.ArchivedAt == null, token)
                ?? throw new InvalidOperationException("A dependency is not complete on the same authorized board.");
            var completed = await db.WorkItemExecutions.AsNoTracking()
                .Include(x => x.Stages).ThenInclude(x => x.Attempts)
                .Where(x => x.WorkItemId == dependencyId && x.SprintExecution!.OrganizationId == organizationId &&
                    x.SprintExecution.BoardId == board.Id)
                .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(token);
            if (completed is null) continue; // Legacy/manual work has no orchestration document output.
            if (completed.Status != WorkItemExecutionStatus.Completed)
                throw new InvalidOperationException("The dependency's current execution is not complete.");
            if (includeCode && dependency.DeliverySpecificationJson is { } specification &&
                JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(specification, JsonOptions) is
                    { DeliveryKind: "Code", DeliveryPlanId: { } planId })
            {
                if (await CodeDependencyEvidenceAsync(db, dependency, completed, planId, token) is { } code)
                {
                    evidence.Add(code);
                }
                continue;
            }
            var worker = completed.Stages.SingleOrDefault(x => (x.StageKey == "specialist-execution" || x.StageKey == "development") &&
                x.Traversal == completed.Traversal && x.Status == WorkStageExecutionStatus.Completed);
            var attempt = worker?.Attempts.OrderByDescending(x => x.Attempt).FirstOrDefault();
            if (worker is null) continue;
            if (attempt?.Status != WorkExecutionAttemptStatus.Completed || string.IsNullOrWhiteSpace(attempt.ResultJson))
                throw new InvalidOperationException("The dependency producing stage has no current completed attempt.");
            var outcome = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(attempt.ResultJson, JsonOptions);
            if (outcome is null || !WorkDeliveryService.TryDocument(outcome.Output, out _, out _, out _)) continue;
            if (outcome.StageExecutionId != worker!.Id || outcome.AttemptId != attempt.Id ||
                outcome.Disposition != Shared.WorkExecutionDispositions.Completed || outcome.OutcomeCode is not ("completed" or "artifact-delivered") || worker.LastOutcomeCode != outcome.OutcomeCode)
                throw new InvalidOperationException("The dependency document does not match its completed producing attempt.");
            var hierarchical = dependency.DeliverySpecificationJson is { } deliveryJson &&
                JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(deliveryJson, JsonOptions)?.DeliveryPlanId.HasValue == true;
            if (hierarchical ? !completed.Stages.Any(x => x.Traversal == completed.Traversal && x.StageKey == "quality" &&
                    x.Status == WorkStageExecutionStatus.Completed && x.LastOutcomeCode == "passed" && x.OrganizationUserId != worker.OrganizationUserId) :
                !completed.Stages.Any(x => x.Traversal == completed.Traversal && x.StageKey == "producer-review" &&
                x.Status == WorkStageExecutionStatus.Completed && x.LastOutcomeCode == "approved" &&
                x.OrganizationUserId == board.ManagerOrganizationUserId && x.OrganizationUserId.HasValue))
                throw new InvalidOperationException("The dependency document has not passed its required independent acceptance gate.");
            if (!Shared.WorkArtifactDelivery.TryRead(outcome.Output, out var reference))
                throw new InvalidOperationException("The dependency document reference is missing.");
            var revision = await db.ArtifactRevisions.AsNoTracking().Include(x => x.Artifact).SingleOrDefaultAsync(x =>
                x.Id == reference.RevisionId && x.ArtifactId == reference.ArtifactId && x.OrganizationId == organizationId, token);
            var document = revision?.Artifact;
            if (revision is null || document is null || document.OrganizationId != organizationId || document.ArchivedAt.HasValue ||
                document.OriginWorkItemId != dependencyId || document.WorkstreamId != board.WorkstreamId || document.TeamId != board.TeamId ||
                document.CreatedByOrganizationUserId != worker.OrganizationUserId || !worker.OrganizationUserId.HasValue ||
                hierarchical && (revision.CreatedByOrganizationUserId != worker.OrganizationUserId ||
                    worker.PrincipalKind is not (WorkOrchestrationPrincipalKind.AgentInstallation or WorkOrchestrationPrincipalKind.Human)) ||
                revision.CreatedByAgentInstallationId != worker.AgentInstallationId ||
                !string.Equals(revision.ContentSha256, reference.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revision.Content))), reference.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The dependency document does not match its scoped author, origin, revision and content hash.");
            evidence.Add(new Shared.WorkExecutionEvidence("dependency-document.v1", dependency.Identifier ?? dependency.Title,
                JsonSerializer.Serialize(new { sourceWorkItemId = dependencyId, stageExecutionId = worker.Id,
                    attemptId = attempt.Id, artifactId = reference.ArtifactId, revisionId = reference.RevisionId,
                    sha256 = reference.Sha256, document.Title, revision.Content }, JsonOptions), "application/json"));
            // The original document evidence is also compared byte-for-byte on retained assignments.
            // Keep the independent task verdict separate. It grants no access or product approval.
            if (includeQualityReceipts && hierarchical &&
                TaskQualityReceipt(completed, worker, reference, dependency) is { } receipt)
                evidence.Add(receipt);
        }
        return evidence;
    }

    private static Shared.WorkExecutionEvidence? TaskQualityReceipt(WorkItemExecution completed,
        WorkStageExecution author, Shared.WorkArtifactDelivery source, WorkTask dependency)
    {
        var review = completed.Stages.SingleOrDefault(s => s.Traversal == completed.Traversal && s.StageKey == "quality");
        if (review is not { Status: WorkStageExecutionStatus.Completed, LastOutcomeCode: "passed",
            OrganizationUserId: Guid reviewer } || reviewer == author.OrganizationUserId ||
            review.AgentInstallationId.HasValue && review.AgentInstallationId == author.AgentInstallationId ||
            review.Attempts.MaxBy(a => a.Attempt) is not { Status: WorkExecutionAttemptStatus.Completed,
                ResultJson: { Length: > 0 } json } attempt) return null;
        var verdict = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(json, JsonOptions);
        if (verdict is not { Disposition: Shared.WorkExecutionDispositions.Completed, OutcomeCode: "passed" } ||
            verdict.StageExecutionId != review.Id || verdict.AttemptId != attempt.Id ||
            verdict.Output.ValueKind != JsonValueKind.Object ||
            verdict.Output.Deserialize<Shared.WorkArtifactQualityResult>(JsonOptions) is not { Passed: true } result ||
            result.ArtifactId != source.ArtifactId || result.RevisionId != source.RevisionId ||
            result.Sha256 != source.Sha256) return null;
        return new("dependency-quality.v1", dependency.Identifier ?? dependency.Title,
            JsonSerializer.Serialize(new { sourceWorkItemId = dependency.Id, source.ArtifactId, source.RevisionId,
                source.Sha256, stageExecutionId = review.Id, attemptId = attempt.Id,
                review.StageKey, verdict.OutcomeCode }, JsonOptions), "application/json");
    }

}
