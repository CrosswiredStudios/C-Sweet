using CSweet.Application.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Repository inputs for artifact authors are derived from accepted dependencies, never output bindings.</summary>
internal static partial class WorkArtifactRepositoryInput
{
    private sealed record Inputs(WorkDeliveryPlan Plan, WorkDeliveryBranchBinding[] Branches, string Digest,
        IReadOnlyDictionary<Guid, string>? Sources = null, Guid? ReleaseId = null,
        IReadOnlyDictionary<Guid, string>? Targets = null);

    internal static async Task<Guid> ReleaseExecutionAsync(CSweetDbContext db, Guid planId, Guid boardId,
        long revision, CancellationToken ct) =>
        await db.WorkDeliveryExecutions.AsNoTracking().Where(e => e.PlanId == planId && e.BoardId == boardId &&
            e.ScopeRevision == revision && e.Scope == WorkExecutionScopes.Release && e.WorkItemId == null &&
            (e.Status == "WaitingForChildren" || e.Status == "WaitingForDependencies" || e.Status == "WaitingForRepairs"))
            .Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct)
        ?? throw new InvalidOperationException("The follow-up review is no longer waiting for this report.");

    private static async Task<Inputs> RequireAsync(
        CSweetDbContext db, WorkTask item, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
        var delivery = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(item.DeliverySpecificationJson!);
        if (delivery.DeliveryKind != "Artifact") throw new UnauthorizedAccessException("Only artifact authors may read task repository inputs.");
        var scopes = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
        var story = scopes.SingleOrDefault(s => s.Scope == WorkExecutionScopes.Story && s.BoardId == item.BoardId && s.ItemId == item.ParentWorkTaskId);
        var branches = WorkDeliveryService.Decode<WorkDeliveryBranchBinding[]>(plan.BranchesJson);
        var selected = new Dictionary<Guid, WorkDeliveryBranchBinding>();
        var inputs = new List<object>();
        foreach (var id in delivery.DependencyItemIds.Distinct())
        {
            var dependency = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == id && x.OrganizationId == item.OrganizationId && x.BoardId == item.BoardId, ct)
                ?? throw new UnauthorizedAccessException("The declared dependency is outside the authorized board.");
            if (story is null || !story.ChildIds.Contains(id))
            {
                // A replacement depends on its original within the same Story. Keep the entire
                // correction subject to the linked release and promotion checks below.
                if (story is null || !story.ChildIds.Contains(item.Id) || dependency.ParentWorkTaskId == item.ParentWorkTaskId)
                    return await CorrectiveInputsAsync(db, item, delivery, plan, story, scopes, branches, assignment, ct);

                var document = await RequireDocumentAsync(db, plan, item, dependency, assignment, ct);
                inputs.Add(new { dependency.Id, dependency.PlanningRevision, dependency.AssignmentRevision, document });
                continue;
            }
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

    // Preflight sees only completed prerequisites. Same-Story corrections and repository
    // inputs have their own promotion checks and are never admitted by this path.
    internal static async Task PreflightDocumentsAsync(CSweetDbContext db, WorkTask item,
        WorkItemDeliverySpecification delivery, Guid[] completed, IReadOnlyList<WorkExecutionEvidence> inputs,
        CancellationToken ct)
    {
        var ids = delivery.DependencyItemIds.Intersect(completed).ToArray();
        if (ids.Length == 0) return;
        var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
        var story = WorkDeliveryService.Scopes(plan).SingleOrDefault(s => s.BoardId == item.BoardId &&
            s.Scope == WorkExecutionScopes.Story && s.ItemId == item.ParentWorkTaskId);
        if (story == null || !story.ChildIds.Contains(item.Id)) return;
        foreach (var id in ids.Except(story.ChildIds))
        {
            var dependency = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == id &&
                t.OrganizationId == item.OrganizationId && t.BoardId == item.BoardId, ct);
            if (dependency.ParentWorkTaskId == item.ParentWorkTaskId) continue;
            await RequireDocumentAuthorityAsync(db, plan, item, dependency, inputs, ct);
        }
    }

    // Another Story can supply an accepted document, never a branch. The producing plan
    // may already be complete. Recheck the exact handed-off revision on later reads too.
    private static async Task<string> RequireDocumentAsync(CSweetDbContext db, WorkDeliveryPlan plan,
        WorkTask item, WorkTask dependency, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var board = await db.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == item.BoardId &&
            b.OrganizationId == plan.OrganizationId && b.WorkstreamId == plan.WorkstreamId, ct);
        var evidence = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, plan.OrganizationId, board, [dependency.Id], ct,
            includeCode: false, includeQualityReceipts: true);
        var document = await RequireDocumentAuthorityAsync(db, plan, item, dependency, evidence, ct);
        if (!assignment.Evidence.Contains(document))
            throw new UnauthorizedAccessException("The assignment requires the current independently accepted dependency document.");
        return WorkDeliveryService.Digest(document);
    }

    private static async Task<WorkExecutionEvidence> RequireDocumentAuthorityAsync(CSweetDbContext db, WorkDeliveryPlan plan,
        WorkTask item, WorkTask dependency, IReadOnlyList<WorkExecutionEvidence> inputs, CancellationToken ct)
    {
        if (!dependency.IsExecutable || dependency.ParentWorkTaskId is null ||
            dependency.DeliverySpecificationJson is not { } json ||
            WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json) is not
                { DeliveryKind: "Artifact", DeliveryPlanId: Guid planId } spec ||
            spec.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(spec.BaseBranch) ||
            !await db.WorkItemDependencies.AnyAsync(d => d.WorkItemId == item.Id && d.DependsOnWorkItemId == dependency.Id, ct))
            throw new UnauthorizedAccessException("Only a declared document can supply evidence from another Story.");

        var source = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == planId &&
            p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId, ct)
            ?? throw new UnauthorizedAccessException("The document requires a delivery in this project.");
        var scopes = await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, source, dependency, ct);

        // Both callers supply current platform reads. The receipt is emitted only when the
        // independent QA attempt matches the author's exact revision and content digest.
        bool Matches(WorkExecutionEvidence entry, string kind) => entry.Kind == kind &&
            System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(entry.Value)
                .GetProperty("sourceWorkItemId").GetGuid() == dependency.Id;
        var document = inputs.SingleOrDefault(e => Matches(e, "dependency-document.v1"))
            ?? throw new InvalidOperationException("The dependency requires an independently accepted document.");
        if (!scopes.Any(s => s.Scope == WorkExecutionScopes.Story && s.ItemId == dependency.ParentWorkTaskId) &&
            !await AcceptedDocumentDependencies.IsCurrentCorrectionDocumentAsync(db, plan, item, dependency, source, document, ct))
            throw new UnauthorizedAccessException("The document is outside its approved Story or accepted corrective lineage.");
        if (source.Status is not ("Active" or "Completed") &&
            (!inputs.Any(e => Matches(e, "dependency-quality.v1")) ||
             !await RetainedDocumentAuthority.AcceptedAsync(db, source, dependency, document, ct)))
            throw new InvalidOperationException("The stopped delivery needs an accepted correction retaining this exact dependency revision.");
        return document;
    }

    // The retained document supplies history only. With code repairs, wait for the
    // new preparation ticket. A report-only repair may reuse unchanged branch heads.
    private static async Task<Inputs> CorrectiveInputsAsync(CSweetDbContext db, WorkTask item,
        WorkItemDeliverySpecification delivery, WorkDeliveryPlan plan, WorkDeliveryScopeSnapshot? story,
        WorkDeliveryScopeSnapshot[] scopes, WorkDeliveryBranchBinding[] branches, WorkExecutionAssignment assignment, CancellationToken ct)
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
        var inherited = delivery.DependencyItemIds.Except(sources).ToArray();
        if (inherited.Length != 0 && (story != null || scopes.Length != 1 || branches.Length != 0))
            throw new UnauthorizedAccessException(denied);
        foreach (var id in delivery.DependencyItemIds.Distinct())
        {
            if (!sources.Contains(id)) continue;
            var prior = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id &&
                t.OrganizationId == item.OrganizationId && t.BoardId == item.BoardId && t.ParentWorkTaskId == item.ParentWorkTaskId &&
                t.IsExecutable && t.ArchivedAt == null && t.Status == WorkTaskStatus.Completed, ct);
            if (prior?.DeliverySpecificationJson is not { } json ||
                WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json) is not { DeliveryKind: "Artifact" } original ||
                original.DeliveryPlanId != parent) throw new UnauthorizedAccessException(denied);
        }
        var release = scopes.SingleOrDefault(s => s.BoardId == item.BoardId && s.Scope == WorkExecutionScopes.Release &&
            s.TicketWorkflow != null && s.ChildDeliveryDigests.ContainsKey(item.Id));
        if (release == null || release.ItemId != null) throw new UnauthorizedAccessException(denied);
        var releaseId = await ReleaseExecutionAsync(db, plan.Id, release.BoardId, plan.ScopeRevision, ct);
        if (story == null && scopes.Length == 1)
            return await ReportOnlyInputsAsync(db, plan, parent, correction, delivery, release, releaseId, branches, item, assignment, ct);
        if (story?.TicketWorkflow is not { PromoteOnCompletion: true } prep ||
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
        return new(plan, selected.Values.OrderBy(b => b.RepositoryId).ToArray(), WorkDeliveryService.Digest(evidence), promoted, releaseId);
    }

    private static async Task<Inputs> ReportOnlyInputsAsync(CSweetDbContext db, WorkDeliveryPlan plan, Guid parent,
        WorkDeliveryCorrection correction, WorkItemDeliverySpecification delivery, WorkDeliveryScopeSnapshot release,
        Guid releaseId, WorkDeliveryBranchBinding[] branches, WorkTask item, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        const string denied = "The report must replace a document from the same rejected release without changing its repository inputs.";
        var rejected = await db.WorkDeliveryExecutions.AsNoTracking().SingleOrDefaultAsync(e => e.Id == correction.ExecutionId &&
            e.PlanId == parent && e.BoardId == release.BoardId && e.Scope == release.Scope && e.WorkItemId == null &&
            e.Status == "Blocked", ct);
        if (rejected == null || WorkDeliveryService.Candidate(rejected) is not { } prior ||
            prior.ScopeRevision != rejected.ScopeRevision || prior.Digest != correction.CandidateDigest ||
            delivery.DependencyItemIds.Any(id => !prior.Documents.Any(d => d.ItemId == id) &&
                !correction.RemediationTaskIds!.Contains(id)) ||
            !release.ChildDeliveryDigests.Keys.ToHashSet().SetEquals(correction.RemediationTaskIds!) ||
            branches.Length != prior.Repositories.Count || branches.Any(b => b.Scope != release.Scope || b.ItemId != null ||
                !prior.Repositories.Any(r => r.RepositoryId == b.RepositoryId && r.SourceBranch == b.SourceBranch && r.TargetBranch == b.TargetBranch)))
            throw new UnauthorizedAccessException(denied);
        var selected = correction.SourceItemIds ?? (correction.SourceItemId is Guid single ? [single] : []);
        if (delivery.DependencyItemIds.Except(selected).Any())
            await RequireReplacementInputsAsync(db, plan, parent, correction, delivery, release, prior, item, assignment, ct);

        // In document-only plans the release depends on workflow tickets. The task which
        // produced the rejected document can be a transitive input through a Story and Epic.
        foreach (var id in delivery.DependencyItemIds.Except(release.PredecessorItemIds))
        {
            if (prior.Repositories.Count != 0 || !await db.WorkItemDependencies.AsNoTracking()
                .AnyAsync(d => d.WorkItemId == item.Id && d.DependsOnWorkItemId == id, ct))
                throw new UnauthorizedAccessException(denied);
            var original = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == parent, ct);
            var source = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == id, ct);
            await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, original, source, ct);
            if (!RetainsDocument(WorkDeliveryService.Scopes(original), release, prior, id, assignment.Evidence))
                throw new UnauthorizedAccessException(denied);
        }
        var ids = release.ChildDeliveryDigests.Keys.ToArray();
        var tasks = await db.CoreWorkTasks.AsNoTracking().Where(t => ids.Contains(t.Id) && t.IsExecutable &&
            t.OrganizationId == plan.OrganizationId && t.BoardId == release.BoardId && t.ArchivedAt == null).ToArrayAsync(ct);
        if (tasks.Length != ids.Length) throw new UnauthorizedAccessException(denied);
        foreach (var task in tasks)
        {
            var (current, binding) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
            if (current.Id != plan.Id || binding != null) throw new UnauthorizedAccessException(denied);
        }
        var digest = WorkDeliveryService.Digest(new { correction.Id, correction.Revision, prior.Digest, prior.Repositories, prior.Documents });
        return new(plan, branches.OrderBy(b => b.RepositoryId).ToArray(), digest,
            prior.Repositories.ToDictionary(r => r.RepositoryId, r => r.SourceCommitSha), releaseId,
            prior.Repositories.ToDictionary(r => r.RepositoryId, r => r.TargetCommitSha));
    }

    internal static bool RetainsDocument(IReadOnlyList<WorkDeliveryScopeSnapshot> scopes, WorkDeliveryScopeSnapshot release,
        WorkDeliveryCandidate candidate, Guid source, IReadOnlyList<WorkExecutionEvidence> evidence)
    {
        if (candidate.Repositories.Count != 0 || candidate.Documents.Where(d => d.ItemId == source).ToArray() is not [var document] ||
            scopes.Where(s => s.BoardId == release.BoardId && s.Scope == WorkExecutionScopes.Release && s.ItemId is null)
                .ToArray() is not [var previous] ||
            previous.PredecessorItemIds.Count == 0 || previous.PredecessorItemIds.Except(release.PredecessorItemIds).Any() ||
            previous.ChildIds.Except(release.ChildIds).Any()) return false;

        var pending = new Queue<Guid>(previous.PredecessorItemIds);
        var seen = new HashSet<Guid>();
        while (pending.TryDequeue(out var id))
        {
            if (!seen.Add(id)) continue;
            if (id == source) break;
            foreach (var scope in scopes.Where(s => s.BoardId == release.BoardId && s.TicketWorkflow?.TicketId == id))
                foreach (var predecessor in scope.PredecessorItemIds) pending.Enqueue(predecessor);
        }
        if (!seen.Contains(source)) return false;
        foreach (var entry in evidence.Where(e => e.Kind == "dependency-document.v1"))
        {
            var data = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(entry.Value);
            if (data.TryGetProperty("sourceWorkItemId", out var key) && key.TryGetGuid(out var task) && task == source &&
                WorkArtifactDelivery.TryRead(data, out var delivered) && delivered.ArtifactId == document.ArtifactId &&
                delivered.RevisionId == document.RevisionId && delivered.Sha256 == document.Sha256) return true;
        }
        return false;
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

    internal static async Task<WorkExecutionAssignment> PinAsync(CSweetDbContext db, ITrustedSourceControlHostClient? host,
        WorkTask item, WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var (plan, branches, dependenciesDigest, sources, releaseId, targets) = await RequireAsync(db, item, assignment, ct);
        if (branches.Length == 0) return assignment with { Candidate = null };
        if (host is null) throw new InvalidOperationException("The repository input snapshot service is unavailable.");
        var repositories = new List<WorkDeliveryRepositoryCandidate>();
        foreach (var binding in branches)
        {
            var repository = await RepositoryAsync(db, item.OrganizationId, assignment.BoardId, assignment.OrganizationUserId, binding.RepositoryId, ct);
            var head = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "inspect", $"artifact-input:{assignment.AttemptId:N}"), ct);
            if (head.Error is not null || head.SourceCommitSha.Length != 40 || !head.SourceCommitSha.All(Uri.IsHexDigit))
                throw new InvalidOperationException("The approved Story input could not be pinned to an exact commit.");
            if (sources != null && sources[binding.RepositoryId] != head.SourceCommitSha ||
                targets != null && targets[binding.RepositoryId] != head.TargetCommitSha)
                throw new InvalidOperationException("The corrective branch has moved since the verified release input.");
            if (releaseId is Guid id)
            {
                if (head.TargetCommitSha.Length != 40 || !head.TargetCommitSha.All(Uri.IsHexDigit))
                    throw new InvalidOperationException("The release target could not be pinned to an exact commit.");
                var candidate = await WorkDeliveryService.PrepareRepositoryAsync(host, plan, id, repository, binding, head, ct);
                if (candidate.CandidateCommitSha.Length != 40 || !candidate.CandidateCommitSha.All(Uri.IsHexDigit))
                    throw new InvalidOperationException("The release input could not be pinned to an exact commit.");
                repositories.Add(candidate);
            }
            else repositories.Add(new(binding.RepositoryId, binding.SourceBranch, binding.SourceBranch,
                head.SourceCommitSha, head.SourceCommitSha, head.SourceCommitSha));
        }
        var pinned = new WorkDeliveryCandidate(InputDigest(assignment, repositories, dependenciesDigest, releaseId),
            plan.ScopeRevision, repositories, []);
        if (releaseId == null) return assignment with { Candidate = pinned };
        // The findings and earlier document may reference several older snapshots.
        // Supply the current identity independently of that history and of any test result.
        var context = new WorkExecutionEvidence("corrective-release-input.v1",
            "Repository versions prepared for the next review", WorkDeliveryService.Encode(new
            {
                releaseExecutionId = releaseId,
                inputs = repositories.Select(r => new { r.RepositoryId, reviewCommit = r.CandidateCommitSha }),
                scope = "Prior review versions are historical. The full release digest depends on the finished report.",
                verification = "This snapshot provides source only. If required test results are missing, request verification for the listed commit."
            }), "application/json");
        return assignment with { Candidate = pinned, Evidence = [.. assignment.Evidence, context] };
    }

    // Reused by live snapshot reads and completed asynchronous compute handoffs. The latter
    // has already relinquished its inbox lease; identity still comes from the protected assignment.
    internal static async Task<WorkDeliveryCandidate> AuthorizeAssignmentAsync(CSweetDbContext db, WorkTask item,
        WorkExecutionAssignment assignment, CancellationToken ct)
    {
        var (plan, branches, dependenciesDigest, sources, releaseId, targets) = await RequireAsync(db, item, assignment, ct);
        // A lease issued before merged inputs were introduced can finish reading
        // its original source only. Never reinterpret it as a new release snapshot.
        var sourceOnly = releaseId == null || targets == null && assignment.Candidate is { } saved &&
            saved.Digest == InputDigest(assignment, saved.Repositories, dependenciesDigest);
        if (assignment.OrganizationId != item.OrganizationId || assignment.TaskItemId != item.Id || assignment.BoardId != item.BoardId ||
            assignment.PlanningRevision != item.PlanningRevision || assignment.AssignmentRevision != item.AssignmentRevision ||
            assignment.DeliveryPlanId != plan.Id || assignment.ScopeRevision != plan.ScopeRevision || assignment.WorkstreamId != plan.WorkstreamId ||
            assignment.Candidate is not { Documents.Count: 0, Repositories.Count: > 0 } candidate || candidate.ScopeRevision != plan.ScopeRevision ||
            candidate.Digest != InputDigest(assignment, candidate.Repositories, dependenciesDigest, sourceOnly ? null : releaseId) ||
            candidate.Repositories.Count != branches.Length ||
            candidate.Repositories.Select(r => r.RepositoryId).Distinct().Count() != branches.Length ||
            sources != null && candidate.Repositories.Any(r => sources.GetValueOrDefault(r.RepositoryId) != r.SourceCommitSha) ||
            targets != null && candidate.Repositories.Any(r => targets.GetValueOrDefault(r.RepositoryId) != r.TargetCommitSha) ||
            candidate.Repositories.Any(r => !branches.Any(b => b.RepositoryId == r.RepositoryId && b.SourceBranch == r.SourceBranch &&
                (sourceOnly ? r.SourceBranch == r.TargetBranch && r.SourceCommitSha == r.TargetCommitSha && r.SourceCommitSha == r.CandidateCommitSha
                    : b.TargetBranch == r.TargetBranch))))
            throw new UnauthorizedAccessException("The saved repository input no longer belongs to the current accepted assignment.");
        foreach (var repository in candidate.Repositories)
            await RepositoryAsync(db, item.OrganizationId, assignment.BoardId, assignment.OrganizationUserId, repository.RepositoryId, ct);
        return candidate;
    }

    internal static string InputDigest(WorkExecutionAssignment assignment, IReadOnlyList<WorkDeliveryRepositoryCandidate> repositories,
        string dependenciesDigest, Guid? releaseId = null) =>
        WorkDeliveryService.Digest(new { purpose = "artifact-repository-input-v1", assignment.DeliveryPlanId, assignment.ScopeRevision,
            assignment.ExecutionId, assignment.StageExecutionId, assignment.AttemptId, assignment.TaskItemId,
            assignment.AssignmentRevision, assignment.PlanningRevision, repositories,
            dependenciesDigest = releaseId == null ? dependenciesDigest : WorkDeliveryService.Digest(new { releaseId, dependenciesDigest }) });
}
