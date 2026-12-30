using System.Text.Json;
using CSweet.Agent.SDK;
using ArtifactRevision = CSweet.Domain.Core.ArtifactRevision;
using CSweet.Domain.Core;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Persistence;

public sealed partial class CSweetDbContext
{
    // All board writers (including the agent broker, revision commands and UI) pass this boundary.
    // Lock before re-reading the other holders and keep the lock through the board/outbox commit.
    private WorkTask[] ChangedEvidenceHolders() => ChangeTracker.Entries<WorkTask>()
        .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified &&
            (e.Property(t => t.AssignmentRevision).IsModified || e.Property(t => t.Status).IsModified ||
             e.Property(t => t.ArchivedAt).IsModified || e.Property(t => t.PlanningSpecificationJson).IsModified ||
             e.Property(t => t.DeliverySpecificationJson).IsModified || e.Property(t => t.SprintId).IsModified))
        .Where(e => Scoped(e.Entity.PlanningSpecificationJson) || Scoped(e.Property(t => t.PlanningSpecificationJson).OriginalValue))
        .Select(e => e.Entity).ToArray();

    private static bool Scoped(string? json) => json != null && (json.Contains(EvidenceWriteScope.Prefix, StringComparison.Ordinal) ||
        json.Contains(RefinementPublication.GroupPrefix, StringComparison.Ordinal));

    private ArtifactRevision[] ChangedEvidenceDocuments() => ChangeTracker.Entries<ArtifactRevision>()
        .Where(e => e.State == EntityState.Added && e.Entity.BaseRevisionId.HasValue && e.Entity.CreatedByAgentInstallationId.HasValue)
        .Select(e => e.Entity).ToArray();

    private async Task CheckEvidenceHoldersAsync(WorkTask[] changed, ArtifactRevision[] documents, CancellationToken ct)
    {
        if (Database.IsNpgsql())
        {
            foreach (var org in changed.Select(t => t.OrganizationId).Union(documents.Select(d => d.OrganizationId)).Order())
            {
                var key = "evidence-writers:" + org;
                await Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
            }
        }
        foreach (var revision in documents)
        {
            var holders = await CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == revision.OrganizationId &&
                t.ArchivedAt == null && t.Status != WorkTaskStatus.Completed && t.Status != WorkTaskStatus.Cancelled &&
                t.PlanningSpecificationJson != null && t.PlanningSpecificationJson.Contains(EvidenceWriteScope.Prefix))
                .Select(t => new { t.Id, t.PlanningSpecificationJson, t.AssignedAgentInstallationId, t.Status }).ToListAsync(ct);
            foreach (var holder in holders)
            {
                var claim = WorkEvidenceOwnership.Parse(holder.PlanningSpecificationJson!)?.Claims.FirstOrDefault(
                    c => c.Kind == "document" && Guid.Parse(c.Slot) == revision.ArtifactId && c.Access == ResourceAccess.Write);
                if (claim == null) continue;
                if (holder.Status != WorkTaskStatus.Running || holder.AssignedAgentInstallationId != revision.CreatedByAgentInstallationId ||
                    claim.PriorRevisionId != revision.BaseRevisionId || !await CoreArtifacts.AsNoTracking().AnyAsync(a =>
                        a.OrganizationId == revision.OrganizationId && a.WorkstreamId == claim.ResourceId &&
                        a.Id == revision.ArtifactId && a.LatestRevisionId == revision.BaseRevisionId && a.ArchivedAt == null,ct))
                    throw WorkEvidenceOwnership.Collision();
            }
        }
        foreach (var batch in changed.GroupBy(t => t.OrganizationId).OrderBy(g => g.Key))
        {
            var replaced = batch.Select(t => t.Id).ToHashSet();
            var pending = new List<(Guid Board, EvidenceWriteScope Scope)>();
            foreach (var item in batch)
            {
                if (item.ArchivedAt != null || item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled ||
                    item.BoardId is not Guid board) continue;
                var entry = Entry(item);
                var old = entry.Property(t => t.PlanningSpecificationJson).OriginalValue;
                if (entry.State != EntityState.Added && Scoped(old))
                {
                    var group = RefinementPublication.ReadGroup(JsonSerializer.Deserialize<CSweet.WorkManagement.Contracts.WorkItemPlanningSpecification>(old!, JsonSerializerOptions.Web));
                    if (!Scoped(item.PlanningSpecificationJson) ||
                        group != null && !item.PlanningSpecificationJson!.Contains(group, StringComparison.Ordinal) ||
                        WorkEvidenceOwnership.Parse(old!) != null && WorkEvidenceOwnership.Parse(item.PlanningSpecificationJson!) == null)
                        throw new InvalidOperationException("Keep the reviewed work group and its evidence claims when revising this item.");
                }
                if (item.PlanningSpecificationJson == null) continue;
                if (item.IsExecutable && (item.DeliverySpecificationJson != null || item.SprintId.HasValue ||
                    item.AssignedAgentInstallationId.HasValue || item.Status is WorkTaskStatus.Running or WorkTaskStatus.Assigned))
                    await WorkEvidenceOwnership.RequireCompleteAsync(this, item, ct);
                if (WorkEvidenceOwnership.Bind(WorkEvidenceOwnership.Parse(item.PlanningSpecificationJson), item.DeliverySpecificationJson) is not { } scope) continue;
                foreach (var claim in scope.Claims.Where(c => c.Kind == "document" && c.Access == ResourceAccess.Write &&
                    (entry.State == EntityState.Added || entry.Property(t => t.PlanningSpecificationJson).IsModified ||
                     entry.Property(t => t.AssignmentRevision).IsModified)))
                {
                    var documentId = Guid.Parse(claim.Slot);
                    if (!await CoreArtifacts.AnyAsync(a => a.OrganizationId == batch.Key && a.Id == documentId &&
                        a.WorkstreamId == claim.ResourceId && a.ArchivedAt == null && a.LatestRevisionId == claim.PriorRevisionId &&
                        WorkBoards.Any(b => b.Id == board && b.WorkstreamId == a.WorkstreamId), ct))
                        throw new InvalidOperationException("Reload the current project document before reserving a revision.");
                }
                if (pending.Any(p => p.Scope.ConflictsWith(scope, p.Board == board))) throw WorkEvidenceOwnership.Collision();
                await WorkEvidenceOwnership.CheckAsync(this, batch.Key, board, item.Id, scope, ct, replaced);
                pending.Add((board, scope));
            }
        }
    }
}
