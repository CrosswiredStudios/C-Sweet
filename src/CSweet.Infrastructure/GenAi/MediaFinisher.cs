using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;

namespace CSweet.Infrastructure.GenAi;

/// <summary>Local, bounded, non-destructive exports. All paths, codecs and filter syntax are owned here.</summary>
public static class MediaFinisher
{
    private const int MaxFile = 128 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(1);
    private static GenAiProviderException Error(string message) => new("media_export_failed", message);
    private static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private sealed record Probe(int Width, int Height, double Seconds, bool Audio);
    private static bool Color(string? value) => value != null && Regex.IsMatch(value, @"\A[0-9a-fA-F]{6}\z");
    public static void Validate(MediaProduction plan, int sources) => Validate(plan,sources,false);

    private static void Validate(MediaProduction plan, int sources, bool rendered)
    {
        if (plan.Exports is not { Count: >= 1 and <= 4 } || plan.Variants is < 1 or > 4 ||
            plan.Exports.Count * plan.Variants > 4 || plan.Quality is not ("draft" or "standard" or "production") ||
            sources is < 0 or > 8 || plan.Style?.Length > 500 || plan.DelayMinutes is < 0 or > 1440)
            throw new ArgumentException("Choose a quality mode and one to four total outputs.");
        plan.Control?.Validate(plan, sources);
        if (plan.ReferenceVideo && (plan.Local || !plan.LocalOnly || plan.Combine!="single" || plan.Variants!=1 ||
            plan.FirstLast || plan.GenerateAudio || plan.Shots!=null || plan.ImageTool!=null || (!rendered && sources is <1 or >4) ||
            plan.Exports.Any(e=>e==null || e.Frame!=null || e.Format is not (null or "mp4" or "webm"))))
            throw new ArgumentException("Use one to four still references for a single local video without endpoint or audio controls.");
        if (plan.ImageTool=="character-swap" && (!rendered && sources!=2 || plan.Variants!=1))
            throw new ArgumentException("Use a scene followed by the replacement character.");
        if ((plan.FirstLast || plan.GenerateAudio) && (plan.Local || !plan.LocalOnly || plan.ImageTool!=null ||
            plan.Combine!="single" || plan.FirstLast && plan.Shots!=null ||
            plan.Exports.Any(e=>e==null || e.Frame!=null || e.Format is not (null or "mp4" or "webm") || e.Mute && plan.GenerateAudio)))
            throw new ArgumentException("Use a local video generation operation with compatible audio and output settings.");
        if (plan.ContinuousShots && plan.Shots == null)
            throw new ArgumentException("Continuity requires an approved shot sequence.");
        if (plan.Shots is { } sequence && (plan.Local || !plan.LocalOnly || plan.Variants!=1 || plan.ImageTool!=null ||
            plan.Combine!="single" || sequence.Count is <2 or >12 || plan.ShotSeconds is <2 or >10 ||
            sequence.Any(s=>string.IsNullOrWhiteSpace(s) || s.Length>1600) || plan.Exports.Any(e=>e==null ||
                e.Seconds!=sequence.Count*plan.ShotSeconds || e.Frame!=null || e.Speed!=1 || e.Start!=0 || e.Reverse ||
                e.Loop || e.Format is not (null or "mp4" or "webm"))))
            throw new ArgumentException("Choose two to twelve local shots, two to ten seconds each, with matching total duration.");
        if (plan.Captions is { } captions && (captions.Count is <1 or >100 ||
            captions.Any(c=>c==null || string.IsNullOrWhiteSpace(c.Text) || c.Text.Length>200 ||
                c.Callout && (c.Text.Length>17 || c.Text.Any(char.IsControl)) ||
                !double.IsFinite(c.Start) || !double.IsFinite(c.End) || c.Start<0 || c.End<=c.Start || c.End>120) ||
            captions.Zip(captions.Skip(1)).Any(pair=>pair.First.End>pair.Second.Start) ||
            plan.Exports.Any(e=>e==null || e.Frame!=null || captions[^1].End>e.Seconds || e.Format is not (null or "mp4" or "webm"))))
            throw new ArgumentException("Use ordered, non-overlapping captions inside the clip.");
        if (plan.ImageTool != null && (plan.ImageTool is not ("cutout" or "upscale2x" or "upscale4x" or "reference" or "character-swap" or "inpaint" or "outpaint" or "replace-background") ||
            !plan.LocalOnly || plan.Local || plan.Combine != "single" || plan.Exports.Any(e => e == null ||
                e.Format is not (null or "png" or "webp") || e.KeyColor != null || e.Frame != null || e.Seconds != null)))
            throw new ArgumentException("Use local AI image tools with PNG or WebP and no color key.");
        if (plan.Local && (plan.Variants != 1 || plan.Combine switch {
            "single" => sources != 1, "overlay" or "crossfade" => sources != 2,
            "grid" or "join" => sources < 2, _ => true }) || !plan.Local && plan.Combine != "single" &&
            !(plan.Combine == "extend" && sources == 1 && plan.Variants == 1))
            throw new ArgumentException("Check the number of source files for this operation.");
        foreach (var e in plan.Exports)
        {
            if (e?.TitleBand is { } band &&
                (e.Format != "png" || e.Width is null or < 480 || e.Height is null or < 480 ||
                 band.Headline == null || band.CallToAction == null || !Color(band.Color) ||
                 band.Headline.Length > 38 || band.CallToAction.Length > 25 ||
                 band.Headline.Any(char.IsControl) || band.CallToAction.Any(char.IsControl) ||
                 string.IsNullOrWhiteSpace(band.Headline + band.CallToAction)))
                throw new ArgumentException("Use a sized PNG and short single-line copy for a title band.");
            if (e == null || e.Width.HasValue != e.Height.HasValue || e.Width is < 1 or > 8192 ||
                e.Height is < 1 or > 8192 || e.Width * e.Height > 16777216 ||
                e.Fit is not ("cover" or "contain" or "stretch") ||
                e.Format is not (null or "png" or "jpg" or "webp" or "mp4" or "webm" or "gif") ||
                e.Seconds is <= 0 or > 120 || e.Start is < 0 or > 3600 || e.Fps is < 1 or > 60 ||
                e.Speed is < .5 or > 2 || e.Rotate is not (0 or 90 or 180 or 270) ||
                e.Flip is not (null or "horizontal" or "vertical") || e.Frame is not (null or "first" or "last" or "best") ||
                e.Font is not ("Sans" or "Serif" or "Monospace") || e.FontSize is < 8 or > 512 ||
                e.Text?.Length > 500 || e.Position is not ("center" or "top" or "bottom" or "top-right" or "bottom-right") ||
                !Color(e.Background) || !Color(e.Color) || (e.KeyColor != null && !Color(e.KeyColor)) ||
                e.MaxBytes is < 1024 or > MaxFile || e.AnchorX is < 0 or > 1 || e.AnchorY is < 0 or > 1 ||
                e.Border is < 0 or > 256 || e.Fade is < 0 or > 10 || (e.Loop && e.Seconds == null) ||
                e.OffsetX is < -8192 or > 8192 || e.OffsetY is < -8192 or > 8192)
                throw new ArgumentException("Unsupported export settings. Check size, format, duration, quality and placement.");
            if (e.CaptionBottomInset is int inset &&
                (plan.Captions == null || e.Height == null || inset < 0 || inset > e.Height / 2))
                throw new ArgumentException("Use timed captions and an inset between zero and half the export height.");
            if ((e.Stabilize || e.SubjectPath != null) &&
                (!plan.Local || plan.Combine != "single" || e.Frame != null || e.Loop ||
                 e.Format is not (null or "mp4" or "webm" or "gif")))
                throw new ArgumentException("Motion edits need one existing video without looping or frame extraction.");
            if (e.SubjectPath is { } path && (path.Count != 6 || e.Width == null || e.Fit != "cover" ||
                e.CropX != null || e.Rotate != 0 || e.Flip != null ||
                path.Any(point => point == null || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                    point.X is < 0 or > 1 || point.Y is < 0 or > 1)))
                throw new ArgumentException("Following a subject requires six valid positions and a sized crop without rotation or flipping.");
            if (plan.Combine == "extend" && (e.Start != 0 || e.Loop || e.Reverse || e.Frame != null ||
                e.Speed != 1 || e.Format is not (null or "mp4" or "webm")))
                throw new ArgumentException("Extend a single video, then apply other time edits separately.");
            if (e.CropX != null || e.CropY != null || e.CropWidth != null || e.CropHeight != null)
                if (e.CropX is not (>= 0 and <= 8192) || e.CropY is not (>= 0 and <= 8192) ||
                    e.CropWidth is not (> 0 and <= 8192) || e.CropHeight is not (> 0 and <= 8192))
                    throw new ArgumentException("Provide a complete positive crop rectangle.");
        }
    }

