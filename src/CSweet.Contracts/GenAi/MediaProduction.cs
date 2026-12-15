namespace CSweet.Contracts.GenAi;

/// <summary>Declarative finishing instructions. Never accepts paths, filter expressions or executable commands.</summary>
public sealed record MediaExport(int? Width = null, int? Height = null, string Fit = "cover",
    string? Format = null, double? Seconds = null, double Start = 0, int? Fps = null,
    double Speed = 1, bool Reverse = false, bool Mute = false, bool Loop = false,
    string? Frame = null, int Rotate = 0, string? Flip = null, string Background = "000000",
    string? Text = null, int FontSize = 48, string Color = "FFFFFF", string Position = "center",
    int? MaxBytes = null, double AnchorX = .5, double AnchorY = .5, int Border = 0,
    bool Interpolate = false, double Fade = 0, string? KeyColor = null,
    int? CropX = null, int? CropY = null, int? CropWidth = null, int? CropHeight = null,
    int OffsetX = 0, int OffsetY = 0, string Font = "Sans", bool Shadow = true,
    bool Stabilize = false, IReadOnlyList<SubjectPoint>? SubjectPath = null)
{
    /// <summary>Optional inset from the bottom of the sized output, in pixels. Omission preserves the standard placement.</summary>
    public int? CaptionBottomInset { get; init; }
    public MediaTitleBand? TitleBand { get; init; }
}

public sealed record MediaTitleBand(string Headline, string CallToAction, string Color, bool Top);

/// <summary>Visual center relative to the active frame, measured from the top left.</summary>
public sealed record SubjectPoint(double X, double Y);

public sealed record MediaProduction(IReadOnlyList<MediaExport> Exports, bool Local = false,
    string Combine = "single", int Variants = 1, string Quality = "standard", bool LocalOnly = false,
    string? Style = null, int DelayMinutes = 0, string? ImageTool = null,
    IReadOnlyList<string>? Shots = null, int ShotSeconds = 5,
    IReadOnlyList<MediaCaption>? Captions = null, bool FirstLast = false, bool GenerateAudio = false)
{
    public SpatialControl? Control { get; init; }
    public bool ReferenceVideo { get; init; }
    public bool ContinuousShots { get; init; }
}

public sealed record MediaCaption(double Start, double End, string Text)
{
    public bool Callout { get; init; }
}

/// <summary>One still guide. Prepared guides already contain skeletons, depth or edges.</summary>
public sealed record SpatialControl(string Kind, bool Prepared = false, double Strength = 1)
{
    // Include object contours with the skeleton only on request. A map has no scene pixels.
    public bool PreserveEdges { get; init; }

    public void Validate(MediaProduction plan, int sources)
    {
        if (PreserveEdges && (Kind != "pose" || Prepared))
            throw new ArgumentException("Use one original pose photo for contact guidance. A prepared map has no object outlines.");
        if (Kind is not ("pose" or "depth" or "composition") || !double.IsFinite(Strength) ||
            Strength is <= 0 or > 2 || sources != 1 || plan.Local || !plan.LocalOnly ||
            plan.Combine != "single" || plan.Variants != 1 || plan.ReferenceVideo || plan.FirstLast ||
            plan.GenerateAudio || plan.ImageTool != null || plan.Shots != null || plan.ContinuousShots)
            throw new ArgumentException("Choose one still guide for pose, depth or composition with strength above 0 and up to 2. Use one local generation without other conditioning.");
    }
}
