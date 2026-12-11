using System.Net;
using System.Text;
using System.Text.Json;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.GenAi;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

/// <summary>Regression coverage for the ComfyUI adapter and job worker rules behind the GenAI test bench.</summary>
public sealed class GenAiPipelineTests
{
    private const string PromptId = "prompt-123";

    [Fact]
    public async Task Submit_ComfyUiValidationRejection_IsFinalAndNamesTheNode()
    {
        var adapter = Adapter(request => request.RequestUri!.AbsolutePath == "/prompt"
            ? Json(HttpStatusCode.BadRequest, """
                {"error":{"type":"prompt_outputs_failed_validation","message":"Prompt outputs failed validation","details":""},
                 "node_errors":{"4":{"class_type":"CheckpointLoaderSimple","errors":[
                   {"type":"value_not_in_list","message":"Value not in list","details":"ckpt_name: 'missing.safetensors' not in ['sdxl.safetensors']"}]}}}
                """)
            : NotFound());

        var error = await Assert.ThrowsAsync<GenAiProviderException>(() =>
            adapter.SubmitAsync(Profile(), Operation(), new("a lighthouse"), new Dictionary<Guid, GenAiAdapterInput>(), null, CancellationToken.None));

        Assert.Equal("provider_rejected", error.ErrorCode);
        Assert.False(error.IsTransient);
        Assert.False(GenAiJobPolicy.IsTransient(error));
        Assert.Contains("Prompt outputs failed validation", error.Message);
        Assert.Contains("Node 4 (CheckpointLoaderSimple)", error.Message);
        Assert.Contains("missing.safetensors", error.Message);
    }

    [Fact]
    public async Task Submit_ServerError_IsTransient()
    {
        var adapter = Adapter(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            adapter.SubmitAsync(Profile(), Operation(), new("a lighthouse"), new Dictionary<Guid, GenAiAdapterInput>(), null, CancellationToken.None));

        Assert.True(GenAiJobPolicy.IsTransient(error));
    }

    [Fact]
    public async Task Submit_UsesTheNameComfyUiStoredForTheUpload()
    {
        string? submitted = null;
        var adapter = Adapter(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/upload/image")
                return Json(HttpStatusCode.OK, """{"name":"source (1).png","subfolder":"","type":"input"}""");
            submitted = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Json(HttpStatusCode.OK, """{"prompt_id":"prompt-123","number":1,"node_errors":{}}""");
        });
        var operation = Operation(template: """{"1":{"class_type":"LoadImage","inputs":{"image":"{{source_asset_0}}"}},"2":{"class_type":"CLIPTextEncode","inputs":{"text":"{{prompt}}"}}}""");
        var inputs = new Dictionary<Guid, GenAiAdapterInput>
        {
            [Guid.NewGuid()] = new(Guid.NewGuid(), "source.png", "image/png", new MemoryStream([1, 2, 3]))
        };

        var submission = await adapter.SubmitAsync(Profile(), operation, new("brighter"), inputs, null, CancellationToken.None);