    public static async Task<List<GenAiAdapterOutput>> ProcessAsync(MediaProduction plan,
        IReadOnlyList<GenAiAdapterOutput> inputs, CancellationToken ct)
    {
        if (plan.Combine == "extend") throw Error("An extension requires the original clip.");
        return await ProcessCoreAsync(plan, inputs, false, ct);
    }

    public static Task<List<GenAiAdapterOutput>> AppendAsync(MediaProduction plan,
        GenAiAdapterOutput original, GenAiAdapterOutput continuation, CancellationToken ct)
    {
        Validate(plan, 1);
        if (plan.Combine != "extend") throw Error("Choose an extension workflow.");
        return ProcessCoreAsync(plan with { Local=true, Combine="join" }, [original,continuation], true, ct);
    }

    internal static void ValidateResults(MediaProduction plan, int count)
    {
        // Provider results are finished once per variation, independent of the input reference count.
        Validate(plan, count, rendered: !plan.Local);
        if (!plan.Local && count != (plan.Shots?.Count ?? plan.Variants))
            throw Error("The workflow returned an unexpected number of variations.");
    }

    private static async Task<List<GenAiAdapterOutput>> ProcessCoreAsync(MediaProduction plan,
        IReadOnlyList<GenAiAdapterOutput> inputs, bool append, CancellationToken ct)
    {
        ValidateResults(plan, inputs.Count);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var output = new List<GenAiAdapterOutput>();
        await Slots.WaitAsync(token);
        try
        {
            var dir = Directory.CreateTempSubdirectory("csweet-export-");
            try
            {
                var files = new List<(string File, string Demux, Probe Info)>();
                foreach (var input in inputs)
                {
                    var demux = input.ContentType switch
                    {
                        "image/png" => "png_pipe", "image/jpeg" => "jpeg_pipe", "image/webp" => "webp_pipe",
                        "image/gif" => "gif", "video/mp4" => "mov", "video/webm" => "matroska",
                        _ => throw Error("Use PNG, JPEG, WebP, GIF, MP4 or WebM.")
                    };
                    var file = $"input{files.Count}";
                    if (!input.Content.CanSeek || input.Content.Length > MaxFile)
                        throw Error("Local editing accepts files up to 128 MiB.");
                    input.Content.Position = 0;
                    await using (var dest = File.Create(Path.Combine(dir.FullName, file)))
                        await input.Content.CopyToAsync(dest, token);
                    var info = await Inspect(dir.FullName, file, demux, token);
                    if ((long)info.Width * info.Height > 33554432 || info.Seconds > 3600)
                        throw Error("Please provide a smaller source.");
                    if (plan.ImageTool == "cutout") await VerifyCutout(dir.FullName,file,demux,token);
                    files.Add((file, demux, info));
                }
                if (plan.Shots!=null)
                {
                    if (files.Any(f=>f.Info.Seconds + .05 < plan.ShotSeconds))
                        throw Error("A generated shot was shorter than requested. Check the video workflow.");
                    plan=plan with { Local=true,Combine="join" };
                }
                if (plan.Combine is "join" or "crossfade" && (files.Any(f => f.Info.Seconds <= 0) ||
                    files.Sum(f => f.Info.Seconds) > 120.5))
                    throw Error("Select video clips totaling up to two minutes.");
                if (append)
                {
                    plan = plan with { Exports = plan.Exports.Select(e => e with {
                        Seconds = files[0].Info.Seconds + (e.Seconds ?? files[1].Info.Seconds)
                    }).ToArray() };
                    if (plan.Exports.Any(e => e.Seconds > 120)) throw Error("The extended video exceeds two minutes.");
                }
                for (int i = 0; i < plan.Variants; i++)
                    foreach (var export in plan.Exports)
                        output.Add(await Encode(dir.FullName, plan.Local ? files : [files[i]], plan, export, output.Count + 1, token));
                return output;
            }
            finally { dir.Delete(true); }
        }
        catch (System.ComponentModel.Win32Exception) { throw Error("Install FFmpeg and FFprobe on the media worker."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Error("Export timed out. Shorten the clip or reduce its resolution."); }
        finally { Slots.Release(); }
    }

    public static async Task<byte[]> ReviewFramesAsync(byte[] data, string contentType, CancellationToken ct)
        => (await SampleFramesAsync(data,contentType,ct,contactSheet:true)).Single();

    public static async Task<IReadOnlyList<byte[]>> SampleFramesAsync(byte[] data, string contentType,
        CancellationToken ct, bool contactSheet = false)
    {
        var demux = contentType switch { "video/mp4" => "mov", "video/webm" => "matroska", _ => throw Error("Unsupported video.") };
        if (data.Length > 25*1024*1024) throw Error("Select a clip smaller than 25 MiB.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var dir = Directory.CreateTempSubdirectory("csweet-frames-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName,"clip"),data,token);
            var probe = await Inspect(dir.FullName,"clip",demux,token);
            if (probe.Seconds is <= 0 or > 120 || (long)probe.Width * probe.Height > 16777216)
                throw Error("Select a video of up to two minutes.");
            var filter = $"fps={N(6/probe.Seconds)},scale=480:320:force_original_aspect_ratio=decrease" +
                (contactSheet ? ",pad=480:320:(ow-iw)/2:(oh-ih)/2,tile=3x2" : "");
            int count = contactSheet ? 1 : 6;
            await Run(dir.FullName,"ffmpeg",["-nostdin","-v","error","-protocol_whitelist","file","-threads","2",
                "-f",demux,"-i","clip","-vf",filter,"-frames:v",N(count),"-q:v","2","sample-%d.jpg"],token);
            var samples = new List<byte[]>(count);
            for (int i=1;i<=count;i++)
            {
                var path=Path.Combine(dir.FullName,$"sample-{i}.jpg");
                if (!File.Exists(path)) throw Error("Unable to sample the clip for review.");
                samples.Add(await File.ReadAllBytesAsync(path,token));
            }
            return samples;
        }
        finally { dir.Delete(true); }
    }

    private static async Task<string> Run(string dir, string name, IEnumerable<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(name) { WorkingDirectory = dir, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var p = Process.Start(start) ?? throw Error("Unable to start the media processor.");
        using var cancel = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(stdout, stderr);
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) throw new GenAiProviderException("media_export_failed",
            "The file could not be processed. Check the source, crop, format and time range.", false,
            new InvalidDataException(stderr.Result[..Math.Min(500, stderr.Result.Length)]));
        return stdout.Result;
    }

    internal static async Task<(int Width,int Height)> CheckImageInputAsync(GenAiAdapterInput input, string tool, CancellationToken ct)
    {
        var demux = input.ContentType switch
        {
            "image/png" => "png_pipe", "image/jpeg" => "jpeg_pipe", "image/webp" => "webp_pipe",
            _ => throw Error("Choose a still PNG, JPEG or WebP image.")
        };
        if (!input.Content.CanSeek || input.Content.Length > MaxFile)
            throw Error("Choose an image under 128 MiB.");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            input.Content.Position = 0;
            await using (var dest = File.Create(Path.Combine(dir.FullName,"source")))
                await input.Content.CopyToAsync(dest,ct);
            var info = await Inspect(dir.FullName,"source",demux,ct);
            // The 2x path also computes a 4x intermediate before downsampling.
            var factor = tool is "upscale2x" or "upscale4x" ? 4 : 1;
            if (info.Width > 8192 / factor || info.Height > 8192 / factor ||
                (long)info.Width * info.Height > 16777216 / (factor * factor))
                throw Error(factor == 1 ? "Reduce the source to 16 megapixels." :
                    "Resize to at most 1,048,576 pixels and 2048 per side before AI enlargement.");
            if (tool=="outpaint" && (info.Width+256>8192 || (info.Width+256)*info.Height>16777216))
                throw Error("Reduce the source to leave room for 128 pixels on each side.");
            return (info.Width,info.Height);
        }
        finally { input.Content.Position = 0; dir.Delete(true); }
    }

    private static async Task VerifyCutout(string dir, string file, string demux, CancellationToken ct)
    {
        // Verify both the matte before padding and the actual encoded delivery.
        await Run(dir,"ffmpeg",["-nostdin","-y","-v","error","-protocol_whitelist","file","-f",demux,
            "-i",file,"-vf","format=rgba,alphaextract","-frames:v","1","-f","rawvideo","-pix_fmt","gray","alpha.raw"],ct);
        var alpha = await File.ReadAllBytesAsync(Path.Combine(dir,"alpha.raw"),ct);
        if (!alpha.Any(x => x < 32) || !alpha.Any(x => x > 223))
            throw Error("No clear foreground and transparent background were detected. Choose a subject with stronger contrast.");
    }

    private static async Task<Probe> Inspect(string dir, string file, string demux, CancellationToken ct)
    {
        var json = await Run(dir, "ffprobe", ["-v","error","-protocol_whitelist","file","-f",demux,
            "-show_entries","stream=codec_type,width,height:format=duration","-of","json",file], ct);
        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var v = streams.FirstOrDefault(x => x.GetProperty("codec_type").GetString() == "video");
        if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("width", out var w) || w.GetInt32() < 1)
            throw Error("No readable video or image stream.");
        var seconds = doc.RootElement.GetProperty("format").TryGetProperty("duration", out var d)
            && double.TryParse(d.GetString(), CultureInfo.InvariantCulture, out var value) ? value : 0;
        return new(w.GetInt32(), v.GetProperty("height").GetInt32(), seconds,
            streams.Any(x => x.GetProperty("codec_type").GetString() == "audio"));
    }

    // ReviewFramesAsync samples six equal intervals. Keep the first and last
    // positions outside the sample centers and interpolate along the source clock.
    private static string FollowExpression(IReadOnlyList<SubjectPoint> points, bool horizontal,
        double seconds, double start)
    {
        var position = points.Select(p => horizontal ? p.X : p.Y).ToArray();
        var axis = horizontal ? "iw" : "ih";
        var size = horizontal ? "ow" : "oh";
        var value = N(position[0]);
        for (int i = 1; i < position.Length; i++)
        {
            var delta = position[i] - position[i-1];
            if (delta != 0)
                value += $"+({N(delta)})*clip((t+{N(start)})*6/{N(seconds)}-{N(i-.5)},0,1)";
        }
        return $"'clip({axis}*({value})-{size}/2,0,{axis}-{size})'";
    }

    private static async Task<GenAiAdapterOutput> Encode(string dir, List<(string File, string Demux, Probe Info)> files,
        MediaProduction plan, MediaExport e, int index, CancellationToken ct)
    {
        var src = files[0].Info;
        var format = e.Format ?? (e.Frame == null && src.Seconds > 0 ? "mp4" : "png");
        var (type, demux) = format switch
        {
            "mp4" => ("video/mp4","mov"), "webm" => ("video/webm","matroska"), "gif" => ("image/gif","gif"),
            "jpg" => ("image/jpeg","jpeg_pipe"), "webp" => ("image/webp","webp_pipe"), _ => ("image/png","png_pipe")
        };
        var moving = format is "mp4" or "webm" or "gif";
        if (moving && (e.Width % 2 == 1 || e.Height % 2 == 1) && format != "gif")
            throw Error("Choose even video dimensions for H.264 or WebM.");
        if (e.CropX + e.CropWidth > src.Width || e.CropY + e.CropHeight > src.Height)
            throw Error("The crop extends outside the original image.");
        if (e.Start > 0 && e.Start >= src.Seconds) throw Error("The start time exceeds the source length.");
        if (e.Reverse && (files.Count > 1 || src.Seconds > 15 || (long)src.Width * src.Height > 2073600))
            throw Error("Reverse is limited to 15 seconds at up to 1080p.");
        var fps = e.Fps ?? (format == "gif" ? 12 : 24);
        var duration = e.Seconds ?? (src.Seconds == 0 ? 5 : 120);
        var file = $"export-{index}.{format}";
        List<string> args = ["-nostdin","-y","-v","error","-filter_complex_threads","2","-filter_threads","2"];
        foreach (var f in files)
        {
            if (f.File == files[0].File)
            {
                if (e.Frame == "last") args.AddRange(["-sseof","-0.2"]);
                else if (e.Start > 0) args.AddRange(["-ss",N(e.Start)]);
                if (moving && (e.Loop || src.Seconds == 0)) args.AddRange(["-stream_loop","-1"]);
            }
            args.AddRange(["-threads","2","-protocol_whitelist","file","-f",f.Demux,"-i",f.File]);
        }
        var filters = new List<string>();
        if (plan.ImageTool != null) filters.Add("format=rgba");
        if (e.Stabilize || e.SubjectPath != null)
        {
            if (files[0].Demux is not ("mov" or "matroska") || src.Seconds is <= 0 or > 120 ||
                (long)src.Width * src.Height > 16777216)
                throw Error("Select an MP4 or WebM up to two minutes and 16 megapixels for motion edits.");
            if (e.Stabilize) filters.Add("deshake=rx=16:ry=16:edge=mirror");
        }
        if (e.Frame == "best") filters.Add("thumbnail=12");
        if (e.Frame == "last") filters.Add("reverse");
        if (e.CropX != null) filters.Add($"crop={e.CropWidth}:{e.CropHeight}:{e.CropX}:{e.CropY}:exact=1");
        if (e.Rotate == 90) filters.Add("transpose=clock");
        if (e.Rotate == 270) filters.Add("transpose=cclock");
        if (e.Rotate == 180) filters.Add("hflip,vflip");
        if (e.Flip != null) filters.Add(e.Flip == "horizontal" ? "hflip" : "vflip");
        if (e.Width is int w && e.Height is int h)
        {
            // Reserve copy space before fitting the photograph. Never cover the product with text.
            var bandHeight = e.TitleBand == null ? 0 : Math.Min(w,h) / 8 * 2;
            h -= bandHeight;
            var scale = $"scale={w}:{h}:flags=lanczos";
            filters.Add(e.Fit switch
            {
                "cover" when e.SubjectPath is { } points =>
                    $"crop=w='min(iw,ih*{w}/{h})':h='min(ih,iw*{h}/{w})':" +
                    $"x={FollowExpression(points,true,src.Seconds,e.Start)}:" +
                    $"y={FollowExpression(points,false,src.Seconds,e.Start)}:exact=1," + scale,
                "cover" => scale + $":force_original_aspect_ratio=increase,crop={w}:{h}:(iw-ow)*{N(e.AnchorX)}:(ih-oh)*{N(e.AnchorY)}:exact=1",
                "contain" => scale + $":force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)*{N(e.AnchorX)}:(oh-ih)*{N(e.AnchorY)}:0x{e.Background}" + (plan.ImageTool is null or "reference" ? "" : "00"),
                _ => scale
            });
            if (e.TitleBand is { } band)
            {
                var top = band.Top ? 0 : h;
                filters.Add($"pad={w}:{h+bandHeight}:0:{(band.Top ? bandHeight : 0)}:0x{band.Color}");
                var font = "font=Sans";
                if (OperatingSystem.IsWindows())
                {
                    File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arialbd.ttf"),
                        Path.Combine(dir,"band.ttf"), true);
                    font = "fontfile=band.ttf";
                }
                var rgb = Convert.FromHexString(band.Color);
                var ink = rgb[0]*299 + rgb[1]*587 + rgb[2]*114 >= 145000 ? "151426" : "FFFFFF";
                var both = band.Headline.Length > 0 && band.CallToAction.Length > 0;
                async Task Line(string text, string name, int size, int center)
                {
                    if (text.Length == 0) return;
                    await File.WriteAllTextAsync(Path.Combine(dir,name), text,ct);
                    var pixels = Math.Min(size, w * 88 / (100 * text.Length));
                    filters.Add($"drawtext=textfile={name}:expansion=none:{font}:fontsize={pixels}:fontcolor=0x{ink}:x=(w-tw)/2:y={top+center}-th/2");
                }
                await Line(band.Headline,"headline.txt",bandHeight/4,both ? bandHeight*37/100 : bandHeight/2);
                await Line(band.CallToAction,"action.txt",bandHeight/7,both ? bandHeight*71/100 : bandHeight/2);
            }
        }
        filters.Add("setsar=1");
        if (e.KeyColor != null) filters.Add($"format=rgba,colorkey=0x{e.KeyColor}:0.15:0.04");
        if (e.Border > 0) filters.Add($"drawbox=color=0x{e.Color}:t={e.Border}");
        if (plan.Captions is { } cues)
        {
            if (!moving || cues[^1].End > (e.Seconds ?? src.Seconds) + .001)
                throw Error("Caption timing exceeds the video.");
            var captionFont="font=Sans";
            if (OperatingSystem.IsWindows())
            {
                File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arial.ttf"),Path.Combine(dir,"subtitle.ttf"),true);
                captionFont="fontfile=subtitle.ttf";
            }
            for (int k=0;k<cues.Count;k++)
            {
                var cue=cues[k];
                await File.WriteAllTextAsync(Path.Combine(dir,$"cue{k}.txt"),cue.Text,ct);
                if (cue.Callout)
                {
                    // Keep the label and section indicator above the focus, clear of later subtitles.
                    var when=$"enable='gte(t,{N(cue.Start)})*lt(t,{N(cue.End)})'";
                    var width=N(.72/cues.Count);
                    filters.Add($"drawbox=x=iw*.14:y=ih*.104:w=iw*.72:h=ih*.07:color=0x09223d@0.92:t=fill:{when}");
                    filters.Add($"drawbox=x=iw*.14:y=ih*.174:w=iw*.72:h=ih*.005:color=0x33617b:t=fill:{when}");
                    filters.Add($"drawbox=x=iw*(.14+{k}*{width}):y=ih*.174:w=iw*{width}:h=ih*.005:color=0x41ead4:t=fill:{when}");
                    filters.Add($"drawtext=textfile=cue{k}.txt:expansion=none:{captionFont}:fontsize=min({e.FontSize}\\,w*.042):"+
                        $"fontcolor=white:x=(w-text_w)/2:y=h*.139-text_h/2:{when}");
                    continue;
                }
                filters.Add($"drawtext=textfile=cue{k}.txt:expansion=none:{captionFont}:fontsize={e.FontSize}:fontcolor=0x{e.Color}:"+
                    $"box=1:boxcolor=black@0.65:boxborderw=6:x=(w-text_w)/2:y=h-text_h-{e.CaptionBottomInset ?? 32}:enable='gte(t,{N(cue.Start)})*lt(t,{N(cue.End)})'");
            }
        }
        if (e.Text != null)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "title.txt"), e.Text, ct);
            var x = e.Position.EndsWith("right", StringComparison.Ordinal) ? "w-text_w-16" : "(w-text_w)/2";
            var y = e.Position.StartsWith("top", StringComparison.Ordinal) ? "16" :
                e.Position.StartsWith("bottom", StringComparison.Ordinal) ? "h-text_h-16" : "(h-text_h)/2";
            var font = $"font={e.Font}";
            if (OperatingSystem.IsWindows())
            {
                var systemFont = e.Font switch { "Serif" => "times.ttf", "Monospace" => "consola.ttf", _ => "arial.ttf" };
                File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), systemFont),
                    Path.Combine(dir, "title.ttf"), true);
                font = "fontfile=title.ttf";
            }
            filters.Add($"drawtext=textfile=title.txt:expansion=none:{font}:fontsize={e.FontSize}:fontcolor=0x{e.Color}:x={x}+{e.OffsetX}:y={y}+{e.OffsetY}" +
                (e.Shadow ? ":shadowx=2:shadowy=2:shadowcolor=black" : ""));
        }
        if (moving)
        {
            if (e.Reverse) filters.Add("reverse");
            filters.Add($"setpts=(PTS-STARTPTS)/{N(e.Speed)}");
            filters.Add(e.Interpolate ? $"minterpolate=fps={fps}" : $"fps={fps}");
            if (e.Fade > 0)
            {
                filters.Add($"fade=t=in:d={N(e.Fade)}");
                filters.Add($"fade=t=out:st={N(Math.Max(0,(e.Seconds ?? src.Seconds / e.Speed)-e.Fade))}:d={N(e.Fade)}");
            }
        }
        var graph = "[0:v]";
        if (plan.Combine == "overlay") graph = "[0:v][1:v]overlay=W-w-16:16,";
        if (plan.Combine is "join" or "crossfade" or "grid")
        {
            var grid = plan.Combine == "grid";
            var size = grid ? "512:512" : $"{e.Width ?? src.Width}:{e.Height ?? src.Height}";
            graph = string.Concat(files.Select((_, i) =>
                $"[{i}:v]" + (plan.Shots!=null ? $"trim=duration={plan.ShotSeconds}," : "") + $"scale={size}:force_original_aspect_ratio=decrease,pad={size}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},settb=AVTB,setpts=PTS-STARTPTS[v{i}];"));
            graph += string.Concat(files.Select((_, i) => $"[v{i}]"));
            graph += plan.Combine switch
            {
                "grid" => $"xstack=inputs={files.Count}:fill=black:layout=" + string.Join("|",files.Select((_,i)=>$"{512*(i%2)}_{512*(i/2)}")) + ",",
                "crossfade" => $"xfade=transition=fade:duration=0.5:offset={N(Math.Max(0,src.Seconds-.5))},",
                _ => $"concat=n={files.Count}:v=1:a=0,"
            };
        }
        graph += string.Join(",",filters) + "[result]";
        if (plan.GenerateAudio)
        {
            foreach (var clip in files)
            {
                if (!clip.Info.Audio) throw Error("A generated clip is missing its requested audio track.");
                // A valid AAC stream can contain nothing but silence. Decode only the retained
                // portion and check for a short stretch of signal above the noise floor.
                var audio=await Run(dir,"ffmpeg",["-nostdin","-v","error","-protocol_whitelist","file",
                    "-f",clip.Demux,"-ss",N(e.Start),"-t",N(plan.Shots!=null ? plan.ShotSeconds : duration*e.Speed),
                    "-i",clip.File,"-map","0:a:0","-af","silenceremove=start_periods=1:start_duration=0.02:start_threshold=-65dB",
                    "-t","0.05","-f","hash","-hash","sha256","-"],ct);
                if (audio.Trim().Equals("SHA256=e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                    StringComparison.OrdinalIgnoreCase))
                    throw Error("A generated clip contains no audible signal.");
            }
        }
        bool combineAudio = moving && format != "gif" && !e.Mute &&
            plan.Combine is "join" or "crossfade" && files.Any(f => f.Info.Audio);
        if (combineAudio)
        {
            for (int i = 0; i < files.Count; i++)
            {
                var clip = files[i].Info;
                graph += clip.Audio ? $";[{i}:a:0]aresample=48000,aformat=channel_layouts=stereo,apad,"
                    : ";anullsrc=r=48000:cl=stereo,";
                graph += $"atrim=duration={N(plan.Shots!=null ? plan.ShotSeconds : clip.Seconds)},asetpts=PTS-STARTPTS[a{i}]";
            }
            graph += ";" + string.Concat(files.Select((_,i) => $"[a{i}]")) +
                (plan.Combine == "crossfade" ? "acrossfade=d=0.5," : $"concat=n={files.Count}:v=0:a=1,") +
                (e.Reverse ? "areverse," : "") + $"atempo={N(e.Speed)}[audio]";
        }
        args.AddRange(["-filter_complex",graph,"-map","[result]"]);
        if (combineAudio) args.AddRange(["-map","[audio]","-c:a",format == "mp4" ? "aac" : "libopus"]);
        else if (moving && format != "gif" && !e.Mute && src.Audio && plan.Combine is "single" or "overlay")
            args.AddRange(["-map","0:a:0","-af",(e.Reverse ? "areverse," : "") + $"atempo={N(e.Speed)}",
                "-c:a",format == "mp4" ? "aac" : "libopus"]);
        else args.Add("-an");
        if (!moving) args.AddRange(["-frames:v","1"]);
        else args.AddRange(["-t",N(duration)]);
        args.AddRange(["-map_metadata","-1","-threads","3","-fs",MaxFile.ToString(CultureInfo.InvariantCulture)]);
        var quality = plan.Quality switch { "draft" => 30, "production" => 17, _ => 22 };
        for (int attempt = 0; ; attempt++)
        {
            string[] codec = format switch
            {
                "mp4" => ["-c:v","libx264","-preset","veryfast","-pix_fmt","yuv420p","-movflags","+faststart","-crf",N(quality+attempt*7)],
                "webm" => ["-c:v","libvpx-vp9","-deadline","realtime","-crf",N(quality+attempt*7),"-b:v","0"],
                "webp" => ["-c:v","libwebp","-quality",N(90-attempt*22)],
                "jpg" => ["-q:v",N(2+attempt*8)],
                _ => []
            };
            await Run(dir, "ffmpeg", [..args,..codec,file], ct);
            var path = Path.Combine(dir, file);
            var length = new FileInfo(path).Length;
            if (length >= MaxFile) throw Error("The export exceeds 128 MiB. Choose a smaller size or shorter clip.");
            if (length > e.MaxBytes)
            {
                if (attempt >= 3 || format is "png" or "gif") throw Error("Could not meet the byte limit. Choose a smaller size or WebP.");
                continue;
            }
            var info = await Inspect(dir, file, demux, ct);
            if (plan.ImageTool == "cutout") await VerifyCutout(dir,file,demux,ct);
            if ((combineAudio || plan.GenerateAudio || moving && !e.Mute && format!="gif" &&
                src.Audio && plan.Combine is "single" or "overlay") && !info.Audio)
                throw Error("The export did not preserve the soundtrack.");
            if (e.Width != null && (info.Width != e.Width || info.Height != e.Height) ||
                moving && (info.Seconds <= 0 || e.Seconds.HasValue && Math.Abs(info.Seconds-e.Seconds.Value) > 1d/fps+.002))
                throw Error("The export missed the requested dimensions or duration. Check the source length or enable looping.");
            return new(file,type,new MemoryStream(await File.ReadAllBytesAsync(path, ct), false))
                { Width = info.Width, Height = info.Height, DurationSeconds = moving ? info.Seconds : null };
        }
    }
}
