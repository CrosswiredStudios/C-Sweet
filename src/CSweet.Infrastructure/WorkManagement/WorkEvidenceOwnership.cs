using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static class WorkEvidenceOwnership
{
    internal static async Task<EvidenceWriteScope?> ReadAsync(CSweetDbContext db, Guid organization, Guid item, CancellationToken ct)
    {
        var work = await db.CoreWorkTasks.AsNoTracking().Where(t => t.Id == item && t.OrganizationId == organization)
            .Select(t => new { t.PlanningSpecificationJson, t.DeliverySpecificationJson, t.BoardId }).SingleOrDefaultAsync(ct);
        if (work?.PlanningSpecificationJson == null || work.BoardId is not Guid board) return null;
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(work.PlanningSpecificationJson,JsonSerializerOptions.Web);
        var scope = Bind(EvidenceWriteScope.Read(planning?.Constraints), work.DeliverySpecificationJson);
        if (scope != null) await CheckAsync(db,organization,board,item,scope,ct);
        return scope;
    }

    internal static async Task CheckAsync(CSweetDbContext db, Guid organization, Guid board, Guid item,
        EvidenceWriteScope scope, CancellationToken ct, IReadOnlyCollection<Guid>? replaced = null)
    {
        // Legacy paths lack repository identity, so compare them on the original board.
        // Bound files, documents and output slots can be shared across boards.
        var others = db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == organization &&
            t.Id != item && t.ArchivedAt == null && t.PlanningSpecificationJson != null &&
            t.PlanningSpecificationJson.Contains(EvidenceWriteScope.Prefix) &&
            t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled)
            .Select(t => new { t.Id, t.BoardId, t.PlanningSpecificationJson, t.DeliverySpecificationJson });
        await foreach (var other in others.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (replaced?.Contains(other.Id) == true) continue;
            var declared = Bind(Parse(other.PlanningSpecificationJson!), other.DeliverySpecificationJson);
            if (declared is not null && scope.ConflictsWith(declared, other.BoardId == board))
                throw Collision();
        }
    }

    internal static EvidenceWriteScope? Bind(EvidenceWriteScope? scope, string? deliveryJson)
    {
        if (scope == null || deliveryJson == null || scope.Targets.Count == 0) return scope;
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(deliveryJson, JsonSerializerOptions.Web);
        if (delivery == null || delivery.RepositoryId == Guid.Empty || string.IsNullOrWhiteSpace(delivery.BaseBranch)) return scope;
        return scope with { Targets = [], Claims = [.. scope.Claims, .. scope.Targets.Select(path =>
            new WorkResourceClaim("file", delivery.RepositoryId, path, ResourceAccess.Write, delivery.BaseBranch))] };
    }

    internal static async Task<string[]> ReservedPathsAsync(CSweetDbContext db, Guid org, Guid current, Guid repo,
        string target, CancellationToken ct)
    {
        var candidates = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == org &&
            t.Id != current && t.ArchivedAt == null && t.PlanningSpecificationJson != null &&
            t.PlanningSpecificationJson.Contains(EvidenceWriteScope.Prefix) &&
            t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled)
            .Select(t => new { t.BoardId, t.PlanningSpecificationJson, t.DeliverySpecificationJson }).ToListAsync(ct);
        if (candidates.Count == 0) return [];
        var board = await db.CoreWorkTasks.Where(t => t.OrganizationId == org && t.Id == current).Select(t => t.BoardId).SingleAsync(ct);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in candidates)
        {
            var scope = Bind(Parse(item.PlanningSpecificationJson!), item.DeliverySpecificationJson);
            if (scope == null) continue;
            if (item.BoardId == board) paths.UnionWith(scope.Targets);
            paths.UnionWith(scope.Claims.Where(c => c.Kind == "file" && c.ResourceId == repo &&
                c.IntegrationTarget == target && c.Access == ResourceAccess.Write).Select(c => c.Slot));
        }
        return paths.ToArray();
    }

    internal static EvidenceWriteScope? Parse(string json) => EvidenceWriteScope.Read(
        JsonSerializer.Deserialize<WorkItemPlanningSpecification>(json, JsonSerializerOptions.Web)?.Constraints);

    internal static InvalidOperationException Collision() => new(
        "Another open ticket owns this work or its evidence. Keep the original files until the owner finishes the review.");

    internal static async Task RequireCompleteAsync(CSweetDbContext db, WorkTask work, CancellationToken ct)
    {
        if (work.PlanningSpecificationJson?.Contains(RefinementPublication.GroupPrefix, StringComparison.Ordinal) != true) return;
        var expected = Group(work.PlanningSpecificationJson);
        if (expected == null) return;
        if (work.ProposalCoordinationSessionId is not Guid session || string.IsNullOrWhiteSpace(work.ProposalArtifactDigest))
            throw new InvalidOperationException("A reviewed work group needs the accepted proposal.");
        var siblings = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == work.OrganizationId &&
            t.BoardId == work.BoardId && t.ArchivedAt == null && t.ProposalCoordinationSessionId == session &&
            t.ProposalArtifactDigest == work.ProposalArtifactDigest)
            .Select(t => new { t.ProposalItemKey, t.PlanningSpecificationJson }).ToListAsync(ct);
        var keys = siblings.Where(t => t.ProposalItemKey != null && t.PlanningSpecificationJson != null &&
            Group(t.PlanningSpecificationJson) == expected).Select(t => t.ProposalItemKey!).ToArray();
        if (RefinementPublication.Group(keys) != expected || !keys.Contains(work.ProposalItemKey))
            throw new InvalidOperationException("This proposal is still being published. Reconcile its missing items before assignment.");

        static string? Group(string json) => RefinementPublication.ReadGroup(
            JsonSerializer.Deserialize<WorkItemPlanningSpecification>(json, JsonSerializerOptions.Web));
    }
}
