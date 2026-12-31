using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    internal async Task<IReadOnlyList<WorkExecutionEvidence>> ReviewedAssignmentAsync(
        WorkTask item, WorkBoard board, CancellationToken ct)
    {
        if (item.BoardId != board.Id || item.OrganizationId != board.OrganizationId ||
            await RequireReviewedItemAsync(item,false,ct) is not { } approved ||
            approved.Project.Id != board.WorkstreamId) return [];
        // Reuse the admitted interpretation at both leases. Only the assignment's
        // own results travel. A reservation at planning time is neither a current
        // decision nor permission to inspect a different assignment or its proof.
        var assigned = approved.Review.Results.Where(r => r.ProposalItemKeys.Contains(item.ProposalItemKey)).ToArray();
        var reserved = approved.Review.Results.Where(r => r.AwaitingDecision != null)
            .SelectMany(r => r.OutcomeKeys).ToHashSet(StringComparer.Ordinal);
        var cited = assigned.SelectMany(r => r.ExistingWorkItemIds ?? []).Distinct().ToArray();
        var preserved = await RetainedResultsAsync(approved.Project, board, cited, ct);
        return [.. assigned.Select(r => DocumentEvidence.ReviewedResult(r.Statement, r.OutcomeKeys.Any(reserved.Contains), r.SeparateReview)),
            .. preserved];
    }

    // A link is not a file grant. Report only the preservation of an approved
    // project criterion. Do not copy the previous product, review or identifiers
    // into an assignment, or grant any credit toward the requested new result.
    private async Task<IReadOnlyList<WorkExecutionEvidence>> RetainedResultsAsync(
        Workstream project, WorkBoard board, Guid[] cited, CancellationToken ct)
    {
        if (cited.Length == 0) return [];
        var completed = await db.CoreWorkTasks.AsNoTracking().Where(t => cited.Contains(t.Id) &&
            t.OrganizationId == board.OrganizationId && t.BoardId == board.Id && t.IsExecutable &&
            t.Status == WorkTaskStatus.Completed && t.ArchivedAt == null).Select(t => t.Id).ToListAsync(ct);
        if (completed.Count == 0) return [];

        var inventory = await ReviewInventoryAsync(project,ct);
        if (!inventory.IsComplete) return [];
        var links = inventory.Outcomes.Where(r => r.Status == "Verified" && r.RemovedAt == null &&
            r.Origin != "finding" && r.FindingId == null && r.Coverage?.WorkItemIds?.Intersect(completed).Any() == true)
            .SelectMany(r => (r.Coverage!.Proofs ?? []).Where(p => r.Evidence.Any(e =>
                e.AttemptId == p.AttemptId && e.StageId == p.StageId && e.CandidateDigest == p.CandidateDigest))
                .Select(p => (Row:r,Proof:p))).ToArray();
        if (links.Length == 0) return [];
        var ids = links.Select(pair => pair.Proof.ExecutionId).Distinct().ToArray();
        var candidates = await db.WorkDeliveryExecutions.AsNoTracking().Where(x => ids.Contains(x.Id) &&
            x.BoardId == board.Id && x.Plan!.OrganizationId == board.OrganizationId &&
            x.Plan.WorkstreamId == project.Id && x.Status == "Completed" && x.Plan.Status == "Completed")
            .Select(x => new { x.Id,x.CandidateJson }).ToDictionaryAsync(x => x.Id,
                x => TryRead<WorkDeliveryCandidate>(x.CandidateJson),ct);
        var records = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (row,proof) in links)
        {
            if (!candidates.TryGetValue(proof.ExecutionId,out var candidate) || candidate == null ||
                candidate.Digest != proof.CandidateDigest) continue;
            foreach (var doc in candidate.Documents.Where(d => completed.Contains(d.ItemId) &&
                row.Coverage!.WorkItemIds!.Contains(d.ItemId)))
            {
                var content = await db.ArtifactRevisions.AsNoTracking().Where(r =>
                    r.OrganizationId == board.OrganizationId && r.Artifact!.OrganizationId == board.OrganizationId &&
                    r.Artifact.WorkstreamId == board.WorkstreamId && r.Artifact.TeamId == board.TeamId &&
                    r.Artifact.ArchivedAt == null && r.Artifact.OriginWorkItemId == doc.ItemId &&
                    r.ArtifactId == doc.ArtifactId && r.Id == doc.RevisionId && r.Artifact.AcceptedRevisionId == r.Id &&
                    r.Status == ArtifactRevisionStatus.Accepted && r.ContentSha256 == doc.Sha256)
                    .Select(r => r.Content).SingleOrDefaultAsync(ct);
                if (content != null && DocumentEvidence.Verify(content,doc.Sha256))
                    records.Add(row.Statement);
            }
        }
        return records.Order(StringComparer.Ordinal).Select(DocumentEvidence.Preserved).ToArray();
    }
}
