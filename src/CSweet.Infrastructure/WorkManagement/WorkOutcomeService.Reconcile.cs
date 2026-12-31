using System.Text.Json;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    public async Task<WorkOutcomeReceipt> ReconcileAsync(Guid org, Guid actor, ReconcileWorkOutcomesRequest command,
        CancellationToken ct)
    {
        if (command.Expected is null || string.IsNullOrWhiteSpace(command.IdempotencyKey) ||
            command.IdempotencyKey.Length > 160 || command.Changes is not { Count: <= 50 } ||
            (command.Changes.Count == 0) != (command.Proposal != null) ||
            command.Changes.Any(x => x is null || string.IsNullOrWhiteSpace(x.Key) || x.Key.Length > 100 ||
                string.IsNullOrWhiteSpace(x.Rationale) || x.Rationale.Length > 1000 || x.WorkItemIds?.Length > 50 || x.IssueIds?.Length > 50 ||
                x.ProposalSessionIds?.Length > 50 || x.FindingIds?.Length > 50 || x.Proofs?.Length > 20) ||
            command.Changes.Select(x => x.Key).Distinct().Count() != command.Changes.Count)
            throw new ArgumentException("Supply a reviewed basis, a bounded command key and up to 50 distinct, explained changes.");

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "Workstreams" WHERE "OrganizationId" = {org} AND "Id" = {command.WorkstreamId} FOR UPDATE""", ct);
        var project = await db.Workstreams.BusinessProjects().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == command.WorkstreamId && p.OrganizationId == org, ct);
        if (project is null || project.AccountableManagerOrganizationUserId != actor ||
            !await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == org && x.Id == actor && x.IsActive && x.ArchivedAt == null, ct))
            throw new UnauthorizedAccessException("Only the current accountable manager can reconcile project coverage.");

        var resource = $"work-outcomes:{project.Id:N}";
        var digest = Digest(command);
        var replay = await db.DurableMutationReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org &&
            x.PrincipalId == actor && x.ResourceKey == resource && x.MutationKey == command.IdempotencyKey, ct);
        if (replay is not null)
        {
            if (replay.ContentDigest != digest) throw new ArgumentException("The mutation key belongs to another coverage change.");
            return Decode<WorkOutcomeReceipt>(replay.ResultJson);
        }

        var retained = await RetainedAsync(project, null, ct);
        var scope = Capture(project, retained, project.Revision);
        var basis = new WorkOutcomeBasis(scope.Revision, await VersionAsync(project, ct), scope.Hash);
        if (command.Expected != basis) return new(project.Id, basis, false, [], "basis-changed");
        if (scope.Errors.Length != 0 || project.Status is WorkstreamStatus.Completed or WorkstreamStatus.Cancelled)
            throw new InvalidOperationException("A complete, nonterminal approved project is required.");
        var changed = new List<Binding>();
        var reviewedDigest = command.Proposal == null ? null :
            await RecordProposalReviewAsync(project, actor, basis, command.Proposal, ct);
        var previous = await LatestAsync(project, command.Changes.Select(x => x.Key).ToArray(), basis.CoverageRevision, ct);
        var facts = await FactsAsync(project, command.Changes, ct);
        foreach (var link in command.Changes)
        {
            var row = scope.Rows.SingleOrDefault(x => x.Key == link.Key)
                ?? throw new ArgumentException("A requirement is absent from the reviewed project.");
            var errors = new HashSet<string>();
            var binding = facts.Bind(scope, row, link, errors);
            facts.ValidateReferences(binding, errors);
            if (errors.Count > 0) throw new ArgumentException("Invalid coverage references: " + string.Join(", ", errors));
            if (previous.TryGetValue(link.Key, out var old))
            {
                if (old.DataJson == Encode(binding)) continue;
                var prior = Decode<Binding>(old.DataJson).Coverage.Decision;
                if (prior != null && prior != link.Decision &&
                    (link.Decision == null || facts.Decisions[link.Decision.DecisionId].SupersedesDecisionId != prior.DecisionId))
                    throw new ArgumentException("Changing a decided policy requires an explicit superseding decision.");
            }
            changed.Add(binding);
        }

        var keys = changed.Select(x => x.Coverage.Key).Order(StringComparer.Ordinal).ToArray();
        var now = clock.GetUtcNow();
        if (changed.Count > 0)
        {
            basis = basis with { CoverageRevision = basis.CoverageRevision + 1 };
            if (retained?.Revision != scope.Revision) Append(project, ScopeKey, scope.Revision, actor, scope);
            var lineage = (await HeaderAsync(project, basis.CoverageRevision - 1, ct))?.Lineage ?? [];
            foreach (var binding in changed)
            {
                lineage.Remove(binding.Coverage.Key);
                if (binding.Policy?.Successors is { Length: > 0 } successors) lineage.Add(binding.Coverage.Key, successors);
            }
            Append(project, CoverageKey, basis.CoverageRevision, actor, new Head(scope.Revision, scope.Hash, keys, lineage));
            foreach (var binding in changed) Append(project, binding.Coverage.Key, basis.CoverageRevision, actor, binding);

            var wake = new GenericResourceEvent(Guid.NewGuid(), now,
                new(org, project.Id, null, null, null, null, null, Guid.NewGuid(), null, project.ProfileKey),
                "WorkOutcomeCoverage", project.Id, basis.CoverageRevision, "work.outcomes", "coverage.changed",
                JsonSerializer.SerializeToElement(basis, Json));
            db.AgentPlatformEventOutbox.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = org, EventType = WorkstreamEventNames.ChangedV2,
                IdempotencyKey = $"{resource}:{basis.CoverageRevision}", DataJson = Encode(wake),
                Status = AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
            });
        }

        var receipt = new WorkOutcomeReceipt(project.Id, basis, true, keys) { ReviewedProposalDigest = reviewedDigest };
        db.DurableMutationReceipts.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = org, PrincipalId = actor, ResourceKey = resource,
            MutationKey = command.IdempotencyKey, ContentDigest = digest, ResultJson = Encode(receipt), CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return receipt;
    }
}
