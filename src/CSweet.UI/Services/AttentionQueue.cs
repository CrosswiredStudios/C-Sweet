using CSweet.Contracts.Compute;
using CSweet.Contracts.Core;

namespace CSweet.UI.Services;

public enum AttentionGroup { All, Decisions, Reviews, Hiring, Setup, Optional }

public abstract record AttentionEntry(string Key, AttentionGroup Group)
{
    public sealed record Issue(OverviewIssueCard Item) : AttentionEntry($"issue:{Item.Key}",
        Item.IsComputeBlocker ? AttentionGroup.Setup : Item.IsReviewReassignment ? AttentionGroup.Reviews : AttentionGroup.Decisions);

    public sealed record Approval(ApprovalDashboardItemResponse Item) : AttentionEntry(
        $"approval:{Item.Kind}:{Item.Id}:{Item.Artifact?.SubmittedRevisionId}:{Item.AgentAction?.ExpectedRevision}:{Item.SourceControl?.Revision}",
        Item.Kind is ApprovalDashboardKinds.ResourceChange or ApprovalDashboardKinds.HiringWorkflow
            ? AttentionGroup.Hiring : AttentionGroup.Reviews);

    public sealed record Match(StaffingMatch Item) : AttentionEntry(
        $"match:{Item.RequestId}:{Item.RoleId}:{Item.EmployeeId}:{Item.TeamRevision}", AttentionGroup.Hiring);
    public sealed record Hire(HiringRecommendationResponse Item) : AttentionEntry($"hire:{Item.Id}", AttentionGroup.Hiring);
    public sealed record Compute(ComputeResourceStatus Item) : AttentionEntry(
        $"compute:{Item.Id}:{Item.RecoverableLockfileSha256}", AttentionGroup.Setup);
    public sealed record Preparation(ComputeSetupStatus Item) : AttentionEntry("preparation", AttentionGroup.Setup);
    public sealed record Resource(ResourceSetupRequest Item) : AttentionEntry($"resource:{Item.Id}:{Item.Revision}", AttentionGroup.Setup);
    public sealed record Spending(int Count) : AttentionEntry("spending", AttentionGroup.Reviews);
    public sealed record Suggestion(BusinessSuggestionResponse Item) : AttentionEntry(
        $"suggestion:{Item.Id}:{Item.Revision}", AttentionGroup.Optional);
}

public static class AttentionQueue
{
    // Counts represent cards. A grouped spending review displays its underlying decision count separately.
    public static IReadOnlyList<AttentionEntry> Build(IEnumerable<OverviewIssueCard> issues,
        IEnumerable<ApprovalDashboardItemResponse> approvals, int spending, ComputeSetupStatus? preparation,
        IEnumerable<ComputeResourceStatus> compute, IEnumerable<StaffingMatch> matches,
        IEnumerable<HiringRecommendationResponse> hires, IEnumerable<ResourceSetupRequest> resources,
        IEnumerable<BusinessSuggestionResponse>? suggestions = null)
    {
        var rows = new List<AttentionEntry>();
        rows.AddRange(issues.Select(x => new AttentionEntry.Issue(x)));
        rows.AddRange(approvals.Where(OverviewAttentionItems.IsActionable).OrderBy(x => x.CreatedAt).Select(x => new AttentionEntry.Approval(x)));
        if (spending > 0) rows.Add(new AttentionEntry.Spending(spending));
        if (preparation is not null) rows.Add(new AttentionEntry.Preparation(preparation));
        // One owner decision can cover both prompts. Keep independent download
        // requests visible when the software review is gone or belongs to another job.
        var libraryReviews = rows.OfType<AttentionEntry.Issue>()
            .SelectMany(x => x.Item.SoftwareReview?.Requests ?? [])
            .Where(x => x.Item.Kind == "library" && x.OperationId.HasValue)
            .Select(x => x.OperationId!.Value).ToHashSet();
        rows.AddRange(compute.Where(x => !OverviewAttentionItems.NeedsPackageRestore(x) ||
            !libraryReviews.Contains(x.LatestOperation!.Id)).Select(x => new AttentionEntry.Compute(x)));
        rows.AddRange(resources.Where(x => x.NeedsAttention).Select(x => new AttentionEntry.Resource(x)));
        rows.AddRange(matches.Select(x => new AttentionEntry.Match(x)));
        rows.AddRange(hires.OrderBy(x => x.Priority).ThenBy(x => x.CreatedAt).Select(x => new AttentionEntry.Hire(x)));
        if (suggestions is not null)
            rows.AddRange(suggestions.Where(x => OverviewAttentionItems.IsPending(x.Status)).Select(x => new AttentionEntry.Suggestion(x)));
        return rows.DistinctBy(x => x.Key).ToArray();
    }
}
