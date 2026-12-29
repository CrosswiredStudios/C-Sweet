using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static partial class RepositoryBuild
{
    // Older builds accepted the owner's library decisions but never populated the
    // project download list. Recover only the retained, undispatched restore.
    public static async Task RecoverRestoreAsync(CSweetDbContext db, ProjectPipeline pipeline, PipelineRun run,
        DateTimeOffset now, CancellationToken ct)
    {
        var org = pipeline.OrganizationId;
        var project = pipeline.WorkstreamId;
        if (run.Status != "Blocked" || run.Diagnostic != ProjectPackageAccess.ApprovalRequired ||
            run.Retry is < 0 or >= 3 || run.BuildId is not Guid id ||
            pipeline.Engine != ProjectPipelines.RepositoryEngine || pipeline.Status != "Active" || pipeline.ApprovedBy == null ||
            run.PipelineId != pipeline.Id || run.RepositoryId != pipeline.RepositoryId || run.WorkstreamId != project ||
            !await db.Set<QualityReservation>().AnyAsync(q => q.RunId == run.Id && q.WorkstreamId == project &&
                q.Status == "Queued" && q.Digest == run.CommitSha, ct)) return;

        var attempt = await db.Set<ProjectBuildAttempt>().AsTracking().SingleOrDefaultAsync(a =>
            a.Id == id && a.RunId == run.Id && a.Retry == run.Retry && a.Status == "Building" && a.CompletedAt == null, ct);
        if (attempt == null || JsonSerializer.Deserialize<ProjectDeclaration>(attempt.Declaration, Schema) is not
            { ManagedBuild: RepositoryPipelineRules.OfficeNodeStatic } plan ||
            JsonSerializer.Deserialize<OfficeNodeBuild.Reservation>(attempt.Receipts) is not { } receipt)
            throw new InvalidOperationException("Review the blocked package restore and its build receipt.");
        var key = RepositoryGuest.Prefix + id.ToString("N");
        var env = await db.ComputeEnvironments.AsNoTracking().SingleAsync(e => e.Id == receipt.Environment &&
            e.OrganizationId == org && e.WorkstreamId == project && e.InstallationId == pipeline.InstallationId &&
            e.DesiredEnvironmentKey == key, ct);
        var op = await db.ComputeOperations.AsNoTracking().SingleAsync(o => o.EnvironmentId == env.Id &&
            o.OrganizationId == org && o.InstallationId == pipeline.InstallationId && o.Generation == receipt.Generation &&
            o.IdempotencyKey == key + ":" + receipt.Sequence && o.Action == InfrastructureActions.Execute, ct);
        if (!OfficeNodeBuild.Matches(attempt.Receipts, env, op, receipt.Sequence) ||
            op.FailureCode != "dispatch-authority-denied" || op.Attempts != 0 || op.ResultJson != null ||
            op.LastResultSequence != 0 || op.LastResultDigest != null || op.DispatchLeaseId != null ||
            op.DispatchLeaseExpiresAt != null || op.Status is not ("Superseded" or "Blocked") ||
            JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson!, ComputeProtocol.Json)?.Validate("linux")
                .NodeDependencies is not { Packages.Count: > 0 } restore)
            throw new InvalidOperationException("Review the package restore. An unexecuted request could not be verified.");
        // A live workspace can still have an outstanding operation. Let normal
        // teardown finish before replacing it. The dispatcher has already set DueAt.
        if (env.TeardownConfirmedAt == null || op.Status != "Superseded") return;

        var approvals = new SoftwareReviews(db, org, project, now);
        if (!await approvals.CoveredAsync(id, plan.Software, ct))
            throw new InvalidOperationException("Review the current software permissions for this build.");
        var policy = await db.ComputeProjectPackages.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == org && x.WorkstreamId == project, ct);
        if (policy == null)
        {
            // An existing list, including an explicitly cleared one, takes precedence.
            var identities = restore.Packages.Select(p => SoftwareReviews.Identity(ComputeSoftware.Package(p))).ToArray();
            var approved = await (from s in db.Set<ProjectSoftware>().AsNoTracking()
                join owner in db.CoreOrganizationUsers on s.DecidedBy equals owner.Id
                where s.OrganizationId == org && s.WorkstreamId == project && s.OperationId == id &&
                    s.State == "Approved" && identities.Contains(s.Identity) && owner.OrganizationId == org &&
                    owner.IsActive && owner.ArchivedAt == null && owner.ApplicationUserId != null &&
                    owner.EmployeeType == EmployeeType.Human && owner.PermissionLevel == OrganizationPermissionLevel.Owner
                select new { owner.Id, s.Identity }).ToListAsync(ct);
            if (approved.Select(x => x.Id).Distinct().Count() != 1 || identities.Except(approved.Select(x => x.Identity)).Any() ||
                restore.Packages.Except(plan.Software.Select(ProjectPackageAccess.Pin).OfType<ComputeNodePackage>()).Any() ||
                await db.ScopedActionGrants.AnyAsync(g => g.Id == op.Id, ct))
                throw new InvalidOperationException("Review the package downloads missing project owner approval.");
            await ProjectPackageAccess.MergeAsync(db, org, project, approved[0].Id, restore.Packages, now, ct);
        }
        else if (restore.Packages.Except(JsonSerializer.Deserialize<ComputeNodePackage[]>(policy.PinsJson, ComputeProtocol.Json)!).Any())
            throw new InvalidOperationException("Review the current package download permissions for this project.");

        attempt.Status = "Blocked";
        attempt.Diagnostic = run.Diagnostic;
        attempt.CompletedAt = now;
        attempt.Revision++;
        run.BuildId = null;
        run.Retry++;
        run.Revision++;
        run.Status = "Queued";
        run.Diagnostic = null;
        run.DueAt = now;
        await PipelineAssessment.InvalidateAsync(db, org, project, null,
            new { projectId = project, change = "pipeline.run" }, now, ct);
        await db.SaveChangesAsync(ct);
    }
}
