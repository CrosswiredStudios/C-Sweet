using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// Read authority only. This never grants execution, a checkout, or permission to change a plan.
internal static class RetainedDocumentAuthority
{
    internal static async Task<bool> AcceptedAsync(CSweetDbContext db, WorkDeliveryPlan source,
        WorkTask dependency, WorkExecutionEvidence evidence, CancellationToken ct)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(evidence.Value);
        if (!WorkArtifactDelivery.TryRead(data, out var reference) ||
            data.GetProperty("sourceWorkItemId").GetGuid() != dependency.Id) return false;
        var expected = new WorkDeliveryDocumentCandidate(dependency.Id, reference.ArtifactId,
            reference.RevisionId, reference.Sha256);
        var visited = new HashSet<Guid>();
        var current = source;
        WorkDeliveryExecution? previous = null;
        // Use the same succession bound as WorkDeliveryService's corrective acceptance.
        while (visited.Add(current.Id) && visited.Count <= 9)
        {
            var executions = await db.WorkDeliveryExecutions.AsNoTracking().Where(e => e.PlanId == current.Id &&
                e.BoardId == dependency.BoardId && e.ScopeRevision == current.ScopeRevision).ToListAsync(ct);
            if (previous is not null)
            {
                var matches = executions.Where(e => e.Scope == previous.Scope && e.WorkItemId == previous.WorkItemId).ToArray();
                if (matches is not [var next] || !Contains(next, expected)) return false;
                if (next.Status == "Completed") return current.Status is "Active" or "Completed";
                if (next.Status != "Superseded") return false;
                executions = [next];
            }
            if (current.Status is not ("Paused" or "Cancelled")) return false;
            var links = WorkDeliveryService.Corrections(current).Where(c => c.BoardId == dependency.BoardId).ToArray();
            if (links.Any(c => c.SourceItemId == dependency.Id || c.SourceItemIds?.Contains(dependency.Id) == true))
                return false;
            var candidates = (from e in executions
                              join c in links on e.Id equals c.ExecutionId
                              where Contains(e, expected)
                              select (Execution: e, Link: c)).ToArray();
            if (candidates is not [var match]) return false;
            var (rejected, link) = match;
            if (rejected.Status != "Superseded" || link.Status != "Completed" ||
                link.FollowUpPlanId is not Guid followUp || link.OwnerOrganizationUserId != source.ManagerOrganizationUserId ||
                link.CandidateDigest != WorkDeliveryService.Candidate(rejected)!.Digest ||
                link.FindingIds.Count == 0 || link.RemediationTaskIds is not { Count: > 0 } ||
                link.SourceItemId == null && link.SourceItemIds is not { Count: > 0 }) return false;
            var findings = await db.Set<WorkDeliveryFinding>().AsNoTracking().Where(f => f.PlanId == current.Id &&
                f.OrganizationId == source.OrganizationId && f.ExecutionId == rejected.Id &&
                f.CandidateDigest == link.CandidateDigest).Select(f => new { f.Id, f.Status }).ToListAsync(ct);
            if (findings.Any(f => f.Status == "Open") ||
                link.FindingIds.Any(id => !findings.Any(f => f.Id == id && f.Status == "Resolved"))) return false;
            var successor = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == followUp &&
                p.OrganizationId == source.OrganizationId && p.WorkstreamId == source.WorkstreamId &&
                p.ManagerOrganizationUserId == source.ManagerOrganizationUserId, ct);
            if (successor == null) return false;
            previous = rejected;
            current = successor;
        }
        return false;
    }

    private static bool Contains(WorkDeliveryExecution execution, WorkDeliveryDocumentCandidate expected) =>
        WorkDeliveryService.Candidate(execution) is { } candidate && candidate.ScopeRevision == execution.ScopeRevision &&
        candidate.Documents.Where(d => d.ItemId == expected.ItemId).ToArray() is [var doc] && doc == expected;
}
