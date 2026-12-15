using System.Security.Claims;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.GenAi;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.GenAi;

public static class GenAiEndpoints
{
    public static IEndpointRouteBuilder MapGenAiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var providers = endpoints.MapGroup("/api/genai-provider-profiles").RequireAuthorization("PluginAdministration");
        providers.MapGet("", async (IGenAiProviderProfileService service, CancellationToken token) =>
            Results.Ok(await service.ListAsync(token)));
        providers.MapPost("/discover-local", async (ILocalGenAiProviderDiscoveryService service, CancellationToken token) =>
            Results.Ok(await service.DiscoverAsync(token)));
        providers.MapPost("/test", async (TestGenAiProviderConnectionRequest request,
            IGenAiProviderProfileService service, CancellationToken token) =>
            Results.Ok(await service.TestDraftAsync(request, token)));
        providers.MapGet("/{id:guid}", async (Guid id, IGenAiProviderProfileService service, CancellationToken token) =>
            await service.GetAsync(id, token) is { } profile ? Results.Ok(profile) : Results.NotFound());
        providers.MapPost("", async (CreateGenAiProviderProfileRequest request, IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.CreateAsync(request, token);
            return result.Succeeded ? Results.Created($"/api/genai-provider-profiles/{result.Profile!.Id}", result) : Results.BadRequest(result);
        });
        providers.MapPut("/{id:guid}", async (Guid id, UpdateGenAiProviderProfileRequest request, IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.UpdateAsync(id, request, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });
        providers.MapDelete("/{id:guid}", async (Guid id, IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.DeleteAsync(id, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });
        providers.MapPost("/{id:guid}/test", async (Guid id, IGenAiProviderProfileService service, CancellationToken token) =>
            Results.Ok(await service.TestAsync(id, token)));
        providers.MapPost("/{providerId:guid}/operations", async (Guid providerId, SaveGenAiOperationConfigurationRequest request,
            IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.SaveOperationAsync(providerId, null, request, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });
        providers.MapPut("/{providerId:guid}/operations/{operationId:guid}", async (Guid providerId, Guid operationId,
            SaveGenAiOperationConfigurationRequest request, IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.SaveOperationAsync(providerId, operationId, request, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });
        providers.MapDelete("/{providerId:guid}/operations/{operationId:guid}", async (Guid providerId, Guid operationId,
            IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.DeleteOperationAsync(providerId, operationId, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });
        providers.MapPost("/defaults", async (SetGenAiOperationDefaultRequest request, IGenAiProviderProfileService service, CancellationToken token) =>
        {
            var result = await service.SetDefaultAsync(request.OperationConfigurationId, token);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        // Owner-initiated test runs: drive a real job through the worker for one exact operation.
        var testRuns = endpoints.MapGroup("/api/genai-test-runs").RequireAuthorization("PluginAdministration");
        testRuns.MapPost("", async (StartGenAiTestRunRequest request, ClaimsPrincipal user, CSweetDbContext db,
            IGenAiJobService service, CancellationToken token) =>
        {
            if (request.Request is null) return Results.BadRequest(new GenAiTestRunError("test_run_invalid", "A request is required."));
            if (!await CanAccessAsync(user, request.OrganizationId, db, token)) return Results.Forbid();
            var userId = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : Guid.Empty;
            try
            {
                return Results.Ok(await service.StartOperatorTestAsync(request.OrganizationId, userId,
                    request.OperationConfigurationId, request.Request, token));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new GenAiTestRunError("test_run_invalid", exception.Message));
            }
        });
        testRuns.MapPost("/preview", async (PreviewGenAiTestRunRequest request, ClaimsPrincipal user, CSweetDbContext db,
            IGenAiJobService service, CancellationToken token) =>
        {
            if (request.Request is null) return Results.BadRequest(new GenAiTestRunError("preview_failed", "A request is required."));
            if (request.OrganizationId is { } organizationId && !await CanAccessAsync(user, organizationId, db, token))
                return Results.Forbid();
            try
            {
                return Results.Ok(await service.RenderPreviewAsync(request.OperationConfigurationId, request.Request,
                    request.OrganizationId, token));
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Text.Json.JsonException or ArgumentException)
            {
                return Results.BadRequest(new GenAiTestRunError("preview_failed", exception.Message));
            }
        });
        testRuns.MapGet("", async (Guid organizationId, int? take, ClaimsPrincipal user, CSweetDbContext db,
            IGenAiJobService service, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            return Results.Ok(await service.ListOperatorTestsAsync(organizationId, take ?? 20, token));
        });

        var jobs = endpoints.MapGroup("/api/genai-jobs");
        jobs.MapGet("/{id:guid}", async (Guid id, Guid organizationId, ClaimsPrincipal user, CSweetDbContext db,
            IGenAiJobService service, CancellationToken token) =>
        {
            if (!await CanAccessJobAsync(user, organizationId, id, db, token)) return Results.Forbid();
            return await service.GetAsync(id, organizationId, cancellationToken: token) is { } job ? Results.Ok(job) : Results.NotFound();
        });
        jobs.MapPost("/{id:guid}/cancel", async (Guid id, Guid organizationId, ClaimsPrincipal user, CSweetDbContext db,
            IGenAiJobService service, CancellationToken token) =>
        {
            if (!await CanAccessJobAsync(user, organizationId, id, db, token)) return Results.Forbid();
            return await service.CancelAsync(id, organizationId, cancellationToken: token) is { } job ? Results.Ok(job) : Results.NotFound();
        });

        var media = endpoints.MapGroup("/api/media-assets");
        media.MapGet("/library", async (Guid organizationId, Guid conversationId, bool? all, bool? requests, ClaimsPrincipal user,
            CSweetDbContext db, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token) ||
                !await CanAccessOriginAsync(user, organizationId, conversationId, db, token) ||
                !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var caller)) return Results.Forbid();
            var projects = AccessibleProjects(db, organizationId, caller);
            var chats = from member in db.ConversationParticipants
                        join person in db.CoreOrganizationUsers on member.OrganizationUserId equals person.Id
                        join chat in db.CoreConversations on member.ConversationId equals chat.Id
                        where person.IsActive && person.OrganizationId == organizationId && person.ApplicationUserId == caller
                            && chat.OrganizationId == organizationId && member.LeftAt == null
                            && (chat.WorkstreamId == null || projects.Contains(chat.WorkstreamId.Value))
                        select chat.Id;
            var jobsQuery = db.GenAiJobs.AsNoTracking().Where(j => j.OrganizationId == organizationId &&
                (j.WorkstreamId == null || projects.Contains(j.WorkstreamId.Value)) &&
                j.ConversationId != null && (j.ConversationId == conversationId || all == true && chats.Contains(j.ConversationId.Value)));
            var rows = await (from a in db.MediaAssets.AsNoTracking()
                join j in jobsQuery on a.GenAiJobId equals j.Id
                where a.OrganizationId == organizationId && (a.WorkstreamId == null || projects.Contains(a.WorkstreamId.Value)) && j.Status == CSweet.Domain.Setup.GenAiJobStatus.Succeeded
                orderby a.CreatedAt descending, a.Id
                select new { Asset = a, j.ConversationId, j.OperationTypeKey }).Take(100).ToListAsync(token);
            var running = await jobsQuery.Where(j => j.ConversationId == conversationId &&
                    (j.Status == CSweet.Domain.Setup.GenAiJobStatus.Queued || j.Status == CSweet.Domain.Setup.GenAiJobStatus.Running))
                .OrderBy(j => j.CreatedAt).Take(20).Select(j => new { j.Id, j.Status, j.CreatedAt,
                    ScheduledAt = j.StartedAt == null && j.LeaseOwner == null ? j.LeaseExpiresAt : null }).ToListAsync(token);
            // Correlate jobs only in this authorized conversation, even for a combined library.
            var activity = requests == true ? await jobsQuery
                .Where(j => j.ConversationId == conversationId && j.MessageId.HasValue)
                .OrderByDescending(j => j.CreatedAt).ThenBy(j => j.Id).Take(60)
                .Select(j => new { j.Id, j.MessageId, j.Status, j.ErrorCode }).ToListAsync(token) : [];
            return Results.Ok(new MediaLibraryPage(rows.Select(r =>
            {
                var a = r.Asset;
                return new LibraryAsset(new(a.Id, a.FileName, a.ContentType, a.SizeBytes, a.Sha256, a.Width, a.Height,
                    a.DurationSeconds, a.CreatedAt) { Generated = true }, a.GenAiJobId!.Value, r.ConversationId!.Value, r.OperationTypeKey,
                    a.ProvenanceJson, a.LibraryJson == null ? null : System.Text.Json.JsonSerializer.Deserialize<LibraryReview>(a.LibraryJson));
            }).ToList(), running.Select(j => new LibraryActivity(j.Id, j.Status.ToString(), j.CreatedAt, j.ScheduledAt)).ToList(),
                user.IsInRole(CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole))
            {
                Requests = activity.Select(j => new LibraryRequest(j.Id,j.MessageId!.Value,j.Status.ToString(),j.ErrorCode)).ToList()
            });
        });
        media.MapPost("/{id:guid}/reference-copy", async (Guid id, Guid organizationId, Guid conversationId,
            ClaimsPrincipal user, CSweetDbContext db, IMediaAssetService service, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token) ||
                !await CanAccessOriginAsync(user, organizationId, conversationId, db, token)) return Results.Forbid();
            var original = await (from asset in db.MediaAssets.AsNoTracking()
                join job in db.GenAiJobs on asset.GenAiJobId equals job.Id
                where asset.Id == id && asset.OrganizationId == organizationId && job.OrganizationId == organizationId &&
                    asset.WorkstreamId == null && job.ConversationId != null && job.WorkstreamId == null && job.Status == CSweet.Domain.Setup.GenAiJobStatus.Succeeded
                select new { asset.LibraryJson, asset.Sha256, asset.SizeBytes, asset.ContentType, asset.FileName, job.ConversationId })
                .SingleOrDefaultAsync(token);
            if (original == null || original.ConversationId == conversationId ||
                !await CanAccessOriginAsync(user,organizationId,original.ConversationId,db,token) ||
                original.LibraryJson == null ||
                System.Text.Json.JsonSerializer.Deserialize<LibraryReview>(original.LibraryJson) is not { Approved:true, Rejected:false } ||
                original.SizeBytes is <= 0 or > 25*1024*1024 || !original.ContentType.StartsWith("image/",StringComparison.Ordinal))
                return Results.Forbid();
            if (await service.OpenReadAsync(id,organizationId,token) is not { } file) return Results.NotFound();
            await using var stream = file.Content;
            var bytes = new byte[(int)original.SizeBytes];
            if (await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream:false, cancellationToken:token) != bytes.Length ||
                !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).Equals(original.Sha256,StringComparison.OrdinalIgnoreCase))
                return Results.Conflict();
            using var data = new MemoryStream(bytes, writable:false);
            try { return Results.Ok(await service.SaveUploadAsync(organizationId,original.FileName,original.ContentType,data,token)); }
            catch (InvalidOperationException) { return Results.BadRequest(); }
        });
        media.MapPut("/{id:guid}/review", async (Guid id, Guid organizationId, LibraryReview review,
            ClaimsPrincipal user, CSweetDbContext db, CancellationToken token) =>
        {
            if (!user.IsInRole(CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole) ||
                !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var caller) ||
                !await CanAccessAssetAsync(user, organizationId, id, db, token)) return Results.Forbid();
            if (review.Name is null or { Length: > 128 } || review.Tags is null || review.Approved && review.Rejected)
                return Results.BadRequest();
            var asset = await db.MediaAssets.SingleOrDefaultAsync(a => a.Id == id && a.OrganizationId == organizationId &&
                db.GenAiJobs.Any(j => j.Id == a.GenAiJobId && j.OrganizationId == organizationId && j.ConversationId != null), token);
            if (asset == null) return Results.NotFound();
            asset.LibraryJson = System.Text.Json.JsonSerializer.Serialize(review with { Reviewer = caller, ReviewedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
            return Results.NoContent();
        });
        media.MapGet("/uploads/policy/organization/{organizationId:guid}", async (Guid organizationId,
            ClaimsPrincipal user, CSweetDbContext db, IOptions<MediaAssetStorageOptions> options, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            return Results.Ok(new MediaUploadPolicyResponse(Math.Clamp(options.Value.MaximumFileSizeBytes, 1,
                MediaAssetStorageOptions.AbsoluteMaximumFileSizeBytes)));
        });
        media.MapPost("/uploads/organization/{organizationId:guid}", async (Guid organizationId,
            CreateMediaUploadSessionRequest request, ClaimsPrincipal user, CSweetDbContext db,
            IResumableMediaUploadService uploads, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            try { return Results.Ok(await uploads.CreateAsync(organizationId, request, token)); }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { errorCode = "invalid_upload", message = exception.Message });
            }
        });
        media.MapGet("/uploads/{sessionId:guid}", async (Guid sessionId, Guid organizationId,
            ClaimsPrincipal user, CSweetDbContext db, IResumableMediaUploadService uploads,
            CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            return await uploads.GetAsync(organizationId, sessionId, token) is { } session
                ? Results.Ok(session) : Results.NotFound();
        });
        media.MapPut("/uploads/{sessionId:guid}/chunks/{offset:long}", async (Guid sessionId, long offset,
            Guid organizationId, HttpRequest request, ClaimsPrincipal user, CSweetDbContext db,
            IResumableMediaUploadService uploads, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            if (request.ContentLength is not { } contentLength)
                return Results.BadRequest(new { errorCode = "content_length_required", message = "Each chunk requires Content-Length." });
            try
            {
                return Results.Ok(await uploads.AppendAsync(organizationId, sessionId, offset, contentLength,
                    request.Body, token));
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { errorCode = "invalid_upload_offset", message = exception.Message });
            }
        });
        media.MapPost("/uploads/{sessionId:guid}/complete", async (Guid sessionId, Guid organizationId,
            ClaimsPrincipal user, CSweetDbContext db, IResumableMediaUploadService uploads,
            CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            try { return Results.Ok(await uploads.CompleteAsync(organizationId, sessionId, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { errorCode = "upload_completion_failed", message = exception.Message });
            }
        });
        media.MapDelete("/uploads/{sessionId:guid}", async (Guid sessionId, Guid organizationId,
            ClaimsPrincipal user, CSweetDbContext db, IResumableMediaUploadService uploads,
            CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            await uploads.CancelAsync(organizationId, sessionId, token);
            return Results.NoContent();
        });
        media.MapPost("/organization/{organizationId:guid}", async (Guid organizationId, IFormFile file, ClaimsPrincipal user,
            CSweetDbContext db, IMediaAssetService service, CancellationToken token) =>
        {
            if (!await CanAccessAsync(user, organizationId, db, token)) return Results.Forbid();
            try
            {
                await using var stream = file.OpenReadStream();
                return Results.Ok(await service.SaveUploadAsync(organizationId, file.FileName, file.ContentType, stream, token));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { errorCode = "invalid_media", message = exception.Message });
            }
        });
        media.MapGet("/{id:guid}", async (Guid id, Guid organizationId, ClaimsPrincipal user, CSweetDbContext db,
            IMediaAssetService service, CancellationToken token) =>
        {
            if (!await CanAccessAssetAsync(user, organizationId, id, db, token)) return Results.Forbid();
            return await service.GetAsync(id, organizationId, token) is { } asset ? Results.Ok(asset) : Results.NotFound();
        });
        media.MapGet("/{id:guid}/content", async (Guid id, Guid organizationId, bool? preview, ClaimsPrincipal user,
            CSweetDbContext db, IMediaAssetService service, HttpResponse response, CancellationToken token) =>
        {
            if (!await CanAccessAssetAsync(user, organizationId, id, db, token)) return Results.Forbid();
            if (await service.OpenReadAsync(id, organizationId, token) is not { } mediaFile) return Results.NotFound();
            var asset = mediaFile.Asset;
            var inline = preview == true && MediaAttachmentPolicy.CanPreview(asset.ContentType);
            response.Headers.CacheControl = "private, no-store";
            response.Headers.XContentTypeOptions = "nosniff";
            return Results.Stream(mediaFile.Content, asset.ContentType, inline ? null : asset.FileName,
                enableRangeProcessing: true);
        });
        media.MapDelete("/{id:guid}", async (Guid id, Guid organizationId, ClaimsPrincipal user, CSweetDbContext db,
            IMediaAssetService service, CancellationToken token) =>
        {
            if (!await CanAccessAssetAsync(user, organizationId, id, db, token)) return Results.Forbid();
            await service.DeleteAsync(id, organizationId, token);
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async Task<bool> CanAccessAssetAsync(ClaimsPrincipal user, Guid organizationId, Guid assetId,
        CSweetDbContext db, CancellationToken token)
    {
        if (!await CanAccessAsync(user, organizationId, db, token)) return false;
        var asset = await db.MediaAssets.AsNoTracking()
            .Where(a => a.Id == assetId && a.OrganizationId == organizationId)
            .Select(a => new { a.GenAiJobId, a.WorkstreamId }).SingleOrDefaultAsync(token);
        if (asset == null || !await CanAccessProjectAsync(user, organizationId, asset.WorkstreamId, db, token))
            return false;
        return asset.GenAiJobId is not { } jobId || await CanAccessJobAsync(user, organizationId, jobId, db, token);
    }

    private static async Task<bool> CanAccessJobAsync(ClaimsPrincipal user, Guid organizationId, Guid jobId,
        CSweetDbContext db, CancellationToken token)
    {
        if (!await CanAccessAsync(user, organizationId, db, token)) return false;
        var job = await db.GenAiJobs.AsNoTracking().Where(j => j.OrganizationId == organizationId && j.Id == jobId)
            .Select(j => new { j.ConversationId, j.WorkstreamId }).SingleOrDefaultAsync(token);
        return job != null && await CanAccessProjectAsync(user, organizationId, job.WorkstreamId, db, token) &&
            await CanAccessOriginAsync(user, organizationId, job.ConversationId, db, token);
    }

    private static IQueryable<Guid> AccessibleProjects(CSweetDbContext db, Guid organizationId, Guid caller) =>
        from project in db.Workstreams
        where project.OrganizationId == organizationId && db.CoreOrganizationUsers.Any(u =>
            u.OrganizationId == organizationId && u.ApplicationUserId == caller && u.IsActive &&
            (project.AccountableManagerOrganizationUserId == u.Id ||
             db.WorkstreamSupervisionAssignments.Any(s => s.WorkstreamId == project.Id &&
                 s.SupervisorOrganizationUserId == u.Id && s.EndsAt == null) ||
             db.WorkstreamTeamAssignments.Any(a => a.WorkstreamId == project.Id && a.EndsAt == null &&
                 db.TeamMemberships.Any(m => m.TeamId == a.TeamId && m.OrganizationUserId == u.Id && m.EndedAt == null))))
        select project.Id;

    private static async Task<bool> CanAccessProjectAsync(ClaimsPrincipal user, Guid organizationId, Guid? project,
        CSweetDbContext db, CancellationToken token)
    {
        return project == null || Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var caller) &&
            await AccessibleProjects(db, organizationId, caller).ContainsAsync(project.Value, token);
    }

    private static async Task<bool> CanAccessOriginAsync(ClaimsPrincipal user, Guid organizationId, Guid? chatId,
        CSweetDbContext db, CancellationToken token)
    {
        if (chatId is null) return true;
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return false;
        var projects = AccessibleProjects(db, organizationId, userId);
        return await db.CoreConversations.AnyAsync(c => c.Id == chatId && c.OrganizationId == organizationId &&
                (c.WorkstreamId == null || projects.Contains(c.WorkstreamId.Value)) &&
                c.Participants.Any(p => p.LeftAt == null && db.CoreOrganizationUsers.Any(u =>
                    u.Id == p.OrganizationUserId && u.OrganizationId == organizationId && u.IsActive &&
                    u.ApplicationUserId == userId)), token);
    }

    private static async Task<bool> CanAccessAsync(ClaimsPrincipal principal, Guid organizationId, CSweetDbContext db, CancellationToken token)
    {
        if (principal.IsInRole(CSweet.Infrastructure.Auth.AuthenticationService.AdministratorRole)) return true;
        var value = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(value, out var userId) &&
            await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(x =>
                x.OrganizationId == organizationId && x.ApplicationUserId == userId && x.IsActive, token);
    }
}
