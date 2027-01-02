using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    private sealed record AcceptedProposal(WorkOutcomeBasis Basis, WorkProposalReview Proposal);
    private static string ProposalReviewKey(Guid session) => $"$proposal:{session:N}";

    // Called under the project's existing reconciliation transaction and lock.
    // Pre-publication review has no item IDs yet. It never changes verified coverage.
    private async Task<string> RecordProposalReviewAsync(Workstream project, Guid actor,
        WorkOutcomeBasis basis, WorkProposalReview proposal, CancellationToken ct)
    {
        if (!await db.WorkBoards.AsNoTracking().AnyAsync(b => b.Id == proposal.BoardId &&
            b.OrganizationId == project.OrganizationId && b.WorkstreamId == project.Id &&
            b.ManagerOrganizationUserId == actor && b.ArchivedAt == null, ct))
            throw new UnauthorizedAccessException("Only the current project and board manager can accept this mapping.");

        var key = ProposalReviewKey(proposal.CoordinationSessionId);
        var existing = await Records(project).Where(r => r.Key == key)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct);
        var value = new AcceptedProposal(basis, proposal);
        var revision = (existing?.Revision ?? 0) + 1;
        if (existing != null)
        {
            if (existing.ActorId == actor && existing.DataJson == Encode(value))
                return WorkProposalAdmission.Digest(proposal);
            // A fresh review can reauthorize the same submission after a
            // basis change. Never replace already reserved content or keys.
            var prior = Decode<AcceptedProposal>(existing.DataJson);
            if (prior.Basis == basis || prior.Proposal.BoardId != proposal.BoardId ||
                prior.Proposal.ArtifactDigest != proposal.ArtifactDigest || proposal.Items == null ||
                !prior.Proposal.Items.SequenceEqual(proposal.Items))
                throw new ArgumentException("Reconcile the existing submission on the current basis. Changed items need a new proposal.");
        }

        WorkProposalAdmission.Validate(proposal, await ReviewInventoryAsync(project,ct), basis);

        var references = proposal.Results.SelectMany(r => r.ExistingWorkItemIds ?? []).Distinct().ToArray();
        if (references.Length > 0 && await db.CoreWorkTasks.AsNoTracking().CountAsync(t =>
            t.OrganizationId == project.OrganizationId && t.Board != null && t.Board.WorkstreamId == project.Id &&
            t.ArchivedAt == null && t.Status != WorkTaskStatus.Cancelled && t.IsExecutable &&
            references.Contains(t.Id), ct) != references.Length)
            throw new ArgumentException("Existing coverage requires current executable work in this project.");
        var waits = proposal.Results.Select(r => r.AwaitingDecision).OfType<WorkOutcomeDecision>().Distinct().ToArray();
        if (waits.Length > 0)
        {
            var ids = waits.Select(w => w.DecisionId).ToArray();
            var pending = await db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == project.OrganizationId &&
                d.WorkstreamId == project.Id && ids.Contains(d.Id) && d.Status == DecisionStatuses.Pending &&
                d.SupersededByDecisionId == null).ToDictionaryAsync(d => d.Id, ct);
            if (waits.Any(w => !pending.TryGetValue(w.DecisionId, out var d) || d.Revision != w.Revision))
                throw new ArgumentException("A pending dependency must reference the current decision and revision.");
        }
        Append(project,key,revision,actor,value);
        var now = clock.GetUtcNow();
        var wake = new GenericResourceEvent(Guid.NewGuid(), now,
            new(project.OrganizationId,project.Id,null,null,null,null,null,Guid.NewGuid(),null,project.ProfileKey),
            "WorkProposalReview",proposal.CoordinationSessionId,revision,"work.outcomes","proposal.reviewed",
            JsonSerializer.SerializeToElement(basis, Json));
        db.AgentPlatformEventOutbox.Add(new()
        {
            Id=Guid.NewGuid(), OrganizationId=project.OrganizationId, EventType=WorkstreamEventNames.ChangedV2,
            IdempotencyKey=$"review:{project.Id:N}:{proposal.CoordinationSessionId:N}:{revision}", DataJson=Encode(wake),
            Status=AgentPlatformEventOutboxStatus.Pending, NextAttemptAt=now, OccurredAt=now
        });
        return WorkProposalAdmission.Digest(proposal);
    }

    private async Task<WorkOutcomePage> ReviewInventoryAsync(Workstream project,CancellationToken ct)
    {
        var inventory = await ReadAsync(project, new(project.Id, PageSize:50), true, ct);
        var rows = inventory.Outcomes.ToList();
        var page = inventory;
        while (page.NextCursor is { } cursor && rows.Count < 1000)
        {
            page = await ReadAsync(project, new(project.Id, Cursor:cursor, PageSize:50), true, ct);
            if (page.Basis != inventory.Basis || page.Historical || page.IncompleteReasons.Count != 0 ||
                page.Total != inventory.Total || page.SourceProposalId != inventory.SourceProposalId || page.Outcomes.Count == 0)
                throw new InvalidOperationException("The current outcome inventory is incomplete or changed during review.");
            rows.AddRange(page.Outcomes);
        }
        return inventory with { Outcomes = rows, NextCursor = page.NextCursor };
    }

    internal async Task<(Workstream Project, WorkProposalReview Review)?> RequireReviewedItemAsync(
        WorkTask item, bool creating, CancellationToken ct)
    {
        if (item.BoardId is not Guid boardId || item.ProposalCoordinationSessionId is not Guid session) return null;
        var board = await db.WorkBoards.AsNoTracking().Where(b => b.Id == boardId && b.OrganizationId == item.OrganizationId &&
            b.ArchivedAt == null).Select(b => new {b.WorkstreamId,b.ManagerOrganizationUserId}).SingleOrDefaultAsync(ct);
        if (board?.WorkstreamId is not Guid projectId) return null;
        var key = ProposalReviewKey(session);
        var record = await db.WorkOutcomeRecords.AsNoTracking().Where(r =>
            r.OrganizationId == item.OrganizationId && r.WorkstreamId == projectId && r.Key == key)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct);
        var planning = item.PlanningSpecificationJson == null ? null :
            JsonSerializer.Deserialize<WorkItemPlanningSpecification>(item.PlanningSpecificationJson, Json);
        planning = await AcceptedDocumentDependencies.DeclaredPlanningAsync(db, item, planning, ct);
        var group = RefinementPublication.ReadGroup(planning);
        if (record == null)
        {
            // Previously published groups continue under their original membership checks.
            // A partial upgrade may finish a retained group but cannot begin a new one.
            if (creating && (group != null || item.ProposalItemKey?.StartsWith("refinement-proposal-item:v1:",StringComparison.Ordinal) == true))
            {
                var retained = await db.CoreWorkTasks.AsNoTracking().Where(t => t.BoardId == boardId &&
                    t.OrganizationId == item.OrganizationId && t.ProposalCoordinationSessionId == session &&
                    t.ProposalArtifactDigest == item.ProposalArtifactDigest && t.ArchivedAt == null)
                    .Select(t => t.PlanningSpecificationJson).ToListAsync(ct);
                if (group == null || !retained.Any(p => p != null &&
                    RefinementPublication.ReadGroup(JsonSerializer.Deserialize<WorkItemPlanningSpecification>(p,Json)) == group))
                    throw new InvalidOperationException("A current reviewed result mapping is required before refinement publication.");
            }
            return null;
        }
        var accepted = Decode<AcceptedProposal>(record.DataJson);
        var review = accepted.Proposal;
        var member = review.Items.SingleOrDefault(i => i.Key == item.ProposalItemKey);
        if (review.BoardId != boardId || review.ArtifactDigest != item.ProposalArtifactDigest || member == null ||
            member.Executable != item.IsExecutable || planning == null ||
            group != RefinementPublication.Group(review.Items.Select(i => i.Key)))
            throw new InvalidOperationException("The item is absent from the accepted proposal or its reviewed group changed.");
        var project = await db.Workstreams.BusinessProjects().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == projectId && p.OrganizationId == item.OrganizationId, ct);
        if (project == null || project.Status is WorkstreamStatus.Completed or WorkstreamStatus.Cancelled ||
            record.ActorId == null || board.ManagerOrganizationUserId != record.ActorId ||
            project.AccountableManagerOrganizationUserId != record.ActorId ||
            !await db.CoreOrganizationUsers.AnyAsync(u => u.Id == record.ActorId && u.OrganizationId == item.OrganizationId &&
                u.IsActive && u.ArchivedAt == null,ct))
            throw new UnauthorizedAccessException("The current project and board owner must reconcile the review.");
        var scope = Capture(project,await RetainedAsync(project,null,ct),project.Revision);
        if (accepted.Basis.ApprovedRevision != scope.Revision || accepted.Basis.Digest != scope.Hash ||
            creating && accepted.Basis.CoverageRevision != await VersionAsync(project,ct))
            throw new InvalidOperationException("The proposal basis changed. Retain existing work and review affected coverage.");

        var related = planning.DependencyItemIds.ToList();
        if (item.ParentWorkTaskId.HasValue) related.Add(item.ParentWorkTaskId.Value);
        var links = await db.CoreWorkTasks.AsNoTracking().Where(t => related.Contains(t.Id) &&
            t.OrganizationId == item.OrganizationId && t.BoardId == boardId && t.ArchivedAt == null &&
            t.ProposalCoordinationSessionId == session && t.ProposalArtifactDigest == review.ArtifactDigest)
            .ToDictionaryAsync(t => t.Id, t => t.ProposalItemKey, ct);
        string Resolve(Guid id) => links.TryGetValue(id,out var value) && value != null
            ? value : throw new InvalidOperationException("The approved parent or prerequisite is missing.");
        var digest = WorkProposalAdmission.ContentDigest(item.Title,item.Description,item.Kind.ToString(),item.TypeKey,
            item.ParentWorkTaskId is Guid parent ? Resolve(parent) : null,
            planning.DependencyItemIds.Select(Resolve).ToArray(),planning);
        if (member.ContentDigest != digest)
            throw new InvalidOperationException("The reviewed assignment content or dependencies changed before execution.");
        return (project, review);
    }
}
