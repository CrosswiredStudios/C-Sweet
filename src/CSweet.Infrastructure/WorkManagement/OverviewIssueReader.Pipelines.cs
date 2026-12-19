using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class OverviewIssueReader
{
    // Project current state, including proposals created before owner alerts were introduced.
    // Reading or dismissing a notification must never hide a pending approval.
    internal static async Task<IReadOnlyList<OverviewIssueCard>> PipelineAttentionAsync(CSweetDbContext db,
        Guid org, Guid viewer, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == viewer &&
            u.IsActive && u.ArchivedAt == null && u.ApplicationUserId != null && u.EmployeeType == EmployeeType.Human &&
            u.PermissionLevel == OrganizationPermissionLevel.Owner, ct)) return [];

        var projects = db.Workstreams.AsNoTracking().Where(w => w.OrganizationId == org &&
            (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved));
        var definitions = db.Set<ProjectPipeline>().AsNoTracking().Where(p => p.OrganizationId == org);
        var software = db.Set<ProjectSoftware>().Where(x => x.OrganizationId == org && x.State == "Pending");
        var packages = PipelinePackageReview.Missing(db, org);
        var rows = await (from w in projects
            where software.Any(x => x.WorkstreamId == w.Id) || definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Proposed") ||
                db.Set<ProjectEnvironments>().Any(e => e.WorkstreamId == w.Id && e.OrganizationId == org &&
                    e.ReadinessStatus == "NeedsOwner" && !definitions.Any(p => p.WorkstreamId == w.Id) &&
                    db.WorkDeliveryPlans.Any(d => d.Id == e.AssessmentPlanId && d.OrganizationId == org &&
                        d.WorkstreamId == w.Id && (d.Status == "Draft" || d.Status == "Active"))) ||
                definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Active" &&
                    db.Set<PipelineRun>().Any(r => r.PipelineId == p.Id && (r.Status == "Blocked" || r.Status == "Failed") &&
                        db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.Status == "Queued")))
            select new {
                w.Id, w.Name, Software = software.Count(x => x.WorkstreamId == w.Id),
                Proposal = definitions.Where(p => p.WorkstreamId == w.Id && p.Status == "Proposed")
                    .OrderByDescending(p => p.Revision).Select(p => (long?)p.Revision).FirstOrDefault(),
                Reason = db.Set<ProjectEnvironments>().Where(e => e.OrganizationId == org && e.WorkstreamId == w.Id &&
                    (e.ReadinessStatus == "Proposed" || e.ReadinessStatus == "NeedsOwner"))
                    .Select(e => e.ReadinessAction).FirstOrDefault(),
                HasActive = definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Active"),
                PackageBuild = packages.Where(b => b.WorkstreamId == w.Id && db.Set<PipelineRun>().Any(r =>
                    r.WorkstreamId == w.Id && r.BuildId == b.Id && (r.Status == "Failed" || r.Status == "Blocked") &&
                    definitions.Any(p => p.Id == r.PipelineId && p.WorkstreamId == w.Id && p.Status == "Active") &&
                    db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.Status == "Queued")))
                    .OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.Id).Select(b => (Guid?)b.Id).FirstOrDefault()
            }).ToListAsync(ct);

        return rows.Select(row =>
        {
            var (title, reason, action, label) = row.Software > 0
                ? ("Review tools and libraries", $"{row.Software} software items are awaiting a decision.",
                    "Review exact versions and delegated decisions before use.", "Review software")
                : row.Proposal is long revision
                ? ($"Review build pipeline revision {revision}", row.Reason ?? "This build pipeline needs your approval.",
                    "Review the pipeline and repository before enabling builds.", "Review pipeline")
                : row.PackageBuild.HasValue
                    ? ("Review build dependencies", "QA is waiting for an offline build from the project’s npm lockfile.",
                        "Check package access and resume the waiting builds.", "Review packages")
                : row.HasActive
                    ? ("QA is waiting for a failed build", "A reserved QA build failed or was blocked.",
                        "Check the diagnostics and retry after resolving the failure.", "Review builds")
                    : ("Build setup needs your decision", row.Reason ?? "The builder could not confirm a suitable pipeline.",
                        "Check access and certification, then reassess the pipeline.", "Review setup");
            return new OverviewIssueCard($"pipeline:{row.Id:N}", null, row.Id, row.Name, title, reason, "Project owner",
                action, true, false, [], [], [], "")
            {
                PackageReviewBuildId = row.Software == 0 && row.Proposal == null ? row.PackageBuild : null,
                PipelineReviewRevision = row.Software == 0 ? row.Proposal : null,
                Actions = [new(row.Id, label, $"/organizations/{org:D}/projects/{row.Id:D}?tab=delivery")]
            };
        }).ToArray();
    }
}
