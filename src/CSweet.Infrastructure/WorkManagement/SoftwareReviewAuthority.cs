using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Resolve one project's owner-confirmed delegation against current eligibility.
/// An agent's role, recommendations and presentation preferences never confer permission.</summary>
internal sealed class SoftwareReviewAuthority(SoftwareDelegation policy, SoftwareReviewer[] eligible, DateTimeOffset now)
{
    private readonly Guid? reviewer = policy.InstallationId is Guid id && policy.ExpiresAt > now &&
        eligible.Any(candidate => candidate.InstallationId == id) ? id : null;

    public long Revision => policy.Revision;

    public Guid? Assign(SoftwareItem item, Guid requester)
    {
        if (!policy.OwnRequests && reviewer == requester) return null;
        return item.Kind switch
        {
            "tool" when policy.Tools => reviewer,
            "library" when policy.Libraries => reviewer,
            _ => null
        };
    }

    internal sealed class Assignment
    {
        public required ProjectSoftware Request { get; init; }
        public Guid? Reviewer { get; init; }
    }

    // Keep this projection translatable so Overview can filter before paging. Scope was
    // checked on assignment. A new policy never transfers an existing owner decision.
    public IQueryable<Assignment> Resolve(IQueryable<ProjectSoftware> requests)
    {
        var cutoff = now.AddHours(-24);
        var revision = policy.Revision;
        return requests.Select(row => new Assignment
        {
            Request = row,
            Reviewer = row.State == "Pending" && row.Reviewer == reviewer && row.PolicyRevision == revision &&
                row.UpdatedAt > cutoff && (policy.OwnRequests || row.Requester != reviewer) ? reviewer : null
        });
    }

    public bool CanDecide(Assignment assignment, Guid installation, SoftwareItem item, string action) =>
        assignment.Reviewer == installation && Assign(item, assignment.Request.Requester) == installation &&
        action is "Approved" or "Once" or "Declined" or "Alternatives" or "Refer";
}
