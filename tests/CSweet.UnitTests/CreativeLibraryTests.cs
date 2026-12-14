using CSweet.Contracts.GenAi;
using CSweet.UI.Components.Communications;
using System.Text.Json;

namespace CSweet.UnitTests;

public class CreativeLibraryTests
{
    private readonly Guid chat = Guid.NewGuid();
    private LibraryAsset Item(Guid id, bool approve=true, string text="Keep the light", params Guid[] sources) =>
        new(new(id, "image.png", "image/png", 300, "digest", 16,16,null,DateTimeOffset.UtcNow),Guid.NewGuid(),
            chat,"media.image.generate.v1",JsonSerializer.Serialize(new { recipe=new { sourceAssetIds=sources } }),
            new("Beacon","lighthouse",approve,Collection:"Products",Feedback:text,Rejected:!approve));

    [Fact]
    public void VersionHistoryIncludesSiblingsAndStopsAtUnseenParents()
    {
        var parent=Item(Guid.NewGuid());
        var a=Item(Guid.NewGuid(),true,"A",parent.Asset.Id);
        var b=Item(Guid.NewGuid(),true,"B",parent.Asset.Id);
        var bad=Item(Guid.NewGuid()) with { Provenance = "not-json" };
        Assert.Equal(3,CreativeLibrary.Versions([b,parent,a,bad],a).Count);
        Assert.Single(CreativeLibrary.Versions([b,a,bad],a));
        Assert.Empty(CreativeLibrary.Sources(bad));
    }

    [Fact]
    public void FeedbackIsScopedAndDistinguishesRejectedFromApproved()
    {
        var a=Item(Guid.NewGuid());
        var b=Item(Guid.NewGuid(),false,"Remove glare");
        var other=Item(Guid.NewGuid(),true,"Private notes");
        var notes=CreativeLibrary.Direction([a,a,b,other with { ConversationId=Guid.NewGuid() },
            other with { Review=other.Review! with { Collection="Characters" } }],a);
        Assert.Contains("Approved example - Keep the light",notes);
        Assert.Contains("Revision requested - Remove glare",notes);
        Assert.Equal(2,notes.Split("Keep the light").Length);
        Assert.DoesNotContain("Private",notes);
    }

    [Fact]
    public void OnlyApprovedBoundedImagesCanBeCopied()
    {
        var a=Item(Guid.NewGuid());
        Assert.True(CreativeLibrary.CanCopy(a));
        Assert.False(CreativeLibrary.CanCopy(a with { Review=null }));
        Assert.False(CreativeLibrary.CanCopy(a with { Review=a.Review! with { Rejected=true } }));
        Assert.False(CreativeLibrary.CanCopy(a with { Asset=a.Asset with { SizeBytes=26*1024*1024 } }));
        Assert.False(CreativeLibrary.CanCopy(a with { Asset=a.Asset with { ContentType="video/mp4" } }));
    }
}
