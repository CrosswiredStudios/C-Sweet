using CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Immutable platform-owned work type and approval policy catalog.</summary>
public static class PlatformWorkTypeCatalog
{
    public const string ProviderKey = WorkItemTypeProviderKeys.Platform;
    public const long Revision = 3;
    public static WorkItemTypeDefinition WorkflowTicketFor(string profileKey) => new(
        WorkItemTypeKeys.WorkflowTicketV1, "Workflow ticket", WorkItemKinds.Task, [profileKey], [], ProviderKey, [])
        { ExecutionMode = WorkItemExecutionModes.Container };

    private static readonly IReadOnlyList<WorkItemApprovalPolicyDefinition> Policies =
    [
        new(WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1,
            "Architecture review", ProviderKey, "software-architect")
    ];

    private static readonly IReadOnlyList<WorkItemTypeDefinition> Types =
    [
        new(WorkItemTypeKeys.WorkflowTicketV1, "Workflow ticket", WorkItemKinds.Task,
            [WorkBoardProfileKeys.SoftwareDeliveryV2, WorkBoardProfileKeys.ProjectDeliveryV2,
             WorkBoardProfileKeys.GeneralWorkV1, WorkBoardProfileKeys.SoftwareDeliveryV1], [], ProviderKey, [])
            { ExecutionMode = WorkItemExecutionModes.Container },
        new(WorkItemTypeKeys.SoftwareEpicV2, "Software epic", WorkItemKinds.Epic,
            [WorkBoardProfileKeys.SoftwareDeliveryV2], [], ProviderKey, []),
        new(WorkItemTypeKeys.SoftwareStoryV2, "Software story", WorkItemKinds.Story,
            [WorkBoardProfileKeys.SoftwareDeliveryV2], [WorkItemTypeKeys.SoftwareEpicV2], ProviderKey,
            [WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1]) { ExecutionMode = WorkItemExecutionModes.Container },
        new(WorkItemTypeKeys.SoftwareTaskV2, "Software task", WorkItemKinds.Task,
            [WorkBoardProfileKeys.SoftwareDeliveryV2], [WorkItemTypeKeys.SoftwareStoryV2], ProviderKey,
            [WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1]),
        new(WorkItemTypeKeys.ProjectEpicV2, "Project epic", WorkItemKinds.Epic,
            [WorkBoardProfileKeys.ProjectDeliveryV2], [], ProviderKey, []),
        new(WorkItemTypeKeys.ProjectStoryV2, "Project story", WorkItemKinds.Story,
            [WorkBoardProfileKeys.ProjectDeliveryV2], [WorkItemTypeKeys.ProjectEpicV2], ProviderKey, []) { ExecutionMode = WorkItemExecutionModes.Container },
        new(WorkItemTypeKeys.ProjectTaskV2, "Project task", WorkItemKinds.Task,
            [WorkBoardProfileKeys.ProjectDeliveryV2], [WorkItemTypeKeys.ProjectStoryV2], ProviderKey, []),
        new(WorkItemTypeKeys.GeneralInitiativeV1, "General initiative", WorkItemKinds.Initiative,
            [WorkBoardProfileKeys.GeneralWorkV1], [], ProviderKey, []),
        new(WorkItemTypeKeys.GeneralEpicV1, "General epic", WorkItemKinds.Epic,
            [WorkBoardProfileKeys.GeneralWorkV1], [WorkItemTypeKeys.GeneralInitiativeV1], ProviderKey, []),
        new(WorkItemTypeKeys.GeneralStoryV1, "General story", WorkItemKinds.Story,
            [WorkBoardProfileKeys.GeneralWorkV1], [WorkItemTypeKeys.GeneralEpicV1], ProviderKey, []),
        new(WorkItemTypeKeys.GeneralTaskV1, "General task", WorkItemKinds.Task,
            [WorkBoardProfileKeys.GeneralWorkV1], [WorkItemTypeKeys.GeneralStoryV1, WorkItemTypeKeys.GeneralTaskV1], ProviderKey, []),
        new(WorkItemTypeKeys.SoftwareEpicV1, "Software epic", WorkItemKinds.Epic,
            [WorkBoardProfileKeys.SoftwareDeliveryV1], [], ProviderKey, []),
        new(WorkItemTypeKeys.SoftwareStoryV1, "Software story", WorkItemKinds.Story,
            [WorkBoardProfileKeys.SoftwareDeliveryV1], [WorkItemTypeKeys.SoftwareEpicV1], ProviderKey,
            [WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1]),
        new(WorkItemTypeKeys.SoftwareTaskV1, "Software task", WorkItemKinds.Task,
            [WorkBoardProfileKeys.SoftwareDeliveryV1], [WorkItemTypeKeys.SoftwareStoryV1, WorkItemTypeKeys.SoftwareTaskV1], ProviderKey,
            [WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1])
    ];

