using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class PlatformWorkTypeCatalogTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("task")]
    public void Invalid_parent_reports_the_board_profile_types(string? parent)
    {
        const string profile = """
            {"key":"studio","workItemTypes":[{"key":"task","displayName":"Task","kind":"Task","permittedParentTypeKeys":["story"]}]}
            """;
        var error = Assert.Throws<ArgumentException>(() =>
            WorkstreamProfileWorkTypeCatalog.RequireType(profile, "board", "task", parent));
        Assert.Contains("story", error.Message);
        Assert.Equal("task", WorkstreamProfileWorkTypeCatalog.RequireType(profile, "board", "task", "story").Key);
    }

    [Fact]
    public void HierarchicalSoftwareProfileKeepsStoriesOutOfSprintExecutionAndRequiresBoardLocalHierarchy()
    {
        var story = PlatformWorkTypeCatalog.RequireType(WorkBoardProfileKeys.SoftwareDeliveryV2,
            WorkItemTypeKeys.SoftwareStoryV2, WorkItemTypeKeys.SoftwareEpicV2);
        Assert.Equal(WorkItemExecutionModes.Container, story.ExecutionMode);
        var task = PlatformWorkTypeCatalog.RequireType(WorkBoardProfileKeys.SoftwareDeliveryV2,
            WorkItemTypeKeys.SoftwareTaskV2, WorkItemTypeKeys.SoftwareStoryV2);
        Assert.Equal(WorkItemExecutionModes.Executable, task.ExecutionMode);
        Assert.Throws<ArgumentException>(() => PlatformWorkTypeCatalog.RequireType(WorkBoardProfileKeys.SoftwareDeliveryV2,
            WorkItemTypeKeys.SoftwareTaskV2, null));
        Assert.Throws<ArgumentException>(() => PlatformWorkTypeCatalog.RequireType(WorkBoardProfileKeys.SoftwareDeliveryV2,
            WorkItemTypeKeys.SoftwareTaskV2, WorkItemTypeKeys.SoftwareEpicV2));
        Assert.Equal(WorkItemExecutionModes.Executable, PlatformWorkTypeCatalog.RequireType(WorkBoardProfileKeys.SoftwareDeliveryV1,
            WorkItemTypeKeys.SoftwareStoryV1, WorkItemTypeKeys.SoftwareEpicV1).ExecutionMode);
    }
    [Fact]
    public void SoftwareStoriesRequireArchitectureReviewAndExactParentType()
    {
        var type = PlatformWorkTypeCatalog.RequireType(
            WorkBoardProfileKeys.SoftwareDeliveryV1,
            WorkItemTypeKeys.SoftwareStoryV1,
            WorkItemTypeKeys.SoftwareEpicV1);

        Assert.Equal(WorkItemKinds.Story, type.Kind);
        Assert.Equal(WorkItemApprovalPolicyKeys.SoftwareArchitectureReviewV1,
            Assert.Single(type.RequiredApprovalPolicyKeys));
        Assert.Throws<ArgumentException>(() => PlatformWorkTypeCatalog.RequireType(
            WorkBoardProfileKeys.SoftwareDeliveryV1,
            WorkItemTypeKeys.SoftwareStoryV1,
            null));
    }

    [Fact]
    public void GeneralWorkHasNoArchitecturePolicyAndRejectsSoftwareTypes()
    {
        var type = PlatformWorkTypeCatalog.RequireType(
            WorkBoardProfileKeys.GeneralWorkV1,
            WorkItemTypeKeys.GeneralTaskV1,
            WorkItemTypeKeys.GeneralStoryV1);

        Assert.Empty(type.RequiredApprovalPolicyKeys);
        Assert.Throws<ArgumentException>(() => PlatformWorkTypeCatalog.RequireType(
            WorkBoardProfileKeys.GeneralWorkV1,
            WorkItemTypeKeys.SoftwareTaskV1,
            WorkItemTypeKeys.SoftwareStoryV1));
    }

    [Fact]
    public void BoardProfileCatalogIsImmutableAndProviderOwned()
    {
        var catalog = PlatformWorkTypeCatalog.Read();

        Assert.Equal(PlatformWorkTypeCatalog.Revision, catalog.Revision);
        Assert.Equal(4, catalog.BoardProfiles.Count);
        Assert.DoesNotContain(catalog.BoardProfiles,
            profile => profile.Key.Contains("video-game", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(catalog.Types,
            type => type.Key.Contains("video-game", StringComparison.OrdinalIgnoreCase));
        Assert.All(catalog.Types, type => Assert.Equal(PlatformWorkTypeCatalog.ProviderKey, type.ProviderKey));
        Assert.All(catalog.ApprovalPolicies,
            policy => Assert.Equal(PlatformWorkTypeCatalog.ProviderKey, policy.ProviderKey));
    }
}
