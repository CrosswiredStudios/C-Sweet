using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.AgentHost.Broker;

/// <summary>
/// Domain-neutral media surface. Operation type keys are data from enabled provider configurations;
/// the broker does not branch on image, video, audio, texture, or model semantics.
/// </summary>
public sealed class GenericMediaCapabilityHandler(CSweetDbContext db, IGenAiJobService jobs, TimeProvider clock)
    : IPlatformCapabilityHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Capabilities =
    [
        W.MediaCapabilityNames.ProviderCatalogReadV1, W.MediaCapabilityNames.JobRequestV1,
        W.MediaCapabilityNames.JobReadV1, W.MediaCapabilityNames.JobCancelV1,
        W.MediaCapabilityNames.AssetReferenceV1
    ];

    public bool CanHandle(string capability) => Capabilities.Contains(capability);

    public async IAsyncEnumerable<CapabilityResult> HandleAsync(AgentSession session, RequestCapability request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(session.BusinessId, out var organizationId) || !Guid.TryParse(session.InstallationId, out var installationId))
        { yield return Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, "The agent identity is invalid."); yield break; }
        CapabilityResult result;
        try
        {
            var canReadChats = session.Grant.RequiredCapabilities.Contains(CommunicationCapabilities.ChatRead);
            object payload = request.Capability switch
            {
                W.MediaCapabilityNames.ProviderCatalogReadV1 => await CatalogAsync(organizationId, installationId, Read<W.ReadMediaProviderCatalogRequest>(request), cancellationToken),
                W.MediaCapabilityNames.JobRequestV1 => await RequestAsync(organizationId, installationId, canReadChats, Read<W.RequestMediaJobRequest>(request), cancellationToken),
                W.MediaCapabilityNames.JobReadV1 => await ReadAsync(organizationId, installationId, canReadChats, Read<W.ReadMediaJobRequest>(request), cancellationToken),
                W.MediaCapabilityNames.JobCancelV1 => await CancelAsync(organizationId, installationId, canReadChats, Read<W.CancelMediaJobRequest>(request), cancellationToken),
                W.MediaCapabilityNames.AssetReferenceV1 => await ReferenceAsync(organizationId, installationId, canReadChats, Read<W.ReferenceMediaAssetRequest>(request), cancellationToken),
                _ => throw new KeyNotFoundException("The media capability is unavailable.")
            };
            result = Success(request.RequestId, payload);
        }
        catch (JsonException exception) { result = Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed, exception.Message); }
        catch (ArgumentException exception) { result = Failure(request.RequestId, PlatformCapabilityErrorCode.ValidationFailed, exception.Message); }
        catch (UnauthorizedAccessException exception) { result = Failure(request.RequestId, PlatformCapabilityErrorCode.Denied, exception.Message); }
        catch (KeyNotFoundException exception) { result = Failure(request.RequestId, PlatformCapabilityErrorCode.NotFound, exception.Message); }
        catch (InvalidOperationException exception) { result = Failure(request.RequestId, PlatformCapabilityErrorCode.Conflict, exception.Message); }
        yield return result;
    }

    private async Task<IReadOnlyList<W.MediaProviderSummary>> CatalogAsync(Guid organizationId, Guid installationId, W.ReadMediaProviderCatalogRequest request, CancellationToken token)
    {
        var operations = await db.GenAiOperationConfigurations.AsNoTracking().Include(x => x.ProviderProfile)
            .Where(x => x.IsEnabled && x.ProviderProfile != null && x.ProviderProfile.IsEnabled && x.OperationTypeKey != "")
            .ToListAsync(token);
        var defaults = (await db.GenAiOperationDefaults.AsNoTracking()
            .Select(x => x.OperationConfigurationId).ToListAsync(token)).ToHashSet();
        // Only aggregate timings from this installation. Do not expose another employee's jobs or charges.
        var timings = await db.GenAiJobs.AsNoTracking().Where(j => j.OrganizationId == organizationId &&
            j.AgentInstallationId == installationId && j.Status == GenAiJobStatus.Succeeded &&
            j.StartedAt != null && j.CompletedAt != null && j.ProviderJobId != null)
            .OrderByDescending(j => j.CompletedAt).Take(80)
            .Select(j => new { j.OperationConfigurationId, j.StartedAt, j.CompletedAt }).ToListAsync(token);
        var seconds = timings.GroupBy(x => x.OperationConfigurationId).ToDictionary(g => g.Key, g =>
        {
            var samples = g.Select(x => (x.CompletedAt!.Value - x.StartedAt!.Value).TotalSeconds)
                .Where(x => x is > 0 and <= 86400).Take(15).Order().ToArray();
            return samples.Length < 3 ? (int?)null : (int)Math.Ceiling(samples[samples.Length/2]);
        });
        return operations.GroupBy(x => x.ProviderProfileId).Select(group =>
        {
            var profile = group.First().ProviderProfile!;
            var keys = group.Select(x => x.OperationTypeKey).Distinct(StringComparer.Ordinal).OrderBy(x => x).ToList();
            var schemas = group.GroupBy(x => x.OperationTypeKey)
                .ToDictionary(g => g.Key,g => ParseSchema(g.OrderByDescending(x => defaults.Contains(x.Id))
                    .ThenBy(x => x.Id).First().DefaultsJson));
            schemas["media.production.v1"] = JsonSerializer.SerializeToElement(new
            {
                localProvider = profile.ProviderType == GenAiProviderType.ComfyUiLocal,
                maxVariants = profile.ProviderType == GenAiProviderType.ComfyUiLocal ? 4 : 1,
                titleBands = true,
                videoMotion = true,
                timedCaptions = true,
                captionBottomInset = true,
                motionOperations = group.Where(o=>profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.TemplateJson!=null && o.TemplateJson.Contains("MiniMaxH3ImageToVideo",StringComparison.Ordinal) &&
                    o.TemplateJson.Contains("CreateVideo",StringComparison.Ordinal)).Select(o=>o.Id).ToArray(),
                sequenceOperations = group.Where(o=>profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.OperationType==GenAiOperationType.VideoGeneration && o.TemplateJson != null &&
                    o.TemplateJson.Contains("{{prompt}}",StringComparison.Ordinal) &&
                    o.TemplateJson.Contains("{{duration}}",StringComparison.Ordinal) &&
                    o.TemplateJson.Contains("{{seed}}",StringComparison.Ordinal)).Select(o=>o.Id).ToArray(),
                imageTools = profile.ProviderType == GenAiProviderType.ComfyUiLocal,
                characterSwapOperations = group.Where(o => profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.OperationType == GenAiOperationType.ImageEditing && ReferenceWorkflow.IsSwap(o.TemplateJson)).Select(o=>o.Id).ToArray(),
                poseContact = profile.ProviderType == GenAiProviderType.ComfyUiLocal,
                controlOperations = group.Where(o => profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.OperationType is GenAiOperationType.ImageEditing or GenAiOperationType.VideoEditing &&
                    ReferenceWorkflow.IsControl(o.TemplateJson, o.OperationType == GenAiOperationType.VideoEditing, o.OutputSelector))
                    .Select(o => o.Id).ToArray(),
                referenceVideoOperations = group.Where(o => profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.OperationType == GenAiOperationType.VideoEditing && ReferenceWorkflow.IsVideo(o.TemplateJson)).Select(o=>o.Id).ToArray(),
                referenceOperations = group.Where(o=>profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    o.OperationType==GenAiOperationType.ImageEditing && o.TemplateJson != null &&
                    o.TemplateJson.Contains("MiniMaxH3ImageConditioning",StringComparison.Ordinal) &&
                    o.TemplateJson.Contains("images.image_1",StringComparison.Ordinal) && !ReferenceWorkflow.IsSwap(o.TemplateJson) &&
                    o.TemplateJson.Contains("{{source_asset_0}}",StringComparison.Ordinal)).Select(o=>o.Id).ToArray(),
                renderEstimates = group.Select(op => RenderEstimate(op,seconds.GetValueOrDefault(op.Id))).ToArray(),
                continuousOperations = group.Where(op => profile.ProviderType == GenAiProviderType.ComfyUiLocal &&
                    op.OperationType == GenAiOperationType.VideoGeneration &&
                    op.TemplateJson?.Contains("MiniMaxH3ImageToVideo",StringComparison.Ordinal) == true &&
                    op.TemplateJson.Contains("CreateVideo", StringComparison.Ordinal)).Select(op=>op.Id).ToArray(),
                maxOutputs = 4
            });
            return new W.MediaProviderSummary(profile.Id, $"core.media-provider.{profile.ProviderType.ToString().ToLowerInvariant()}",
                "1.0.0", keys, JsonSerializer.SerializeToElement(schemas), request.OperationTypeKeys is not { Count: > 0 } ||
                    request.OperationTypeKeys.All(key => keys.Contains(key, StringComparer.Ordinal)))
            {
                Operations = group.OrderBy(x => x.Id).Select(x => new W.MediaProviderOperation(
                    x.Id, x.Name, x.OperationTypeKey, defaults.Contains(x.Id))).ToArray()
            };
        }).Where(x => x.Eligible).ToList();
    }

    private async Task<W.MediaJob> RequestAsync(Guid organizationId, Guid installationId, bool canReadChats, W.RequestMediaJobRequest request, CancellationToken token)
    {
        var origin = request.Origin;
        if (origin?.ConversationId != null && !canReadChats)
            throw new UnauthorizedAccessException("Reading the originating conversation requires chat access.");
        Guid? project = request.WorkstreamId == Guid.Empty ? null : request.WorkstreamId;
        if (project.HasValue) await RequireWorkstreamAccessAsync(organizationId, installationId, project.Value, token);
        if (request.WorkItemId is { } item && (project is null || !await (
            from task in db.CoreWorkTasks join board in db.WorkBoards on task.BoardId equals (Guid?)board.Id
            where task.Id == item && task.OrganizationId == organizationId && board.OrganizationId == organizationId &&
                board.WorkstreamId == project select task.Id).AnyAsync(token)))
            throw new UnauthorizedAccessException("The item does not belong to this project.");
        if (origin?.ConversationId is { } chat && origin.MessageId is { } message && origin.AssignmentWorkId is null)
            await RequireConversationAsync(organizationId, installationId, chat, message, origin.DelegationId, project, token);
        else if (project is null || origin?.ConversationId != null || origin?.MessageId != null || origin?.DelegationId != null)
            throw new UnauthorizedAccessException("An authorized project or conversation message is required.");
        if (origin?.AssignmentWorkId is { } work && !await db.AgentWorkItems.AnyAsync(x => x.Id == work &&
            x.AgentInstallationId == installationId && x.OrganizationId == organizationId.ToString() &&
            x.Status == AgentWorkStatus.Leased && x.SourceType == "WorkStageExecution" && x.Name == "work.execution.run", token))
            throw new UnauthorizedAccessException("The assignment is no longer leased.");
        if (string.IsNullOrWhiteSpace(request.OperationTypeKey) || request.Input.ValueKind != JsonValueKind.Object ||
            request.Configuration.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("A media request requires an operation type key, object input/configuration, and idempotency key.");
        var operationId = request.Configuration.TryGetProperty("operationConfigurationId", out var configuredId) &&
                          configuredId.TryGetGuid(out var id) ? id : (Guid?)null;
        var query = db.GenAiOperationConfigurations.AsNoTracking().Include(x => x.ProviderProfile).Where(x =>
            x.ProviderProfileId == request.ProviderInstallationId && x.OperationTypeKey == request.OperationTypeKey &&
            x.IsEnabled && x.ProviderProfile != null && x.ProviderProfile.IsEnabled);
        if (operationId.HasValue) query = query.Where(x => x.Id == operationId.Value);
        var configured = await query.ToListAsync(token);
        if (configured.Count > 1 && !operationId.HasValue)
        {
            var defaults = await db.GenAiOperationDefaults.AsNoTracking().Select(x => x.OperationConfigurationId).ToListAsync(token);
            var preferred = configured.Where(x => defaults.Contains(x.Id)).ToList();
            if (preferred.Count == 1) configured = preferred;
        }
        if (configured.Count != 1) throw new InvalidOperationException(configured.Count == 0
            ? "The selected provider does not offer that operation type key."
            : "Select one exact provider operation configuration.");
        var input = request.Input.Deserialize<GenAiMediaRequest>(JsonOptions)
            ?? throw new ArgumentException("The media input does not match the selected provider schema.");
        var sources = (input.SourceAssetIds ?? []).Concat(input.MaskAssetId is { } mask ? [mask] : []).Distinct().ToArray();
        if (sources.Length > 0)
        {
            var allowed = db.MediaAssets.AsNoTracking().Where(x => x.OrganizationId == organizationId && sources.Contains(x.Id));
            if (origin?.ConversationId is { } conversation)
            {
                // A local derivative of this exact message's own completed output can precede delivery.
                // Never carry this permission to a different message, delegated task or external provider.
                var derivative = project == null && input.Production is { Local:true, LocalOnly:true } &&
                    request.OperationTypeKey == W.MediaOperationTypeKeys.VideoEditV1 && sources.Length == 1 &&
                    input.MaskAssetId == null;
                allowed = allowed.Where(x => (derivative && x.WorkstreamId == null && x.CreatingAgentInstallationId == installationId &&
                    x.ContentType == "video/mp4" && x.Sha256.Length == 64 && x.SizeBytes > 0 &&
                    db.GenAiJobs.Any(j=>j.Id == x.GenAiJobId && j.OrganizationId == organizationId &&
                        j.WorkstreamId == null && j.AgentInstallationId == installationId && j.ConversationId == conversation &&
                        j.MessageId == origin.MessageId && j.DelegationId == origin.DelegationId && j.Status == GenAiJobStatus.Succeeded))
                    || db.ConversationMessageAttachments.Any(a => a.ConversationId == conversation &&
                    a.MediaAssetId == x.Id && a.OrganizationId == organizationId && a.Sha256 == x.Sha256 &&
                    a.SizeBytes == x.SizeBytes && a.ContentType == x.ContentType &&
                    db.CoreConversationMessages.Any(m => m.Id == a.MessageId && m.ConversationId == conversation &&
                        db.CoreConversationMessages.Any(current => current.Id == origin.MessageId &&
                            current.ConversationId == conversation && current.Sequence >= m.Sequence))));
            }
            else allowed = allowed.Where(x => x.WorkstreamId == project &&
                !db.GenAiJobs.Any(j => j.Id == x.GenAiJobId && j.ConversationId != null));
            if (await allowed.CountAsync(token) != sources.Length)
                throw new UnauthorizedAccessException("The source is unavailable in this conversation or project.");
        }
        if (input.ApprovedReferenceIds is { Count: > 0 } named)
        {
            if (origin?.ConversationId == null || named.Count > 8 || named.Except(input.SourceAssetIds ?? []).Any())
                throw new UnauthorizedAccessException("Invalid reference selection.");
            var reviews = await db.MediaAssets.AsNoTracking().Where(a => a.OrganizationId == organizationId &&
                a.CreatingAgentInstallationId == installationId && named.Contains(a.Id)).Select(a=>a.LibraryJson).ToListAsync(token);
            if (reviews.Count != named.Count || reviews.Any(x => x == null ||
                JsonSerializer.Deserialize<LibraryReview>(x, JsonOptions) is not { Approved:true, Rejected:false }))
                throw new UnauthorizedAccessException("One of these references is no longer approved.");
        }
        input = input with { OperationConfigurationId = configured[0].Id, IdempotencyKey = request.IdempotencyKey };
        // Scope is recorded at creation: updating the job afterwards raced the worker, which could store
        // outputs without their project or hit a revision conflict.
        var response = await jobs.StartAsync(organizationId, installationId, configured[0].OperationType, input, token,
            new GenAiJobScope(project, request.WorkItemId, origin?.ConversationId, origin?.MessageId,
                origin?.DelegationId, origin?.AssignmentWorkId));
        var job = await db.GenAiJobs.AsNoTracking().SingleAsync(x => x.Id == response.Id, token);
        return await MapAsync(job, token);
    }

    private async Task<object> ReadAsync(Guid organizationId, Guid installationId, bool canReadChats, W.ReadMediaJobRequest request, CancellationToken token)
    {
        var query = db.GenAiJobs.AsNoTracking().Where(x => x.OrganizationId == organizationId && x.AgentInstallationId == installationId);
        if (!canReadChats) query = query.Where(x => x.ConversationId == null);
        if (request.IdempotencyKey is { Length: > 0 } key) query = query.Where(x => x.IdempotencyKey == key);
        if (request.PendingDelivery)
        {
            var actor = await db.CoreOrganizationUsers.Where(x => x.OrganizationId == organizationId &&
                x.AgentInstallationId == installationId && x.IsActive).Select(x => x.Id).SingleAsync(token);
            var prefix = $"communication-message:{actor:N}:media-result:";
            query = query.Where(x => x.ConversationId != null && x.CompletedAt != null &&
                !db.CoreConversationMessages.Any(m => m.ConversationId == x.ConversationId &&
                    m.SenderOrganizationUserId == actor && m.IdempotencyKey == prefix + x.Id.ToString()));
        }
        if (request.JobId.HasValue) query = query.Where(x => x.Id == request.JobId);
        if (request.WorkstreamId.HasValue)
        {
            await RequireWorkstreamAccessAsync(organizationId, installationId, request.WorkstreamId.Value, token);
            query = query.Where(x => x.WorkstreamId == request.WorkstreamId);
        }
        var records = await query.OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(token);
        var result = new List<W.MediaJob>();
        foreach (var job in records)
        {
            try
            {
                if (job.WorkstreamId is { } project)
                    await RequireWorkstreamAccessAsync(organizationId, installationId, project, token);
                if (job.ConversationId is { } chat && job.MessageId is { } message)
                    await RequireConversationAsync(organizationId, installationId, chat, message, job.DelegationId, job.WorkstreamId, token);
                result.Add(await MapAsync(job, token));
            }
            catch (UnauthorizedAccessException) when (!request.JobId.HasValue) { }
            catch (KeyNotFoundException) when (!request.JobId.HasValue) { }
        }
        // The SDK exposes job reads as JSON. Enrich bounded discovery only after the
        // same project, membership and installation checks as individual job reads.
        if (request.JobId.HasValue || request.PendingDelivery || request.IdempotencyKey != null) return result;
        var visible = result.Where(j => j.Origin?.ConversationId != null && j.Status == "Succeeded")
            .SelectMany(j => j.Assets).Select(a => a.Id).Distinct().ToArray();
        if (visible.Length == 0) return result;
        var reviews = await db.MediaAssets.AsNoTracking().Where(a => a.OrganizationId == organizationId &&
            a.CreatingAgentInstallationId == installationId && visible.Contains(a.Id) && a.LibraryJson != null)
            .Select(a => new { a.Id,a.LibraryJson }).ToListAsync(token);
        var approved = reviews.ToDictionary(a=>a.Id,a=>JsonSerializer.Deserialize<LibraryReview>(a.LibraryJson!,JsonOptions));
        var jobsWithNames = JsonSerializer.SerializeToNode(result,JsonOptions)!.AsArray();
        foreach (var row in jobsWithNames)
            foreach (var asset in row!["assets"]!.AsArray())
                if (approved.GetValueOrDefault(asset!["id"]!.GetValue<Guid>()) is { Approved:true, Rejected:false } review)
                    asset["approvedName"] = review.Name;
        return jobsWithNames;
    }

    private async Task<W.MediaJob> CancelAsync(Guid organizationId, Guid installationId, bool canReadChats, W.CancelMediaJobRequest request, CancellationToken token)
    {
        var record = await db.GenAiJobs.SingleOrDefaultAsync(x => x.Id == request.JobId && x.OrganizationId == organizationId &&
            x.AgentInstallationId == installationId, token) ?? throw new KeyNotFoundException("The media job was not found.");
        if (record.WorkstreamId is { } project)
            await RequireWorkstreamAccessAsync(organizationId, installationId, project, token);
        if (record.ConversationId is { } chat)
        {
            if (!canReadChats || record.MessageId is not Guid message)
                throw new UnauthorizedAccessException("The originating conversation is unavailable.");
            await RequireConversationAsync(organizationId, installationId, chat, message, record.DelegationId, record.WorkstreamId, token);
        }
        if (string.IsNullOrWhiteSpace(request.Reason) || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("Cancellation requires a reason and idempotency key.");
        if (record.Status == GenAiJobStatus.Canceled) return await MapAsync(record, token);
        if (record.Revision != request.ExpectedRevision || record.CompletedAt.HasValue)
            throw new InvalidOperationException("The media job changed before cancellation.");
        var reason = request.Reason.Trim();
        record.ErrorMessage = $"Canceled: {reason[..Math.Min(2000, reason.Length)]}";
        await jobs.CancelAsync(record.Id, organizationId, installationId, token);
        return await MapAsync(record, token);
    }

    private async Task<W.MediaAssetReference> ReferenceAsync(Guid organizationId, Guid installationId,
        bool canReadChats, W.ReferenceMediaAssetRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.PurposeTypeKey)) throw new ArgumentException("A media reference purpose type key is required.");
        var asset = await db.MediaAssets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.AssetId &&
            x.OrganizationId == organizationId && x.WorkstreamId == (request.WorkstreamId == Guid.Empty ? null : request.WorkstreamId), token)
            ?? throw new KeyNotFoundException("The media asset was not found.");
        if (request.WorkstreamId == Guid.Empty)
        {
            if (!canReadChats || request.PurposeTypeKey != "media.visual-review.v1" ||
                asset.CreatingAgentInstallationId != installationId)
                throw new UnauthorizedAccessException("A conversation review requires the producing installation.");
            var source = await db.GenAiJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == asset.GenAiJobId &&
                j.OrganizationId == organizationId && j.AgentInstallationId == installationId && j.WorkstreamId == null &&
                j.Status == GenAiJobStatus.Succeeded, token);
            if (source?.ConversationId is not Guid chat || source.MessageId is not Guid message)
                throw new UnauthorizedAccessException("The originating request is unavailable.");
            await RequireConversationAsync(organizationId, installationId, chat, message, source.DelegationId, null, token);
        }
        else
        {
            await RequireWorkstreamAccessAsync(organizationId, installationId, request.WorkstreamId, token);
            if (await db.GenAiJobs.AnyAsync(j => j.Id == asset.GenAiJobId && j.ConversationId != null, token))
                throw new UnauthorizedAccessException("Private conversation results cannot become project references.");
        }
        var secret = RandomNumberGenerator.GetBytes(32); var now = clock.GetUtcNow();
        var grant = new MediaAssetReferenceGrantRecord { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = installationId, WorkstreamId = request.WorkstreamId, AssetId = asset.Id,
            PurposeTypeKey = request.PurposeTypeKey, SecretHash = Convert.ToHexString(SHA256.HashData(secret)).ToLowerInvariant(),
            CreatedAt = now, ExpiresAt = now.AddMinutes(15) };
        db.MediaAssetReferenceGrants.Add(grant); await db.SaveChangesAsync(token);
        var opaque = $"csweet-media-ref.v1.{grant.Id:N}.{Convert.ToBase64String(secret).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
        return new W.MediaAssetReference(asset.Id, request.WorkstreamId, request.PurposeTypeKey, asset.ContentType,
            asset.Sha256, asset.SizeBytes, opaque, grant.ExpiresAt);
    }

    private async Task RequireConversationAsync(Guid organization, Guid installation, Guid chat, Guid message,
        Guid? delegation, Guid? project, CancellationToken token)
    {
        var actor = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organization &&
            x.AgentInstallationId == installation && x.IsActive).Select(x => x.Id).SingleOrDefaultAsync(token);
        if (actor == Guid.Empty || !await db.CoreConversations.AnyAsync(c => c.Id == chat && c.OrganizationId == organization &&
            c.ArchivedAt == null && (c.WorkstreamId == null || c.WorkstreamId == project) &&
            c.Participants.Any(p => p.OrganizationUserId == actor && p.LeftAt == null) &&
            c.Messages.Any(m => m.Id == message && m.SenderOrganizationUserId != actor), token))
            throw new UnauthorizedAccessException("The conversation is unavailable.");
        if (delegation is { } id && !await db.TrackedDelegations.AnyAsync(d => d.Id == id &&
            d.OrganizationId == organization && d.RecipientId == actor && d.RecipientConversationId == chat &&
            d.ExecutionMessageId == message, token))
            throw new UnauthorizedAccessException("The delegation is unavailable.");
    }

    private async Task RequireWorkstreamAccessAsync(Guid organizationId, Guid installationId, Guid workstreamId, CancellationToken token)
    {
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.AgentInstallationId == installationId && x.IsActive, token) ?? throw new UnauthorizedAccessException("The agent is not active.");
        var workstream = await db.Workstreams.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workstreamId && x.OrganizationId == organizationId, token)
            ?? throw new KeyNotFoundException("The Workstream was not found.");
        var teamIds = await db.WorkstreamTeamAssignments.AsNoTracking().Where(x => x.WorkstreamId == workstreamId && x.EndsAt == null)
            .Select(x => x.TeamId).ToListAsync(token);
        var authorized = workstream.AccountableManagerOrganizationUserId == actor.Id ||
            await db.WorkstreamSupervisionAssignments.AsNoTracking().AnyAsync(x => x.WorkstreamId == workstreamId && x.SupervisorOrganizationUserId == actor.Id && x.EndsAt == null, token) ||
            await db.TeamMemberships.AsNoTracking().AnyAsync(x => teamIds.Contains(x.TeamId) && x.OrganizationUserId == actor.Id && x.EndedAt == null, token);
        if (!authorized) throw new UnauthorizedAccessException("The agent is not assigned to or supervising this Workstream.");
    }

    private async Task<W.MediaJob> MapAsync(GenAiJob job, CancellationToken token)
    {
        var assets = await db.MediaAssets.AsNoTracking().Where(x => x.GenAiJobId == job.Id).OrderBy(x => x.CreatedAt).ToListAsync(token);
        return new W.MediaJob(job.Id, job.WorkstreamId ?? Guid.Empty, job.WorkItemId, job.ProviderProfileId,
            job.OperationTypeKey, job.Status.ToString(), assets.Select(x => new W.MediaJobAsset(x.Id, x.FileName,
                x.ContentType, x.SizeBytes, x.Sha256, x.Width, x.Height, x.DurationSeconds)).ToList(),
            job.ErrorCode, job.ErrorMessage, job.Revision, job.CreatedAt, job.UpdatedAt)
        {
            Origin = job.ConversationId == null && job.AssignmentWorkId == null ? null :
                new(job.ConversationId, job.MessageId, job.DelegationId, job.AssignmentWorkId),
            OperationConfigurationId = job.OperationConfigurationId
        };
    }

    private static object RenderEstimate(GenAiOperationConfiguration operation, int? observedSeconds)
    {
        var defaults = ParseSchema(operation.DefaultsJson);
        var policy = defaults.ValueKind == JsonValueKind.Object && defaults.TryGetProperty("mediaPolicy",out var p) &&
            p.ValueKind == JsonValueKind.Object ? p : default;
        decimal? Read(string name, decimal max) => policy.ValueKind == JsonValueKind.Object &&
            policy.TryGetProperty(name,out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetDecimal(out var value) && value >= 0 && value <= max ? value : null;
        return new { id=operation.Id, usdPerRender=Read("usdPerRender",1000000),
            secondsPerRender=Read("secondsPerRender",86400), observedJobSeconds=observedSeconds,
            maxRenders=Read("maxRenders",12) ?? 6 };
    }

    private static JsonElement ParseSchema(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return JsonSerializer.SerializeToElement(new { type = "object" });
        try { return JsonDocument.Parse(value).RootElement.Clone(); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(new { type = "object" }); }
    }
    private static T Read<T>(RequestCapability request) => JsonSerializer.Deserialize<T>(request.Payload.Span, JsonOptions)
        ?? throw new JsonException("The media payload is empty.");
    private static CapabilityResult Success<T>(string requestId, T value) => new() { RequestId = requestId,
        Succeeded = true, ContentType = "application/json", Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions)) };
    private static CapabilityResult Failure(string requestId, PlatformCapabilityErrorCode code, string error) => new() {
        RequestId = requestId, Succeeded = false, ContentType = "application/json", Error = error,
        Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(new { isError = true, code = code.ToString(), error }, JsonOptions)) };
}
