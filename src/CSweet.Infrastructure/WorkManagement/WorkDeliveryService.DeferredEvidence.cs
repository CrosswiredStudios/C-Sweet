using System.Data;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private const string EvidenceTransfer = "delivery.evidence.deferred";
    private sealed record Transfer(Guid Plan, Guid Correction, Guid Finding, Guid From, Guid To,
        long Revision, long DestinationRevision, string Criterion, string Candidate, string Proposal);

    internal static async Task RequireDeferredEvidenceAsync(CSweetDbContext db, Guid org, Guid project, CancellationToken ct)
    {
        await RequireReturnedCriteriaAsync(db, org, project, ct);
        var plans = db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == org && p.WorkstreamId == project);
        var deferred = await plans.SelectMany(p => p.Findings.Where(f => f.Status == "Deferred")).ToListAsync(ct);
        if (deferred.Count == 0) return;

        var records = await db.WorkItemActivities.AsNoTracking().Where(a => a.OrganizationId == org && a.EventType == EvidenceTransfer &&
            db.WorkBoards.Any(b => b.Id == a.BoardId && b.OrganizationId == org && b.WorkstreamId == project)).ToListAsync(ct);
        var transfers = records.Select(a => (Activity: a, Entry: Decode<Transfer>(a.DataJson!))).ToArray();
        var accepted = await plans.Where(p => p.Status == "Completed").Select(p => new { p.Id, p.ScopesJson, p.ScopeRevision }).ToListAsync(ct);
        foreach (var finding in deferred)
        {
            var (activity, entry) = transfers.SingleOrDefault(x => x.Entry.Plan == finding.PlanId && x.Entry.Finding == finding.Id);
            if (entry == null || entry.To != activity.WorkItemId || entry.Candidate != finding.CandidateDigest)
                throw new InvalidOperationException("The deferred finding needs its original evidence transfer.");
            var target = await db.CoreWorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == entry.To && t.OrganizationId == org &&
                t.BoardId == activity.BoardId && t.ArchivedAt == null && t.Status == WorkTaskStatus.Completed, ct);
            if (target?.PlanningSpecificationJson == null ||
                !Decode<WorkItemPlanningSpecification>(target.PlanningSpecificationJson).AcceptanceCriteria.Contains(entry.Criterion))
                throw new InvalidOperationException("The dependent story still owes the deferred evidence.");

            var proved = false;
            foreach (var plan in accepted.Where(p => p.Id != entry.Plan))
            {
                var scopes = Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
                if (!scopes.Any(s => s.Scope == WorkExecutionScopes.Story && s.BoardId == activity.BoardId && s.ItemId == entry.To &&
                    s.PlanningRevision == target.PlanningRevision && s.Planning.AcceptanceCriteria.Contains(entry.Criterion))) continue;
                var release = scopes.SingleOrDefault(s => s.Scope == WorkExecutionScopes.Release);
                if (release == null || !release.Planning.AcceptanceCriteria.Contains(entry.Criterion)) continue;
                var execution = await db.WorkDeliveryExecutions.AsNoTracking().Include(e => e.Stages).ThenInclude(s => s.Attempts)
                    .SingleOrDefaultAsync(e => e.PlanId == plan.Id && e.ScopeRevision == plan.ScopeRevision &&
                        e.Scope == WorkExecutionScopes.Release && e.Status == "Completed", ct);
                if (execution == null || Candidate(execution) is not { } candidate || candidate.ScopeRevision != plan.ScopeRevision) continue;
                proved = execution.Stages.Any(s => s.Status == WorkStageExecutionStatus.Completed &&
                    Handler(release, s.StageKey) is "source-review" or "quality" &&
                    s.Attempts.MaxBy(a => a.Attempt) is { Status: WorkExecutionAttemptStatus.Completed, ResultJson: { } result } &&
                    Decode<WorkExecutionOutcomeV1>(result).Output.Deserialize<WorkDeliveryReviewResult>(Json) is { Approved: true } review &&
                    review.CandidateDigest == candidate.Digest && review.Criteria.Any(c => c.Satisfied && c.Criterion == entry.Criterion));
                if (proved) break;
            }
            if (!proved) throw new InvalidOperationException("A current accepted candidate must independently demonstrate the deferred criterion.");
        }
    }

    // Offline upgrade entry point. Both the operator and manager paths require the same retained
    // rejection, current manager authority and independently declared downstream obligation.
    public async Task<bool> ReconcileDeferredEvidenceAsync(Guid organization, Guid project, Guid planId,
        long revision, Guid correction, Guid successor, bool preview, CancellationToken ct)
    {
        if (db.ChangeTracker.Entries().Any()) throw new InvalidOperationException("Use a fresh reconciliation scope.");
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var plan = await Load().SingleAsync(p => p.OrganizationId == organization && p.WorkstreamId == project && p.Id == planId, ct);
        if (await db.WorkItemActivities.AnyAsync(a => a.OrganizationId == organization && a.EventType == EvidenceTransfer &&
            a.WorkItemId == successor && a.IdempotencyKey == "defer-evidence:" + correction.ToString("N"), ct)) return false;
        if (plan.Revision != revision) throw new DbUpdateConcurrencyException("The delivery plan changed.");
        await DeferEvidenceAsync(plan, correction, successor, preview, ct);
        if (preview) return true;
        plan.Revision++;
        plan.UpdatedAt = clock.GetUtcNow();
        foreach (var execution in plan.Executions.Where(e => e.ScopeRevision == plan.ScopeRevision))
            await SynchronizeTicketAsync(plan, execution, ct);
        Queue(plan, "evidence.deferred");
        await SaveDeliveryAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return true;
    }

    private async Task DeferEvidenceAsync(WorkDeliveryPlan plan, Guid? correctionId, Guid? successorId,
        bool preview, CancellationToken ct)
    {
        var org = plan.OrganizationId;
        var corrections = Corrections(plan);
        if (plan.Status != "Active" || Branches(plan).Count != 0 ||
            corrections.Where(c => c.Status != "Completed").ToArray() is not
                [{ Status: "NeedsPlanning", FollowUpPlanId: null, SourceItemId: null, FindingIds: [var findingId] } correction] ||
            correction.SourceItemIds is { Count: > 0 } || correction.RemediationTaskIds is { Count: > 0 } ||
            correction.OwnerOrganizationUserId != plan.ManagerOrganizationUserId ||
            correctionId.HasValue && correction.Id != correctionId ||
            plan.Findings.Where(f => f.Status == "Open").ToArray() is not [var finding] || finding.Id != findingId ||
            finding.ExecutionId != correction.ExecutionId || finding.CandidateDigest != correction.CandidateDigest ||
            plan.Findings.Any(f => f.Status == "Deferred"))
            throw new InvalidOperationException("Only one unassigned, unpromoted planning correction can be transferred.");

        var execution = plan.Executions.Single(e => e.Id == correction.ExecutionId);
        var release = ScopeFor(plan, execution);
        var scopes = Scopes(plan);
        if (execution.Status != "Blocked" || execution.ScopeRevision != plan.ScopeRevision || execution.AcceptanceJson != null ||
            release.Scope != WorkExecutionScopes.Release || release.TicketWorkflow is not
                { ProjectCompletionSource: null, CompleteContainerItemIds: [var from], FinalReleaseDependencyItemIds.Count: 0 } ||
            Handler(release, execution.CurrentStageKey) != "source-review" ||
            Candidate(execution) is not { Repositories.Count: 0, Documents.Count: > 0 } candidate ||
            candidate.Digest != correction.CandidateDigest || scopes.Where(s => s.Scope == WorkExecutionScopes.Story).ToArray()
                is not [var story] || story.ItemId != from || story.BoardId != correction.BoardId ||
            scopes.Any(s => s.BoardId != story.BoardId || s.TicketWorkflow?.ProjectCompletionSource != null) ||
            plan.Executions.Any(e => e.ScopeRevision == plan.ScopeRevision && e.Id != execution.Id && e.Status != "Completed"))
            throw new InvalidOperationException("Only a document increment with one unfinished independent review qualifies.");

        await ValidateCurrentScopeAsync(plan, ct);
        await RequireCandidateCurrentAsync(plan, execution, ct);
        await AuthorizeProjectAsync(org, plan.ManagerOrganizationUserId, plan.WorkstreamId, WorkDeliveryCapabilities.Control, ct);
        await AuthorizeProjectAsync(org, plan.ManagerOrganizationUserId, plan.WorkstreamId, WorkDeliveryCapabilities.Correct, ct);
        await AuthorizeBoardsAsync(org, plan.ManagerOrganizationUserId, plan, CSweet.Contracts.WorkManagement.WorkItemActions.Read, ct);
        if (!await db.WorkBoards.AnyAsync(b => b.Id == story.BoardId && b.OrganizationId == org &&
            b.WorkstreamId == plan.WorkstreamId && b.ManagerOrganizationUserId == plan.ManagerOrganizationUserId, ct))
            throw new UnauthorizedAccessException("The current board owner must own the correction.");
        var stage = CurrentDeliveryStage(execution);
        var attempt = stage.Attempts.MaxBy(a => a.Attempt);
        if (stage.Status != WorkStageExecutionStatus.Completed || stage.LastOutcomeCode != "changes_requested" ||
            stage.AgentInstallationId == null || stage.OrganizationUserId == plan.ManagerOrganizationUserId ||
            attempt?.Status != WorkExecutionAttemptStatus.Completed || attempt.ResultJson == null ||
            Decode<WorkExecutionOutcomeV1>(attempt.ResultJson).Output.Deserialize<WorkDeliveryReviewResult>(Json) is not
                { Approved: false, Findings: [var message] } review || message != finding.Summary ||
            review.CandidateDigest != candidate.Digest || !review.Criteria.Any(c => c.Satisfied) ||
            review.Criteria.Where(c => !c.Satisfied).ToArray() is not [var unmet])
            throw new InvalidOperationException("A single outstanding criterion from the exact agent review is required.");
        ValidateCriteria(release.Planning.AcceptanceCriteria, false, review.Summary, review.Criteria, review.Findings);

        var board = db.CoreWorkTasks.Where(t => t.OrganizationId == org && t.BoardId == story.BoardId && t.ArchivedAt == null);
        var source = await board.SingleAsync(t => t.Id == from && t.Kind == WorkItemKind.Story, ct);
        var current = Decode<WorkItemPlanningSpecification>(source.PlanningSpecificationJson!);
        var tasks = await board.Where(t => story.ChildIds.Contains(t.Id)).ToListAsync(ct);
        if (source.ProposalCoordinationSessionId == null || string.IsNullOrWhiteSpace(source.ProposalArtifactDigest) ||
            source.ParentWorkTaskId == null || current.ArtifactPackageDigest == null ||
            !current.AcceptanceCriteria.SequenceEqual(release.Planning.AcceptanceCriteria) ||
            tasks.Count == 0 || tasks.Count != story.ChildIds.Count ||
            tasks.Any(t => t.Status != WorkTaskStatus.Completed || t.ParentWorkTaskId != from ||
                t.DeliverySpecificationJson == null ||
                Decode<WorkItemDeliverySpecification>(t.DeliverySpecificationJson) is not { DeliveryKind: "Artifact" } delivery ||
                delivery.DeliveryPlanId != plan.Id ||
                Decode<WorkItemPlanningSpecification>(t.PlanningSpecificationJson!) is not { DeliveryKind: "Artifact", Verifications: null or { Count: 0 } }))
            throw new InvalidOperationException("The accepted proposal and completed document inputs must remain intact.");

        // Text is compared exactly, never classified by keywords. No criterion can disappear:
        // the very same approved statement must already be owned by a direct successor.
        var siblings = await board.Where(t => t.Kind == WorkItemKind.Story && t.ParentWorkTaskId == source.ParentWorkTaskId &&
            t.Id != from && !t.IsExecutable && (t.Status == WorkTaskStatus.Ready || t.Status == WorkTaskStatus.Backlog) &&
            t.ProposalCoordinationSessionId == source.ProposalCoordinationSessionId && t.ProposalArtifactDigest == source.ProposalArtifactDigest)
            .ToListAsync(ct);
        if (siblings.Where(t => t.PlanningSpecificationJson != null &&
            Decode<WorkItemPlanningSpecification>(t.PlanningSpecificationJson) is { } target &&
            target.DependencyItemIds.Contains(from) && target.AcceptanceCriteria.Contains(unmet.Criterion) &&
            target.ArtifactPackageDigest != null && target.ArtifactPackageDigest.Sha256 == current.ArtifactPackageDigest.Sha256 &&
            target.ArtifactPackageDigest.PackageId == current.ArtifactPackageDigest.PackageId).ToArray() is not [var next] ||
            successorId.HasValue && successorId != next.Id)
            throw new InvalidOperationException("A unique dependent story must already require the exact same evidence.");
        var ticket = await board.SingleAsync(t => t.Id == release.TicketWorkflow.TicketId, ct);
        var transfer = new Transfer(plan.Id, correction.Id, finding.Id, from, next.Id, plan.ScopeRevision,
            next.PlanningRevision, unmet.Criterion, candidate.Digest, source.ProposalArtifactDigest);
        var planning = Decode<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!);
        if (!planning.AcceptanceCriteria.SequenceEqual(release.Planning.AcceptanceCriteria) ||
            planning.AcceptanceCriteria.Count(c => c == unmet.Criterion) != 1 ||
            execution.Stages.Any(s => s.Attempts.Any(a => a.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running)))
            throw new InvalidOperationException("The workflow ticket must still match the rejected scope with no active attempt.");
        if (preview) return;
        var now = clock.GetUtcNow();
        var reason = $"The outstanding evidence is required on dependent story {next.Identifier} ({next.Id:D}). " +
            "The document increment requires a fresh review. No implementation or build is accepted by this change.";
        db.WorkItemActivities.Add(new WorkItemActivity {
            Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = next.Id, BoardId = story.BoardId,
            ActorKind = GrantSubjectKind.AutomationIdentity, ActorDisplayName = "C-Sweet",
            Action = "defer-evidence", EventType = EvidenceTransfer, OccurredAt = now,
            IdempotencyKey = "defer-evidence:" + correction.Id.ToString("N"), DataJson = Encode(transfer)
        });
        // Keep every original task, review and finding. Only the workflow ticket for the
        // unaccepted aggregate changes revision. The earlier candidate cannot be reused.
        ticket.PlanningSpecificationJson = Encode(planning with {
            AcceptanceCriteria = planning.AcceptanceCriteria.Where(c => c != unmet.Criterion).ToArray(),
            Requirements = [.. planning.Requirements, reason]
        });
        ticket.PlanningRevision++;
        ticket.Revision++;
        ticket.UpdatedAt = now;
        finding.Status = "Deferred";
        finding.ResolutionEvidence = reason;
        plan.CorrectionsJson = Encode(corrections.Select(c => c.Id == correction.Id
            ? c with { Status = "Completed", Revision = c.Revision + 1, WaitingReason = reason } : c));
        await SaveDeliveryAsync(ct); // Validation reads the canonical ticket inside this same transaction.
        await ReconcileCurrentPlanningAsync(plan, ct);
    }
}
