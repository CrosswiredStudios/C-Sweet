using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Governed project closure binds approved scope to an explicitly declared accepted final product.</summary>
public static class WorkstreamDeliveryCompletionValidator
{
    public static async Task<WorkOutcomeObservation> ValidateAsync(CSweetDbContext db, Workstream project, WorkstreamDeliveryCompletion proof, CancellationToken ct,
        IOutcomeCandidateCheck? candidates = null, TimeProvider? clock = null)
    {
        if (proof?.ApprovedSource == null) throw new InvalidOperationException("Identify the approved source for the final result.");
        if (db.Database.IsNpgsql() && db.Database.CurrentTransaction != null)
        {
            var locked = await db.Database.SqlQuery<long>($"""
                SELECT "Revision" AS "Value" FROM "Workstreams"
                WHERE "OrganizationId" = {project.OrganizationId} AND "Id" = {project.Id} FOR UPDATE
                """).ToArrayAsync(ct);
            if (locked is not [var revision] || revision != project.Revision)
                throw new DbUpdateConcurrencyException("The project changed before acceptance. Read the current requirements again.");
        }
        var outcomes = new WorkOutcomeService(db, clock ?? TimeProvider.System, candidates);
        var stamp = await outcomes.AcceptanceStampAsync(project, ct);
        var plan = await db.WorkDeliveryPlans.AsNoTracking().Include(p=>p.Executions).Include(p=>p.Findings)
            .SingleOrDefaultAsync(p=>p.Id==proof.PlanId&&p.OrganizationId==project.OrganizationId&&p.WorkstreamId==project.Id,ct);
        if (plan is null || plan.Status!="Completed" || plan.ScopeRevision!=proof.ScopeRevision || plan.Findings.Any(f=>f.Status=="Open"))
            throw new InvalidOperationException("Project completion requires a completed current final-product plan without unresolved findings.");
        var scopes=WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
        if (!scopes.Any(s=>s.TicketWorkflow?.ProjectCompletionSource==proof.ApprovedSource) ||
            scopes.Any(s=>!plan.Executions.Any(e=>e.ScopeRevision==plan.ScopeRevision&&e.Scope==s.Scope&&e.WorkItemId==s.ItemId&&e.Status=="Completed")))
            throw new InvalidOperationException("Completion must use an explicitly declared final product bound to the approved source.");
        await RequireCurrentSourceAsync(db,project.OrganizationId,project.Id,proof.ApprovedSource,ct);
        await WorkDeliveryService.RequireDeferredEvidenceAsync(db, project.OrganizationId, project.Id, ct);
        if (await db.CoreWorkTasks.AnyAsync(t=>t.Board!=null&&t.Board.WorkstreamId==project.Id&&t.ArchivedAt==null&&
            t.Status!=WorkTaskStatus.Completed&&t.Status!=WorkTaskStatus.Cancelled,ct))
            throw new InvalidOperationException("Complete or explicitly dispose the remaining project work before closure.");
        var coverage = await outcomes.ObserveAsync(project, proof, ct);
        if (coverage.Reasons.Contains("document-approval-required"))
            throw new InvalidOperationException("An authorized document reviewer must decide the submitted revision before project completion. Preserve the existing delivery review.");
        if (coverage.Reasons.Contains("pending-result-decision"))
            throw new InvalidOperationException("An owner decision is pending for a required result. Review that result after the decision.");
        if (coverage.Reasons.Contains("review-predates-result-decision") || coverage.Reasons.Contains("result-decision-unconfirmed"))
            throw new InvalidOperationException("Confirm the current owner decision and independently review the affected result again.");
        if (!coverage.Satisfied || coverage.Acceptance == null)
            throw new InvalidOperationException(coverage.OpenFindings > 0
                ? "An earlier review still has unresolved findings. Resolve them before completing this project."
                : $"The final result still needs independent verification. {coverage.Unverified} of {coverage.Requirements} requirements lack current proof. Review the approved requirements and final delivery together.");
        await RequireCurrentSourceAsync(db, project.OrganizationId, project.Id, proof.ApprovedSource, ct);
        if (stamp != await outcomes.AcceptanceStampAsync(project, ct))
            throw new DbUpdateConcurrencyException("New review evidence arrived during acceptance. Recheck the final result.");
        return coverage;
    }

    internal static async Task RequireCurrentSourceAsync(CSweetDbContext db,Guid org,Guid project,WorkApprovedSource source,CancellationToken ct)
    {
        if (!await db.ArtifactRevisions.AsNoTracking().AnyAsync(r=>r.Id==source.RevisionId&&r.ArtifactId==source.DocumentId&&
            r.OrganizationId==org&&r.ContentSha256==source.Digest&&r.Status==ArtifactRevisionStatus.Accepted&&
            r.Artifact!.WorkstreamId==project&&r.Artifact.AcceptedRevisionId==r.Id&&r.Artifact.ArchivedAt==null,ct))
            throw new InvalidOperationException("The final product's approved source was changed, revoked or belongs to another project.");
    }
}
