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
    public async Task H3_operator_bench_runs_serially()
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_H3_TEST_ROOT")!;
        var output = Directory.CreateDirectory(Path.Combine(root, "artifacts", "h3")).FullName;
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
        var cases = new[]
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
            operation.OperationType = type;
            operation.OutputSelector = "9";
            operation.TemplateJson = await File.ReadAllTextAsync(Path.Combine(root, "samples", "comfyui", "minimax-h3", name + ".json"), ct);
            db.GenAiOperationConfigurations.Add(operation);
            await db.SaveChangesAsync(ct);
            var source = name.StartsWith("image-") ? previous! : null;
            var request = new GenAiMediaRequest(prompt, Seed: 5128, Width: 1024, Height: 576,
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
                await data.CopyToAsync(dest, ct);
            }
            if (!video)
            {
                previous = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
                    FileName = Path.GetFileName(path), ContentType = "image/png", SizeBytes = new FileInfo(path).Length };
                db.MediaAssets.Add(previous);
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
