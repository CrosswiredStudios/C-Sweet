using System.Diagnostics;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.GenAi;
using System.Globalization;

namespace CSweet.CreatorWorkflow.Tests;

public sealed partial class EpisodeJourney
{
    [Fact]
    public async Task Audio_callouts_and_local_captions_preserve_signal_and_reject_silent_shots()
    {
        var dir=Directory.CreateTempSubdirectory("csweet-signal-");
        try
        {
            async Task<string> Run(params string[] args)
            {
                var start=new ProcessStartInfo("ffmpeg"){WorkingDirectory=dir.FullName,UseShellExecute=false,
                    CreateNoWindow=true,RedirectStandardError=true};
                foreach(var arg in args) start.ArgumentList.Add(arg);
                using var p=Process.Start(start)!;
                var log=await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                Assert.True(p.ExitCode==0,log);
                return log;
            }
            foreach(var variant in new[]{"sound","silence"})
                await Run("-nostdin","-loglevel","error","-f","lavfi","-i","color=c=blue:s=180x320:r=24:d=2","-f","lavfi","-i",
                    variant=="sound" ? "sine=frequency=650:duration=2" : "anullsrc=d=2","-c:v","libx264","-c:a","aac",variant+".mp4");
            GenAiAdapterOutput Input(string name)=>new(name+".mp4","video/mp4",File.OpenRead(Path.Combine(dir.FullName,name+".mp4")));
            var sound=Input("sound");
            var silence=Input("silence");
            await using var soundStream=sound.Content;
            await using var silentStream=silence.Content;
            MediaExport export=new(360,640,Format:"mp4",Seconds:4,Fps:30,FontSize:18);
            MediaProduction plan=new([export],LocalOnly:true,GenerateAudio:true,Shots:["First","Second"],ShotSeconds:2,
                Captions:[new(0,2,"Phase 1"){Callout=true},new(2,4,"Phase 2"){Callout=true}]);
            var failure=await Assert.ThrowsAsync<GenAiProviderException>(()=>
                MediaFinisher.ProcessAsync(plan,[sound,silence],default));
            Assert.Contains("no audible signal",failure.Message);
            var master=Assert.Single(await MediaFinisher.ProcessAsync(plan,[sound,sound],default));
            await using var masterStream=master.Content;
            var cut=Assert.Single(await MediaFinisher.ProcessAsync(new([export with {CaptionBottomInset=90}],
                Local:true,LocalOnly:true,Captions:[new(0,4,"Lower caption")]),[master],default));
            await using var cutStream=cut.Content;
            await using(var file=File.Create(Path.Combine(dir.FullName,"cut.mp4"))) await cutStream.CopyToAsync(file);
            var stats=await Run("-nostdin","-i","cut.mp4","-vn","-af","volumedetect","-f","null","-");
            var volume=stats.Split("max_volume: ").Last().Split(' ')[0];
            Assert.InRange(double.Parse(volume,CultureInfo.InvariantCulture),-30,0);
        }
        finally { dir.Delete(true); }
    }
}
