using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    // A final release can reference earlier accepted release tickets from different plans.
    // Carry their exact documents into the reviewed candidate instead of silently reviewing an empty set.
    private async Task IncludeFinalDocumentsAsync(WorkDeliveryPlan plan, HashSet<Guid> inputs,
        List<WorkDeliveryDocumentCandidate> documents, CancellationToken ct)
    {
        var prior = await db.WorkDeliveryPlans.AsNoTracking().Include(p => p.Executions)
            .Where(p => p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
                p.Id != plan.Id && p.Status == "Completed").ToArrayAsync(ct);
        foreach (var parent in prior)
        foreach (var scope in Scopes(parent).Where(s => s.TicketWorkflow != null && inputs.Contains(s.TicketWorkflow.TicketId)))
        {
            var accepted = parent.Executions.SingleOrDefault(e => e.Scope == scope.Scope && e.WorkItemId == scope.ItemId &&
                e.Status == "Completed" && e.ScopeRevision == parent.ScopeRevision);
            if (accepted == null || Candidate(accepted) is not { } candidate)
                throw new InvalidOperationException("The selected release input has no accepted result.");
            foreach (var doc in candidate.Documents)
            {
                if (documents.Any(d => d.ItemId == doc.ItemId && d != doc))
                    throw new InvalidOperationException("Select one current document revision for each delivery.");
                if (!documents.Contains(doc)) documents.Add(doc);
            }
        }
    }

    // A corrective release keeps the old workflow tickets as evidence. Those tickets
    // belong to the rejected plan, so walking only the new plan stops at their IDs.
    private async Task IncludeRetainedDocumentsAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        List<WorkDeliveryDocumentCandidate> documents, CancellationToken ct)
    {
        var scope = ScopeFor(plan, execution);
        if (scope.ChildDeliveryDigests.Count == 0 || scope.ChildIds.All(scope.ChildDeliveryDigests.ContainsKey)) return;
        var parents = await db.WorkDeliveryPlans.AsNoTracking().Where(p =>
            p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
            p.ManagerOrganizationUserId == plan.ManagerOrganizationUserId && p.Status == "Paused").ToListAsync(ct);
        var linked = parents.SelectMany(parent => Corrections(parent).Where(c =>
            c.FollowUpPlanId == plan.Id && c.BoardId == execution.BoardId && c.Status == "Assigned" &&
            c.OwnerOrganizationUserId == plan.ManagerOrganizationUserId).Select(c => (parent, correction: c))).ToArray();
        if (linked.Length == 0) return;
        var (original, correction) = linked.Single();
        var previous = Scopes(original).Single(s => s.Scope == execution.Scope && s.BoardId == execution.BoardId &&
            s.ItemId == execution.WorkItemId);
        if (!previous.ChildIds.Any(id => Scopes(original).Any(s => s.TicketWorkflow?.TicketId == id))) return;
        var rejected = await db.WorkDeliveryExecutions.AsNoTracking().SingleAsync(e =>
            e.Id == correction.ExecutionId && e.PlanId == original.Id && e.ScopeRevision == original.ScopeRevision &&
            e.BoardId == execution.BoardId && e.Scope == execution.Scope && e.WorkItemId == null && e.Status == "Blocked", ct);
        if (Candidate(rejected) is not { Repositories.Count: 0 } prior ||
            prior.ScopeRevision != rejected.ScopeRevision || prior.Digest != correction.CandidateDigest)
            throw new InvalidOperationException("The retained release evidence changed.");
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == execution.BoardId &&
            b.WorkstreamId == plan.WorkstreamId && b.OrganizationId == plan.OrganizationId, ct);
        // Direct evidence can already have been collected. Revalidate its identity too.
        var oldIds = prior.Documents.Select(d => d.ItemId).ToHashSet();
        if (documents.Any(d => oldIds.Contains(d.ItemId) && !prior.Documents.Contains(d)))
            throw new InvalidOperationException("The retained evidence now refers to a different document.");
        documents.RemoveAll(d => oldIds.Contains(d.ItemId));
        var retained = UnchangedDocuments(prior, correction, documents);
        foreach (var document in retained)
        {
            var source = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == document.ItemId &&
                t.OrganizationId == plan.OrganizationId && t.BoardId == board.Id && t.IsExecutable &&
                t.ArchivedAt == null && t.Status == WorkTaskStatus.Completed, ct);
            await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, original, source, ct);
            var current = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, board.OrganizationId, board,
                [source.Id], ct, includeCode: false, includeQualityReceipts: true);
            if (current is not [_, { Kind: "dependency-quality.v1" }] ||
                !WorkArtifactRepositoryInput.RetainsDocument(Scopes(original), scope, prior, source.Id, current))
                throw new InvalidOperationException("Restore the exact reviewed input of the retained workflow ticket.");
        }
        documents.AddRange(retained);
    }

    internal static WorkDeliveryDocumentCandidate[] UnchangedDocuments(WorkDeliveryCandidate prior,
        WorkDeliveryCorrection correction, IReadOnlyCollection<WorkDeliveryDocumentCandidate> current)
    {
        var replaced = correction.SourceItemIds ?? (correction.SourceItemId is Guid id ? [id] : []);
        if (replaced.Count == 0 || correction.RemediationTaskIds is not { Count: > 0 } tasks ||
            tasks.Distinct().Count() != tasks.Count || current.Count != tasks.Count ||
            !current.Select(d => d.ItemId).ToHashSet().SetEquals(tasks) ||
            replaced.Except(prior.Documents.Select(d => d.ItemId)).Any() ||
            prior.Documents.Any(d => tasks.Contains(d.ItemId)))
            throw new InvalidOperationException("The replacement release must contain every declared repair exactly once.");
        return prior.Documents.Where(d => !replaced.Contains(d.ItemId)).ToArray();
    }
}
