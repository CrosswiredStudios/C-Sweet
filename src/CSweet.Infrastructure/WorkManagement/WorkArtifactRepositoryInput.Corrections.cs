using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static partial class WorkArtifactRepositoryInput
{
    // A correction can consume the current replacements of the original's declared
    // inputs. The manager's assignment alone never authorizes another source.
    private static async Task RequireReplacementInputsAsync(CSweetDbContext db, WorkDeliveryPlan plan,
        Guid parent, WorkDeliveryCorrection correction, WorkItemDeliverySpecification delivery,
        WorkDeliveryScopeSnapshot release, WorkDeliveryCandidate prior, WorkTask item,
        WorkExecutionAssignment assignment, CancellationToken ct)
    {
        const string denied = "Only reviewed replacements of the rejected document's own inputs can be used.";
        if (prior.Repositories.Count != 0 || correction.SourceItemIds is not { Count: > 0 } selected ||
            delivery.DependencyItemIds.Intersect(selected).ToArray() is not [var sourceId] ||
            !prior.Documents.Any(d => d.ItemId == sourceId) || delivery.DependencyItemIds.Contains(item.Id))
            throw new UnauthorizedAccessException(denied);

        var original = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == parent, ct);
        var source = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == sourceId, ct);
        await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, original, source, ct);
        var accepted = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(source.DeliverySpecificationJson!);
        var originals = accepted.DependencyItemIds.Intersect(prior.Documents.Select(d => d.ItemId)).ToHashSet();
        var current = delivery.DependencyItemIds.Where(id => id != sourceId).ToArray();
        if (current.Length != originals.Count || current.Distinct().Count() != current.Length)
            throw new UnauthorizedAccessException(denied);
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == item.BoardId &&
            b.OrganizationId == plan.OrganizationId && b.WorkstreamId == plan.WorkstreamId, ct);
        foreach (var id in current)
        {
            if (!await db.WorkItemDependencies.AsNoTracking()
                .AnyAsync(d => d.WorkItemId == item.Id && d.DependsOnWorkItemId == id, ct))
                throw new UnauthorizedAccessException(denied);
            var input = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id &&
                t.OrganizationId == plan.OrganizationId && t.BoardId == board.Id && t.IsExecutable &&
                t.ArchivedAt == null && t.Status == WorkTaskStatus.Completed, ct);
            if (input?.DeliverySpecificationJson is not { } json ||
                WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json) is not { DeliveryKind: "Artifact" } spec ||
                spec.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(spec.BaseBranch))
                throw new UnauthorizedAccessException(denied);

            if (correction.RemediationTaskIds!.Contains(id))
            {
                if (spec.DeliveryPlanId != plan.Id || !release.PredecessorItemIds.Contains(id) ||
                    spec.DependencyItemIds.Intersect(selected).ToArray() is not [var replaces] ||
                    !originals.Remove(replaces))
                    throw new UnauthorizedAccessException(denied);
                await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, plan, input, ct);
            }
            else
            {
                if (!originals.Remove(id) || selected.Contains(id) || spec.DeliveryPlanId != parent ||
                    !RetainsDocument(WorkDeliveryService.Scopes(original), release, prior, id, assignment.Evidence))
                    throw new UnauthorizedAccessException(denied);
                await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, original, input, ct);
            }

            await RequireReviewedInputAsync(db, board, id, assignment.Evidence, ct);
        }
        if (originals.Count != 0) throw new UnauthorizedAccessException(denied);
    }

    internal static async Task RequireReviewedInputAsync(CSweetDbContext db, WorkBoard board, Guid id,
        IReadOnlyList<WorkExecutionEvidence> supplied, CancellationToken ct)
    {
        var evidence = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, board.OrganizationId, board,
            [id], ct, includeCode: false, includeQualityReceipts: true);
        if (evidence is not [{ Kind: "dependency-document.v1" } document, { Kind: "dependency-quality.v1" } review] ||
            !supplied.Contains(document) || !supplied.Contains(review))
            throw new UnauthorizedAccessException("The document and its independent task review must match the assignment.");
    }
}
