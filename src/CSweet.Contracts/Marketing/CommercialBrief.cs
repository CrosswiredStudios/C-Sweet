using System.Text.Json;
using System.Text.Json.Serialization;

namespace CSweet.Contracts.Marketing;

// One still for a shot, or the approved clips in edit order for assembly.
// Asset IDs describe the order only. Every file must also be attached to the message.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommercialPart(Guid AssetId,int Seconds,string Motion,string Direction="",string Caption="");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommercialBrief(Guid BoardId,Guid RequestId,Guid? ShotId,int Width,int Height,CommercialPart[] Parts)
{
    public const string Capability="generative-art.commercial.v1";
    public const string Prefix="Commercial v1\n";
    public string ToMessage()
    {
        Validate();
        var text=Prefix+JsonSerializer.Serialize(this,JsonSerializerOptions.Web);
        if (text.Length>3800) throw new ArgumentException("Shorten the commercial copy.");
        return text;
    }
    public static CommercialBrief Parse(string text)
    {
        try
        {
            if (text.Length<=3800 && text.StartsWith(Prefix,StringComparison.Ordinal) &&
                JsonSerializer.Deserialize<CommercialBrief>(text[Prefix.Length..],JsonSerializerOptions.Web) is { } brief)
            {
                brief.Validate();
                return brief;
            }
        }
        catch (JsonException) { }
        throw new ArgumentException("Review the commercial brief in Marketing.");
    }
    public void Validate()
    {
        if (BoardId==Guid.Empty || RequestId==Guid.Empty || ShotId==Guid.Empty ||
            (Width,Height) is not ((1280,720) or (720,1280) or (1080,1080)) ||
            Parts==null || (ShotId.HasValue ? Parts.Length!=1 : Parts.Length is <2 or >4))
            throw new ArgumentException("Choose one shot or assemble two to four approved clips in one format.");
        foreach(var p in Parts)
        {
            if (p==null || p.AssetId==Guid.Empty || p.Seconds is <2 or >10 || p.Caption==null ||
                p.Caption.Length>38 || p.Caption.Any(char.IsControl) || p.Direction==null ||
                p.Direction.Length>360 || p.Direction.Any(char.IsControl) ||
                (ShotId.HasValue ? p.Motion is not ("still" or "subtle" or "balanced" or "dynamic") ||
                    p.Caption!="" || (p.Motion=="still" ? p.Direction!="" : string.IsNullOrWhiteSpace(p.Direction))
                    : p.Motion!="clip" || p.Direction!=""))
                throw new ArgumentException("Check the shot reference, motion, direction and timing. Keep captions to 38 characters.");
        }
        if (Parts.DistinctBy(p=>p.AssetId).Count()!=Parts.Length)
            throw new ArgumentException("Choose a distinct approved clip for each shot.");
    }
}
