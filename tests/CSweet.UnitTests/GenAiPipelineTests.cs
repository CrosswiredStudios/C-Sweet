using System.Net;
using System.Text;
using System.Text.Json;
using CSweet.AgentHost.Broker;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using W = CSweet.WorkManagement.Contracts;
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
    [Fact]
    public void Local_worker_claim_translates_the_active_queue_guard_to_postgres()
    {
        using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_only").Options);
        var sql = GenAiJobWorker.Runnable(db.GenAiJobs, DateTimeOffset.UtcNow).ToQueryString();
        Assert.Contains("NOT EXISTS", sql);
        Assert.Contains("JOIN", sql);
    }

    private const string PromptId = "prompt-123";

    [Fact]
    public void Browser_media_links_use_the_configured_api_origin_and_path_for_previews_and_downloads()
    {
        using var http = new HttpClient { BaseAddress = new Uri("https://localhost:7033/headquarters/") };
        var client = new CSweet.UI.Services.GenAiProviderApiClient(http);
        var asset = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var expected = $"https://localhost:7033/headquarters/api/media-assets/{asset:D}/content?organizationId={organization:D}";
        Assert.Equal(expected, client.MediaContentUrl(asset, organization));
        Assert.Equal(expected + "&preview=true", client.MediaContentUrl(asset, organization, preview: true));
    }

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
        var accepted = await GenAiJobWorker.ValidateOutputsAsync(result.Outputs, CancellationToken.None);
        Assert.Equal("image/gif", Assert.Single(accepted).ContentType);
        var bad = new GenAiAdapterOutput("clip.gif", "image/gif", new MemoryStream("not a gif"u8.ToArray()));
        var error = await Assert.ThrowsAsync<GenAiProviderException>(() =>
            GenAiJobWorker.ValidateOutputsAsync([bad], CancellationToken.None));
        Assert.Equal("provider_invalid_output", error.ErrorCode);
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

    [Theory]
    [InlineData(GenAiJobStatus.Succeeded)]
    [InlineData(GenAiJobStatus.Failed)]
    [InlineData(GenAiJobStatus.Canceled)]
    public async Task CompletionEvent_ForPrivateChatTargetsOnlyRequestingInstallation(GenAiJobStatus status)
    {
        await using var db = Db();
        var job = Job(Guid.NewGuid(), null, status);
        job.ConversationId = Guid.NewGuid();
        job.MessageId = Guid.NewGuid();
        await GenAiJobEvents.AddCompletedAsync(db, job, [], default);
        await db.SaveChangesAsync();
        var item = Assert.Single(db.AgentPlatformEventOutbox);
        Assert.Equal(job.AgentInstallationId, item.TargetInstallationId);
        Assert.DoesNotContain(job.ConversationId.ToString()!, item.DataJson);
    }

    [Fact]
    public async Task Conversation_media_uses_the_default_and_rejects_unrelated_sources_and_revoked_membership()
    {
        await using var db = Db();
        var org = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var actor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, AgentInstallationId = installation,
            EmployeeType = EmployeeType.Agent, IsActive = true };
        var chat = new Conversation { Id = Guid.NewGuid(), OrganizationId = org };
        var member = new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = actor.Id };
        chat.Participants.Add(member);
        var message = new ConversationMessage { Id = Guid.NewGuid(), SenderOrganizationUserId = Guid.NewGuid(), Content = "Edit this image" };
        chat.Messages.Add(message);
        var source = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = org, ContentType = "image/png", Sha256 = "abc" };
        var provider = new GenAiProviderProfile { Id = Guid.NewGuid(), IsEnabled = true };
        GenAiOperationConfiguration Operation() => new() { Id = Guid.NewGuid(), ProviderProfileId = provider.Id,
            OperationType = GenAiOperationType.ImageEditing, OperationTypeKey = W.MediaOperationTypeKeys.ImageEditV1 };
        var preferred = Operation();
        db.AddRange(actor, chat, source, provider, preferred, Operation(), new GenAiOperationDefault
        {
            Id = Guid.NewGuid(), OperationType = preferred.OperationType, OperationConfigurationId = preferred.Id
        });
        await db.SaveChangesAsync();
        var handler = new GenericMediaCapabilityHandler(db, new GenAiJobService(db), TimeProvider.System);
        var session = new AgentSession("s", "artist", installation.ToString(), org.ToString(), "r", "t",
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { CommunicationCapabilities.ChatRead }, 1));
        async Task<CapabilityResult> Call(string capability, object input)
        {
            var results = new List<CapabilityResult>();
            await foreach (var result in handler.HandleAsync(session, new RequestCapability
            {
                RequestId = Guid.NewGuid().ToString(), Capability = capability,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input, JsonSerializerOptions.Web))
            }, default)) results.Add(result);
            return Assert.Single(results);
        }
        var catalog = await Call(PlatformCapabilities.MediaProviderCatalogRead, new W.ReadMediaProviderCatalogRequest());
        var summary = Assert.Single(JsonSerializer.Deserialize<W.MediaProviderSummary[]>(catalog.Payload.Span, JsonSerializerOptions.Web)!);
        Assert.Equal(preferred.Id, Assert.Single(summary.Operations, x => x.IsDefault).Id);
        Assert.True(summary.ConfigurationSchemas.GetProperty("media.production.v1").GetProperty("videoMotion").GetBoolean());
        Assert.Equal(4,summary.ConfigurationSchemas.GetProperty("media.production.v1").GetProperty("maxOutputs").GetInt32());
        var request = new W.RequestMediaJobRequest(Guid.Empty, null, provider.Id, preferred.OperationTypeKey,
            JsonSerializer.SerializeToElement(new { prompt = "Warmer", sourceAssetIds = new[] { source.Id } }),
            JsonSerializer.SerializeToElement(new { }), "edit") { Origin = new(chat.Id, message.Id) };
        Assert.False((await Call(PlatformCapabilities.MediaJobRequest, request)).Succeeded);
        Assert.Empty(db.GenAiJobs);
        db.ConversationMessageAttachments.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, ConversationId = chat.Id,
            MessageId = message.Id, MediaAssetId = source.Id, ContentType = source.ContentType, Sha256 = source.Sha256 });
        await db.SaveChangesAsync();
        var accepted = await Call(PlatformCapabilities.MediaJobRequest, request);
        Assert.True(accepted.Succeeded, accepted.Error);
        Assert.True((await Call(PlatformCapabilities.MediaJobRequest, request)).Succeeded);
        var job = Assert.Single(db.GenAiJobs);
        Assert.Null(job.WorkstreamId);
        Assert.Equal(chat.Id, job.ConversationId);
        Assert.Equal(preferred.Id, job.OperationConfigurationId);
        var resultJob = new GenAiJob { Id = Guid.NewGuid(), OrganizationId=org, AgentInstallationId=installation,
            OperationConfigurationId=preferred.Id, ConversationId=chat.Id, MessageId=message.Id, Status=GenAiJobStatus.Succeeded };
        var resultAsset = new MediaAsset { Id=Guid.NewGuid(), OrganizationId=org, CreatingAgentInstallationId=installation,
            GenAiJobId=resultJob.Id, ContentType="image/png", Sha256="abc" };
        resultAsset.LibraryJson=JsonSerializer.Serialize(new LibraryReview("Elena","portrait",true,Feedback:"Private"));
        db.AddRange(resultJob,resultAsset);
        await db.SaveChangesAsync();
        var discovery = await Call(PlatformCapabilities.MediaJobRead,new W.ReadMediaJobRequest());
        Assert.True(discovery.Succeeded,discovery.Error);
        var names = System.Text.Encoding.UTF8.GetString(discovery.Payload.Span);
        Assert.Contains("Elena",names);
        Assert.DoesNotContain("Private",names);
        resultAsset.LibraryJson=JsonSerializer.Serialize(new LibraryReview("Elena","portrait",false));
        await db.SaveChangesAsync();
        var revoked=await Call(PlatformCapabilities.MediaJobRead,new W.ReadMediaJobRequest());
        Assert.DoesNotContain("Elena",System.Text.Encoding.UTF8.GetString(revoked.Payload.Span));
        var review = new W.ReferenceMediaAssetRequest(resultAsset.Id,Guid.Empty,"media.visual-review.v1");
        Assert.True((await Call(PlatformCapabilities.MediaAssetReference,review)).Succeeded);
        Assert.False((await Call(PlatformCapabilities.MediaAssetReference,review with { AssetId=source.Id })).Succeeded);
        Assert.False((await Call(PlatformCapabilities.MediaAssetReference,review with { PurposeTypeKey="publish" })).Succeeded);
        var editor = new GenAiOperationConfiguration { Id=Guid.NewGuid(), ProviderProfileId=provider.Id,
            OperationType=GenAiOperationType.VideoEditing, OperationTypeKey=W.MediaOperationTypeKeys.VideoEditV1 };
        var master = new MediaAsset { Id=Guid.NewGuid(),OrganizationId=org,CreatingAgentInstallationId=installation,
            GenAiJobId=resultJob.Id, ContentType="video/mp4",Sha256=new string('a',64),SizeBytes=1234 };
        var other = new ConversationMessage { Id=Guid.NewGuid(),ConversationId=chat.Id,SenderOrganizationUserId=message.SenderOrganizationUserId,
            Content="An unrelated request",Sequence=message.Sequence+1 };
        db.AddRange(editor,master,other);
        await db.SaveChangesAsync();
        var cut=request with {OperationTypeKey=editor.OperationTypeKey,IdempotencyKey="local-cut",
            Input=JsonSerializer.SerializeToElement(new { prompt="Apply captions",sourceAssetIds=new[]{master.Id},
                production=new {local=true,localOnly=true,exports=new[]{new {width=320,height=480}}} }) };
        Assert.False((await Call(PlatformCapabilities.MediaJobRequest,cut with {Origin=new(chat.Id,other.Id)})).Succeeded);
        Assert.False((await Call(PlatformCapabilities.MediaJobRequest,cut with
            {Input=JsonSerializer.SerializeToElement(new {prompt="Upload",sourceAssetIds=new[]{master.Id}})})).Succeeded);
        resultJob.Status=GenAiJobStatus.Failed;
        await db.SaveChangesAsync();
        Assert.False((await Call(PlatformCapabilities.MediaJobRequest,cut)).Succeeded);
        resultJob.Status=GenAiJobStatus.Succeeded;
        await db.SaveChangesAsync();
        var derivative=await Call(PlatformCapabilities.MediaJobRequest,cut);
        Assert.True(derivative.Succeeded,derivative.Error);
        Assert.True((await Call(PlatformCapabilities.MediaJobRequest,cut)).Succeeded);
        Assert.Single(db.GenAiJobs,x=>x.IdempotencyKey=="local-cut");
        var cancel = new W.CancelMediaJobRequest(job.Id, job.Revision, "Owner canceled", "cancel-edit");
        var before = job.Revision;
        Assert.True((await Call(PlatformCapabilities.MediaJobCancel, cancel)).Succeeded);
        Assert.True((await Call(PlatformCapabilities.MediaJobCancel, cancel)).Succeeded);
        Assert.Equal(GenAiJobStatus.Canceled, job.Status);
        Assert.Equal(before + 1, job.Revision);
        Assert.Single(db.AgentPlatformEventOutbox);
        member.LeftAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.False((await Call(PlatformCapabilities.MediaJobRead, new W.ReadMediaJobRequest(job.Id))).Succeeded);
        Assert.False((await Call(PlatformCapabilities.MediaAssetReference,review)).Succeeded);
        Assert.Single(db.MediaAssetReferenceGrants);
        Assert.False((await Call(PlatformCapabilities.MediaJobCancel, cancel)).Succeeded);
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
