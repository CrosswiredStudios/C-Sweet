using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static class WorkEvidenceOwnership
{
    internal sealed record Resolution(Guid Session, string Digest, string Group, Guid Owner, string ItemKey)
    {
        internal static Resolution? Read(Guid? session, string? digest, string? key, Guid? owner, string? json)
        {
            if (session.GetValueOrDefault() == Guid.Empty || owner.GetValueOrDefault() == Guid.Empty ||
                string.IsNullOrWhiteSpace(digest) || string.IsNullOrWhiteSpace(key) || json == null) return null;
            var group = RefinementPublication.ReadGroup(
                JsonSerializer.Deserialize<WorkItemPlanningSpecification>(json, JsonSerializerOptions.Web));
            return group == null ? null : new(session!.Value,digest,group,owner!.Value,key);
        }
    }

    // A shared observation is never a write permit. Legacy holders remain exclusive without
    // matching, explicit contribution links on both members of the same reviewed group.
    internal static bool Compete(EvidenceWriteScope left, Resolution? a, EvidenceWriteScope right, Resolution? b, bool sameBoard)
    {
        if (left.ConflictsWith(right, sameBoard)) return true;
        foreach (var id in left.FindingIds.Intersect(right.FindingIds))
            if (!sameBoard || a == null || b == null || a.ItemKey == b.ItemKey ||
                a.Session != b.Session || a.Digest != b.Digest || a.Group != b.Group || a.Owner != b.Owner ||
                left.SharedFindings?.Contains(id) != true || right.SharedFindings?.Contains(id) != true)
                return true;
        return false;
    }

    internal static async Task<EvidenceWriteScope?> ReadAsync(CSweetDbContext db, Guid organization, Guid item, CancellationToken ct)
    {
        var work = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t =>
            t.Id == item && t.OrganizationId == organization, ct);
        if (work?.PlanningSpecificationJson == null || work.BoardId is not Guid board) return null;
        await RequireCompleteAsync(db, work, ct);
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(work.PlanningSpecificationJson,JsonSerializerOptions.Web);
        var scope = Bind(EvidenceWriteScope.Read(planning?.Constraints), work.DeliverySpecificationJson);
        if (scope != null) await CheckAsync(db,organization,board,item,scope,ct, resolution:
            Resolution.Read(work.ProposalCoordinationSessionId, work.ProposalArtifactDigest, work.ProposalItemKey,
                scope.ResolutionOwnerId,work.PlanningSpecificationJson));
        return scope;
    }

    internal static async Task CheckAsync(CSweetDbContext db, Guid organization, Guid board, Guid item,
        EvidenceWriteScope scope, CancellationToken ct, IReadOnlyCollection<Guid>? replaced = null, Resolution? resolution = null)
    {
        if (scope.SharedFindings != null && resolution == null)
            throw new InvalidOperationException("Shared findings require a reviewed work group, accountable owner and proposal item key.");
        // Legacy paths lack repository identity, so compare them on the original board.
        // Bound files, documents and output slots can be shared across boards.
        var others = db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == organization &&
            t.Id != item && t.ArchivedAt == null && t.PlanningSpecificationJson != null &&
            t.PlanningSpecificationJson.Contains(EvidenceWriteScope.Prefix) &&
            t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled)
            .Select(t => new { t.Id, t.BoardId, t.PlanningSpecificationJson, t.DeliverySpecificationJson,
                t.ProposalCoordinationSessionId, t.ProposalArtifactDigest, t.ProposalItemKey });
        await foreach (var other in others.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (replaced?.Contains(other.Id) == true) continue;
            var declared = Bind(Parse(other.PlanningSpecificationJson!), other.DeliverySpecificationJson);
            if (declared is not null && Compete(scope, resolution, declared,
                Resolution.Read(other.ProposalCoordinationSessionId,other.ProposalArtifactDigest,other.ProposalItemKey,
                    declared.ResolutionOwnerId,other.PlanningSpecificationJson), other.BoardId == board))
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
        await new WorkOutcomeService(db,TimeProvider.System).RequireReviewedItemAsync(work,false,ct);
        var siblings = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == work.OrganizationId &&
            t.BoardId == work.BoardId && t.ArchivedAt == null && t.ProposalCoordinationSessionId == session &&
            t.ProposalArtifactDigest == work.ProposalArtifactDigest)
            .Select(t => new { t.Id, t.IsExecutable, t.ProposalItemKey, t.PlanningSpecificationJson, t.Status }).ToListAsync(ct);
        var members = siblings.Where(t => t.ProposalItemKey != null && t.PlanningSpecificationJson != null &&
            Group(t.PlanningSpecificationJson) == expected).ToArray();
        var keys = members.Select(t => t.ProposalItemKey!).ToArray();
        if (keys.Distinct().Count() != keys.Length || RefinementPublication.Group(keys) != expected ||
            !members.Any(t => t.Id == work.Id && t.ProposalItemKey == work.ProposalItemKey))
            throw new InvalidOperationException("This proposal is still being published. Reconcile its missing items before assignment.");

        // Membership alone cannot establish that all contributors to this finding are still present.
        // Preserve completed contributions and leave unrelated resolutions available.
        var scope = Parse(work.PlanningSpecificationJson);
        if (scope?.SharedFindings == null) return;
        var owner = scope.ResolutionOwnerId;
        if (!await db.WorkBoards.AnyAsync(b => b.Id == work.BoardId && b.OrganizationId == work.OrganizationId &&
                b.ManagerOrganizationUserId == owner,ct))
            throw new InvalidOperationException("Reconcile shared findings with the current board manager before execution.");
        if (!RefinementPublication.ContributionsIntact(scope, members.Where(t => t.IsExecutable)
            .Select(t => (Parse(t.PlanningSpecificationJson!), t.Status == WorkTaskStatus.Cancelled))))
            throw new InvalidOperationException("Reconcile missing contributions with the resolution owner before execution.");

        static string? Group(string json) => RefinementPublication.ReadGroup(
            JsonSerializer.Deserialize<WorkItemPlanningSpecification>(json, JsonSerializerOptions.Web));
    }
}
