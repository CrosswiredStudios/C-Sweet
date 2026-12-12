using System.Net;
using System.Text.Json;
using CSweet.AI.Providers;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.GenAi;

public sealed class GenAiJobWorker(IServiceScopeFactory scopes, ILogger<GenAiJobWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _workerId = Guid.NewGuid().ToString("N");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await ProcessOneAsync(stoppingToken);
                if (!processed) await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError(exception, "GenAI job worker failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    internal static async Task ResumeAssignmentsAsync(CSweetDbContext db, DateTimeOffset now, CancellationToken token)
    {
        // A completion may race lease surrender. Reconcile the persisted pair even after restart.
        var ready = (from finished in db.GenAiJobs
            join work in db.AgentWorkItems on finished.AssignmentWorkId equals (Guid?)work.Id
            where finished.AssignmentWorkId != null && finished.AgentInstallationId == work.AgentInstallationId &&
                finished.CompletedAt != null && work.Status == AgentWorkStatus.Pending &&
                work.LastError == "runtime.media.wait" && work.AvailableAt > now && work.DeadlineAt > now
            select work).Take(20);
        if (db.Database.IsRelational())
        {
            var ids = ready.Select(x => x.Id);
            await db.AgentWorkItems.Where(x => ids.Contains(x.Id) && x.Status == AgentWorkStatus.Pending &&
                x.LastError == "runtime.media.wait").ExecuteUpdateAsync(s => s.SetProperty(x => x.AvailableAt, now)
                    .SetProperty(x => x.LastError, (string?)null), token);
            return;
        }
        var items = await ready.ToListAsync(token);
        foreach (var work in items)
        {
            work.AvailableAt = now;
            work.LastError = null;
        }
        if (items.Count != 0) await db.SaveChangesAsync(token);
    }

    // Use the same database predicate for selection and the conditional lease update.
    // Running jobs remain pollable while other organizations wait for the local GPU.
    internal static IQueryable<GenAiJob> Runnable(IQueryable<GenAiJob> jobs, DateTimeOffset now) =>
        jobs.Where(job => (job.Status == GenAiJobStatus.Queued || job.Status == GenAiJobStatus.Running) &&
            (!job.LeaseExpiresAt.HasValue || job.LeaseExpiresAt < now) &&
            (job.Status == GenAiJobStatus.Running ||
             job.OperationConfiguration!.ProviderProfile!.ProviderType != GenAiProviderType.ComfyUiLocal ||
             !jobs.Any(other => other.OperationConfiguration!.ProviderProfile!.ProviderType == GenAiProviderType.ComfyUiLocal &&
                (other.Status == GenAiJobStatus.Running ||
                 other.Status == GenAiJobStatus.Queued && other.LeaseOwner != null && other.LeaseExpiresAt >= now))));

    // Serialize the short check-and-claim transaction across all Headquarters workers.
    // A provider call never runs inside the transaction.
    private async Task<int> ClaimAsync(CSweetDbContext db, Guid id, GenAiJobStatus status, CancellationToken token)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock(hashtextextended('csweet.media-claim', 0))", token);
            var now = DateTimeOffset.UtcNow;
            var claimed = await Runnable(db.GenAiJobs, now).Where(x => x.Id == id && x.Status == status)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.LeaseOwner, _workerId)
                    .SetProperty(x => x.LeaseExpiresAt, now.AddMinutes(2)), token);
            await transaction.CommitAsync(token);
            return claimed;
        });
    }

    private async Task<bool> ProcessOneAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var now = DateTimeOffset.UtcNow;
        await ResumeAssignmentsAsync(db, now, token);
        var candidate = await Runnable(db.GenAiJobs.AsNoTracking(),now)
            .OrderBy(x => x.CreatedAt).ThenBy(x=>x.Id).Select(x => new { x.Id, x.Status }).FirstOrDefaultAsync(token);
        if (candidate is null) return false;
        var claimed = await ClaimAsync(db,candidate.Id,candidate.Status,token);
        if (claimed == 0) return true;
        var job = await db.GenAiJobs.Include(x => x.OperationConfiguration)!.ThenInclude(x => x!.ProviderProfile)
            .SingleAsync(x => x.Id == candidate.Id, token);
        var operation = job.OperationConfiguration!;
        var profile = operation.ProviderProfile!;
        var adapter = scope.ServiceProvider.GetServices<IGenAiProviderAdapter>().Single(x => x.ProviderType == profile.ProviderType);
        var secrets = scope.ServiceProvider.GetRequiredService<ILlmProviderSecretStore>();
        var store = scope.ServiceProvider.GetRequiredService<IMediaAssetStore>();
        try
        {
            var request = JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson, JsonOptions)
                ?? throw new GenAiProviderException("genai_request_invalid", "The stored job request could not be read.");
            var local = request.Production?.Local == true;
            if (job.Status == GenAiJobStatus.Queued && !local &&
                (!operation.IsEnabled || !profile.IsEnabled ||
                 request.WorkflowSha256 is { } expected && GenAiJobService.WorkflowDigest(operation) != expected))
                throw new GenAiProviderException("workflow_changed","The selected workflow changed or was disabled. Review the configuration and submit again.");
            var key = local || profile.ApiKeySecretName is null ? null : await secrets.GetAsync(profile.ApiKeySecretName, token);
            if (job.Status == GenAiJobStatus.Queued || local)
            {
                job.Status = GenAiJobStatus.Running;
                job.StartedAt ??= DateTimeOffset.UtcNow;
                job.UpdatedAt = DateTimeOffset.UtcNow;
                job.AttemptCount++;
                await db.SaveChangesAsync(token);

                var inputs = await OpenInputsAsync(db, store, job, request, token);
                try
                {
                    if (local)
                    {
                        var media = inputs.Values.Select(i => new GenAiAdapterOutput(i.FileName, i.ContentType, i.Content)).ToList();
                        await CompleteAsync(db, store, job, media, token);
                        return true;
                    }
                    if (request.Production?.Combine == "extend")
                    {
                        var (id, clip) = inputs.Single();
                        var frame = (await MediaFinisher.ProcessAsync(new([new(Frame:"last")], Local:true),
                            [new(clip.FileName, clip.ContentType, clip.Content)], token)).Single();
                        await clip.Content.DisposeAsync();
                        inputs[id] = new(id, frame.FileName, frame.ContentType, frame.Content);
                    }
                    var submission = await adapter.SubmitAsync(profile, operation, request, inputs, key, token);
                    job.ProviderJobId = submission.ProviderJobId;
                    if (submission.IsComplete) await CompleteAsync(db, store, job, submission.Outputs, token);
                    else
                    {
                        job.UpdatedAt = DateTimeOffset.UtcNow;
                        Wait(job, GenAiJobPolicy.PollInterval(job.OperationType));
                        await db.SaveChangesAsync(token);
                    }
                }
                finally
                {
                    foreach (var input in inputs.Values) await input.Content.DisposeAsync();
                }
            }
            else if (string.IsNullOrWhiteSpace(job.ProviderJobId))
            {
                // The worker stopped between marking the job running and recording the provider's job ID.
                // Resubmitting could run the workflow twice, so report it instead.
                await FailAsync(db, job, "provider_submission_lost",
                    "C-Sweet lost track of this job while submitting it, so it may or may not have run on the provider. Run it again.", token);
            }
            else if (GenAiJobPolicy.IsTimedOut(job, operation, DateTimeOffset.UtcNow))
            {
                try { await adapter.CancelAsync(profile, job.ProviderJobId, key, token); }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    logger.LogInformation(exception, "Could not cancel timed-out GenAI job {JobId} on the provider.", job.Id);
                }
                var limit = GenAiJobPolicy.Timeout(operation);
                await FailAsync(db, job, "provider_timeout",
                    $"The job did not finish within {limit.TotalMinutes:0} minutes. If this workflow needs longer, set \"timeoutSeconds\" in the operation defaults.", token);
            }
            else
            {
                var poll = await adapter.PollAsync(profile, operation, job.ProviderJobId, key, token);
                if (!poll.IsComplete)
                {
                    Wait(job, GenAiJobPolicy.PollInterval(job.OperationType));
                    await db.SaveChangesAsync(token);
                    return true;
                }
                if (poll.Failed) await FailAsync(db, job, poll.ErrorCode ?? "provider_error", poll.ErrorMessage ?? "Provider job failed.", token);
                else await CompleteAsync(db, store, job, poll.Outputs, token);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another worker or a cancellation committed the terminal state and its notification.
            // Never turn a lost race into a second terminal event.
            if (!await db.GenAiJobs.AsNoTracking().AnyAsync(j => j.Id == job.Id && j.CompletedAt != null, token))
                throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
        {
            if (GenAiJobPolicy.IsTransient(exception) && job.AttemptCount < 3)
            {
                logger.LogWarning(exception, "GenAI job {JobId} hit a transient provider failure and will retry.", job.Id);
                await RetryAsync(db, job, token);
            }
            else
            {
                var (code, message) = GenAiJobPolicy.Describe(exception);
                if (exception is GenAiProviderException) logger.LogInformation("GenAI job {JobId} failed: {Code} {Message}", job.Id, code, message);
                else logger.LogWarning(exception, "GenAI job {JobId} failed.", job.Id);
                await FailAsync(db, job, code, message, token);
            }
        }
        return true;
    }

    /// <summary>Opens source media in request order, so <c>{{source_asset_N}}</c> maps to the Nth requested asset.</summary>
    private static async Task<Dictionary<Guid, GenAiAdapterInput>> OpenInputsAsync(CSweetDbContext db, IMediaAssetStore store,
        GenAiJob job, GenAiMediaRequest request, CancellationToken token)
    {
        var ids = (request.SourceAssetIds ?? []).Concat(request.MaskAssetId.HasValue ? [request.MaskAssetId.Value] : []).Distinct().ToList();
        var assets = await db.MediaAssets.AsNoTracking().Where(x => ids.Contains(x.Id) && x.OrganizationId == job.OrganizationId).ToListAsync(token);
        var inputs = new Dictionary<Guid, GenAiAdapterInput>();
        try
        {
            foreach (var id in ids)
            {
                var asset = assets.SingleOrDefault(x => x.Id == id)
                    ?? throw new GenAiProviderException("source_asset_missing", "A source media file for this job no longer exists.");
                if (request.ApprovedReferenceIds?.Contains(asset.Id) == true &&
                    (asset.LibraryJson == null || JsonSerializer.Deserialize<LibraryReview>(asset.LibraryJson,JsonOptions)
                        is not { Approved:true,Rejected:false }))
                    throw new GenAiProviderException("source_asset_missing","A named source is no longer approved.");
                inputs[asset.Id] = new(asset.Id, asset.FileName, asset.ContentType, await store.OpenReadAsync(asset.StorageKey, token));
            }
            return inputs;
        }
        catch
        {
            foreach (var input in inputs.Values) await input.Content.DisposeAsync();
            throw;
        }
    }

    private static async Task RetryAsync(CSweetDbContext db, GenAiJob job, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(job.ProviderJobId))
            job.Status = GenAiJobStatus.Queued;
        else
            job.AttemptCount++;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        Wait(job, TimeSpan.FromSeconds(10));
        AddAudit(db, job, "genai.job.retrying", "GenAI media job will retry after a transient provider failure.");
        await db.SaveChangesAsync(token);
    }

    internal static async Task CompleteAsync(CSweetDbContext db, IMediaAssetStore store, GenAiJob job, IReadOnlyList<GenAiAdapterOutput> outputs, CancellationToken token)
    {
        var originals = outputs;
        try
        {
            if (outputs.Count == 0)
                throw new GenAiProviderException("output_missing", "The provider finished but returned no media files.");
            var persistedStatus = await db.GenAiJobs.AsNoTracking().Where(x => x.Id == job.Id).Select(x => x.Status).SingleAsync(token);
            if (persistedStatus != GenAiJobStatus.Running) return;

            var request = JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson, JsonOptions);
            if (request?.Production is { } plan)
            {
                await ValidateOutputsAsync(outputs, token);
                if (!plan.Local && outputs.Any(x => x.ContentType.StartsWith("video/") !=
                    (job.OperationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing)))
                    throw new GenAiProviderException("provider_invalid_output", "The provider returned a different media kind.");
                if (plan.Combine == "extend")
                {
                    if (outputs.Count != 1) throw new GenAiProviderException("provider_invalid_output", "Expected one continuation.");
                    var original = (await OpenInputsAsync(db, store, job, request, token)).Values.Single();
                    await using var stream = original.Content;
                    outputs = await MediaFinisher.AppendAsync(plan, new(original.FileName, original.ContentType, stream), outputs[0], token);
                }
                else outputs = await MediaFinisher.ProcessAsync(plan, outputs, token);
                if (await db.GenAiJobs.AsNoTracking().AnyAsync(j => j.Id == job.Id && j.CompletedAt != null, token)) return;
            }
            // Validate every file before storing any, so a bad second output never leaves orphaned files behind.
            var accepted = await ValidateOutputsAsync(outputs.Take(4).ToList(), token);
            var provenance = Provenance(job);
            var assets = new List<MediaAsset>(accepted.Count);
            foreach (var (output, contentType) in accepted)
            {
                var saved = await store.SaveAsync(output.FileName, output.Content, token);
                var asset = new MediaAsset
                {
                    Id = Guid.NewGuid(), OrganizationId = job.OrganizationId,
                    CreatingAgentInstallationId = job.AgentInstallationId == GenAiJob.OperatorTestInstallationId ? null : job.AgentInstallationId,
                    GenAiJobId = job.Id, WorkstreamId = job.WorkstreamId, WorkItemId = job.WorkItemId, ProvenanceJson = provenance,
                    Width = output.Width, Height = output.Height, DurationSeconds = output.DurationSeconds,
                    FileName = Path.GetFileName(output.FileName), ContentType = contentType,
                    SizeBytes = saved.SizeBytes, Sha256 = saved.Sha256, StorageKey = saved.StorageKey, CreatedAt = DateTimeOffset.UtcNow
                };
                db.MediaAssets.Add(asset);
                assets.Add(asset);
            }
            job.Revision++;
            job.Status = GenAiJobStatus.Succeeded;
            job.CompletedAt = job.UpdatedAt = DateTimeOffset.UtcNow;
            job.RequestJson = "{}";
            Release(job);
            AddAudit(db, job, "genai.job.succeeded", "GenAI media job completed.");
            await GenAiJobEvents.AddCompletedAsync(db, job, assets, token);
            await db.SaveChangesAsync(token);
        }
        finally
        {
            if (!ReferenceEquals(originals, outputs))
                foreach (var item in originals) await item.Content.DisposeAsync();
            foreach (var output in outputs) await output.Content.DisposeAsync();
        }
    }

    /// <summary>
    /// Normalizes each output's content type and checks its file signature. Throws a non-transient
    /// <see cref="GenAiProviderException"/> naming the file and the fix when an output cannot be stored.
    /// </summary>
    public static async Task<IReadOnlyList<(GenAiAdapterOutput Output, string ContentType)>> ValidateOutputsAsync(
        IReadOnlyList<GenAiAdapterOutput> outputs, CancellationToken token)
    {
        var accepted = new List<(GenAiAdapterOutput, string)>(outputs.Count);
        foreach (var output in outputs)
        {
            string contentType;
            try { contentType = MediaAssetService.NormalizeContentType(output.ContentType); }
            catch (InvalidOperationException)
            {
                throw new GenAiProviderException("provider_unsupported_output",
                    $"The provider produced {output.ContentType} output ({Path.GetFileName(output.FileName)}), which C-Sweet does not store. " +
                    "Supported formats are PNG, JPEG, GIF, WebP, MP4 and WebM. In ComfyUI, set the save node's format to video/h264-mp4 or WebP.");
            }
            if (!contentType.StartsWith("image/", StringComparison.Ordinal) && !contentType.StartsWith("video/", StringComparison.Ordinal))
                throw new GenAiProviderException("provider_unsupported_output",
                    $"The provider produced {contentType} output ({Path.GetFileName(output.FileName)}); generation operations must return images or video.");
            try { await MediaAssetService.ValidateSignatureAsync(output.Content, contentType, token); }
            catch (InvalidOperationException)
            {
                throw new GenAiProviderException("provider_invalid_output",
                    $"The provider labeled {Path.GetFileName(output.FileName)} as {contentType}, but the file content does not match that format.");
            }
            accepted.Add((output, contentType));
        }
        return accepted;
    }

    private static async Task FailAsync(CSweetDbContext db, GenAiJob job, string code, string message, CancellationToken token)
    {
        job.Revision++;
        job.Status = GenAiJobStatus.Failed;
        job.ErrorCode = code.Length > 160 ? code[..160] : code;
        job.ErrorMessage = message.Length > 2048 ? message[..2048] : message;
        job.CompletedAt = job.UpdatedAt = DateTimeOffset.UtcNow;
        job.RequestJson = "{}";
        Release(job);
        AddAudit(db, job, "genai.job.failed", $"GenAI media job failed: {job.ErrorCode}");
        await GenAiJobEvents.AddCompletedAsync(db, job, [], token);
        await db.SaveChangesAsync(token);
    }

    internal static string Provenance(GenAiJob job) => JsonSerializer.Serialize(new
    {
        aiGenerated = true,
        origin = job.AgentInstallationId == GenAiJob.OperatorTestInstallationId ? GenAiJobOrigins.OperatorTest : GenAiJobOrigins.Agent,
        agentInstallationId = job.AgentInstallationId == GenAiJob.OperatorTestInstallationId ? (Guid?)null : job.AgentInstallationId,
        genAiJobId = job.Id,
        operationTypeKey = job.OperationTypeKey,
        operationConfigurationId = job.OperationConfigurationId,
        providerProfileId = job.ProviderProfileId,
        providerJobId = job.ProviderJobId,
        model = job.OperationConfiguration?.ModelId,
        startedAt = job.StartedAt,
        elapsedSeconds = job.StartedAt is { } start ? Math.Max(0,(DateTimeOffset.UtcNow-start).TotalSeconds) : (double?)null,
        recipe = JsonSerializer.Deserialize<GenAiMediaRequest>(job.RequestJson, JsonOptions) is { Production: not null } recipe
            ? new { recipe.SourceAssetIds, recipe.MaskAssetId, recipe.Seed, recipe.Width, recipe.Height, recipe.Production,
                recipe.EstimatedCostUsd, recipe.EstimatedSeconds, recipe.AspectRatio, recipe.DurationSeconds, recipe.EditStrength, recipe.WorkflowSha256, recipe.ApprovedReferenceIds,
                prompt = job.ConversationId != null ? recipe.Prompt : null,
                negativePrompt = job.ConversationId != null ? recipe.NegativePrompt : null } : null,
        promptSha256 = job.PromptHash
    }, JsonOptions);

    /// <summary>Releases the lease but keeps the job out of the queue until <paramref name="delay"/> passes.</summary>
    private static void Wait(GenAiJob job, TimeSpan delay)
    {
        job.LeaseOwner = null;
        job.LeaseExpiresAt = DateTimeOffset.UtcNow.Add(delay);
    }

    private static void Release(GenAiJob job)
    {
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
    }

    private static void AddAudit(CSweetDbContext db, GenAiJob job, string eventType, string summary) =>
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = job.OrganizationId, EventType = eventType,
            EntityType = nameof(GenAiJob), EntityId = job.Id, Summary = summary, CreatedAt = DateTimeOffset.UtcNow
        });
}

