using System.Diagnostics;
using System.Security.Cryptography;
using CSweet.Application.GenAi;
using CSweet.Infrastructure.GenAi;
using CSweet.WorkManagement.Contracts;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    private sealed class VideoFactAttribute : FactAttribute
    {
        public VideoFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_CREATOR_EXPORTS") is not { Length: >0 })
                Skip = "Set CSWEET_CREATOR_EXPORTS to run the FFmpeg integration and retain the two MP4s.";
        }
    }

    // Use fixture shots, scripted judgments and the exact production plans through the real media processor.
    [VideoFact]
    public async Task Produced_recipes_export_two_distinct_vertical_cuts_with_real_ffmpeg()
    {
        var folder = Directory.CreateDirectory(Environment.GetEnvironmentVariable("CSWEET_CREATOR_EXPORTS")!);
        await StartEpisode();
        await Chat($"Render {Code} | educator checked");
        var masterKey = Assert.Single(jobs.Keys);
        var (asset, master) = await RenderMaster(jobs[masterKey].Request);
        await Wake(Complete(masterKey, asset).Id);
        await Chat($"Finish {Code} | rotation and proof checked");
        await ExportCuts(folder, master, asset.Id);
    }

    private static async Task<(MediaJobAsset,byte[])> RenderMaster(RequestMediaJobRequest request)
    {
        var clips = new List<GenAiAdapterOutput>();
        try
        {
            var plan=Recipe(request);
            Assert.Equal(6,plan.ShotSeconds);
            Assert.Equal(4,plan.Shots!.Count);
            foreach (var instruction in plan.Shots)
                clips.Add(await SquareClip(instruction));
            var film = Assert.Single(await MediaFinisher.ProcessAsync(Recipe(request), clips, default));
            var master = await Read(film);
            return (Asset("master.mp4", film, master), master);
        }
        finally
        {
            foreach (var clip in clips) await clip.Content.DisposeAsync();
        }
    }

    private async Task ExportCuts(DirectoryInfo folder, byte[] master, Guid sourceId)
    {
        var hashes = new HashSet<string>();
        var renderedCaptions = new List<byte[][]>();
        foreach (var key in jobs.Where(pair => Recipe(pair.Value.Request).Local).Select(pair => pair.Key).ToArray())
        {
            Assert.Equal(sourceId, jobs[key].Request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            var channel = key.Split(':')[^1];
            var name = channel + ".mp4";
            await using var source = new MemoryStream(master, false);
            var output = Assert.Single(await MediaFinisher.ProcessAsync(Recipe(jobs[key].Request),
                [new("master.mp4", "video/mp4", source)], default));
            Assert.Equal(1080,output.Width);
            Assert.Equal(1920,output.Height);
            Assert.InRange(output.DurationSeconds!.Value,23.95,24.05);
            var bytes = await Read(output);
            var asset = Asset(name,output,bytes);
            Assert.True(hashes.Add(asset.Sha256));
            await Wake(Complete(key,asset).Id);
            Assert.Contains("Nothing posted",await Chat($"Approve {Code} {channel} | @Lab | Test export reviewed"));
            var checklist = Assert.Single(documents.Values, d=>d.Request.Content.Contains(asset.Sha256));
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName,name),bytes);
            renderedCaptions.Add(await InspectFrames(Path.Combine(folder.FullName,name)));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName,channel + ".md"),
                "> Test fixture only. No real approval, account or publication.\n\n" + checklist.Request.Content);
        }
        Assert.Equal(2,hashes.Count);
        for (var i=0;i<4;i++)
            Assert.False(renderedCaptions[0][i].SequenceEqual(renderedCaptions[1][i]));
    }

    // Decode one frame per shot. Check that the diagram moves, the angle marks appear
    // at the explanation and each caption is visible above the bottom overlay area.
    private static async Task<byte[][]> InspectFrames(string file)
    {
        var info=new ProcessStartInfo("ffmpeg") { UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true };
        foreach (var arg in new[]{"-nostdin","-v","error","-i",file,"-vf",
            "select='eq(n,90)+eq(n,330)+eq(n,450)+eq(n,690)',scale=270:480","-fps_mode","passthrough",
            "-pix_fmt","rgb24","-f","rawvideo","pipe:1"}) info.ArgumentList.Add(arg);
        using var process=Process.Start(info)!;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        const int row=270*3;
        var captions=new byte[4][];
        var frame=new byte[row*480];
        for (var i=0;i<4;i++)
        {
            await process.StandardOutput.BaseStream.ReadExactlyAsync(frame,timeout.Token);
            int white=0,gold=0;
            for (var offset=100*row;offset<400*row;offset+=3)
            {
                if (offset>=338*row && frame[offset]>155 && frame[offset+1]>155 && frame[offset+2]>155) white++;
                if (offset<335*row && frame[offset]>170 && frame[offset+1]>130 && frame[offset+2]<158) gold++;
            }
            Assert.True(white>55,$"No readable caption pixels in shot {i+1}.");
            Assert.Equal(i>=2,gold>35);
            // The diamond reaches a point above the original square's top edge.
            Assert.Equal(i is 1 or 2,frame[167*row+135*3+1]>65);
            captions[i]=frame[(338*row)..(400*row)];
        }
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(0,process.ExitCode);
        return captions;
    }

    private static MediaJobAsset Asset(string name, GenAiAdapterOutput output, byte[] bytes) =>
        new(Guid.NewGuid(),name,output.ContentType,bytes.Length,Convert.ToHexStringLower(SHA256.HashData(bytes)),
            output.Width,output.Height,output.DurationSeconds);

    private static async Task<byte[]> Read(GenAiAdapterOutput output)
    {
        await using var stream = output.Content;
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    private static async Task<GenAiAdapterOutput> SquareClip(string instruction)
    {
        // This fixture is a catalogue of known animation directions, never a default
        // video for any prompt. Unknown shots must fail the test.
        const string style="Original vertical illustration, no lettering. ";
        var direction=instruction.StartsWith(style,StringComparison.Ordinal) ? instruction[style.Length..] : instruction;
        var i=direction switch
        {
            "Outline a square." => 0,
            "Turn it 45 degrees." => 1,
            "Mark all four sides and corners." => 2,
            "Return to the start." => 3,
            _ => throw new InvalidOperationException("No fixture clip for this storyboard shot: "+direction)
        };
        const string ease = "(1-cos(PI*clip((t-1)/4,0,1)))/2";
        var angle = i switch { 0=>"0",1=>$"PI/4*{ease}",2=>"PI/4",_=>$"PI/4*(1-{ease})" };
        var markers = i < 2 ? "" :
            ",drawbox=x=150:y=360:w=30:h=30:c=0xffd568:t=3,drawbox=x=360:y=360:w=30:h=30:c=0xffd568:t=3" +
            ",drawbox=x=150:y=570:w=30:h=30:c=0xffd568:t=3,drawbox=x=360:y=570:w=30:h=30:c=0xffd568:t=3" +
            ",drawbox=x=268:y=346:w=4:h=28:c=0xffd568:t=fill,drawbox=x=268:y=586:w=4:h=28:c=0xffd568:t=fill" +
            ",drawbox=x=136:y=478:w=28:h=4:c=0xffd568:t=fill,drawbox=x=376:y=478:w=28:h=4:c=0xffd568:t=fill";
        var filter = "color=c=0x101d35:s=540x960:r=30:d=6,drawbox=x=150:y=360:w=240:h=240:c=0x176c88:t=fill" +
            ",drawbox=x=150:y=360:w=240:h=240:c=0x62eee0:t=6" + markers + $",rotate='{angle}':c=0x101d35" +
            ",drawgrid=width=45:height=45:thickness=1:color=white@0.04" +
            $",drawbox=x=54:y=90:w={108*(i+1)}:h=4:c=0xffd568:t=fill";
        var info = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute=false, RedirectStandardOutput=true, CreateNoWindow=true
        };
        foreach (var arg in new[] { "-v","error","-nostdin","-f","lavfi","-i",filter,"-c:v","libx264","-preset","fast",
            "-movflags","frag_keyframe+empty_moov","-f","mp4","pipe:1" }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var buffer = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await process.StandardOutput.BaseStream.CopyToAsync(buffer,timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(0,process.ExitCode);
        buffer.Position = 0;
        return new("source.mp4","video/mp4",buffer);
    }
}