    private static readonly IReadOnlyList<WorkBoardProfileDefinition> Profiles =
    [
        new(WorkBoardProfileKeys.SoftwareDeliveryV2, "Hierarchical software delivery",
            [WorkItemTypeKeys.SoftwareEpicV2, WorkItemTypeKeys.SoftwareStoryV2, WorkItemTypeKeys.SoftwareTaskV2, WorkItemTypeKeys.WorkflowTicketV1], "software-delivery.v4"),
        new(WorkBoardProfileKeys.ProjectDeliveryV2, "Hierarchical project delivery",
            [WorkItemTypeKeys.ProjectEpicV2, WorkItemTypeKeys.ProjectStoryV2, WorkItemTypeKeys.ProjectTaskV2, WorkItemTypeKeys.WorkflowTicketV1], null),
        new(WorkBoardProfileKeys.GeneralWorkV1, "General work",
            [WorkItemTypeKeys.GeneralInitiativeV1, WorkItemTypeKeys.GeneralEpicV1,
             WorkItemTypeKeys.GeneralStoryV1, WorkItemTypeKeys.GeneralTaskV1, WorkItemTypeKeys.WorkflowTicketV1], null),
        new(WorkBoardProfileKeys.SoftwareDeliveryV1, "Software delivery",
            [WorkItemTypeKeys.SoftwareEpicV1, WorkItemTypeKeys.SoftwareStoryV1,
             WorkItemTypeKeys.SoftwareTaskV1, WorkItemTypeKeys.WorkflowTicketV1], "software-delivery.v1")
    ];

    private static readonly IReadOnlyDictionary<string, WorkItemTypeDefinition> TypesByKey =
        Types.ToDictionary(x => x.Key, StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, WorkBoardProfileDefinition> ProfilesByKey =
        Profiles.ToDictionary(x => x.Key, StringComparer.Ordinal);

    public static WorkItemTypeCatalog Read(string? profileKey = null)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
            return new(Revision, Profiles, Types, Policies);
        var profile = RequireProfile(profileKey);
        return new(Revision, [profile], Types.Where(x =>
            x.CompatibleBoardProfiles.Contains(profile.Key, StringComparer.Ordinal)).ToList(), Policies);
    }

    public static WorkBoardProfileDefinition RequireProfile(string profileKey) =>
        ProfilesByKey.TryGetValue(profileKey, out var profile)
            ? profile
            : throw new ArgumentException($"Unknown work board profile '{profileKey}'.");

    public static WorkItemTypeDefinition RequireType(
        string profileKey,
        string typeKey,
        string? parentTypeKey)
    {
        var profile = RequireProfile(profileKey);
        if (!TypesByKey.TryGetValue(typeKey, out var type))
            throw new ArgumentException($"Unknown work item type '{typeKey}'.");
        if (!profile.PermittedTypeKeys.Contains(typeKey, StringComparer.Ordinal) ||
            !type.CompatibleBoardProfiles.Contains(profileKey, StringComparer.Ordinal))
            throw new ArgumentException($"Work item type '{typeKey}' is not permitted on board profile '{profileKey}'.");
        RequireCompatibleParent(type, parentTypeKey);
        return type;
    }

    internal static void RequireCompatibleParent(WorkItemTypeDefinition type, string? parent)
    {
        var allowed = type.PermittedParentTypeKeys;
        if (parent == null ? allowed.Count == 0 || type.Kind is WorkItemKinds.Initiative or WorkItemKinds.Epic
                           : allowed.Contains(parent, StringComparer.Ordinal)) return;
        var reason = parent == null ? $"Work item type '{type.Key}' requires a compatible parent."
            : $"Work item type '{type.Key}' cannot be parented by '{parent}'.";
        var next = allowed.Count == 0 ? "Omit the parent." :
            $"Choose an existing parent on this board with one of these types — {string.Join(", ", allowed)}.";
        throw new ArgumentException($"{reason} {next}");
    }

    public static string DefaultTypeKey(string profileKey, string kind) =>
        Types.SingleOrDefault(x => x.Key != WorkItemTypeKeys.WorkflowTicketV1 && x.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) &&
            x.CompatibleBoardProfiles.Contains(profileKey, StringComparer.Ordinal))?.Key
        ?? throw new ArgumentException($"Board profile '{profileKey}' does not support work kind '{kind}'.");
}
