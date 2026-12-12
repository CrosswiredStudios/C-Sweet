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

    private static async Task BenchAsync(bool imageTools)
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var output = Directory.CreateDirectory(Path.Combine(root, "artifacts", "h3", imageTools ? "image-tools" : "")).FullName;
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
        var cases = imageTools ? new[]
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
        MediaAsset? previous = null;
        foreach (var (name, type, prompt) in cases)
        {
            var video = name.EndsWith("video");
            var path = Path.Combine(output, name + (video ? ".mp4" : ".png"));
            var operation = Operation(Guid.NewGuid(), name, true, DateTimeOffset.UtcNow);
            var workflow = !imageTools ? name : previous == null ? "text-to-image" : "image-to-image";
            var tool = name.StartsWith("upscale") ? name : "cutout";
            operation.OperationType = type;
            operation.OutputSelector = "9";
            operation.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root, "samples", "comfyui", "minimax-h3", workflow + ".json"), ct);
            db.GenAiOperationConfigurations.Add(operation);
            await db.SaveChangesAsync(ct);
            var source = workflow.StartsWith("image-") ? previous! : null;
            var request = new GenAiMediaRequest(prompt, Seed: 5128, Width: 1024, Height: 576,
                Production: imageTools ? new([new()],LocalOnly:true,ImageTool:tool) : null,
                DurationSeconds: video ? 5 : null, SourceAssetIds: source is null ? null : [source.Id]);
            {
                using var queued = await client.PostAsJsonAsync("/api/genai-test-runs",
                    new StartGenAiTestRunRequest(OrganizationId, operation.Id, request), ct);
                Assert.True(queued.IsSuccessStatusCode, await queued.Content.ReadAsStringAsync(ct));
                var accepted = await queued.Content.ReadFromJsonAsync<GenAiJobResponse>(ct);
                var job = await db.GenAiJobs.AsNoTracking().SingleAsync(x => x.Id == accepted!.Id, ct);
                var submitted = JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson, JsonSerializerOptions.Web)!;
                var inputs = new Dictionary<Guid, GenAiAdapterInput>();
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
                db.MediaAssets.Add(previous);
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
