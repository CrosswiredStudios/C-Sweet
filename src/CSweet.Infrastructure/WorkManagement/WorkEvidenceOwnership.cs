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
            .Select(t => new { t.PlanningSpecificationJson, t.BoardId }).SingleOrDefaultAsync(ct);
        if (work?.PlanningSpecificationJson == null || work.BoardId is not Guid board) return null;
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(work.PlanningSpecificationJson,JsonSerializerOptions.Web);
        var scope = EvidenceWriteScope.Read(planning?.Constraints);
        if (scope != null) await CheckAsync(db,organization,board,item,scope,ct);
        return scope;
    }

    internal static async Task CheckAsync(CSweetDbContext db, Guid organization, Guid board, Guid item, EvidenceWriteScope scope,
        CancellationToken ct)
    {
        var others = db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == organization && t.BoardId == board &&
            t.Id != item && t.ArchivedAt == null && (t.Kind == WorkItemKind.Task || t.Kind == WorkItemKind.Bug) &&
            t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled)
            .Select(t => new { t.Title, t.Description, t.PlanningSpecificationJson });
        await foreach (var other in others.AsAsyncEnumerable().WithCancellation(ct))
        {
            var declared = other.PlanningSpecificationJson is not { } json ? null :
                EvidenceWriteScope.Read(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(json, JsonSerializerOptions.Web)?.Constraints);
            if (scope.ConflictsWith(other.Title + "\n" + other.Description) ||
                declared != null && (declared.Targets.Intersect(scope.Targets, StringComparer.OrdinalIgnoreCase).Any() ||
                    declared.FindingIds.Intersect(scope.FindingIds).Any()))
                throw new InvalidOperationException("Another open ticket owns this work or its evidence. Keep the original files until the owner finishes the review.");
        }
    }
}