        Assert.Equal(PromptId, submission.ProviderJobId);
        Assert.Contains("\"image\":\"source (1).png\"", submitted);
    }

    [Fact]
    public async Task Poll_ExecutionError_ReportsTheFailingNodeAndMessage()
    {
        var adapter = Adapter(request => request.RequestUri!.AbsolutePath == $"/history/{PromptId}"
            ? Json(HttpStatusCode.OK, """
                {"prompt-123":{"outputs":{},"status":{"status_str":"error","completed":false,"messages":[
                  ["execution_start",{"prompt_id":"prompt-123"}],
                  ["execution_error",{"prompt_id":"prompt-123","node_id":"3","node_type":"KSampler","exception_message":"CUDA out of memory"}]]}}}
                """)
            : NotFound());

        var result = await adapter.PollAsync(Profile(), Operation(), PromptId, null, CancellationToken.None);

        Assert.True(result.IsComplete);
        Assert.True(result.Failed);
        Assert.Equal("provider_execution_error", result.ErrorCode);
        Assert.Contains("node 3 (KSampler)", result.ErrorMessage);
        Assert.Contains("CUDA out of memory", result.ErrorMessage);
    }

    [Fact]
    public async Task Poll_JobStillQueued_KeepsWaiting()
    {
        var adapter = Adapter(request => request.RequestUri!.AbsolutePath switch
        {
            "/queue" => Json(HttpStatusCode.OK, """{"queue_running":[],"queue_pending":[[2,"prompt-123",{},{},["9"]]]}"""),
            _ => Json(HttpStatusCode.OK, "{}")
        });

        var result = await adapter.PollAsync(Profile(), Operation(), PromptId, null, CancellationToken.None);

        Assert.False(result.IsComplete);
    }

    [Fact]
    public async Task Poll_JobUnknownToComfyUi_FailsAsLostInsteadOfPollingForever()
    {
        var historyReads = 0;
        var adapter = Adapter(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/queue")
                return Json(HttpStatusCode.OK, """{"queue_running":[],"queue_pending":[]}""");
            historyReads++;
            return Json(HttpStatusCode.OK, "{}");
        });

        var result = await adapter.PollAsync(Profile(), Operation(), PromptId, null, CancellationToken.None);

        Assert.True(result.Failed);
        Assert.Equal("provider_job_lost", result.ErrorCode);
        Assert.Equal(2, historyReads); // re-read once to close the finish-between-reads race
    }

    [Fact]
    public async Task Poll_MissingOutputNode_ListsTheNodesThatDidProduceOutput()
    {
        var adapter = Adapter(_ => Json(HttpStatusCode.OK, """
            {"prompt-123":{"outputs":{"12":{"images":[]}},"status":{"status_str":"success","completed":true,"messages":[]}}}
            """));

        var result = await adapter.PollAsync(Profile(), Operation(), PromptId, null, CancellationToken.None);

        Assert.Equal("output_missing", result.ErrorCode);
        Assert.Contains("Output node 9", result.ErrorMessage);
        Assert.Contains("12", result.ErrorMessage);
    }

    [Fact]
    public async Task Poll_GifOutput_IsReportedWithItsRealType()
    {
        var adapter = Adapter(request => request.RequestUri!.AbsolutePath == "/view"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("GIF89a....")) }
            : Json(HttpStatusCode.OK, """
                {"prompt-123":{"outputs":{"9":{"gifs":[{"filename":"clip.gif","subfolder":"","type":"output"}]}},"status":{"status_str":"success","completed":true}}}
                """));

        var result = await adapter.PollAsync(Profile(), Operation(), PromptId, null, CancellationToken.None);

        var output = Assert.Single(result.Outputs);
        Assert.Equal("image/gif", output.ContentType);
        var error = await Assert.ThrowsAsync<GenAiProviderException>(() => GenAiJobWorker.ValidateOutputsAsync(result.Outputs, CancellationToken.None));
        Assert.Equal("provider_unsupported_output", error.ErrorCode);
        Assert.Contains("clip.gif", error.Message);
        Assert.Contains("video/h264-mp4", error.Message);
    }

    [Fact]
    public async Task ValidateOutputs_RejectsContentThatDoesNotMatchItsType()
    {
        var outputs = new List<GenAiAdapterOutput> { new("image.png", "image/png", new MemoryStream(Encoding.ASCII.GetBytes("not a png file"))) };

        var error = await Assert.ThrowsAsync<GenAiProviderException>(() => GenAiJobWorker.ValidateOutputsAsync(outputs, CancellationToken.None));

        Assert.Equal("provider_invalid_output", error.ErrorCode);
    }

    [Fact]
    public async Task Cancel_PendingPrompt_RemovesItFromTheQueueWithoutInterruptingOtherWork()
    {
        var paths = new List<string>();
        string? deleteBody = null;
        var adapter = Adapter(request =>
        {
            paths.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, """{"queue_running":[[1,"other-job",{},{},[]]],"queue_pending":[[2,"prompt-123",{},{},[]]]}""");
            deleteBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return Json(HttpStatusCode.OK, "{}");
        });

        await adapter.CancelAsync(Profile(), PromptId, null, CancellationToken.None);

        Assert.Equal(["GET /queue", "POST /queue"], paths.ToArray());
        Assert.Contains(PromptId, deleteBody);
    }

    [Fact]
    public async Task Cancel_RunningPrompt_InterruptsIt()
    {
        var paths = new List<string>();
        var adapter = Adapter(request =>
        {
            paths.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return request.Method == HttpMethod.Get
                ? Json(HttpStatusCode.OK, """{"queue_running":[[1,"prompt-123",{},{},[]]],"queue_pending":[]}""")
                : Json(HttpStatusCode.OK, "{}");
        });

        await adapter.CancelAsync(Profile(), PromptId, null, CancellationToken.None);

        Assert.Equal(["GET /queue", "POST /interrupt"], paths.ToArray());
    }

    [Fact]
    public async Task RenderRequest_ShowsTheWorkflowExactlyAsItWouldBeSent()
    {
        var adapter = Adapter(_ => NotFound());

        var payload = await adapter.RenderRequestAsync(Profile(), Operation(), new("a lighthouse at dusk", Seed: 42, Width: 768, Height: 512), [], CancellationToken.None);

        using var json = JsonDocument.Parse(payload);
        var prompt = json.RootElement.GetProperty("prompt");
        Assert.Equal("a lighthouse at dusk", prompt.GetProperty("6").GetProperty("inputs").GetProperty("text").GetString());
        Assert.Equal("42", prompt.GetProperty("3").GetProperty("inputs").GetProperty("seed").GetString());
        Assert.Equal("768", prompt.GetProperty("5").GetProperty("inputs").GetProperty("width").GetString());
    }

    [Theory]
    [InlineData(GenAiOperationType.ImageGeneration, 2)]
    [InlineData(GenAiOperationType.VideoGeneration, 5)]
    public void PollInterval_SpacesOutStatusChecks(GenAiOperationType type, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), GenAiJobPolicy.PollInterval(type));

    [Theory]
    [InlineData(GenAiOperationType.ImageGeneration, null, 15 * 60)]
    [InlineData(GenAiOperationType.VideoGeneration, null, 60 * 60)]
    [InlineData(GenAiOperationType.ImageGeneration, """{"timeoutSeconds":120}""", 120)]
    [InlineData(GenAiOperationType.ImageGeneration, """{"timeoutSeconds":5}""", 15 * 60)]
    [InlineData(GenAiOperationType.ImageGeneration, "not json", 15 * 60)]
    public void Timeout_UsesOperationDefaultWithinBounds(GenAiOperationType type, string? defaults, int seconds)
    {
        var operation = Operation();
        operation.OperationType = type;
        operation.DefaultsJson = defaults;

        Assert.Equal(TimeSpan.FromSeconds(seconds), GenAiJobPolicy.Timeout(operation));
    }

    [Fact]
    public void IsTimedOut_MeasuresFromStart()
    {
        var now = DateTimeOffset.UtcNow;
        var job = new GenAiJob { StartedAt = now.AddMinutes(-16) };

        Assert.True(GenAiJobPolicy.IsTimedOut(job, Operation(), now));
        Assert.False(GenAiJobPolicy.IsTimedOut(new GenAiJob { StartedAt = now.AddMinutes(-1) }, Operation(), now));
        Assert.False(GenAiJobPolicy.IsTimedOut(new GenAiJob { StartedAt = null }, Operation(), now));
    }

    [Fact]
    public void Describe_KeepsProviderMessagesAndHidesUnexpectedExceptions()
    {
        Assert.Equal(("provider_rejected", "Node 4 failed."), GenAiJobPolicy.Describe(new GenAiProviderException("provider_rejected", "Node 4 failed.")));
        Assert.Equal("provider_rejected", GenAiJobPolicy.Describe(new HttpRequestException("x", null, HttpStatusCode.Unauthorized)).Code);
        Assert.False(GenAiJobPolicy.IsTransient(new HttpRequestException("x", null, HttpStatusCode.Unauthorized)));
        Assert.True(GenAiJobPolicy.IsTransient(new HttpRequestException("x", null, HttpStatusCode.TooManyRequests)));
        Assert.Equal(("provider_error", GenAiJobPolicy.GenericFailureMessage),
            GenAiJobPolicy.Describe(new NullReferenceException("internal detail")));
    }

    [Fact]
    public async Task CompletionEvent_IsTargetedAtTheRequestingAgentInsideAProject()
    {
        await using var db = Db();
        var agent = Guid.NewGuid();
        var job = Job(agent, workstreamId: Guid.NewGuid(), GenAiJobStatus.Succeeded);
        var asset = new MediaAsset { Id = Guid.NewGuid(), FileName = "out.png", ContentType = "image/png", SizeBytes = 10, Sha256 = "abc" };

        await GenAiJobEvents.AddCompletedAsync(db, job, [asset], CancellationToken.None);
        await db.SaveChangesAsync();

        var item = Assert.Single(db.AgentPlatformEventOutbox);
        Assert.Equal(CSweet.WorkManagement.Contracts.WorkstreamEventNames.MediaJobCompletedV1, item.EventType);
        Assert.Equal(agent, item.TargetInstallationId);
        Assert.Contains(asset.Id.ToString(), item.DataJson);
        Assert.EndsWith(":Succeeded", item.IdempotencyKey);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CompletionEvent_IsSkippedForOperatorTestsAndJobsOutsideAProject(bool operatorTest, bool withoutProject)
    {
        await using var db = Db();
        var job = Job(operatorTest ? GenAiJob.OperatorTestInstallationId : Guid.NewGuid(),
            withoutProject ? null : Guid.NewGuid(), GenAiJobStatus.Failed);

        await GenAiJobEvents.AddCompletedAsync(db, job, [], CancellationToken.None);
        await db.SaveChangesAsync();

        Assert.Empty(db.AgentPlatformEventOutbox);
    }

    [Fact]
    public void Provenance_MarksOutputsAsAiGeneratedAndRecordsTheirOrigin()
    {
        using var agentJob = JsonDocument.Parse(GenAiJobWorker.Provenance(Job(Guid.NewGuid(), null, GenAiJobStatus.Running)));
        using var testJob = JsonDocument.Parse(GenAiJobWorker.Provenance(Job(GenAiJob.OperatorTestInstallationId, null, GenAiJobStatus.Running)));

        Assert.True(agentJob.RootElement.GetProperty("aiGenerated").GetBoolean());
        Assert.Equal(GenAiJobOrigins.Agent, agentJob.RootElement.GetProperty("origin").GetString());
        Assert.Equal(GenAiJobOrigins.OperatorTest, testJob.RootElement.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, testJob.RootElement.GetProperty("agentInstallationId").ValueKind);
    }

    private static GenAiJob Job(Guid installationId, Guid? workstreamId, GenAiJobStatus status) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), AgentInstallationId = installationId, WorkstreamId = workstreamId,
        OperationConfigurationId = Guid.NewGuid(), ProviderProfileId = Guid.NewGuid(), OperationType = GenAiOperationType.ImageGeneration,
        OperationTypeKey = "media.image.generate.v1", Status = status, PromptHash = "hash", ErrorCode = status == GenAiJobStatus.Failed ? "provider_rejected" : null
    };

    private static CSweetDbContext Db() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static ComfyUiLocalGenAiProviderAdapter Adapter(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHttpClientFactory(new HttpClient(new StubHandler(respond))));

    private static GenAiProviderProfile Profile() => new()
    {
        Id = Guid.NewGuid(), Name = "ComfyUI Local", ProviderType = GenAiProviderType.ComfyUiLocal,
        BaseUrl = "http://localhost:8188", IsEnabled = true
    };

    private const string DefaultTemplate = """
        {"3":{"class_type":"KSampler","inputs":{"seed":"{{seed}}","model":["4",0]}},
         "4":{"class_type":"CheckpointLoaderSimple","inputs":{"ckpt_name":"sdxl.safetensors"}},
         "5":{"class_type":"EmptyLatentImage","inputs":{"width":"{{width}}","height":"{{height}}","batch_size":1}},
         "6":{"class_type":"CLIPTextEncode","inputs":{"text":"{{prompt}}","clip":["4",1]}},
         "9":{"class_type":"SaveImage","inputs":{"filename_prefix":"csweet","images":["8",0]}}}
        """;

    private static GenAiOperationConfiguration Operation(string template = DefaultTemplate) => new()
    {
        Id = Guid.NewGuid(), OperationType = GenAiOperationType.ImageGeneration, OperationTypeKey = "media.image.generate.v1",
        Name = "Default text to image", TemplateJson = template, OutputSelector = "9", IsEnabled = true
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    private sealed class StubHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
