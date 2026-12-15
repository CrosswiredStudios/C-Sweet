using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CSweet.IntegrationTests;

public sealed partial class GenAiTestRunEndpointTests
{
    private sealed class LocalH3FactAttribute : FactAttribute
    {
        public LocalH3FactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")))
                Skip = "Requires the local MiniMax H3 workflows and CSWEET_H3_TEST_ROOT.";
        }
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public async Task H3_operator_extend_clip_from_last_frame()
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var folder = Path.Combine(root,"artifacts","h3");
        var output = Directory.CreateDirectory(Path.Combine(folder,"extensions",Guid.NewGuid().ToString("N")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory,true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var adapter = new ComfyUiLocalGenAiProviderAdapter(scope.ServiceProvider.GetRequiredService<IHttpClientFactory>());
        var profile = await db.GenAiProviderProfiles.SingleAsync(ct);
        Assert.Equal("http://127.0.0.1:8188", profile.BaseUrl);
        var op = Operation(Guid.NewGuid(), "test extension", true, DateTimeOffset.UtcNow);
        op.OperationType = GenAiOperationType.VideoEditing;
        op.OutputSelector = "9";
        op.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root,"samples","comfyui","minimax-h3","image-to-video.json"),ct);
        var source = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
            FileName = "image-to-video.mp4", ContentType = "video/mp4" };
        await using var clip = File.OpenRead(Path.Combine(folder,source.FileName));
        source.SizeBytes = clip.Length;
        db.Add(source);
        db.Add(op);
        await db.SaveChangesAsync(ct);
        var request = new GenAiMediaRequest("Continue the slow cinematic push toward the lighthouse with gentle waves. Maintain the lighting.",
            Seed:818,Width:1024,Height:576,DurationSeconds:5,SourceAssetIds:[source.Id],
            Production:new([new(1024,576,Seconds:5)],Combine:"extend"));
        using var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId,op.Id,request),ct);
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync(ct));
        var accepted = await response.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
        var job=await db.GenAiJobs.SingleAsync(x=>x.Id==accepted!.Id,ct);
        var stored=JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson,JsonSerializerOptions.Web)!;
        var original = new GenAiAdapterOutput(source.FileName,source.ContentType,clip);
        var frame=Assert.Single(await MediaFinisher.ProcessAsync(new([new(Frame:"last")],Local:true),[original],ct));
        await using var image = frame.Content;
        var inputs = new Dictionary<Guid,GenAiAdapterInput> { [source.Id]=new(source.Id,frame.FileName,frame.ContentType,image) };
        var receipt=await adapter.SubmitAsync(profile,op,stored,inputs,null,ct);
        await File.WriteAllTextAsync(Path.Combine(output.FullName,"receipt.txt"),receipt.ProviderJobId,ct);
        GenAiAdapterPollResult poll;
        do
        {
            await Task.Delay(TimeSpan.FromSeconds(5),ct);
            poll=await adapter.PollAsync(profile,op,receipt.ProviderJobId,null,ct);
            Assert.False(poll.Failed,poll.ErrorMessage);
        } while(!poll.IsComplete);
        try
        {
            var file=Assert.Single(await MediaFinisher.AppendAsync(stored.Production!,original,Assert.Single(poll.Outputs),ct));
            await using var content=file.Content;
            Assert.Equal(1024,file.Width);
            Assert.Equal(576,file.Height);
            Assert.Equal("video/mp4",file.ContentType);
            Assert.InRange(file.DurationSeconds!.Value,10.1,10.25);
            await using var dest=File.Create(Path.Combine(output.FullName,file.FileName));
            await content.CopyToAsync(dest,ct);
        }
        finally { foreach (var file in poll.Outputs) await file.Content.DisposeAsync(); }
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_video_sequence() => SequenceAsync(false);

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public Task H3_operator_endpoint_audio() => SequenceAsync(true);

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public Task H3_operator_continuous_video_sequence() => SequenceAsync(false, true);

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public Task H3_operator_music() => SequenceAsync(false, audio:"music");

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public Task H3_operator_sfx() => SequenceAsync(false, audio:"sfx");

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public Task H3_operator_voiceover() => SequenceAsync(false, audio:"voiceover");

    private static async Task SequenceAsync(bool endpoints, bool continuous = false, string? audio = null)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var output = Directory.CreateDirectory(Path.Combine(root,"artifacts","h3","sequences",Guid.NewGuid().ToString("N")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory,true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var adapter = new ComfyUiLocalGenAiProviderAdapter(scope.ServiceProvider.GetRequiredService<IHttpClientFactory>());
        var profile = await db.GenAiProviderProfiles.SingleAsync(ct);
        Assert.Equal("http://127.0.0.1:8188", profile.BaseUrl);
        var op = Operation(Guid.NewGuid(), audio == null ? "two approved shots" : $"Studio [{audio}]", true, DateTimeOffset.UtcNow);
        op.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root,"samples","comfyui","minimax-h3","text-to-video.json"),ct);
        op.OperationType=endpoints?GenAiOperationType.VideoEditing:GenAiOperationType.VideoGeneration;
        op.OperationTypeKey=endpoints?"media.video.edit.v1":"media.video.generate.v1";
        var media=new Dictionary<Guid,GenAiAdapterInput>();
        if (endpoints)
        {
            op.TemplateJson=await File.ReadAllTextAsync(Path.Combine(root,"samples","comfyui","minimax-h3","image-to-video.json"),ct);
            foreach (var name in new[]{"text-to-image.png","image-to-image.png"})
            {
                var file=File.OpenRead(Path.Combine(root,"artifacts","h3",name));
                var id=Guid.NewGuid();
                db.Add(new MediaAsset{Id=id,OrganizationId=OrganizationId,FileName=name,ContentType="image/png",SizeBytes=file.Length});
                media.Add(id,new(id,name,"image/png",file));
            }
        }
        db.Add(op);
        await db.SaveChangesAsync(ct);
        string[] shots=["Wide view of a sunny library. A folded yellow paper plane glides past tall windows.",
            "Close tracking shot of a folded yellow paper plane floating gently down onto an oak library table in sunlight."];
        var sound = audio switch
        {
            "music" => "A sunlit library, slow push in. Gentle solo piano music plays, no other sounds.",
            "sfx" => "Close-up of a small brass desk bell being tapped. Two crisp bell sounds, no music or speech.",
            "voiceover" => "Morning at a quiet lighthouse. A clear adult narrator says in English, \"Welcome to the harbor.\" No music.",
            _ => null
        };
        var request = sound != null ? new GenAiMediaRequest(sound,
            Seed:721,Width:768,Height:432,DurationSeconds:4,
            Production:new([new(768,432,Seconds:4)],LocalOnly:true,GenerateAudio:true)) :
            endpoints ? new GenAiMediaRequest("Gentle waves moving as sunrise brightens the lighthouse. Sound of the sea and distant gulls.",
            Seed:717,Width:768,Height:432,DurationSeconds:5,SourceAssetIds:media.Keys.ToArray(),
            Production:new([new(768,432,Seconds:5)],LocalOnly:true,FirstLast:true,GenerateAudio:true)) :
            new GenAiMediaRequest(shots[0],Seed:818,Width:768,Height:432,DurationSeconds:3,
            Production:new([new(768,432,Seconds:6,Format:"mp4",FontSize:26)],LocalOnly:true,Shots:shots,ShotSeconds:3,
                Captions:[new(0,2,"A quiet morning"),new(3,5,"A soft landing")]) { ContinuousShots = continuous });
        using var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId,op.Id,request),ct);
        response.EnsureSuccessStatusCode();
        var accepted = await response.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
        var job=await db.GenAiJobs.SingleAsync(x=>x.Id==accepted!.Id,ct);
        var stored=JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        GenAiAdapterSubmission receipt;
        try { receipt=await adapter.SubmitAsync(profile,op,stored,media,null,ct); }
        finally { foreach(var input in media.Values) await input.Content.DisposeAsync(); }
        await File.WriteAllTextAsync(Path.Combine(output.FullName,"receipt.txt"),receipt.ProviderJobId,ct);
        GenAiAdapterPollResult poll;
        do
        {
            await Task.Delay(TimeSpan.FromSeconds(4),ct);
            poll=await adapter.PollAsync(profile,op,receipt.ProviderJobId,null,ct);
            Assert.False(poll.Failed,poll.ErrorMessage);
        } while(!poll.IsComplete);
        try
        {
            var files=await MediaFinisher.ProcessAsync(stored.Production!,poll.Outputs,ct);
            var file=Assert.Single(files);
            await using var content=file.Content;
            Assert.Equal(audio!=null?4:endpoints?5:6,file.DurationSeconds!.Value,1);
            Assert.Equal("video/mp4",file.ContentType);
            await using var dest=File.Create(Path.Combine(output.FullName,audio!=null?$"{audio}.mp4":endpoints?"sea.mp4":"library.mp4"));
            await content.CopyToAsync(dest,ct);
        }
        finally { foreach (var file in poll.Outputs) await file.Content.DisposeAsync(); }
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public async Task H3_operator_batch_exports_distinct_seeded_variations()
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var output = Directory.CreateDirectory(Path.Combine(root,"artifacts","h3","variants",Guid.NewGuid().ToString("N")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory,true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var adapter = new ComfyUiLocalGenAiProviderAdapter(scope.ServiceProvider.GetRequiredService<IHttpClientFactory>());
        var profile = await db.GenAiProviderProfiles.SingleAsync(ct);
        Assert.Equal("http://127.0.0.1:8188", profile.BaseUrl);
        var op = Operation(Guid.NewGuid(), "test variations", true, DateTimeOffset.UtcNow);
        op.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root,"samples","comfyui","minimax-h3","text-to-image.json"),ct);
        db.Add(op);
        await db.SaveChangesAsync(ct);
        var request = new GenAiMediaRequest("Lighthouse at dawn, sparkling sea, soft pastel watercolor illustration, warm peach sky",
            Seed:817,Width:1024,Height:576,Production:new([new(1280,720,Format:"webp")],Variants:2));
        using var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId,op.Id,request),ct);
        response.EnsureSuccessStatusCode();
        var accepted = await response.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
        var job=await db.GenAiJobs.SingleAsync(x=>x.Id==accepted!.Id,ct);
        var stored=JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var receipt=await adapter.SubmitAsync(profile,op,stored,new Dictionary<Guid,GenAiAdapterInput>(),null,ct);
        await File.WriteAllTextAsync(Path.Combine(output.FullName,"receipt.txt"),receipt.ProviderJobId,ct);
        GenAiAdapterPollResult poll;
        do
        {
            await Task.Delay(TimeSpan.FromSeconds(4),ct);
            poll=await adapter.PollAsync(profile,op,receipt.ProviderJobId,null,ct);
            Assert.False(poll.Failed,poll.ErrorMessage);
        } while(!poll.IsComplete);
        try
        {
            var files=await MediaFinisher.ProcessAsync(stored.Production!,poll.Outputs,ct);
            Assert.Equal(2,files.Count);
            var hashes=new HashSet<string>();
            foreach(var file in files)
            {
                await using var content=file.Content;
                Assert.Equal(1280,file.Width);
                Assert.Equal(720,file.Height);
                Assert.Equal("image/webp",file.ContentType);
                hashes.Add(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(content,ct)));
                content.Position=0;
                await using var dest=File.Create(Path.Combine(output.FullName,file.FileName));
                await content.CopyToAsync(dest,ct);
            }
            Assert.Equal(2,hashes.Count);
        }
        finally { foreach (var file in poll.Outputs) await file.Content.DisposeAsync(); }
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_bench_runs_serially() => BenchAsync(false);

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_image_tools_preserve_alpha_and_dimensions() => BenchAsync(true);

    [LocalH3Fact]
    [Trait("Category","LocalComfy")]
    public async Task H3_operator_art_direction()
    {
        var root=Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var folder=Directory.CreateDirectory(Path.Combine(root,"artifacts","h3","directed",Guid.NewGuid().ToString("N"))).FullName;
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(25));
        var ct=timeout.Token;
        await using var factory=await CreateFactoryAsync();
        using var client=Client(factory,true);
        using var scope=factory.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var adapter=new ComfyUiLocalGenAiProviderAdapter(scope.ServiceProvider.GetRequiredService<IHttpClientFactory>());
        var profile=await db.GenAiProviderProfiles.SingleAsync(ct);
        Assert.Equal("http://127.0.0.1:8188",profile.BaseUrl);
        var op=Operation(Guid.NewGuid(),"Art direction",true,DateTimeOffset.UtcNow);
        op.OperationType=GenAiOperationType.ImageEditing;
        op.OperationTypeKey="media.image.edit.v1";
        op.TemplateJson=await File.ReadAllTextAsync(Path.Combine(root,"samples","comfyui","minimax-h3","image-to-image.json"),ct);
        db.Add(op);
        var teapot=Path.Combine(root,"artifacts","h3","image-tools","transparent.png");
        var coast=Path.Combine(root,"artifacts","h3","text-to-image.png");
        var mask=Path.Combine(folder,"mask.png");
        var start=new System.Diagnostics.ProcessStartInfo("ffmpeg"){UseShellExecute=false,CreateNoWindow=true};
        foreach (var arg in new[]{"-nostdin","-v","error","-f","lavfi","-i","color=black:s=1024x576,drawbox=x=350:y=280:w=310:h=220:c=white:t=fill","-frames:v","1",mask})
            start.ArgumentList.Add(arg);
        using var ff=System.Diagnostics.Process.Start(start)!;
        await ff.WaitForExitAsync(ct);
        Assert.Equal(0,ff.ExitCode);
        var assets=new[]{teapot,coast,mask}.ToDictionary(path=>path,path=>new MediaAsset{Id=Guid.NewGuid(),
            OrganizationId=OrganizationId,FileName=Path.GetFileName(path),ContentType="image/png",SizeBytes=new FileInfo(path).Length});
        db.AddRange(assets.Values);
        await db.SaveChangesAsync(ct);
        foreach (var (tool,prompt) in new[]{
            ("inpaint","Decorate the body of the teapot with painted gold stars. Preserve its shape."),
            ("outpaint","Continue the plain white studio setting on both sides, retaining the central subject."),
            ("replace-background","Place this teapot on a wooden table in a garden of blue flowers."),
            ("reference","The red teapot from the first image sits on a stone ledge with the second image as the coastal backdrop.")})
        {
            string[] paths=tool=="inpaint"?[teapot,mask]:tool=="reference"?[teapot,coast]:[teapot];
            var request=new GenAiMediaRequest(prompt,Seed:600,Width:1024,Height:576,
                SourceAssetIds:tool=="reference"?[assets[teapot].Id,assets[coast].Id]:[assets[teapot].Id],
                MaskAssetId:tool=="inpaint"?assets[mask].Id:null,Production:new([new()],LocalOnly:true,ImageTool:tool));
            using var response=await client.PostAsJsonAsync("/api/genai-test-runs",new StartGenAiTestRunRequest(OrganizationId,op.Id,request),ct);
            Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync(ct));
            var accepted=await response.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
            var job=await db.GenAiJobs.AsNoTracking().SingleAsync(j=>j.Id==accepted!.Id,ct);
            var stored=JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson,JsonSerializerOptions.Web)!;
            var inputs=paths.ToDictionary(path=>assets[path].Id,path=>new GenAiAdapterInput(assets[path].Id,
                assets[path].FileName,"image/png",File.OpenRead(path)));
            GenAiAdapterSubmission receipt;
            try { receipt=await adapter.SubmitAsync(profile,op,stored,inputs,null,ct); }
            finally { foreach(var input in inputs.Values) await input.Content.DisposeAsync(); }
            await File.AppendAllTextAsync(Path.Combine(folder,"receipts.txt"),$"{tool} {job.Id} {receipt.ProviderJobId}\n",ct);
            GenAiAdapterPollResult poll;
            do
            {
                await Task.Delay(3000,ct);
                poll=await adapter.PollAsync(profile,op,receipt.ProviderJobId,null,ct);
                Assert.False(poll.Failed,poll.ErrorMessage);
            } while(!poll.IsComplete);
            var raw=Assert.Single(await GenAiJobWorker.ValidateOutputsAsync(poll.Outputs,ct));
            await using var data=raw.Output.Content;
            var file=Assert.Single(await MediaFinisher.ProcessAsync(stored.Production!,poll.Outputs,ct));
            await using var content=file.Content;
            Assert.Equal(tool=="outpaint"?1280:1024,file.Width);
            Assert.Equal(576,file.Height);
            await using var dest=File.Create(Path.Combine(folder,tool+".png"));
            await content.CopyToAsync(dest,ct);
        }
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public async Task H3_operator_visual_profile_uses_ordered_product_and_environment()
    {
        var path = Environment.GetEnvironmentVariable("KAI_PROFILE_PROOF");
        var profile = path == null
            ? new GenAiMediaRequest("A red teapot on the stone ledge. Picture 1 supplies product. Picture 2 supplies environment.",
                Production:new([new(1024,576)], LocalOnly:true, ImageTool:"reference"))
            : JsonSerializer.Deserialize<GenAiMediaRequest>(await File.ReadAllTextAsync(path), JsonSerializerOptions.Web)!;
        Assert.Equal("reference",profile.Production!.ImageTool);
        Assert.True(profile.Production.LocalOnly);
        Assert.Contains("Picture 1 supplies product. Picture 2 supplies environment.",profile.Prompt);
        await BenchAsync(false,profile);
    }

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_swaps_character_then_renders_reference_video() => BenchAsync(false, characters:true);

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_spatial_controls() => BenchAsync(false, controls:true);

    [LocalH3Fact]
    [Trait("Category", "LocalComfy")]
    public Task H3_operator_pose_contact_and_dynamic_motion() => BenchAsync(false, controls:true, motion:true);

    private static async Task BenchAsync(bool imageTools, GenAiMediaRequest? visual = null, bool characters = false,
        bool controls = false, bool motion = false)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var output = Directory.CreateDirectory(Path.Combine(root, "artifacts", "h3", controls ? "controls" : characters ? "characters" : imageTools ? "image-tools" : "")).FullName;
        if (Directory.EnumerateFileSystemEntries(output).Any())
            output = Directory.CreateDirectory(Path.Combine(output, Guid.NewGuid().ToString("N"))).FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(45));
        var ct = timeout.Token;
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory, true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var adapter = new ComfyUiLocalGenAiProviderAdapter(scope.ServiceProvider.GetRequiredService<IHttpClientFactory>());
        var profile = await db.GenAiProviderProfiles.SingleAsync(ct);
        Assert.Equal("http://127.0.0.1:8188",profile.BaseUrl);
        const string portrait = "An adult cyclist in a red coat with a silver bicycle at a snowy winter market, cinematic lighting.";
        var cases = motion ? new[]
        {
            ("pose-contact", GenAiOperationType.ImageEditing, portrait),
            ("pose-contact-video", GenAiOperationType.VideoEditing, portrait + " Keep hand contact as snow falls."),
            ("composition-dynamic-video", GenAiOperationType.VideoEditing, portrait + " Snow blows across the scene.")
        } : controls ? new[]
        {
            ("pose", GenAiOperationType.ImageEditing, portrait),
            ("depth", GenAiOperationType.ImageEditing, portrait),
            ("composition", GenAiOperationType.ImageEditing, portrait),
            ("composition-video", GenAiOperationType.VideoEditing, portrait + " Snow falls gently.")
        } : characters ? new[]
        {
            ("scene",GenAiOperationType.ImageGeneration,"A single adult woman with short black hair in a red coat standing beside a teal bicycle in a sunlit flower market. Medium shot, whimsical clay stop motion film, wide composition."),
            ("identity",GenAiOperationType.ImageGeneration,"A single original clay animation character, adult man with curly ginger hair, round blue glasses, ginger beard and a bright yellow raincoat. Front view, waist up, plain gray backdrop."),
            ("character-swap",GenAiOperationType.ImageEditing,"Replace only the character, keeping the pose, teal bicycle, sunlit flower market, lighting and composition. Keep the new character's ginger beard, blue glasses and yellow coat."),
            ("reference-to-video",GenAiOperationType.VideoEditing,"The ginger bearded man in round blue glasses and a bright yellow coat from <Picture 2> walks slowly beside his teal bicycle in the flower market of <Picture 1>. Gentle camera pan. Clay stop motion.")
        } : visual != null ? new[]
        {
            ("product", GenAiOperationType.ImageGeneration, "A single glossy red ceramic teapot, round body, white polka dots and gold handle. Studio photograph, white background."),
            ("environment", GenAiOperationType.ImageGeneration, "A white lighthouse with a blue roof on the rocky coast behind a weathered stone ledge, warm sunrise, photographic."),
            ("reference", GenAiOperationType.ImageEditing, visual.Prompt)
        } : imageTools ? new[]
        {
            ("transparent", GenAiOperationType.ImageGeneration, "Studio product photo of a single bright red ceramic teapot, handle and spout visible, isolated on plain white, no shadows, centered with ample margins."),
            ("background-removed", GenAiOperationType.ImageEditing, "Remove the background."),
            ("upscale2x", GenAiOperationType.ImageEditing, "AI upscale 2x."),
            ("upscale4x", GenAiOperationType.ImageEditing, "AI upscale 4x.")
        } : new[]
        {
            ("text-to-image", GenAiOperationType.ImageGeneration, "A cinematic white lighthouse on a rocky coast overlooking a stormy ocean at sunset, golden light breaking through clouds."),
            ("image-to-image", GenAiOperationType.ImageEditing, "Keep the lighthouse and rocky coast, change the storm to a calm morning with warm sunlight, clear sky, gentle waves."),
            ("image-to-video", GenAiOperationType.VideoEditing, "Waves move around the rocks below the lighthouse, slow cinematic camera push forward."),
            ("text-to-video", GenAiOperationType.VideoGeneration, "A paper airplane gracefully flies through a sunlit library, tracking shot, warm light through tall windows.")
        };
        MediaAsset? product = null, previous = null, identity = null;
        if (controls)
        {
            var guide = Environment.GetEnvironmentVariable("KAI_CONTROL_SOURCE");
            Assert.True(File.Exists(guide), "Set KAI_CONTROL_SOURCE to a PNG still of a clearly visible person.");
            File.Copy(guide!, Path.Combine(output, "guide.png"));
            product = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId, FileName = "guide.png",
                ContentType = "image/png", SizeBytes = new FileInfo(guide!).Length };
            db.MediaAssets.Add(product);
        }
        foreach (var (name, type, prompt) in cases)
        {
            var video = name.EndsWith("video");
            var path = Path.Combine(output, name + (video ? ".mp4" : ".png"));
            var operation = Operation(Guid.NewGuid(), name, true, DateTimeOffset.UtcNow);
            var workflow = controls ? (video ? "control-to-video" : "control-to-image") : characters && type==GenAiOperationType.ImageGeneration ? "text-to-image" :
                visual != null ? (name=="reference" ? "image-to-image" : "text-to-image") :
                !imageTools ? name : previous == null ? "text-to-image" : "image-to-image";
            var tool = name.StartsWith("upscale") ? name : "cutout";
            operation.OperationType = type;
            operation.OperationTypeKey = type switch
            {
                GenAiOperationType.ImageEditing => "media.image.edit.v1",
                GenAiOperationType.VideoEditing => "media.video.edit.v1",
                GenAiOperationType.VideoGeneration => "media.video.generate.v1",
                _ => "media.image.generate.v1"
            };
            operation.OutputSelector = "9";
            operation.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root, "samples", "comfyui", "minimax-h3", workflow + ".json"), ct);
            db.GenAiOperationConfigurations.Add(operation);
            await db.SaveChangesAsync(ct);
            var source = controls ? product : (workflow.StartsWith("image-") || name=="character-swap") ? previous :
                name=="reference-to-video" ? identity : null;
            if (name=="reference-to-video")
            {
                product=previous;
                // The live bench uses a dedicated local server. Never evict a running or queued job.
                using var backend=new HttpClient { BaseAddress=new Uri(profile.BaseUrl!) };
                var queue=await backend.GetFromJsonAsync<JsonElement>("/queue",ct);
                Assert.Equal(0,queue.GetProperty("queue_running").GetArrayLength());
                Assert.Equal(0,queue.GetProperty("queue_pending").GetArrayLength());
                using var freed=await backend.PostAsJsonAsync("/free",new { unload_models=true,free_memory=true },ct);
                freed.EnsureSuccessStatusCode();
            }
            // Bind the two newly generated files in the test organization, never use external IDs.
            var request = name=="character-swap" ? new GenAiMediaRequest(prompt, Seed:5128, Width:1024, Height:576,
                Production:new([new(1024,576)], LocalOnly:true, ImageTool:"character-swap"), SourceAssetIds:[product!.Id,source!.Id]) :
                name=="reference-to-video" ? new GenAiMediaRequest(prompt, Seed:5128, Width:1024, Height:576, DurationSeconds:5,
                Production:new MediaProduction([new(1024,576,Seconds:5)], LocalOnly:true) { ReferenceVideo=true },
                SourceAssetIds:[product!.Id,source!.Id]) :
                name=="reference" ? new GenAiMediaRequest(prompt, Seed:5128, Width:visual!.Width, Height:visual.Height,
                NegativePrompt:visual.NegativePrompt, Production:visual.Production, SourceAssetIds:[product!.Id,source!.Id]) :
                new GenAiMediaRequest(prompt, Seed: 5128, Width: 1024, Height: 576,
                Production: imageTools ? new([new()],LocalOnly:true,ImageTool:tool) : null,
                DurationSeconds: video ? 5 : null, SourceAssetIds: source is null ? null : [source.Id]);
            if (controls)
            {
                var kind = name.Split('-')[0];
                request = request with { Production = new MediaProduction([new(1024,576,Seconds:video ? 5 : null)], LocalOnly:true)
                    { Control = new(kind, Strength: motion && video ? .6 : 1) { PreserveEdges = motion && kind == "pose" } } };
                if (Environment.GetEnvironmentVariable("KAI_CONTROL_PROOF") is { Length: > 0 } proofDir)
                {
                    var json = await File.ReadAllTextAsync(Path.Combine(proofDir, name + ".json"), ct);
                    var agent = JsonSerializer.Deserialize<GenAiMediaRequest>(json, JsonSerializerOptions.Web)!;
                    Assert.Single(agent.SourceAssetIds!);
                    Assert.Equal(kind, agent.Production!.Control!.Kind);
                    Assert.Equal(motion && kind == "pose",agent.Production.Control.PreserveEdges);
                    request = agent with { Seed = agent.Seed ?? request.Seed, SourceAssetIds = [product!.Id] };
                }
            }
            if (characters && source!=null && Environment.GetEnvironmentVariable("KAI_REFERENCE_PROOF") is {Length:>0} dir)
            {
                var proof=await File.ReadAllTextAsync(Path.Combine(dir,video ? "reference-video.json" : "character-swap.json"),ct);
                var agent=JsonSerializer.Deserialize<GenAiMediaRequest>(proof,JsonSerializerOptions.Web)!;
                Assert.Equal(2,agent.SourceAssetIds!.Count);
                Assert.Equal(video,agent.Production!.ReferenceVideo);
                if (!video) Assert.Equal("character-swap",agent.Production.ImageTool);
                request=request with { Prompt=agent.Prompt, NegativePrompt=agent.NegativePrompt, Production=agent.Production,
                    DurationSeconds=agent.DurationSeconds, Width=agent.Width, Height=agent.Height };
            }
            {
                using var queued = await client.PostAsJsonAsync("/api/genai-test-runs",
                    new StartGenAiTestRunRequest(OrganizationId, operation.Id, request), ct);
                Assert.True(queued.IsSuccessStatusCode, await queued.Content.ReadAsStringAsync(ct));
                var accepted = await queued.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
                var job = await db.GenAiJobs.AsNoTracking().SingleAsync(x => x.Id == accepted!.Id, ct);
                var submitted = JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson, JsonSerializerOptions.Web)!;
                if (motion)
                {
                    Assert.Equal(request.Production!.Control, submitted.Production!.Control);
                    Assert.Equal(request.Prompt, submitted.Prompt);
                    Assert.Equal(product!.Id, Assert.Single(submitted.SourceAssetIds!));
                }
                var inputs = new Dictionary<Guid, GenAiAdapterInput>();
                using var subject = name is "reference" or "character-swap" or "reference-to-video" ? File.OpenRead(Path.Combine(output, product!.FileName)) : null;
                if (subject != null) inputs.Add(product!.Id,new(product.Id,product.FileName,product.ContentType,subject));
                using var stream = source == null ? null : File.OpenRead(Path.Combine(output, source.FileName));
                if (source != null) inputs.Add(source.Id, new(source.Id, source.FileName, source.ContentType, stream!));
                var receipt = await adapter.SubmitAsync(profile, operation, submitted, inputs, null, ct);
                await File.AppendAllTextAsync(Path.Combine(output, "receipts.txt"), $"{name} {job.Id} {receipt.ProviderJobId}\n", ct);
                GenAiAdapterPollResult poll;
                do
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    poll = await adapter.PollAsync(profile, operation, receipt.ProviderJobId, null, ct);
                    Assert.False(poll.Failed, poll.ErrorMessage);
                } while (!poll.IsComplete);
                var file = Assert.Single(await GenAiJobWorker.ValidateOutputsAsync(poll.Outputs, ct));
                Assert.Equal(video ? "video/mp4" : "image/png", file.ContentType);
                await using var data = file.Output.Content;
                await using var dest = File.Create(path);
                if (submitted.Production is { } plan)
                {
                    var result = Assert.Single(await MediaFinisher.ProcessAsync(plan,poll.Outputs,ct));
                    await using var content = result.Content;
                    int factor = tool switch { "upscale2x" => 2, "upscale4x" => 4, _ => 1 };
                    Assert.Equal(1024 * factor,result.Width);
                    Assert.Equal(576 * factor,result.Height);
                    await content.CopyToAsync(dest,ct);
                }
                else await data.CopyToAsync(dest, ct);
            }
            if (!video && (!imageTools || tool == "cutout"))
            {
                // Start removal with an opaque photograph, then upscale the resulting cutout.
                var opaque = name == "transparent";
                if (opaque)
                {
                    await using var original = File.OpenRead(path);
                    var jpeg = Assert.Single(await MediaFinisher.ProcessAsync(new([new(Format:"jpg")],Local:true),
                        [new("original.png","image/png",original)],ct));
                    await using var content = jpeg.Content;
                    path = Path.Combine(output,"opaque.jpg");
                    await using var destination = File.Create(path);
                    await content.CopyToAsync(destination,ct);
                }
                previous = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
                    FileName = Path.GetFileName(path), ContentType = opaque ? "image/jpeg" : "image/png", SizeBytes = new FileInfo(path).Length };
                if (name is "product" or "scene") product = previous;
                if (name == "identity") identity = previous;
                db.MediaAssets.Add(previous);
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
