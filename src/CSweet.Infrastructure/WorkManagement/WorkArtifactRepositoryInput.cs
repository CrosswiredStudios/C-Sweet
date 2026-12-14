using CSweet.Application.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Repository inputs for artifact authors are derived from accepted dependencies, never output bindings.</summary>
internal static class WorkArtifactRepositoryInput
{
    private sealed record Inputs(WorkDeliveryPlan Plan, WorkDeliveryBranchBinding[] Branches, string Digest,
        IReadOnlyDictionary<Guid, string>? Promoted = null);

    private static async Task<Inputs> RequireAsync(
        CSweetDbContext db, WorkTask item, CancellationToken ct)
    {
        var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
        var delivery = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(item.DeliverySpecificationJson!);
        if (delivery.DeliveryKind != "Artifact") throw new UnauthorizedAccessException("Only artifact authors may read task repository inputs.");
        var scopes = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
        var story = scopes.SingleOrDefault(s => s.Scope == WorkExecutionScopes.Story && s.BoardId == item.BoardId && s.ItemId == item.ParentWorkTaskId);
        var branches = WorkDeliveryService.Decode<WorkDeliveryBranchBinding[]>(plan.BranchesJson);
        if (delivery.DependencyItemIds.Any(id => story?.ChildIds.Contains(id) != true))
            return await CorrectiveInputsAsync(db, item, delivery, plan, story, scopes, branches, ct);
        var selected = new Dictionary<Guid, WorkDeliveryBranchBinding>();
        var inputs = new List<object>();
        foreach (var id in delivery.DependencyItemIds.Distinct())
        {
            if (story is null || !story.ChildIds.Contains(id)) throw new UnauthorizedAccessException("Repository inputs must belong to declared dependencies in the same approved Story.");
            var dependency = await db.CoreWorkTasks.AsNoTracking().SingleAsync(x => x.Id == id && x.OrganizationId == item.OrganizationId, ct);
            await WorkDeliveryTaskAuthorization.RequireAsync(db, dependency, ct);
            var spec = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(dependency.DeliverySpecificationJson!);
            if (spec.DeliveryKind != "Code") continue;
            var receipt = await db.WorkTaskIntegrationReceipts.AsNoTracking().Where(r => r.OrganizationId == item.OrganizationId && r.PlanId == plan.Id &&
                r.WorkItemId == id && r.RepositoryId == spec.RepositoryId && r.Status == "Completed" && r.CandidateCommitSha == dependency.MergeCommitSha)
                .OrderBy(r => r.Id).FirstOrDefaultAsync(ct);
            if (dependency.Status != WorkTaskStatus.Completed || dependency.MergeStatus != "Merged" || string.IsNullOrWhiteSpace(dependency.MergeCommitSha) || receipt is null)
                throw new InvalidOperationException("Repository input dependencies must have completed trusted integration and QA.");
            inputs.Add(new { dependency.Id, dependency.PlanningRevision, dependency.AssignmentRevision, dependency.MergeCommitSha, integrationReceiptId = receipt.Id });
            var branch = branches.Single(b => b.Scope == WorkExecutionScopes.Story && b.ItemId == story.ItemId && b.RepositoryId == spec.RepositoryId);
            selected[branch.RepositoryId] = branch;
        }
        return new(plan, selected.Values.OrderBy(b => b.RepositoryId).ToArray(), WorkDeliveryService.Digest(inputs));
    }

