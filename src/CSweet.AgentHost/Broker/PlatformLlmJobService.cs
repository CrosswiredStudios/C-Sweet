using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using AgentWorkKind = CSweet.Domain.Setup.AgentWorkKind;

namespace CSweet.AgentHost.Broker;

public sealed class PlatformLlmJobOptions
{
    public const string SectionName = "CSweet:Llm:Queue";
    public int MaximumQueuedRequests { get; set; } = 256;
    /// <summary>
    /// Optional wall-clock cap on a single generation. Zero (the default) means no limit: long generations,
    /// such as large outputs from local models, are legitimate. Provider silence is bounded separately;
    /// an unpolled request is cancelled after 60 seconds, and leases, cancellation and shutdown still apply.
    /// </summary>
    public int GenerationTimeoutSeconds { get; set; }
    /// <summary>Maximum wait for a provider stream update, including the first. Zero disables the silence limit.</summary>
    public int ProviderSilenceTimeoutSeconds { get; set; } = 300;
    /// <summary>Maximum serialized inference bytes; zero disables this limit.</summary>
    public int MaximumRequestBytes { get; set; }
    /// <summary>Optional message count limit; zero lets model capacity govern context.</summary>
    public int MaximumMessageCount { get; set; }
    /// <summary>Maximum message characters; zero disables this limit.</summary>
    public int MaximumMessageCharacters { get; set; }
    public int MaximumToolCount { get; set; } = 256;
}

public interface IPlatformLlmJobExecutor
{
    IAsyncEnumerable<CapabilityResult> ExecuteAsync(AgentSession session, RequestCapability request, CancellationToken token);
}

public sealed class PlatformLlmJobExecutor(PlatformLlmCapabilityHandler handler) : IPlatformLlmJobExecutor
{
    public IAsyncEnumerable<CapabilityResult> ExecuteAsync(AgentSession session, RequestCapability request, CancellationToken token) =>
        handler.StreamAsync(session, request, token, providerSlotAcquired: true);
}

