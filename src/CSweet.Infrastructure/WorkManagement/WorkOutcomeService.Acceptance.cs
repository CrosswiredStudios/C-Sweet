using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed record DeliveryAcceptance(WorkstreamDeliveryCompletion Final, WorkOutcomeBasis Basis,
    Guid? SourceProposal, WorkRequiredOutcome[] Outcomes, WorkDeliveryCandidate Candidate, Guid ExecutionId);

public sealed partial class WorkOutcomeService
{
    public const string AcceptanceKey = "$acceptance";
    public const string ReviewKey = "$acceptance-review";

    // Pin the approved wording on the original ticket before dispatch, including criteria lost in planning.
    public static async Task<WorkItemPlanningSpecification> WithApprovedCriteriaAsync(CSweetDbContext db, Guid org,
        Guid projectId, WorkItemPlanningSpecification planning, CancellationToken ct)
    {
        var project = await db.Workstreams.AsNoTracking().SingleAsync(p => p.Id == projectId && p.OrganizationId == org, ct);
        await WorkstreamDeliveryCompletionValidator.RequireCurrentSourceAsync(db, org, projectId,
            planning.Workflow!.ProjectCompletionSource!, ct);
        var scope = Capture(project, null, project.Revision);
        if (planning.AcceptanceCriteria == null || scope.Errors.Length != 0) throw new InvalidOperationException("Confirm what the project must deliver before final review.");
        return planning with { AcceptanceCriteria = planning.AcceptanceCriteria.Concat(scope.Rows.Select(x => x.Statement))
            .Distinct(StringComparer.Ordinal).ToArray() };
    }

    // Completed review attempts already identify the exact criteria, candidate and evaluator.
    // Fill only missing links. Never discard an explicit policy, evidence reference, or unresolved dependency.
    private async Task<(Guid Execution, WorkDeliveryCandidate Candidate, WorkOutcomeProof[] Proofs)?> FinalAsync(
        Workstream project, WorkstreamDeliveryCompletion final, CancellationToken ct)
    {
        var plan = await db.WorkDeliveryPlans.AsNoTracking().Include(p => p.Executions)
            .ThenInclude(e => e.Stages).ThenInclude(s => s.Attempts).AsSplitQuery()
            .SingleOrDefaultAsync(p => p.Id == final.PlanId && p.OrganizationId == project.OrganizationId &&
                p.WorkstreamId == project.Id && p.ScopeRevision == final.ScopeRevision && p.Status == "Completed", ct);
        if (plan == null) return null;
        var finals = Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson)
            .Where(s => s.TicketWorkflow?.ProjectCompletionSource == final.ApprovedSource).ToArray();
        if (finals is not [var scope] || scope.Scope != WorkExecutionScopes.Release) return null;
        var execution = plan.Executions.SingleOrDefault(e => e.ScopeRevision == plan.ScopeRevision && e.Scope == scope.Scope &&
            e.WorkItemId == scope.ItemId && e.Status == "Completed");
        if (execution == null || TryRead<WorkDeliveryCandidate>(execution.CandidateJson) is not { } candidate ||
            candidate.Repositories == null || candidate.Documents == null ||
            candidate.Repositories.Count + candidate.Documents.Count == 0 ||
            candidate.Digest != Digest(candidate with { Digest = "" })) return null;
        var reviews = scope.TicketWorkflow!.Steps.Where(x => x.Handler is "review" or "quality" or "source-review")
            .Select(x => execution.Stages.Where(s => s.StageKey == x.Key).MaxBy(s => s.Traversal)).ToArray();
        var proofs = new List<WorkOutcomeProof>();
        foreach (var stage in reviews)
        {
            if (stage?.Status != WorkStageExecutionStatus.Completed || stage.Attempts.MaxBy(a => a.Attempt) is not { } attempt)
                return null;
            proofs.Add(new(execution.Id, stage.Id, attempt.Id, candidate.Digest));
        }
        return proofs.Count == 0 ? null : (execution.Id, candidate, proofs.ToArray());
    }

    // Re-read after candidate inspection, which can cross process and provider boundaries.
    // Do not rely on a tracked project or the submitted revision to detect concurrent changes.
    internal async Task<string> AcceptanceStampAsync(Workstream project, CancellationToken ct)
    {
        var current = await db.Workstreams.AsNoTracking().SingleAsync(p =>
            p.Id == project.Id && p.OrganizationId == project.OrganizationId, ct);
        if (project.Revision != current.Revision || project.AccountableManagerOrganizationUserId != current.AccountableManagerOrganizationUserId ||
            project.Outcome != current.Outcome || project.SuccessCriteriaJson != current.SuccessCriteriaJson || project.Status != current.Status)
            throw new DbUpdateConcurrencyException("The approved project changed during final review.");
        var version = await VersionAsync(current, ct);
        var basis = new WorkOutcomeBasis(current.Revision, version, Digest(new { current.Outcome, current.SuccessCriteriaJson, current.Status }));
        return await StampAsync(current, basis, true, await OpenFindings(current).CountAsync(ct), ct);
    }

    internal void RecordAcceptance(Workstream project, Guid actor, WorkOutcomeObservation observation)
    {
        if (observation.Acceptance is not { } accepted || !observation.Satisfied)
            throw new InvalidOperationException(observation.Summary);
        Append(project, AcceptanceKey, project.Revision + 1, actor, accepted);
    }
}