/// <summary>Scheduling and failure rules for GenAI jobs, independent of any one provider.</summary>
public static class GenAiJobPolicy
{
    public static readonly TimeSpan DefaultImageTimeout = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultVideoTimeout = TimeSpan.FromMinutes(60);
    public const string GenericFailureMessage = "The GenAI provider could not complete this job.";

    public static TimeSpan PollInterval(GenAiOperationType operationType) =>
        operationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing
            ? TimeSpan.FromSeconds(5)
            : TimeSpan.FromSeconds(2);

    /// <summary>The operation's <c>timeoutSeconds</c> default (30 seconds to 24 hours), else 15 minutes for images and 60 for video.</summary>
    public static TimeSpan Timeout(GenAiOperationConfiguration operation)
    {
        if (!string.IsNullOrWhiteSpace(operation.DefaultsJson))
        {
            try
            {
                using var defaults = JsonDocument.Parse(operation.DefaultsJson);
                if (defaults.RootElement.ValueKind == JsonValueKind.Object &&
                    defaults.RootElement.TryGetProperty("timeoutSeconds", out var value) &&
                    value.TryGetInt32(out var seconds) && seconds is >= 30 and <= 86_400)
                    return TimeSpan.FromSeconds(seconds);
            }
            catch (JsonException) { }
        }
        return operation.OperationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing
            ? DefaultVideoTimeout
            : DefaultImageTimeout;
    }