/// <summary>Short authenticated polling keeps buffered Office broker calls out of the inference lifetime.</summary>
public sealed class PlatformLlmJobService(IServiceScopeFactory scopes, PlatformLlmJobOptions options,
    TimeProvider clock, ILogger<PlatformLlmJobService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Job> jobs = new();
    private readonly ConcurrentDictionary<Guid, ProviderInferenceGate> providers = new();
    private readonly SemaphoreSlim budgetGate = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> runtimeAccounted = new();
    private CancellationToken shutdown;
    private const string OrphanedJobMessage = "AgentHost restarted before this inference finished; the owning work retries through its durable lease.";
    private const string ShutdownJobMessage = "AgentHost stopped before this inference finished; retry the pending work from its retained state.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<IDisposable> AcquireProviderAsync(Guid provider, CancellationToken token, bool delivery = false)
    {
        int capacity;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            capacity = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.Id == provider)
                .Select(x => (int?)x.MaximumConcurrentRequests).SingleOrDefaultAsync(token)
                ?? throw new InvalidOperationException("The selected LLM provider is unavailable.");
        }
        var gate = providers.GetOrAdd(provider, _ => new(capacity, options.MaximumQueuedRequests));
        gate.UpdateCapacity(capacity);
        return await gate.AcquireAsync(delivery, token);
    }

    // Reuse the job maintenance pass so a capacity increase wakes already queued requests,
    // including legacy streaming callers, without a new request or an AgentHost restart.
    internal async Task RefreshProviderCapacitiesAsync(CancellationToken token)
    {
        var ids = providers.Keys.ToArray();
        if (ids.Length == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var profiles = await db.LlmProviderProfiles.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.MaximumConcurrentRequests }).ToListAsync(token);
        foreach (var profile in profiles)
            if (providers.TryGetValue(profile.Id, out var gate)) gate.UpdateCapacity(profile.MaximumConcurrentRequests);
    }

    internal sealed class Job
    {
        public required Guid Id { get; init; }
        public required AgentSession Session { get; init; }
        public required Guid WorkId { get; init; }
        public required int Attempt { get; init; }
        public required string LeaseToken { get; init; }
        public required string Key { get; init; }
        public required string Hash { get; init; }
        public required Guid Provider { get; init; }
        public required RequestCapability Request { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public bool IsDelivery { get; init; }
        public DateTimeOffset WorkDeadline { get; set; }
        public DateTimeOffset LastPoll { get; set; }
        public DateTimeOffset AccountedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public string State { get; set; } = "Received";
        public string? Error { get; set; }
        public string? FailureCode { get; set; }
        public bool Retryable { get; set; }
        public PlatformLlmResultBuffer Results { get; } = new();
        public CancellationTokenSource Cancellation { get; } = new();
        public CancellationTokenSource InfrastructureCancellation { get; } = new();
        public Task? Execution { get; set; }
        public object Sync { get; } = new();
    }

    public async Task<Guid> StartAsync(AgentSession session, Guid workId, int attempt, string leaseToken,
        string key, JsonElement arguments, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("An inference request key is required.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(arguments);
        if (options.MaximumRequestBytes > 0 && bytes.Length > options.MaximumRequestBytes)
            throw new ArgumentException($"The inference payload exceeds the configured {options.MaximumRequestBytes}-byte limit.");
        var provider = arguments.GetProperty("providerProfileId").GetGuid();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        await budgetGate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AgentWorkInbox>().ReadDeadlineAsync(
                Persisted(session), workId, attempt, leaseToken, token);
            // Priority is derived from authenticated durable work, never caller telemetry.
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var work = await db.AgentWorkItems.SingleAsync(x => x.Id == workId, token);
            var existing = jobs.Values.SingleOrDefault(x => x.Session.RuntimeInstanceId == session.RuntimeInstanceId && x.Key == key);
            if (existing is not null)
            {
                if (existing.Hash != hash || existing.WorkId != workId || existing.Attempt != attempt)
                    throw new InvalidOperationException("The inference key belongs to a different request.");
                return existing.Id;
            }
            var capacity = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.Id == provider)
                .Select(x => (int?)x.MaximumConcurrentRequests).SingleOrDefaultAsync(token)
                ?? throw new InvalidOperationException("The selected LLM provider is unavailable.");
            if (jobs.Values.Count(x => x.Provider == provider && x.FinishedAt is null) >= (long)options.MaximumQueuedRequests + capacity ||
                jobs.Values.Any(x => x.WorkId == workId && x.FinishedAt is null))
                throw new InvalidOperationException("The inference queue is full or this work already has an active request.");
            var now = clock.GetUtcNow();
            var job = new Job { Id = Guid.NewGuid(), Session = session, WorkId = workId, Attempt = attempt,
                LeaseToken = leaseToken, Key = key, Hash = hash, Provider = provider, CreatedAt = now,
                LastPoll = now, AccountedAt = now, WorkDeadline = work.DeadlineAt,
                IsDelivery = work.Kind == AgentWorkKind.Capability && work.SourceType == "WorkStageExecution" ||
                    work.Kind == AgentWorkKind.Event && (
                        work.SourceType == "agent-coordination" && work.Name == AgentCoordinationEvents.TurnRequested ||
                        work.SourceType == "platform-event" && work.Name == CSweet.WorkManagement.Contracts.PersonalTodoEvents.Available),
                Request = new() { RequestId = Guid.NewGuid().ToString("N"), Capability = PlatformCapabilities.LlmChatStream,
                    Payload = JsonPayload.From(bytes) } };
            jobs[job.Id] = job;
            job.Execution = RunAsync(job);
            return job.Id;
        }
        finally { budgetGate.Release(); }
    }

    public async Task<object> ReadAsync(AgentSession session, Guid id, int after, CancellationToken token)
    {
        if (after < 0) throw new ArgumentException("Invalid inference cursor.");
        if (!jobs.TryGetValue(id, out var job)) return await ReadInterruptedAsync(session, id, after, token);
        RequireOwner(session, job);
        lock (job.Sync) job.LastPoll = clock.GetUtcNow();
        // Buffered transports can drain tiny token pages faster than the session request
        // budget permits. Coalesce output for one second, leaving room for lease/control calls.
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        var deadline = job.FailureCode == "llm.budget_denied" ? job.WorkDeadline : await AccountWaitAsync(job, token);
        lock (job.Sync)
        {
            // The next cursor acknowledges the previous response. Keep its data until then
            // so a lost response can be requested again without loss or duplication.
            var page = job.Results.Read(after);
            return new { jobId = id, state = job.State, workId = job.WorkId, workDeadline = deadline,
                next = after + page.Length, completed = job.FinishedAt.HasValue && after + page.Length == job.Results.End,
                error = job.Error, retryable = job.Retryable,
                failureCode = job.Error is null ? null : job.FailureCode ?? (job.Retryable ? "llm.provider_unavailable" : "llm.request_failed"),
                chunks = page.Select(x => new { x.Succeeded, x.HasMore, x.Sequence, x.Error, x.FailureCode, x.Retryable,
                    payload = x.Payload.IsEmpty ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(x.Payload.Span) }) };
        }
    }

    internal static CapabilityResult[] SelectResultPage(IReadOnlyList<CapabilityResult> results, int after)
    {
        var page = new List<CapabilityResult>();
        var payloadBytes = 0;
        for (var i = after; i < results.Count && page.Count < 256; i++)
        {
            var result = results[i];
            // Preserve progress for a single large chunk; the existing transport frame limit
            // still applies. Ordinary pages leave ample room for JSON and response metadata.
            if (page.Count > 0 && payloadBytes + result.Payload.Length > 64 * 1024) break;
            page.Add(result);
            payloadBytes += result.Payload.Length;
        }
        return page.ToArray();
    }
    public void Cancel(AgentSession session, Guid id) => Owned(session, id).Cancellation.Cancel();

    private async Task<object> ReadInterruptedAsync(AgentSession session, Guid id, int after, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        var runtimeId = Guid.Parse(session.RuntimeInstanceId);
        var installationId = Guid.Parse(session.InstallationId);
        var now = clock.GetUtcNow();
        // Startup closes orphaned queue records. Only that durable record and its exact live lease
        // authorize a recovery response; a missing ID or another runtime's record reveals nothing.
        var interrupted = await (from run in db.AgentRunLogs.AsNoTracking()
            join attempt in db.AgentWorkAttempts on run.AgentWorkAttemptId equals attempt.Id
            join work in db.AgentWorkItems on attempt.AgentWorkItemId equals work.Id
            join runtime in db.AgentRuntimeInstances on attempt.RuntimeInstanceId equals runtime.Id
            where run.Id == id && run.InvocationKind == "llm-queue" && run.CompletedAt != null &&
                run.Status == "Interrupted" &&
                run.AgentWorkItemId == work.Id && run.AgentInstallationId == installationId &&
                work.OrganizationId == session.BusinessId && work.AgentInstallationId == installationId &&
                work.Status == AgentWorkStatus.Leased && work.DeadlineAt > now &&
                attempt.RuntimeInstanceId == runtimeId && attempt.FinishedAt == null && attempt.LeaseExpiresAt > now &&
                runtime.Status == AgentRuntimeStatus.Running && runtime.RuntimeDeadlineAt > now &&
                runtime.AgentInstallation!.IsEnabled && runtime.AgentInstallation.Grant!.GrantRevision == session.Grant.Revision
            select new { work.Id, work.DeadlineAt }).SingleOrDefaultAsync(token);
        if (interrupted is null) throw new UnauthorizedAccessException("The inference request is unavailable to this runtime.");
        return new { jobId = id, state = "Failed", workId = interrupted.Id, workDeadline = interrupted.DeadlineAt,
            next = after, completed = true, retryable = true, failureCode = "llm.provider_unavailable",
            error = "AgentHost no longer has this inference response buffer. Retry the pending work from its retained state.",
            chunks = Array.Empty<object>() };
    }

    private Job Owned(AgentSession session, Guid id)
    {
        if (!jobs.TryGetValue(id, out var job))
            throw new UnauthorizedAccessException("The inference request is unavailable to this runtime.");
        RequireOwner(session, job);
        return job;
    }

    private static void RequireOwner(AgentSession session, Job job)
    {
        if (job.Session.RuntimeInstanceId != session.RuntimeInstanceId ||
            job.Session.InstallationId != session.InstallationId || job.Session.BusinessId != session.BusinessId)
            throw new UnauthorizedAccessException("The inference request is unavailable to this runtime.");
    }

    private async Task RunAsync(Job job)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token,
            job.InfrastructureCancellation.Token, shutdown);
        var token = cancellation.Token;
        try
        {
            await SetStateAsync(job, "Queued", token);
            using var permit = await AcquireProviderAsync(job.Provider, token, job.IsDelivery);
            await AccountWaitAsync(job, token);
            await SetStateAsync(job, "Generating", token);
            if (options.GenerationTimeoutSeconds > 0)
                cancellation.CancelAfter(TimeSpan.FromSeconds(options.GenerationTimeoutSeconds));
            await using var scope = scopes.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<IPlatformLlmJobExecutor>();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var work = await db.AgentWorkItems.SingleAsync(x => x.Id == job.WorkId, token);
            var context = await AgentTicketFeedback.ReadContextAsync(db, work, token);
            var request = job.Request;
            if (context is not null)
            {
                var payload = JsonNode.Parse(request.Payload.ToStringUtf8())!.AsObject();
                var messages = payload["messages"]!.AsArray();
                // A user message keeps ticket discussion below system/developer instructions.
                // Prepend rather than splitting a tool-call / tool-result exchange.
                messages.Insert(0, new JsonObject { ["role"] = "user", ["text"] = context });
                request = new RequestCapability
                {
                    RequestId = request.RequestId, RequestingAgentId = request.RequestingAgentId,
                    Capability = request.Capability, ContentType = request.ContentType,
                    Payload = JsonPayload.FromUtf8(payload.ToJsonString())
                };
            }
            using var attribution = new InferenceExecutionAttribution(job.WorkId, job.Id, job.Attempt).Enter();
            await foreach (var result in handler.ExecuteAsync(job.Session, request, token))
            {
                lock (job.Sync)
                {
                    job.Results.Add(result);
                    if (!result.Succeeded)
                    {
                        job.Error = result.Error ?? "The provider request failed.";
                        job.Retryable = result.Retryable == true;
                        job.FailureCode = result.FailureCode;
                    }
                }
            }
            // A budget wait atomically closes the execution lease. Preserve the actual
            // funding decision when the old lease is no longer available for accounting.
            if (job.FailureCode != "llm.budget_denied") await AccountWaitAsync(job, token);
            await SetStateAsync(job, job.Error is null ? "Completed" : "Failed", token);
        }
        catch (OperationCanceledException)
        {
            var callerCancelled = job.Cancellation.IsCancellationRequested;
            job.Retryable = !callerCancelled;
            job.Error = callerCancelled
                ? "The inference request was cancelled or its caller disconnected."
                : shutdown.IsCancellationRequested ? ShutdownJobMessage
                : job.InfrastructureCancellation.IsCancellationRequested
                ? "The infrastructure inference waiting allowance was exhausted."
                : "The provider exceeded its generation time limit.";
            // A provider timeout is a failed attempt eligible for cooldown recovery,
            // not a deliberate cancellation of the caller's work.
            await SetStateAsync(job, callerCancelled ? "Cancelled" : shutdown.IsCancellationRequested ? "Interrupted" : "Failed", CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Inference job {JobId} failed.", job.Id);
            job.Error = LlmProviderFailureMessage.From(exception);
            job.Retryable = LlmProviderFailureMessage.IsTransient(exception);
            job.FailureCode = LlmProviderFailureMessage.CodeFrom(exception);
            await SetStateAsync(job, "Failed", CancellationToken.None);
        }
        finally { lock (job.Sync) job.FinishedAt = clock.GetUtcNow(); }
    }

    private async Task<DateTimeOffset> AccountWaitAsync(Job job, CancellationToken token)
    {
        await budgetGate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var inbox = scope.ServiceProvider.GetRequiredService<AgentWorkInbox>();
            await inbox.ReadDeadlineAsync(Persisted(job.Session), job.WorkId, job.Attempt, job.LeaseToken, token);
            var work = await db.AgentWorkItems.SingleAsync(x => x.Id == job.WorkId, token);
            var runtimeId = Guid.Parse(job.Session.RuntimeInstanceId);
            var runtime = await db.AgentRuntimeInstances.Include(x => x.AgentInstallation)!.ThenInclude(x => x!.Grant)
                .SingleAsync(x => x.Id == runtimeId, token);
            var now = clock.GetUtcNow();
            if (runtime.Status != AgentRuntimeStatus.Running || runtime.RuntimeDeadlineAt <= now ||
                runtime.AgentInstallation?.IsEnabled != true ||
                runtime.AgentInstallation.Grant?.GrantRevision != job.Session.Grant.Revision)
                throw new UnauthorizedAccessException("The inference runtime is no longer active.");
            if (job.FinishedAt is null)
            {
                // Inference has its own generation deadline. Both queue and provider waiting
                // are platform-owned time, not agent execution. Never revive an expired lease.
                var delta = now - job.AccountedAt;
                var allowance = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentRuntimeManagerOptions>>()
                    .Value.InferenceWaitAllowanceSeconds;
                if (now - job.CreatedAt > TimeSpan.FromSeconds(Math.Clamp(allowance, 0, 86400)))
                {
                    // Infrastructure waiting is a retryable failure, never caller cancellation.
                    // Keep polling readable until execution has cancelled and persisted its terminal result.
                    job.InfrastructureCancellation.Cancel();
                    return work.DeadlineAt;
                }
                work.DeadlineAt = ExtendDeadline(work.DeadlineAt, delta);
                var previous = runtimeAccounted.GetValueOrDefault(runtimeId, job.AccountedAt);
                if (previous < job.AccountedAt) previous = job.AccountedAt;
                if (now > previous) runtime.RuntimeDeadlineAt += now - previous;
                // Durable queued/leased work protects OnDemand runtimes from idle teardown.
                // Inference bookkeeping (including periodic attention) is not user activity.
                await db.SaveChangesAsync(token);
                job.AccountedAt = now;
                runtimeAccounted[runtimeId] = now;
            }
            return work.DeadlineAt;
        }
        finally { budgetGate.Release(); }
    }

    internal static DateTimeOffset ExtendDeadline(DateTimeOffset deadline, TimeSpan elapsed) =>
        elapsed <= TimeSpan.Zero ? deadline :
        elapsed >= DateTimeOffset.MaxValue - deadline ? DateTimeOffset.MaxValue : deadline + elapsed;

    private async Task SetStateAsync(Job job, string state, CancellationToken token)
    {
        lock (job.Sync) job.State = state;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            await WorkExecutionConflictRetry.RunAsync(db, async () =>
            {
                var row = await db.AgentRunLogs.SingleOrDefaultAsync(x => x.Id == job.Id, token);
                if (row is null)
                {
                    row = new() { Id = job.Id, OrganizationId = Guid.Parse(job.Session.BusinessId),
                        AgentInstallationId = Guid.Parse(job.Session.InstallationId), AgentKey = job.Session.AgentId,
                        ProviderProfileId = job.Provider, StartedAt = job.CreatedAt, PromptHash = job.Hash,
                        InvocationKind = "llm-queue", MeasurementKind = "Queue", AgentWorkItemId = job.WorkId };
                    db.AgentRunLogs.Add(row);
                    await CSweet.Infrastructure.Analytics.InferenceAttribution.CaptureAsync(db, row, job.WorkId, token, job.Attempt);
                }
                row.Status = state;
                row.FailureMessage = job.Error;
                row.DurationMs = (long)(clock.GetUtcNow() - job.CreatedAt).TotalMilliseconds;
                if (state is "Completed" or "Failed" or "Cancelled" or "Interrupted") row.CompletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(token);
            }, token);
        }
        catch (Exception exception) { logger.LogWarning(exception, "Could not persist inference status for {JobId}.", job.Id); }
    }

    // Jobs live in memory. Rows left open by a previous AgentHost process (crash or restart) can never
    // complete, and activity views would show them as phantom "waiting for model capacity" work. The
    // owning agent work recovers through its durable lease, so the stale rows are only closed here.
    internal async Task CloseOrphanedJobsAsync(CancellationToken token)
    {
        try
        {
            var startedAt = clock.GetUtcNow();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            var open = await db.AgentRunLogs.Where(x => (x.InvocationKind == "llm-queue" ||
                x.InspectionHostId != null && x.InspectionHostId != ModelStreamRegistry.HostId) &&
                x.CompletedAt == null && x.StartedAt < startedAt).ToListAsync(token);
            var orphans = open.Where(x => !jobs.ContainsKey(x.Id)).ToList();
            if (orphans.Count == 0) return;
            foreach (var row in orphans)
            {
                row.Status = "Interrupted";
                row.FailureMessage ??= OrphanedJobMessage;
                row.CompletedAt = startedAt;
            }
            await db.SaveChangesAsync(token);
            logger.LogInformation("Closed {Count} inference job record(s) orphaned by a previous AgentHost process.", orphans.Count);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not close inference job records orphaned by a previous AgentHost process.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        shutdown = stoppingToken;
        await CloseOrphanedJobsAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await RefreshProviderCapacitiesAsync(stoppingToken); }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Could not refresh LLM provider concurrency settings.");
                }
                foreach (var job in jobs.Values)
                {
                    var now = clock.GetUtcNow();
                    if (job.FinishedAt is { } finished)
                    {
                        if (now - finished > TimeSpan.FromMinutes(5) && jobs.TryRemove(job.Id, out _))
                        {
                            job.Cancellation.Dispose();
                            job.InfrastructureCancellation.Dispose();
                        }
                        continue;
                    }
                    if (now - job.LastPoll > TimeSpan.FromSeconds(60)) job.Cancellation.Cancel();
                    else
                    {
                        try { await AccountWaitAsync(job, stoppingToken); }
                        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning(exception, "Inference lease validation failed for {JobId}.", job.Id);
                            job.Cancellation.Cancel();
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await Task.WhenAll(jobs.Values.Select(x => x.Execution ?? Task.CompletedTask));
        }
    }

    private static McpAgentSession Persisted(AgentSession session) => new()
    {
        RuntimeInstanceId = Guid.Parse(session.RuntimeInstanceId), AgentInstallationId = Guid.Parse(session.InstallationId),
        OrganizationId = session.BusinessId
    };
}
