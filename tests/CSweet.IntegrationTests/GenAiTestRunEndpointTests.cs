using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CSweet.IntegrationTests;

/// <summary>Owner test runs drive the real job pipeline for one exact operation and never reach agents.</summary>
public sealed partial class GenAiTestRunEndpointTests
{
    private static readonly Guid OrganizationId = Guid.Parse("00000000-0000-0000-0000-00000000a001");
    private static readonly Guid ProviderId = Guid.Parse("00000000-0000-0000-0000-00000000b001");
    private static readonly Guid OperationId = Guid.Parse("00000000-0000-0000-0000-00000000c001");
    private static readonly Guid DisabledOperationId = Guid.Parse("00000000-0000-0000-0000-00000000c002");
    private static readonly Guid AdminId = Guid.Parse("00000000-0000-0000-0000-00000000d001");

    private const string Template = """
        {"3":{"class_type":"KSampler","inputs":{"seed":"{{seed}}"}},
         "6":{"class_type":"CLIPTextEncode","inputs":{"text":"{{prompt}}"}},
         "9":{"class_type":"SaveImage","inputs":{"filename_prefix":"csweet"}}}
        """;

    [Fact]
    public async Task Preview_RendersTheComfyUiWorkflowAsItWouldBeSent()
    {
        await using var factory = await CreateFactoryAsync();
        var client = Client(factory, admin: true);

        var response = await client.PostAsJsonAsync("/api/genai-test-runs/preview",
            new PreviewGenAiTestRunRequest(OperationId, new GenAiMediaRequest("a lighthouse at dusk", Seed: 7), OrganizationId));
        var preview = await response.Content.ReadFromJsonAsync<GenAiRequestPreviewResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Default text to image", preview!.OperationName);
        using var payload = JsonDocument.Parse(preview.Payload);
        var prompt = payload.RootElement.GetProperty("prompt");
        Assert.Equal("a lighthouse at dusk", prompt.GetProperty("6").GetProperty("inputs").GetProperty("text").GetString());
        Assert.Equal("7", prompt.GetProperty("3").GetProperty("inputs").GetProperty("seed").GetString());
    }

