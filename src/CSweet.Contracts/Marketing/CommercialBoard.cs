namespace CSweet.Contracts.Marketing;

public sealed record CommercialScene(Guid Id,string Name,Guid PhotoId,int Seconds=5,string Motion="still",
    string Direction="",string Script="",string Caption="")
{
    public CommercialPart Source() => new(PhotoId,Seconds,Motion,Direction);
}

public sealed record CommercialClip(Guid RequestId,Guid? ShotId,Guid AssetId,int Version,
    CommercialPart[] Parts,int Width,int Height,bool Accepted);

public sealed record CommercialBoard(Guid Id,Guid CampaignId,Guid ArtistId,Guid ConversationId,
    int Width,int Height,CommercialScene[] Scenes)
{
    public bool Approved { get; init; }
    public CommercialBrief? Pending { get; init; }
    public DateTimeOffset? RequestedAt { get; init; }
    public CommercialClip[] History { get; init; }=[];
    public Dictionary<Guid,Guid> Selected { get; init; }=new();
    public Guid? ApprovedCut { get; init; }
    public Guid? CurrentCut { get; init; }

    public CommercialBrief Request(Guid? shot,Guid request)
    {
        var parts=shot is Guid id ? new[] { Scenes.SingleOrDefault(x=>x.Id==id)?.Source()
            ?? throw new ArgumentException("Select a shot on this board.") } :
            Scenes.Select(x=>new CommercialPart(Selected.GetValueOrDefault(x.Id),x.Seconds,"clip",Caption:x.Caption)).ToArray();
        var brief=new CommercialBrief(Id,request,shot,Width,Height,parts);
        brief.ToMessage();
        return brief;
    }
}

public sealed record CommercialEdit(string Command,Guid BoardId,Guid ArtistId,Guid ConversationId,
    int Width=1280,int Height=720,CommercialScene[]? Scenes=null,Guid? ShotId=null,Guid? RequestId=null);
public sealed record CommercialProgress(Guid RequestId,string Status,Guid? AssetId=null,string? Detail=null);
