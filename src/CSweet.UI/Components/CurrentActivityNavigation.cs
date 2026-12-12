using CSweet.Contracts.Core;

namespace CSweet.UI.Components;

internal static class CurrentActivityNavigation
{
    public static string WorkItemHref(Guid organizationId, CurrentActivityItem item) =>
        WorkItemHref(organizationId, item.PersonalBoardOwnerId, item.ProjectId, item.BoardId, item.WorkItemId);

    public static string WorkItemHref(Guid organizationId, CurrentActivityRelatedWork item) =>
        WorkItemHref(organizationId, item.PersonalBoardOwnerId, item.ProjectId, item.BoardId, item.WorkItemId);

    private static string WorkItemHref(Guid org, Guid? owner, Guid? project, Guid? board, Guid? work) =>
        owner.HasValue ? $"/organizations/{org}/employees/{owner}?tab=personal-board&item={work}" :
        project.HasValue ? $"/organizations/{org}/projects/{project}?tab=work&board={board}&item={work}" :
        $"/organizations/{org}/projects/boards/{board}?item={work}";
}