    public static bool IsTimedOut(GenAiJob job, GenAiOperationConfiguration operation, DateTimeOffset now) =>
        job.StartedAt is { } started && now - started > Timeout(operation);

    /// <summary>Connection problems, timeouts and provider 5xx/408/429 responses retry; everything else is final.</summary>
    public static bool IsTransient(Exception exception) => exception switch
    {
        GenAiProviderException provider => provider.IsTransient,
        HttpRequestException { StatusCode: { } status } => (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests,
        HttpRequestException or IOException or TimeoutException or TaskCanceledException => true,
        _ => false
    };

    /// <summary>The error code and owner-facing message to record for a final failure.</summary>
    public static (string Code, string Message) Describe(Exception exception) => exception switch
    {
        GenAiProviderException provider => (provider.ErrorCode, provider.Message),
        HttpRequestException { StatusCode: { } status } when (int)status is >= 400 and < 500 =>
            ("provider_rejected", $"The provider rejected the request with HTTP {(int)status}."),
        HttpRequestException or IOException or TimeoutException or TaskCanceledException =>
            ("provider_unreachable", "The provider could not be reached after several attempts."),
        _ => ("provider_error", GenericFailureMessage)
    };
}

/// <summary>Writes the media-job completion event in the same transaction as the job's terminal state.</summary>
public static class GenAiJobEvents
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds <c>com.csweet.media-job.completed.v1</c> to the outbox, targeted at the requesting agent. Operator test runs
    /// and jobs without an authorized origin are not announced. Call before <c>SaveChangesAsync</c>.
    /// </summary>
    public static async Task AddCompletedAsync(CSweetDbContext db, GenAiJob job, IReadOnlyList<MediaAsset> assets, CancellationToken token)
    {
        if (job.AgentInstallationId == GenAiJob.OperatorTestInstallationId || (job.WorkstreamId is null && job.ConversationId is null)) return;
        var workstreamId = job.WorkstreamId ?? Guid.Empty;
        var profileKey = await db.Workstreams.AsNoTracking().Where(x => x.Id == workstreamId).Select(x => x.ProfileKey).FirstOrDefaultAsync(token);
        var now = DateTimeOffset.UtcNow;
        var status = job.Status.ToString();
        var context = new W.AgentWorkContext(job.OrganizationId, workstreamId, null, null, job.WorkItemId, null, null, Guid.NewGuid(), null, profileKey);
        var metadata = new
        {
            jobId = job.Id,
            status,
            operationTypeKey = job.OperationTypeKey,
            providerInstallationId = job.ProviderProfileId,
            workItemId = job.WorkItemId,
            errorCode = job.ErrorCode,
            errorMessage = job.ErrorMessage,
            assets = assets.Select(x => new { id = x.Id, fileName = x.FileName, contentType = x.ContentType, size = x.SizeBytes, sha256 = x.Sha256 }).ToList()
        };
        var data = new W.GenericResourceEvent(Guid.NewGuid(), now, context, "MediaJob", job.Id, job.Revision, job.OperationTypeKey,
            status.ToLowerInvariant(), JsonSerializer.SerializeToElement(metadata, JsonOptions));
        db.AgentPlatformEventOutbox.Add(new CSweet.Domain.Core.AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = job.OrganizationId, TargetInstallationId = job.AgentInstallationId,
            EventType = W.WorkstreamEventNames.MediaJobCompletedV1, DataJson = JsonSerializer.Serialize(data, JsonOptions),
            IdempotencyKey = $"{W.WorkstreamEventNames.MediaJobCompletedV1}:{job.Id:N}:{status}",
            Status = CSweet.Domain.Core.AgentPlatformEventOutboxStatus.Pending, NextAttemptAt = now, OccurredAt = now
        });
    }
}
