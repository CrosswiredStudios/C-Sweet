using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// One resolver for publication and recovery. Correction acceptance owns the mapping;
// neither an agent's prose nor a newer timestamp can replace a declared input.
internal static class AcceptedDocumentDependencies
{
    internal const string Event = "dependency.correction-bound";
    private const int MaximumHistory = 9;
    internal sealed record Binding(Guid SourceItemId, Guid ReplacementItemId, Guid CorrectionId,
        Guid SourcePlanId, Guid AcceptedExecutionId, WorkDeliveryDocumentCandidate Document);

    // Corrective document-only releases deliberately have no Story workflow. Establish their
    // owning Story from the explicit accepted source mapping, never from a scope-name exception.
    internal static async Task<bool> IsCurrentCorrectionDocumentAsync(CSweetDbContext db, WorkDeliveryPlan consumer,
        WorkTask item, WorkTask dependency, WorkDeliveryPlan source, WorkExecutionEvidence document, CancellationToken ct)
    {
        if (dependency.DeliverySpecificationJson is not { } json) return false;
        var declared = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json).DependencyItemIds;
        var specifications = await db.CoreWorkTasks.AsNoTracking().Where(t => declared.Contains(t.Id) &&
            t.OrganizationId == consumer.OrganizationId && t.BoardId == item.BoardId && t.DeliverySpecificationJson != null)
            .Select(t => t.DeliverySpecificationJson!).ToListAsync(ct);
        var parentIds = specifications.Select(WorkDeliveryService.Decode<WorkItemDeliverySpecification>)
            .Where(d => d.DeliveryPlanId.HasValue).Select(d => d.DeliveryPlanId!.Value).Distinct().ToArray();
        var parents = await db.WorkDeliveryPlans.AsNoTracking().Where(p => parentIds.Contains(p.Id) &&
            p.OrganizationId == consumer.OrganizationId && p.WorkstreamId == consumer.WorkstreamId &&
            (p.Status == "Paused" || p.Status == "Cancelled")).ToListAsync(ct);
        var links = parents.SelectMany(p => WorkDeliveryService.Corrections(p).Where(c => c.FollowUpPlanId == source.Id &&
            c.Status == "Completed" && c.BoardId == item.BoardId && c.RemediationTaskIds?.Contains(dependency.Id) == true)).ToArray();
        if (links.Length != 1) return false;
        var ids = (links[0].SourceItemIds ?? (links[0].SourceItemId is Guid id ? [id] : Array.Empty<Guid>())).Intersect(declared).ToArray();
        if (ids.Length == 0 || !WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(document.Value), out var reference)) return false;
        var bindings = await ResolveAsync(db, consumer, item, ids, ct);
        return !bindings.Any(b => b.SourceItemId == dependency.Id) && bindings.Any(b => b.ReplacementItemId == dependency.Id &&
            b.Document == new WorkDeliveryDocumentCandidate(dependency.Id, reference.ArtifactId, reference.RevisionId, reference.Sha256));
    }

    internal static async Task<IReadOnlyList<Binding>> ResolveAsync(CSweetDbContext db, WorkDeliveryPlan consumer,
        WorkTask item, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var result = new List<Binding>();
        async Task Visit(Guid id, HashSet<Guid> path)
        {
            if (!path.Add(id) || path.Count > 9)
                throw new InvalidOperationException("The accepted dependency correction chain is cyclic or exceeds its bound.");
            var source = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id &&
                t.OrganizationId == consumer.OrganizationId && t.BoardId == item.BoardId && t.ArchivedAt == null, ct);
            if (source?.DeliverySpecificationJson is not { } json || WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json)
                    is not { DeliveryKind: "Artifact", DeliveryPlanId: Guid sourcePlanId } sourceDelivery) return;
            var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == sourcePlanId &&
                p.OrganizationId == consumer.OrganizationId && p.WorkstreamId == consumer.WorkstreamId, ct)
                ?? throw new InvalidOperationException("Restore the dependency's project delivery plan.");
            var links = WorkDeliveryService.Corrections(plan).Where(c => c.BoardId == item.BoardId &&
                (c.SourceItemId == id || c.SourceItemIds?.Contains(id) == true)).ToArray();
            // Corrective authors retain their rejected input; consumers use the accepted successor.
            if (links.Any(c => c.RemediationTaskIds?.Contains(item.Id) == true)) return;
            if (links.Length == 0) return;
            if (links is not [var link] || link.Status != "Completed" || link.FollowUpPlanId is not Guid nextId ||
                link.RemediationTaskIds is not { Count: > 0 } repairs || link.FindingIds.Count == 0 ||
                link.OwnerOrganizationUserId != plan.ManagerOrganizationUserId ||
                plan.ManagerOrganizationUserId != consumer.ManagerOrganizationUserId || plan.Status is not ("Paused" or "Cancelled"))
                throw new InvalidOperationException("The superseded dependency requires one accepted, manager-owned corrective handoff.");
            await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, plan, source, ct);
            var rejected = await db.WorkDeliveryExecutions.AsNoTracking().SingleOrDefaultAsync(e => e.Id == link.ExecutionId &&
                e.PlanId == plan.Id && e.BoardId == item.BoardId && e.ScopeRevision == plan.ScopeRevision && e.Status == "Superseded", ct);
            if (rejected is null || WorkDeliveryService.Candidate(rejected) is not { } prior || prior.Digest != link.CandidateDigest ||
                prior.ScopeRevision != rejected.ScopeRevision || prior.Documents.Count(d => d.ItemId == id) != 1)
                throw new InvalidOperationException("The rejected dependency candidate no longer matches its corrective handoff.");
            var board = await db.WorkBoards.AsNoTracking().SingleAsync(b => b.Id == item.BoardId && b.OrganizationId == plan.OrganizationId, ct);
            var originalEvidence = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, plan.OrganizationId, board, [id], ct,
                includeCode: false, includeQualityReceipts: true);
            var originalDocument = originalEvidence.SingleOrDefault(e => e.Kind == "dependency-document.v1");
            if (originalDocument is null || !originalEvidence.Any(e => e.Kind == "dependency-quality.v1") ||
                !WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(originalDocument.Value), out var original) ||
                !prior.Documents.Contains(new(id, original.ArtifactId, original.RevisionId, original.Sha256)))
                throw new InvalidOperationException("The original dependency document changed after its corrective review.");
            var findings = await db.Set<WorkDeliveryFinding>().AsNoTracking().Where(f => f.PlanId == plan.Id &&
                f.ExecutionId == rejected.Id && f.OrganizationId == plan.OrganizationId && f.CandidateDigest == link.CandidateDigest).ToListAsync(ct);
            if (findings.Any(f => f.Status == "Open") || link.FindingIds.Any(id => !findings.Any(f => f.Id == id && f.Status == "Resolved")))
                throw new InvalidOperationException("The dependency correction still has unresolved findings.");
            var next = await db.WorkDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == nextId &&
                p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
                p.ManagerOrganizationUserId == plan.ManagerOrganizationUserId, ct)
                ?? throw new InvalidOperationException("The dependency correction has no same-project successor.");
            var accepted = await db.WorkDeliveryExecutions.AsNoTracking().SingleOrDefaultAsync(e => e.PlanId == next.Id &&
                e.BoardId == item.BoardId && e.Scope == rejected.Scope && e.WorkItemId == rejected.WorkItemId &&
                e.ScopeRevision == next.ScopeRevision && (e.Status == "Completed" || e.Status == "Superseded"), ct);
            if (accepted is null || WorkDeliveryService.Candidate(accepted) is not { } candidate || candidate.ScopeRevision != accepted.ScopeRevision)
                throw new InvalidOperationException("The corrective dependency candidate has not been accepted.");
            var mapped = new List<(WorkTask Task, WorkDeliveryDocumentCandidate Document)>();
            foreach (var repairId in repairs.Distinct())
            {
                var repair = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == repairId &&
                    t.OrganizationId == plan.OrganizationId && t.BoardId == item.BoardId && t.ArchivedAt == null, ct);
                if (repair?.DeliverySpecificationJson is not { } repairJson) continue;
                var delivery = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(repairJson);
                if (!delivery.DependencyItemIds.Contains(id)) continue;
                if (repair.Id == item.Id || repair.ParentWorkTaskId != source.ParentWorkTaskId ||
                    repair.Status != WorkTaskStatus.Completed || !repair.IsExecutable || delivery.DeliveryPlanId != next.Id ||
                    delivery.DeliveryKind != "Artifact" || delivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(delivery.BaseBranch) ||
                    sourceDelivery.RepositoryId != Guid.Empty || !string.IsNullOrEmpty(sourceDelivery.BaseBranch) ||
                    !sourceDelivery.Requirements.All(delivery.Requirements.Contains) ||
                    !sourceDelivery.AcceptanceCriteria.All(delivery.AcceptanceCriteria.Contains) ||
                    !(sourceDelivery.Constraints ?? []).All(c => (delivery.Constraints ?? []).Contains(c)))
                    throw new InvalidOperationException("The corrective dependency changed its original obligations or owning scope.");
                await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, next, repair, ct);
                var current = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, plan.OrganizationId,
                    board, [repair.Id], ct,
                    includeCode: false, includeQualityReceipts: true);
                var document = current.SingleOrDefault(e => e.Kind == "dependency-document.v1");
                if (document is null || !current.Any(e => e.Kind == "dependency-quality.v1") ||
                    !WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(document.Value), out var reference))
                    throw new InvalidOperationException("The corrective dependency requires its exact independent quality receipt.");
                var expected = new WorkDeliveryDocumentCandidate(repair.Id, reference.ArtifactId, reference.RevisionId, reference.Sha256);
                if (candidate.Documents.Count(d => d.ItemId == repair.Id) != 1 || !candidate.Documents.Contains(expected))
                    throw new InvalidOperationException("The accepted correction does not contain the current exact dependency document.");
                mapped.Add((repair, expected));
            }
            if (mapped.Count == 0) throw new InvalidOperationException("The correction does not explicitly map this dependency to accepted work.");
            foreach (var (repair, document) in mapped)
            {
                result.Add(new(id, repair.Id, link.Id, plan.Id, accepted.Id, document));
                await Visit(repair.Id, new(path));
            }
        }
        foreach (var id in ids.Distinct()) await Visit(id, []);
        return result.Distinct().ToArray();
    }

    // Clock order can differ from commit order. Read the bounded history once per
    // view and use the writer's item revision in both directions on every provider.
    private static async Task<JsonElement[]> HistoryAsync(CSweetDbContext db, WorkTask item, CancellationToken ct)
    {
        var rows = await db.WorkItemActivities.AsNoTracking().Where(a => a.WorkItemId == item.Id &&
            a.OrganizationId == item.OrganizationId && a.BoardId == item.BoardId &&
            a.EventType == Event && a.ActorKind == GrantSubjectKind.AutomationIdentity)
            .Select(a => a.DataJson).Take(MaximumHistory + 1).ToListAsync(ct);
        if (rows.Count > MaximumHistory)
            throw new InvalidOperationException("The retained input correction history requires owner-directed replanning.");
        if (rows.Count == 0) return [];
        var history = new SortedDictionary<long, JsonElement>();
        foreach (var row in rows)
        {
            var data = JsonSerializer.Deserialize<JsonElement>(row);
            if (!data.TryGetProperty("bindings", out var bindings) || bindings.ValueKind != JsonValueKind.Array ||
                bindings.GetArrayLength() == 0)
                throw new InvalidOperationException("The retained input correction is missing its bindings.");
            if (!data.TryGetProperty("boundRevision", out var revision) || !revision.TryGetInt64(out var value) ||
                !history.TryAdd(value, data))
                throw new InvalidOperationException("The input correction history has no unique revision order.");
        }
        return history.Values.ToArray();
    }

    // Proposal admission still checks the exact reviewed logical assignment. Only this code-owned,
    // fully captured dependency substitution may project it back; changed text/staffing is never excused.
    internal static async Task<WorkItemPlanningSpecification?> DeclaredPlanningAsync(CSweetDbContext db, WorkTask item,
        WorkItemPlanningSpecification? current, CancellationToken ct)
    {
        if (current is null) return null;
        foreach (var data in (await HistoryAsync(db, item, ct)).Reverse())
        {
            var original = WorkDeliveryService.Decode<WorkItemPlanningSpecification>(data.GetProperty("originalPlanning").GetString()!);
            var bindings = data.GetProperty("bindings").Deserialize<Binding[]>(WorkDeliveryService.Json)!;
            Guid[] Expand(Guid id) => bindings.Where(b => b.SourceItemId == id).ToArray() is { Length: > 0 } found
                ? found.SelectMany(b => Expand(b.ReplacementItemId)).Distinct().ToArray() : [id];
            if (WorkDeliveryService.Encode(original with { DependencyItemIds = original.DependencyItemIds.SelectMany(Expand).Distinct().ToArray() })
                    != WorkDeliveryService.Encode(current))
                throw new InvalidOperationException("The dependency substitution no longer matches its retained reviewed planning.");
            current = original;
        }
        return current;
    }

    internal static async Task<IReadOnlyList<WorkExecutionEvidence>> EvidenceAsync(CSweetDbContext db, WorkTask item, CancellationToken ct) =>
        (await HistoryAsync(db, item, ct))
        .Select(data => new WorkExecutionEvidence("dependency-correction.v1", "Accepted input correction provenance",
            data.GetProperty("bindings").GetRawText(), "application/json")).ToArray();

    // Caller owns the plan/dispatch transaction and saves the mutation with its notifications.
    internal static async Task<bool> BindAsync(CSweetDbContext db, WorkDeliveryPlan plan, WorkTask item,
        DateTimeOffset now, CancellationToken ct)
    {
        if (item.DeliverySpecificationJson is not { } json || item.PlanningSpecificationJson is not { } planningJson ||
            WorkDeliveryService.Decode<WorkItemDeliverySpecification>(json) is not { DeliveryKind: "Artifact" or "Code" } delivery ||
            delivery.DeliveryPlanId != plan.Id || !item.IsExecutable || item.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled) return false;
        var planning = WorkDeliveryService.Decode<WorkItemPlanningSpecification>(planningJson);
        var bindings = await ResolveAsync(db, plan, item, delivery.DependencyItemIds, ct);
        if (bindings.Count == 0) return false;
        if (plan.Status is not ("Draft" or "Active") || item.Status is not (WorkTaskStatus.Backlog or WorkTaskStatus.Ready) ||
            !planning.DependencyItemIds.Order().SequenceEqual(delivery.DependencyItemIds.Order()) ||
            await db.WorkItemApprovals.AnyAsync(a => a.WorkItemId == item.Id, ct) ||
            await db.WorkItemActivities.CountAsync(a => a.WorkItemId == item.Id && a.EventType == Event, ct) >= MaximumHistory ||
            await db.WorkExecutionAttempts.AnyAsync(a => a.StageExecution!.ItemExecution!.WorkItemId == item.Id, ct) ||
            await db.WorkDeliveryExecutions.AnyAsync(e => e.PlanId == plan.Id &&
                (e.CandidateJson != null || e.AcceptanceJson != null || e.Promotions.Any() || e.Stages.Any(s => s.Attempts.Any())), ct))
            throw new InvalidOperationException("Accepted input corrections require an unstarted consumer and uncaptured delivery; preserve existing work for owner-directed replanning.");
        if (!await db.ProjectParticipants.AnyAsync(p => p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
                p.OrganizationUserId == plan.ManagerOrganizationUserId && p.RemovedAt == null, ct))
            throw new UnauthorizedAccessException("The current delivery manager must still participate in this project.");
        var manager = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == plan.ManagerOrganizationUserId &&
            u.OrganizationId == plan.OrganizationId && u.IsActive && u.ArchivedAt == null, ct);
        if (manager is null || !(await new ScopedActionAuthorizationService(db).AuthorizeAsync(plan.OrganizationId,
                manager.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser,
                manager.AgentInstallationId ?? manager.Id, WorkDeliveryCapabilities.Control, GrantScopeKind.Workstream, plan.WorkstreamId, ct)).Allowed ||
            !await db.Workstreams.AnyAsync(p => p.Id == plan.WorkstreamId && p.OrganizationId == plan.OrganizationId &&
                (p.Status == WorkstreamStatus.Active || p.Status == WorkstreamStatus.Approved), ct))
            throw new UnauthorizedAccessException("Current project delivery authority is required to bind accepted corrections.");
        var scopes = WorkDeliveryService.Scopes(plan).ToArray();
        if (plan.Status == "Active") await WorkDeliveryTaskAuthorization.RequirePinnedInputsAsync(db, plan, item, ct);
        Guid[] Expand(Guid id) => bindings.Where(b => b.SourceItemId == id).ToArray() is { Length: > 0 } matches
            ? matches.SelectMany(b => Expand(b.ReplacementItemId)).Distinct().ToArray() : [id];
        var ids = delivery.DependencyItemIds.SelectMany(Expand).Distinct().ToArray();
        if (ids.Contains(item.Id)) throw new InvalidOperationException("A corrective input cannot make its consumer depend on itself.");
        var edges = await db.WorkItemDependencies.Where(d => d.WorkItemId == item.Id).ToListAsync(ct);
        if (!edges.Select(d => d.DependsOnWorkItemId).Order().SequenceEqual(delivery.DependencyItemIds.Distinct().Order()))
            throw new InvalidOperationException("Reconcile the declared dependency graph before binding accepted corrections.");
        var originalPins = scopes.Where(s => s.ChildDeliveryDigests.ContainsKey(item.Id)).Select(s => new
        { s.Scope, s.ItemId, digest = s.ChildDeliveryDigests[item.Id], input = s.ChildInputs?.SingleOrDefault(i => i.ItemId == item.Id) }).ToArray();
        var originalRevision = item.Revision;
        item.PlanningSpecificationJson = WorkDeliveryService.Encode(planning with { DependencyItemIds = ids });
        item.DeliverySpecificationJson = WorkDeliveryService.Encode(delivery with { DependencyItemIds = ids });
        foreach (var edge in edges.Where(e => !ids.Contains(e.DependsOnWorkItemId)))
        { item.Dependencies.Remove(edge); db.WorkItemDependencies.Remove(edge); }
        foreach (var id in ids.Except(edges.Select(e => e.DependsOnWorkItemId)))
        { var edge = new WorkItemDependency { WorkItemId = item.Id, DependsOnWorkItemId = id }; item.Dependencies.Add(edge); db.WorkItemDependencies.Add(edge); }
        var assignments = await db.WorkItemStageAssignments.AsNoTracking().Where(a => a.WorkItemId == item.Id).ToListAsync(ct);
        for (var i = 0; i < scopes.Length; i++)
        {
            if (!scopes[i].ChildDeliveryDigests.ContainsKey(item.Id)) continue;
            var digests = scopes[i].ChildDeliveryDigests.ToDictionary();
            digests[item.Id] = WorkDeliveryService.TaskDeliveryDigest(item, assignments);
            scopes[i] = scopes[i] with { ChildDeliveryDigests = digests,
                ChildInputs = scopes[i].ChildInputs?.Select(input => input.ItemId == item.Id ? input with
                    { DeliverySpecificationJson = item.DeliverySpecificationJson } : input).ToArray() };
        }
        plan.ScopesJson = WorkDeliveryService.Encode(scopes); plan.Revision++; plan.UpdatedAt = now;
        item.Revision++; item.UpdatedAt = now;
        var effectId = Guid.NewGuid();
        var key = $"{Event}:{item.Id:N}:{WorkDeliveryService.Digest(bindings)}";
        db.WorkItemActivities.Add(new() { Id = effectId, OrganizationId = plan.OrganizationId, BoardId = item.BoardId!.Value,
            WorkItemId = item.Id, EventType = Event, Action = "work.delivery.correction.bind",
            ActorKind = GrantSubjectKind.AutomationIdentity, ActorSubjectId = plan.Id, ActorDisplayName = "Accepted delivery corrections",
            IdempotencyKey = key,
            DataJson = WorkDeliveryService.Encode(new { bindings, originalRevision, boundRevision = item.Revision,
                originalPlanning = planningJson, originalDelivery = json, originalPins }), OccurredAt = now });
        var wake = new GenericResourceEvent(effectId, now,
            new(plan.OrganizationId, plan.WorkstreamId, null, item.BoardId, item.Id, null, null, effectId, null, null),
            "WorkItem", item.Id, item.Revision, item.TypeKey, Event, JsonSerializer.SerializeToElement(new { bindings }, WorkDeliveryService.Json));
        db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId,
            EventType = WorkstreamEventNames.WorkItemChangedV1, IdempotencyKey = key,
            DataJson = WorkDeliveryService.Encode(wake), OccurredAt = now, NextAttemptAt = now });
        return true;
    }
}
