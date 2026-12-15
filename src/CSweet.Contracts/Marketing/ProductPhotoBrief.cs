using System.Text.Json;
using System.Text.Json.Serialization;

namespace CSweet.Contracts.Marketing;

// The same public wire format is consumed by qualified artists. No file IDs or provider
// settings are accepted here. The verified message supplies the single reference.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProductPhotoBrief(string Treatment, ProductPlacement[] Layouts,
    string Scene = "", string Preserve = "", string Style = "", Guid? CampaignId = null, Guid? PostId = null)
{
    public const string Capability = "generative-art.product-photo.v1";
    public const string Prefix = "Product photo v1\n";

    public string ToMessage()
    {
        Validate();
        var message = Prefix + JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
        if (message.Length > 3800) throw new ArgumentException("Shorten the product brief before sending.");
        return message;
    }

    public static ProductPhotoBrief Parse(string text)
    {
        try
        {
            if (text.StartsWith(Prefix, StringComparison.Ordinal) && text.Length <= 3800 &&
                JsonSerializer.Deserialize<ProductPhotoBrief>(text[Prefix.Length..], JsonSerializerOptions.Web) is { } brief)
            {
                brief.Validate();
                return brief;
            }
        }
        catch (JsonException) { }
        throw new ArgumentException("Reopen the product editor and review the photo request.");
    }

    public void Validate()
    {
        if (Treatment is not ("original" or "styled") || Scene == null || Preserve == null || Style == null ||
            Scene.Length > 500 || Preserve.Length > 240 || Style.Length > 240 ||
            Treatment == "styled" && string.IsNullOrWhiteSpace(Scene) ||
            Treatment == "original" && (Scene.Length + Preserve.Length + Style.Length != 0))
            throw new ArgumentException("Choose the original photo or describe one short styled scene.");
        if (Layouts is not { Length: >=1 and <=4 } || Layouts.Any(l => l == null) ||
            Layouts.DistinctBy(l => (l.Width,l.Height)).Count() != Layouts.Length)
            throw new ArgumentException("Choose up to four different placements.");
        foreach (var l in Layouts) l.Validate();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProductPlacement(int Width, int Height, string Fit = "contain", int X = 50, int Y = 50,
    string Headline = "", string CallToAction = "", string Color = "302347", bool Top = false)
{
    public void Validate()
    {
        if ((Width,Height) is not ((1080,1080) or (1080,1350) or (1080,1920) or (1920,1080)) ||
            Fit is not ("cover" or "contain") || X is < 0 or > 100 || Y is < 0 or > 100 ||
            Headline == null || CallToAction == null || Headline.Length > 38 || CallToAction.Length > 25 ||
            Headline.Any(char.IsControl) || CallToAction.Any(char.IsControl) ||
            Color is not { Length:6 } || !Color.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Check the placement size, crop, color and single-line copy.");
    }
}
