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
        Guid org, Guid viewer, CancellationToken ct, DateTimeOffset? asOf = null)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == viewer &&
            u.IsActive && u.ArchivedAt == null && u.ApplicationUserId != null && u.EmployeeType == EmployeeType.Human &&
            u.PermissionLevel == OrganizationPermissionLevel.Owner, ct)) return [];

        var now = asOf ?? DateTimeOffset.UtcNow;
        var projects = db.Workstreams.AsNoTracking().Where(w => w.OrganizationId == org &&
            (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved));
        var definitions = db.Set<ProjectPipeline>().AsNoTracking().Where(p => p.OrganizationId == org);
        var software = db.Set<ProjectSoftware>().Where(x => x.OrganizationId == org && x.State == "Pending");
        var packages = PipelinePackageReview.Missing(db, org);
        var rows = await (from w in projects
            let hasSoftware = software.Any(x => x.WorkstreamId == w.Id)
            let pipelineIssue = definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Proposed") ||
                db.Set<ProjectEnvironments>().Any(e => e.WorkstreamId == w.Id && e.OrganizationId == org &&
                    e.ReadinessStatus == "NeedsOwner" && !definitions.Any(p => p.WorkstreamId == w.Id) &&
                    db.WorkDeliveryPlans.Any(d => d.Id == e.AssessmentPlanId && d.OrganizationId == org &&
                        d.WorkstreamId == w.Id && (d.Status == "Draft" || d.Status == "Active"))) ||
                definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Active" &&
                    db.Set<PipelineRun>().Any(r => r.PipelineId == p.Id && (r.Status == "Blocked" || r.Status == "Failed") &&
                        db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.Status == "Queued")))
            where hasSoftware || pipelineIssue
            select new {
                w.Id, w.Name, hasSoftware, pipelineIssue,
                Proposal = definitions.Where(p => p.WorkstreamId == w.Id && p.Status == "Proposed")
                    .OrderByDescending(p => p.Revision).Select(p => (long?)p.Revision).FirstOrDefault(),
                Reason = db.Set<ProjectEnvironments>().Where(e => e.OrganizationId == org && e.WorkstreamId == w.Id &&
                    (e.ReadinessStatus == "Proposed" || e.ReadinessStatus == "NeedsOwner"))
                    .Select(e => e.ReadinessAction).FirstOrDefault(),
                HasActive = definitions.Any(p => p.WorkstreamId == w.Id && p.Status == "Active"),
                Blocked = db.Set<PipelineRun>().Where(r => r.WorkstreamId == w.Id && r.Status == "Blocked" &&
                    definitions.Any(p => p.Id == r.PipelineId && p.WorkstreamId == w.Id && p.Status == "Active") &&
                    db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.Status == "Queued"))
                    .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
                    .Select(r => r.Diagnostic ?? "The build is blocked.").FirstOrDefault(),
                PackageBuild = packages.Where(b => b.WorkstreamId == w.Id && db.Set<PipelineRun>().Any(r =>
                    r.WorkstreamId == w.Id && r.BuildId == b.Id && (r.Status == "Failed" || r.Status == "Blocked") &&
                    definitions.Any(p => p.Id == r.PipelineId && p.WorkstreamId == w.Id && p.Status == "Active") &&
                    db.Set<QualityReservation>().Any(q => q.RunId == r.Id && q.Status == "Queued")))
                    .OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.Id).Select(b => (Guid?)b.Id).FirstOrDefault()
            }).ToListAsync(ct);

        var cards = new List<OverviewIssueCard>();
        foreach (var row in rows)
        {
            var review = row.hasSoftware ? await SoftwareAttentionAsync(db, org, row.Id, now, ct) : null;
            var delivery = $"/organizations/{org:D}/projects/{row.Id:D}?tab=delivery";
            if (review != null)
            {
                cards.Add(new OverviewIssueCard($"software:{row.Id:N}", null, row.Id, row.Name, SoftwareQuestion(review, row.Name),
                    review.PendingCount == 1 ? review.Requests[0].Item.Purpose : $"{review.PendingCount} requests need your decision.",
                    "Project owner", "Choose whether the team can use this software.", true, false, [], [], [], "")
                {
                    SoftwareReview = review,
                    Actions = [new(row.Id, "View delivery", delivery)]
                });
            }
            // A pending software permission must not mask an independent activation decision.
            if (!row.pipelineIssue || review != null && row.Proposal == null && row.PackageBuild == null) continue;
            var (title, reason, action, label) = row.Proposal is long revision
                ? ($"Review build pipeline revision {revision}", row.Reason ?? "This build pipeline needs your approval.",
                    "Review the pipeline and repository before enabling builds.", "Review pipeline")
                : row.PackageBuild.HasValue
                    ? ("Review build dependencies", "QA is waiting for an offline build from the project’s npm lockfile.",
                        "Check package access and resume the waiting builds.", "Review packages")
                : row.Blocked == Compute.ProjectPackageAccess.ApprovalRequired
                    ? ("QA is waiting for package access", row.Blocked,
                        "C-Sweet checks the project's existing approvals before retrying.", "Review builds")
                : row.Blocked != null
                    ? ("QA is waiting for a blocked build", row.Blocked, "Review the build prerequisites.", "Review builds")
                : row.HasActive
                    ? ("QA is waiting for a failed build", "A reserved QA build failed.",
                        "Check the diagnostics and retry after resolving the failure.", "Review builds")
                    : ("Build setup needs your decision", row.Reason ?? "The builder could not confirm a suitable pipeline.",
                        "Check access and certification, then reassess the pipeline.", "Review setup");
            cards.Add(new OverviewIssueCard($"pipeline:{row.Id:N}", null, row.Id, row.Name, title, reason, "Project owner",
                action, true, false, [], [], [], "")
            {
                PackageReviewBuildId = row.Proposal == null ? row.PackageBuild : null,
                PipelineReviewRevision = row.Proposal,
                Actions = [new(row.Id, label, delivery)]
            });
        }
        return cards;
    }
}
