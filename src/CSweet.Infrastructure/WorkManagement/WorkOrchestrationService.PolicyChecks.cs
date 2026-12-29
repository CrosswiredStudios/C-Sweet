using CSweet.Contracts.WorkManagement;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrationService
{
    public async Task<WorkPolicyAnalysis> PreviewPolicyAsync(
        Guid organizationId, Guid boardId, Guid applicationUserId, SaveWorkOrchestrationPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        await RequireManagerAsync(organizationId, boardId, applicationUserId, cancellationToken);
        return await ValidateProposalAsync(boardId, request, cancellationToken);
    }

    private async Task<WorkPolicyAnalysis> ValidateProposalAsync(
        Guid boardId, SaveWorkOrchestrationPolicyRequest request, CancellationToken cancellationToken) =>
        WorkOrchestrationPolicyValidator.Analyze(request.InitialStageKey, request.MergeMode, request.Concurrency,
            request.Stages, request.Transitions, await ReadBoardColumnsAsync(boardId, cancellationToken));

    private Task<HashSet<Guid>> ReadBoardColumnsAsync(Guid boardId, CancellationToken cancellationToken) =>
        db.WorkBoardColumns.AsNoTracking().Where(c => c.BoardId == boardId).Select(c => c.Id)
            .ToHashSetAsync(cancellationToken);

    private static WorkPolicyRevisionCheck CheckRevision(WorkOrchestrationPolicyRevision revision, IReadOnlySet<Guid> columns)
    {
        var result = AnalyzeRevision(revision, columns);
        return new(revision.Id, revision.Revision, result.Errors) { Definition = result.Definition };
    }

    // Audit the published definition and the actual pins, even when a newer revision has
    // superseded them. Never choose a replacement or change a running execution here.
    public async Task<WorkPolicyAudit> AuditPolicyAsync(Guid organizationId, Guid boardId, Guid applicationUserId,
        Guid? afterExecutionId = null, CancellationToken cancellationToken = default)
    {
        await RequireManagerAsync(organizationId, boardId, applicationUserId, cancellationToken);
        const int pageSize = 25;
        var published = await db.WorkOrchestrationPolicies.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.BoardId == boardId)
            .Select(p => p.PublishedRevisionId).SingleOrDefaultAsync(cancellationToken);
        var query = db.WorkSprintExecutions.AsNoTracking().Where(e => e.OrganizationId == organizationId &&
            e.BoardId == boardId && e.Status != WorkSprintExecutionStatus.Completed &&
            e.Status != WorkSprintExecutionStatus.Cancelled);
        if (afterExecutionId is Guid cursor) query = query.Where(e => e.Id.CompareTo(cursor) > 0);
        var records = await query.OrderBy(e => e.Id).Take(pageSize + 1)
            .Select(e => new { e.Id, e.SprintId, e.PolicyRevisionId, e.Status, e.Revision }).ToArrayAsync(cancellationToken);
        var pins = records.Take(pageSize)
            .Select(e => new WorkPolicyPin(e.Id, e.SprintId, e.PolicyRevisionId, e.Status.ToString()) { ExecutionRevision = e.Revision }).ToArray();
        var ids = pins.Select(e => e.PolicyRevisionId).ToHashSet();
        if (published.HasValue) ids.Add(published.Value);
        var columns = await ReadBoardColumnsAsync(boardId, cancellationToken);
        var definitions = await db.WorkOrchestrationPolicyRevisions.AsNoTracking().AsSplitQuery()
            .Where(r => r.OrganizationId == organizationId && r.BoardId == boardId && ids.Contains(r.Id))
            .Include(r => r.Stages).Include(r => r.Transitions).ToDictionaryAsync(r => r.Id, cancellationToken);
        var checks = ids.Order().Select(id => definitions.TryGetValue(id, out var revision)
            ? CheckRevision(revision, columns)
            : new WorkPolicyRevisionCheck(id, null, [new("policy.missing_revision",
                "This board cannot resolve the policy revision. Reconcile the original assignment before continuing.")]))
            .ToArray();
        return new(published, pins, checks, records.Length > pageSize ? pins[^1].ExecutionId : null);
    }
}