    [Fact]
    public async Task Scheduled_export_is_durable_and_not_claimed_before_its_start()
    {
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory, admin:true);
        var before = DateTimeOffset.UtcNow;
        using var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId,OperationId,
                new GenAiMediaRequest("Harbor",Production:new([new(800,600)],DelayMinutes:30))));
        response.EnsureSuccessStatusCode();
        var accepted = await response.Content.ReadFromJsonAsync<GenAiJobResponse>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var job = await db.GenAiJobs.AsNoTracking().SingleAsync(j=>j.Id==accepted!.Id);
        Assert.Equal(GenAiJobStatus.Queued,job.Status);
        Assert.Null(job.LeaseOwner);
        Assert.Null(job.StartedAt);
        Assert.InRange(job.LeaseExpiresAt!.Value,before.AddMinutes(30),DateTimeOffset.UtcNow.AddMinutes(30));
        Assert.Equal(job.CreatedAt.AddMinutes(30),job.LeaseExpiresAt);
    }

    [Fact]
    public async Task Start_QueuesAnOperatorRun_ListsIt_AndKeepsItAwayFromAgents()
    {
        await using var factory = await CreateFactoryAsync();
        var client = Client(factory, admin: true);

        var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId, OperationId, new GenAiMediaRequest("a lighthouse", IdempotencyKey: "ignored")));
        var job = await response.Content.ReadFromJsonAsync<GenAiJobResponse>();
        var listed = await client.GetFromJsonAsync<IReadOnlyList<GenAiJobResponse>>($"/api/genai-test-runs?organizationId={OrganizationId:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(GenAiJobOrigins.OperatorTest, job!.Origin);
        Assert.Equal("Default text to image", job.OperationName);
        Assert.Equal(OperationId, job.OperationConfigurationId);
        Assert.Equal(GenAiJobStatus.Queued, job.Status);
        Assert.Contains(listed!, run => run.Id == job.Id);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var stored = await db.GenAiJobs.SingleAsync(x => x.Id == job.Id);
        Assert.Equal(GenAiJob.OperatorTestInstallationId, stored.AgentInstallationId);
        Assert.Null(stored.IdempotencyKey); // each click is a new run
        var audit = await db.AuditEvents.SingleAsync(x => x.EntityId == job.Id && x.EventType == "genai.job.test-run.queued");
        Assert.Contains(AdminId.ToString(), audit.MetadataJson);
        Assert.Empty(db.AgentPlatformEventOutbox);
    }

    [Fact]
    public async Task Start_WithoutAccessToTheBusiness_IsForbidden()
    {
        await using var factory = await CreateFactoryAsync();
        var client = Client(factory, admin: false);

        var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId, OperationId, new GenAiMediaRequest("a lighthouse")));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("cutout","jpg",true)]
    [InlineData("cutout","png",false)]
    [InlineData("upscale2x","png",true)]
    [InlineData("untrusted","webp",true)]
    public async Task Invalid_image_tool_does_not_queue(string tool,string format,bool localOnly)
    {
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory,true);
        using var response = await client.PostAsJsonAsync("/api/genai-test-runs",
            new StartGenAiTestRunRequest(OrganizationId,OperationId,new GenAiMediaRequest("a lighthouse",
                Production:new([new(Format:format)],LocalOnly:localOnly,ImageTool:tool))));
        Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<CSweetDbContext>().GenAiJobs.AnyAsync());
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("empty-prompt")]
    public async Task Start_InvalidRequest_ExplainsWhy(string scenario)
    {
        await using var factory = await CreateFactoryAsync();
        var client = Client(factory, admin: true);
        var request = scenario == "disabled"
            ? new StartGenAiTestRunRequest(OrganizationId, DisabledOperationId, new GenAiMediaRequest("a lighthouse"))
            : new StartGenAiTestRunRequest(OrganizationId, OperationId, new GenAiMediaRequest("   "));

        var response = await client.PostAsJsonAsync("/api/genai-test-runs", request);
        var error = await response.Content.ReadFromJsonAsync<GenAiTestRunError>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("test_run_invalid", error!.ErrorCode);
        Assert.Contains(scenario == "disabled" ? "unavailable" : "prompt", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("result.png", "image/png", true)]
    [InlineData("result.mp4", "video/mp4", true)]
    [InlineData("notes.txt", "text/plain", false)]
    public async Task Conversation_result_requires_membership_even_with_organization_access(
        string fileName, string contentType, bool inline)
    {
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory, admin: true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var user = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
            ApplicationUserId = AdminId, IsActive = true };
        var chat = new Conversation { Id = Guid.NewGuid(), OrganizationId = OrganizationId };
        var job = new GenAiJob { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
            AgentInstallationId = Guid.NewGuid(), ConversationId = chat.Id, OperationConfigurationId = OperationId };
        var asset = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId, GenAiJobId = job.Id,
            FileName = fileName, ContentType = contentType, SizeBytes = 17 };
        db.AddRange(user, chat, job, asset);
        await db.SaveChangesAsync();
        job.Status = GenAiJobStatus.Succeeded;
        await db.SaveChangesAsync();
        var library = $"/api/media-assets/library?organizationId={OrganizationId}&conversationId={chat.Id}";
        var review = $"/api/media-assets/{asset.Id}/review?organizationId={OrganizationId}";
        var approval = new LibraryReview("Lighthouse", "campaign", true, Guid.NewGuid(), Collection:"Launch", Favorite:true);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(library)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(review,approval)).StatusCode);
        var media = $"/api/media-assets/{asset.Id}?organizationId={OrganizationId}";
        var result = $"/api/genai-jobs/{job.Id}?organizationId={OrganizationId}";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(media)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(result)).StatusCode);
        var download = $"/api/media-assets/{asset.Id}/content?organizationId={OrganizationId}";
        var preview = download + "&preview=true";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(download)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(preview)).StatusCode);
        var membership = new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = user.Id,
            ConversationId = chat.Id };
        db.Add(membership);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(media)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(review,approval)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(review,approval with { Rejected=true })).StatusCode);
        var page = await client.GetFromJsonAsync<MediaLibraryPage>(library + "&all=true");
        Assert.Equal("Launch",Assert.Single(page!.Items).Review?.Collection);
        Assert.True(page.Items[0].Review?.Favorite);
        var entry = Assert.Single(page!.Items);
        Assert.Equal(asset.Id,entry.Asset.Id);
        Assert.Equal(AdminId,entry.Review!.Reviewer);
        Assert.True(entry.Review.Approved);
        await db.Entry(asset).ReloadAsync();
        var store = scope.ServiceProvider.GetRequiredService<IMediaAssetStore>();
        var bytes = Enumerable.Range(0, 17).Select(i => (byte)i).ToArray();
        using var stream = new MemoryStream(bytes);
        var saved = await store.SaveAsync(fileName, stream);
        try
        {
            asset.StorageKey = saved.StorageKey;
            await db.SaveChangesAsync();
            using var full = await client.GetAsync(download);
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            Assert.Equal("attachment", full.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(fileName, full.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.Equal(bytes, await full.Content.ReadAsByteArrayAsync());

            using var request = new HttpRequestMessage(HttpMethod.Get, preview);
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(3, 8);
            using var partial = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal("bytes 3-8/17", partial.Content.Headers.ContentRange?.ToString());
            Assert.Equal(contentType, partial.Content.Headers.ContentType?.MediaType);
            Assert.Equal(inline ? null : "attachment", partial.Content.Headers.ContentDisposition?.DispositionType);
            Assert.True(partial.Headers.CacheControl?.NoStore);
            Assert.Equal(bytes[3..9], await partial.Content.ReadAsByteArrayAsync());

            membership.LeftAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(media)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(preview)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(library)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(review,approval)).StatusCode);
        }
        finally
        {
            await store.DeleteAsync(saved.StorageKey);
        }
    }

    [Fact]
    public async Task Project_media_requires_current_project_authority_even_for_a_chat_participant()
    {
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory, admin: true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var user = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
            ApplicationUserId = AdminId, IsActive = true };
        var chat = new Conversation { Id = Guid.NewGuid(), OrganizationId = OrganizationId };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = OrganizationId };
        var member = new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = user.Id, ConversationId = chat.Id };
        var job = new GenAiJob { Id = Guid.NewGuid(), OrganizationId = OrganizationId, WorkstreamId = project.Id,
            Status = GenAiJobStatus.Succeeded, AgentInstallationId = Guid.NewGuid(), ConversationId = chat.Id, OperationConfigurationId = OperationId };
        var asset = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId, GenAiJobId = job.Id,
            FileName = "evidence.png", ContentType = "image/png", SizeBytes = 17 };
        db.AddRange(user, chat, project, member, job, asset);
        await db.SaveChangesAsync();
        var library = $"/api/media-assets/library?organizationId={OrganizationId}&conversationId={chat.Id}&all=true";
        var media = $"/api/media-assets/{asset.Id}?organizationId={OrganizationId}";
        var result = $"/api/genai-jobs/{job.Id}?organizationId={OrganizationId}";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(result)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(media)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<MediaLibraryPage>(library))!.Items);
        project.AccountableManagerOrganizationUserId = user.Id;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(media)).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<MediaLibraryPage>(library))!.Items);
        project.AccountableManagerOrganizationUserId = null;
        job.ConversationId = null;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(media)).StatusCode);
    }

    [Fact]
    public async Task Reference_copy_requires_both_memberships_approval_and_original_bytes()
    {
        await using var factory = await CreateFactoryAsync();
        using var client = Client(factory, admin: true);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var user = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = OrganizationId,
            ApplicationUserId = AdminId, IsActive = true };
        var from = new Conversation { Id = Guid.NewGuid(), OrganizationId = OrganizationId };
        var to = new Conversation { Id = Guid.NewGuid(), OrganizationId = OrganizationId };
        var source = new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = user.Id, ConversationId = from.Id };
        var target = new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = user.Id, ConversationId = to.Id };
        var job = new GenAiJob { Id = Guid.NewGuid(), OrganizationId = OrganizationId, Status = GenAiJobStatus.Succeeded,
            AgentInstallationId = Guid.NewGuid(), ConversationId = from.Id, OperationConfigurationId = OperationId };
        var store = scope.ServiceProvider.GetRequiredService<IMediaAssetStore>();
        using var data = new MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a4qQAAAAASUVORK5CYII="));
        var saved = await store.SaveAsync("source.png",data);
        var asset = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = OrganizationId, GenAiJobId = job.Id,
            FileName = "source.png", ContentType = "image/png", SizeBytes = saved.SizeBytes, StorageKey = saved.StorageKey };
        db.AddRange(user, from, to, source, job, asset);
        await db.SaveChangesAsync();
        var url = $"/api/media-assets/{asset.Id}/reference-copy?organizationId={OrganizationId}&conversationId={to.Id}";
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsync(url,null)).StatusCode);
            db.Add(target);
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsync(url,null)).StatusCode);
            asset.LibraryJson = JsonSerializer.Serialize(new LibraryReview("Subject","person",true,AdminId));
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(url,null)).StatusCode);
            asset.Sha256 = saved.Sha256;
            await db.SaveChangesAsync();
            var result = await client.PostAsync(url,null);
            Assert.Equal(HttpStatusCode.OK,result.StatusCode);
            var copy = await result.Content.ReadFromJsonAsync<MediaAssetResponse>();
            Assert.NotEqual(asset.Id,copy!.Id);
            var row = await db.MediaAssets.SingleAsync(a=>a.Id==copy.Id);
            Assert.Equal(asset.Sha256,row.Sha256);
            Assert.Null(row.LibraryJson);
            Assert.Null(row.GenAiJobId);
            source.LeftAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsync(url,null)).StatusCode);
            Assert.Equal(2,await db.MediaAssets.CountAsync());
        }
        finally
        {
            foreach (var key in await db.MediaAssets.Select(a=>a.StorageKey).Distinct().ToListAsync())
                await store.DeleteAsync(key);
        }
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, bool admin)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(GenAiTestAuthenticationHandler.UserHeader, (admin ? AdminId : Guid.NewGuid()).ToString("D"));
        if (admin) client.DefaultRequestHeaders.Add(GenAiTestAuthenticationHandler.AdminHeader, "true");
        return client;
    }

    private static async Task<WebApplicationFactory<Program>> CreateFactoryAsync()
    {
        var databaseName = Guid.NewGuid().ToString();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                services.AddDbContext<CSweetDbContext>(options => options.UseInMemoryDatabase(databaseName));
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = GenAiTestAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = GenAiTestAuthenticationHandler.SchemeName;
                    options.DefaultScheme = GenAiTestAuthenticationHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions, GenAiTestAuthenticationHandler>(GenAiTestAuthenticationHandler.SchemeName, _ => { });
            });
        });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var now = DateTimeOffset.UtcNow;
        // The test bench lives on the Settings page, which is only reachable after first-run setup;
        // FirstRunSetupGuardMiddleware answers 409 for these endpoints until then.
        db.SystemConfigurations.Add(new SystemConfiguration { Id = Guid.NewGuid(), IsFirstRunComplete = true, CreatedAt = now, UpdatedAt = now });
        db.CoreOrganizations.Add(new Organization { Id = OrganizationId, Name = "Test bench business", CreatedAt = now });
        db.GenAiProviderProfiles.Add(new GenAiProviderProfile
        {
            Id = ProviderId, Name = "ComfyUI Local", ProviderType = GenAiProviderType.ComfyUiLocal,
            BaseUrl = "http://127.0.0.1:8188", IsEnabled = true, CreatedAt = now, UpdatedAt = now
        });
        db.GenAiOperationConfigurations.AddRange(
            Operation(OperationId, "Default text to image", enabled: true, now),
            Operation(DisabledOperationId, "Retired workflow", enabled: false, now));
        await db.SaveChangesAsync();
        return factory;
    }

    private static GenAiOperationConfiguration Operation(Guid id, string name, bool enabled, DateTimeOffset now) => new()
    {
        Id = id, ProviderProfileId = ProviderId, OperationType = GenAiOperationType.ImageGeneration,
        OperationTypeKey = "media.image.generate.v1", Name = name, TemplateJson = Template, OutputSelector = "9",
        IsEnabled = enabled, CreatedAt = now, UpdatedAt = now
    };
}

file sealed class GenAiTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "GenAiTestRunTest";
    public const string UserHeader = "X-GenAi-Test-UserId";
    public const string AdminHeader = "X-GenAi-Test-Admin";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserHeader, out var value) || !Guid.TryParse(value, out var id))
            return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id.ToString("D")) };
        if (Request.Headers.ContainsKey(AdminHeader))
            claims.Add(new Claim(ClaimTypes.Role, CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole));
        var identity = new ClaimsIdentity(claims, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