    // The retained document supplies history only. A declared preparation ticket in
    // the new plan supplies the repository input, after its trusted promotion.
    private static async Task<Inputs> CorrectiveInputsAsync(CSweetDbContext db, WorkTask item,
        WorkItemDeliverySpecification delivery, WorkDeliveryPlan plan, WorkDeliveryScopeSnapshot? story,
        WorkDeliveryScopeSnapshot[] scopes, WorkDeliveryBranchBinding[] branches, CancellationToken ct)
    {
        const string denied = "Repository inputs must belong to declared dependencies in the same approved Story.";
        var parents = await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == item.OrganizationId &&
            p.WorkstreamId == plan.WorkstreamId && p.ManagerOrganizationUserId == plan.ManagerOrganizationUserId && p.Status == "Paused")
            .Select(p => new { p.Id, p.CorrectionsJson, Blocked = p.Executions.Where(e => e.BoardId == item.BoardId &&
                e.ScopeRevision == p.ScopeRevision && e.Status == "Blocked").Select(e => e.Id).ToList() }).ToListAsync(ct);
        var links = parents.SelectMany(p => WorkDeliveryService.Decode<WorkDeliveryCorrection[]>(p.CorrectionsJson)
            .Where(c => c.Status == "Assigned" && c.BoardId == item.BoardId && c.FollowUpPlanId == plan.Id &&
                c.OwnerOrganizationUserId == plan.ManagerOrganizationUserId && c.RemediationTaskIds?.Contains(item.Id) == true &&
                p.Blocked.Contains(c.ExecutionId)).Select(c => (Parent: p.Id, Correction: c))).ToArray();
        if (links.Length != 1) throw new UnauthorizedAccessException(denied);
        var (parent, correction) = links[0];
        var sources = correction.SourceItemIds ?? (correction.SourceItemId is Guid source ? [source] : []);
        foreach (var id in delivery.DependencyItemIds.Distinct())
        {
            if (!sources.Contains(id)) throw new UnauthorizedAccessException(denied);
            var prior = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id &&
                t.OrganizationId == item.OrganizationId && t.BoardId == item.BoardId && t.ParentWorkTaskId == item.ParentWorkTaskId &&
                t.IsExecutable && t.ArchivedAt == null && t.Status == WorkTaskStatus.Completed, ct);
            if (prior?.DeliverySpecificationJson is not { } json ||
                WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json) is not { DeliveryKind: "Artifact" } original ||
                original.DeliveryPlanId != parent) throw new UnauthorizedAccessException(denied);
        }
        var release = scopes.SingleOrDefault(s => s.BoardId == item.BoardId && s.Scope == WorkExecutionScopes.Release &&
            s.TicketWorkflow != null && s.ChildDeliveryDigests.ContainsKey(item.Id));
        if (release == null || story?.TicketWorkflow is not { PromoteOnCompletion: true } prep ||
            !release.PredecessorItemIds.Contains(prep.TicketId) || story.ChildDeliveryDigests.Count == 0 ||
            !story.ChildDeliveryDigests.Keys.All(correction.RemediationTaskIds!.Contains))
            throw new UnauthorizedAccessException(denied);
        var execution = await db.WorkDeliveryExecutions.AsNoTracking().Include(e => e.Promotions)
            .SingleOrDefaultAsync(e => e.PlanId == plan.Id && e.BoardId == item.BoardId && e.ScopeRevision == plan.ScopeRevision &&
                e.Scope == story.Scope && e.WorkItemId == story.ItemId, ct);
        if (execution?.Status != "Completed")
            throw new InvalidOperationException("Waiting for the linked corrective source preparation and its trusted promotion.");
        var evidence = new List<object> { new { correction.Id, correction.Revision, preparation = execution.Id } };
        var selected = new Dictionary<Guid, WorkDeliveryBranchBinding>();
        var promoted = new Dictionary<Guid, string>();
        foreach (var id in story.ChildDeliveryDigests.Keys.Order())
        {
            var task = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == id && t.OrganizationId == item.OrganizationId &&
                t.BoardId == item.BoardId && t.ParentWorkTaskId == story.ItemId && t.IsExecutable && t.ArchivedAt == null, ct);
            var (current, binding) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
            if (current.Id != plan.Id || task.Status != WorkTaskStatus.Completed) throw new UnauthorizedAccessException(denied);
            if (binding == null) continue;
            var receipt = execution.Promotions.SingleOrDefault(p => p.RepositoryId == binding.RepositoryId && p.Status == "Completed");
            var target = branches.SingleOrDefault(b => b.Scope == release.Scope && b.ItemId == release.ItemId &&
                b.RepositoryId == binding.RepositoryId && b.SourceBranch == binding.TargetBranch);
            var integration = await db.WorkTaskIntegrationReceipts.AsNoTracking().Where(r =>
                r.PlanId == plan.Id && r.OrganizationId == item.OrganizationId && r.RepositoryId == binding.RepositoryId &&
                r.WorkItemId == id && r.Status == "Completed" && r.CandidateCommitSha == task.MergeCommitSha)
                .OrderBy(r => r.Id).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            if (target == null || binding.Scope != story.Scope || binding.ItemId != story.ItemId ||
                receipt?.MergeCommitSha is not { Length: 40 } sha || !sha.All(Uri.IsHexDigit) || task.MergeStatus != "Merged" ||
                string.IsNullOrWhiteSpace(task.MergeCommitSha) || integration is null)
                throw new UnauthorizedAccessException(denied);
            evidence.Add(new { task.Id, task.PlanningRevision, task.AssignmentRevision, task.MergeCommitSha, integration,
                promotion = receipt.Id, receipt.Revision, receipt.SourceCommitSha, sha });
            selected[target.RepositoryId] = target;
            promoted[target.RepositoryId] = sha;
        }
        return new(plan, selected.Values.OrderBy(b => b.RepositoryId).ToArray(), WorkDeliveryService.Digest(evidence), promoted);
    }

    internal static async Task<SourceControlRepository> RepositoryAsync(CSweetDbContext db, Guid org, Guid board, Guid member, Guid repository, CancellationToken ct)
    {
        var result = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection).SingleOrDefaultAsync(r => r.Id == repository &&
            r.OrganizationId == org && r.ArchivedAt == null && r.Status == SourceControlRepositoryStatus.Ready &&
            r.Connection != null && r.Connection.Status == SourceControlConnectionStatus.Connected, ct)
            ?? throw new UnauthorizedAccessException("The repository input connection is unavailable.");
        if (!await db.TeamRepositoryPolicies.AnyAsync(p => p.OrganizationId == org && p.RepositoryId == repository && p.DisabledAt == null &&
            db.WorkBoards.Any(b => b.Id == board && b.OrganizationId == org && b.TeamId == p.TeamId) &&
            db.TeamMemberships.Any(m => m.OrganizationId == org && m.TeamId == p.TeamId && m.OrganizationUserId == member && m.EndedAt == null), ct))
            throw new UnauthorizedAccessException("The artifact author requires current team repository access.");
        return result;
    }

    internal static async Task<WorkDeliveryCandidate?> PinAsync(CSweetDbContext db, ITrustedSourceControlHostClient? host,
        WorkTask item, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var (plan, branches, dependenciesDigest, promoted) = await RequireAsync(db, item, ct);
        if (branches.Length == 0) return null; // Ordinary document-only artifact work retains its existing path.
        if (host is null) throw new InvalidOperationException("The repository input snapshot service is unavailable.");
        var repositories = new List<WorkDeliveryRepositoryCandidate>();
        foreach (var binding in branches)
        {
            var repository = await RepositoryAsync(db, item.OrganizationId, assignment.BoardId, assignment.OrganizationUserId, binding.RepositoryId, ct);
            var head = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "inspect", $"artifact-input:{assignment.AttemptId:N}"), ct);
            if (head.Error is not null || head.SourceCommitSha.Length != 40 || !head.SourceCommitSha.All(Uri.IsHexDigit))
                throw new InvalidOperationException("The approved Story input could not be pinned to an exact commit.");
            if (promoted != null && promoted[binding.RepositoryId] != head.SourceCommitSha)
                throw new InvalidOperationException("The corrective branch has moved since the verified source promotion.");
            repositories.Add(new(binding.RepositoryId, binding.SourceBranch, binding.SourceBranch,
                head.SourceCommitSha, head.SourceCommitSha, head.SourceCommitSha));
        }
        return new(InputDigest(assignment, repositories, dependenciesDigest), plan.ScopeRevision, repositories, []);
    }

    // Reused by live snapshot reads and completed asynchronous compute handoffs. The latter
    // has already relinquished its inbox lease; identity still comes from the protected assignment.
    internal static async Task<WorkDeliveryCandidate> AuthorizeAssignmentAsync(CSweetDbContext db, WorkTask item,
        WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var (plan, branches, dependenciesDigest, promoted) = await RequireAsync(db, item, ct);
        if (assignment.OrganizationId != item.OrganizationId || assignment.TaskItemId != item.Id || assignment.BoardId != item.BoardId ||
            assignment.PlanningRevision != item.PlanningRevision || assignment.AssignmentRevision != item.AssignmentRevision ||
            assignment.DeliveryPlanId != plan.Id || assignment.ScopeRevision != plan.ScopeRevision || assignment.WorkstreamId != plan.WorkstreamId ||
            assignment.Candidate is not { Documents.Count: 0, Repositories.Count: > 0 } candidate || candidate.ScopeRevision != plan.ScopeRevision ||
            candidate.Digest != InputDigest(assignment, candidate.Repositories, dependenciesDigest) || candidate.Repositories.Count != branches.Length ||
            candidate.Repositories.Select(r => r.RepositoryId).Distinct().Count() != branches.Length ||
            promoted != null && candidate.Repositories.Any(r => promoted.GetValueOrDefault(r.RepositoryId) != r.CandidateCommitSha) ||
            candidate.Repositories.Any(r => !branches.Any(b => b.RepositoryId == r.RepositoryId && b.SourceBranch == r.SourceBranch &&
                r.SourceBranch == r.TargetBranch && r.SourceCommitSha == r.TargetCommitSha && r.SourceCommitSha == r.CandidateCommitSha)))
            throw new UnauthorizedAccessException("The saved repository input no longer belongs to the current accepted assignment.");
        foreach (var repository in candidate.Repositories)
            await RepositoryAsync(db, item.OrganizationId, assignment.BoardId, assignment.OrganizationUserId, repository.RepositoryId, ct);
        return candidate;
    }

    internal static string InputDigest(WorkExecutionAssignment assignment, IReadOnlyList<WorkDeliveryRepositoryCandidate> repositories, string dependenciesDigest) =>
        WorkDeliveryService.Digest(new { purpose = "artifact-repository-input-v1", assignment.DeliveryPlanId, assignment.ScopeRevision,
            assignment.ExecutionId, assignment.StageExecutionId, assignment.AttemptId, assignment.TaskItemId,
            assignment.AssignmentRevision, assignment.PlanningRevision, repositories, dependenciesDigest });
}
