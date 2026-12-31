using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.Communications;
using CSweet.Application.GenAi;
using CSweet.Application.Setup;
using CSweet.AI.Providers;
using CSweet.Domain.Setup;
using CSweet.Contracts.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace CSweet.AgentHost.Broker;

public sealed partial class PlatformLlmCapabilityHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly CSweetDbContext _dbContext;
    private readonly ILlmProviderFactory _providerFactory;
    private readonly ILogger<PlatformLlmCapabilityHandler> _logger;
    private readonly AgentEmployeeIdentityResolver _employeeIdentityResolver;
    private readonly IAgentConfigurationService _configurations;
    private readonly IReadOnlyList<IConversationAttachmentSourceResolver> _attachmentResolvers;
    private readonly IMediaAssetService _mediaAssets;
    private readonly TimeSpan _generationTimeout;
    private readonly PlatformLlmJobOptions _options;
    private readonly PlatformLlmJobService? _jobs;
    private readonly ModelStreamRegistry? _streams;
    private readonly TimeProvider _clock;
    private readonly IConfiguration? _configuration;

    public PlatformLlmCapabilityHandler(
        CSweetDbContext dbContext,
        ILlmProviderFactory providerFactory,
        AgentEmployeeIdentityResolver employeeIdentityResolver,
        IAgentConfigurationService configurations,
        IEnumerable<IConversationAttachmentSourceResolver> attachmentResolvers,
        IMediaAssetService mediaAssets,
        ILogger<PlatformLlmCapabilityHandler> logger,
        PlatformLlmJobOptions? jobOptions = null,
        PlatformLlmJobService? jobs = null, IConfiguration? configuration = null, ModelStreamRegistry? streams = null,
        TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _providerFactory = providerFactory;
        _employeeIdentityResolver = employeeIdentityResolver;
        _configurations = configurations;
        _attachmentResolvers = attachmentResolvers.ToList();
        _mediaAssets = mediaAssets;
        _logger = logger;
        _options = jobOptions ?? new PlatformLlmJobOptions();
        // Zero means no generation time limit (see PlatformLlmJobOptions.GenerationTimeoutSeconds).
        _generationTimeout = _options.GenerationTimeoutSeconds > 0
            ? TimeSpan.FromSeconds(_options.GenerationTimeoutSeconds)
            : Timeout.InfiniteTimeSpan;
        _jobs = jobs;
        _streams = streams;
        _clock = clock ?? TimeProvider.System;
        _configuration = configuration;
    }

    public async IAsyncEnumerable<CapabilityResult> StreamAsync(
        AgentSession session,
        RequestCapability request,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        bool providerSlotAcquired = false)
    {
        var attempt = new BudgetFallbackAttempt(FallbackModelRequirements.Text);
        BudgetLocalRoute? local = null;
        var primaryEmitted = false;
        await foreach (var result in StreamAttemptAsync(session, request, attempt, null, providerSlotAcquired, cancellationToken))
        {
            if (!primaryEmitted && !result.Succeeded && result.FailureCode == "llm.budget_denied" && attempt.Route != null)
                local = attempt.Route;
            else
            {
                primaryEmitted = true;
                yield return result;
            }
        }
        if (local == null) yield break;
        var finance = new InferenceBudgetService(_dbContext, _configuration);
        var emitted = false;
        await foreach (var result in StreamAttemptAsync(session, request, attempt, local, false, cancellationToken))
        {
            if (!result.Succeeded)
            {
                var parked = await finance.ReportLocalFailureAsync(local, !emitted && result.FailureCode != "llm.dispatch_denied",
                    attempt.Requirements, cancellationToken, attempt.PaidRequestHash);
                if (parked) { result.FailureCode = "llm.budget_denied"; result.Retryable = false; }
            }
            emitted |= result.Succeeded && result.HasMore;
            yield return result;
        }
    }

    private async IAsyncEnumerable<CapabilityResult> StreamAttemptAsync(AgentSession session, RequestCapability request,
        BudgetFallbackAttempt attempt, BudgetLocalRoute? local, bool providerSlotAcquired,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_options.MaximumRequestBytes > 0 && request.Payload.Length > _options.MaximumRequestBytes)
        {
            yield return Failure(request.RequestId,
                $"The LLM request exceeds the configured {_options.MaximumRequestBytes}-byte payload limit.");
            yield break;
        }

        if (!session.Grant.RequestedCapabilities.Contains(PlatformChatCapabilities.ChatStream))
        {
            yield return Failure(request.RequestId,
                $"The installation is not granted {PlatformChatCapabilities.ChatStream}.");
            yield break;
        }

        PlatformChatRequest? input = null;
        var parseFailed = false;
        try
        {
            input = JsonSerializer.Deserialize<PlatformChatRequest>(request.Payload.Span, JsonOptions);
        }
        catch (JsonException)
        {
            parseFailed = true;
        }

        if (parseFailed)
        {
            yield return Failure(request.RequestId, "The LLM request payload is not valid JSON.");
            yield break;
        }

        if (input is null || input.ProviderProfileId == Guid.Empty || input.Messages.Count == 0)
        {
            yield return Failure(request.RequestId, "The LLM request requires a provider and at least one message.");
            yield break;
        }

        if (local != null) input = input with { ProviderProfileId = local.Profile, Model = local.Model };
        var messageCharacters = input.Messages.Sum(message => (long)MessageSize(message));
        var toolCount = input.Tools?.Count ?? 0;
        if ((_options.MaximumMessageCount > 0 && input.Messages.Count > _options.MaximumMessageCount) ||
            (_options.MaximumMessageCharacters > 0 && messageCharacters > _options.MaximumMessageCharacters) ||
            toolCount > _options.MaximumToolCount)
        {
            yield return Failure(request.RequestId,
                $"The LLM request exceeds the message, text, or tool limit. " +
                $"Messages: {input.Messages.Count}/{_options.MaximumMessageCount}; " +
                $"message characters: {messageCharacters}/{_options.MaximumMessageCharacters}; " +
                $"tools: {toolCount}/{_options.MaximumToolCount}. Compact the conversation and retry.");
            yield break;
        }

        if (input.Temperature is < 0 or > 2)
        {
            yield return Failure(request.RequestId, "The LLM request temperature must be between 0 and 2.");
            yield break;
        }

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(_generationTimeout);
        var requestToken = requestTimeout.Token;

        var profile = await _dbContext.LlmProviderProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == input.ProviderProfileId && x.IsEnabled, requestToken);
        if (profile is null)
        {
            LogDenied(
                session,
                request,
                input.ProviderProfileId,
                input.Model,
                "The selected LLM provider profile does not exist or is disabled.");
            yield return Failure(request.RequestId, "The selected LLM provider is unavailable.");
            yield break;
        }

        // Use the installation's model capacity on every call. Legacy task-specific
        // hints remain wire-compatible but must not silently shrink that capacity.
        // Omitting the provider option would instead restore its often smaller default.
        AgentEffortDefaults? reasoningDefaults = null;
        int effectiveMaxOutputTokens = 0;
        int effectiveContext = 0;
        string? budgetError = null;
        if (!Guid.TryParse(session.InstallationId, out var budgetInstallationId))
            budgetError = "The agent installation identity is invalid.";
        else
        {
            try
            {
                var configuration = await _configurations.ResolveInstallationAsync(budgetInstallationId, requestToken);
                effectiveMaxOutputTokens = AgentTokenBudget.ResolveOutput(configuration.Settings);
                effectiveContext = AgentTokenBudget.ResolveContext(configuration.Settings);
                reasoningDefaults = configuration.ReasoningDefaults ??
                    new AgentEffortDefaults(Agent: ReasoningCapabilityResolver.Read(configuration.Settings));
            }
            catch (AgentInstallationException exception)
            {
                budgetError = exception.Message;
            }
        }
        if (budgetError is not null)
        {
            yield return Failure(request.RequestId, budgetError);
            yield break;
        }

        var selectedModel = string.IsNullOrWhiteSpace(input.Model)
            ? profile.DefaultChatModel
            : input.Model.Trim();
        if (string.IsNullOrWhiteSpace(selectedModel))
        {
            LogDenied(
                session,
                request,
                input.ProviderProfileId,
                selectedModel,
                "Neither the request nor the provider profile specifies a model.");
            yield return Failure(request.RequestId, "No model is configured for this LLM request.");
            yield break;
        }

        if (!await IsModelApprovedAsync(
                session,
                input.ProviderProfileId,
                selectedModel,
                profile.DefaultChatModel,
                requestToken))
        {
            LogDenied(
                session,
                request,
                input.ProviderProfileId,
                selectedModel,
                "The requested model does not match the provider default or the installation's approved model.");
            yield return Failure(request.RequestId, "The selected model is not approved for this provider profile.");
            yield break;
        }

        var identity = await _employeeIdentityResolver.ResolveAsync(session, requestToken);
        var hasOrganization = Guid.TryParse(session.BusinessId, out var organizationId);
        if (!Guid.TryParse(session.InstallationId, out var installationId) ||
            (!hasOrganization && !await UserScopedAgentPolicy.IsAuthorizedAsync(_dbContext, installationId, session.BusinessId, requestToken)))
        {
            yield return Failure(request.RequestId, "The agent organization identity is unavailable.");
            yield break;
        }
        var benchmarkModel = await CSweet.Infrastructure.Analytics.BenchmarkModelPolicy.ResolveAsync(
            _dbContext, installationId, session.BusinessId, requestToken);
        if (benchmarkModel is not null && (benchmarkModel.ProviderProfileId != input.ProviderProfileId ||
                !string.Equals(benchmarkModel.Model, selectedModel, StringComparison.Ordinal)))
        {
            yield return Failure(request.RequestId, "This benchmark requires the variant's assigned provider and model.");
            yield break;
        }
        var hasMediaReferences = input.Messages.Any(message => message.Contents?.Any(content =>
            content.Kind is "media_reference" or "media_asset_reference") == true);
        var employeeId = Guid.Empty;
        var hasEmployeeIdentity = identity is not null && Guid.TryParse(identity.EmployeeId, out employeeId);
        if (hasMediaReferences && !hasEmployeeIdentity)
        {
            yield return Failure(request.RequestId, "The agent employee identity is unavailable for attachment resolution.");
            yield break;
        }

        List<ChatMessage> messages = [];
        string? attachmentResolutionError = null;
        string? preparationFailureCode = null;
        CaseInstructionContext? caseInstructions = null;
        MemoryReadInvocation? instructionInvocation = null;
        try
        {
            messages = await ResolveMessagesAsync(
                organizationId, installationId, hasEmployeeIdentity ? employeeId : Guid.Empty, input, requestToken);
            if (hasEmployeeIdentity && _dbContext.Database.IsNpgsql() && InferenceExecutionAttribution.Current is { } attribution)
            {
                var work = await _dbContext.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attribution.WorkId &&
                    x.OrganizationId == session.BusinessId && x.AgentInstallationId == installationId, requestToken)
                    ?? throw new ProviderDispatchDeniedException();
                caseInstructions = await new MemoryRecallDispatchEvidence(_dbContext).PrepareCaseInstructionsAsync(work, employeeId, requestToken);
                if (caseInstructions is not null)
                {
                    instructionInvocation = await new PlatformMemoryReadEvidence(_dbContext).BeginAsync(session, PlatformChatCapabilities.ChatStream, requestToken);
                    if (instructionInvocation.WorkId != work.Id || instructionInvocation.Attempt != attribution.Attempt ||
                        instructionInvocation.EmployeeId != employeeId) throw new ProviderDispatchDeniedException();
                }
            }
        }
        catch (InvalidOperationException exception)
        {
            LogDenied(session, request, input.ProviderProfileId, selectedModel, exception.Message);
            attachmentResolutionError = exception.Message;
            if (exception is ProviderDispatchDeniedException) preparationFailureCode = "llm.dispatch_denied";
        }
        catch (UnauthorizedAccessException)
        {
            attachmentResolutionError = "The current work is no longer authorized to receive this context.";
            preparationFailureCode = "llm.dispatch_denied";
        }
        if (attachmentResolutionError is not null)
        {
            yield return Failure(request.RequestId, attachmentResolutionError, failureCode: preparationFailureCode);
            yield break;
        }
        var systemMessages = messages
            .Where(message => message.Role == ChatRole.System)
            .Select(message => message.Text)
            .ToArray();
        messages = messages.Where(message => message.Role != ChatRole.System).ToList();
        // The workspace language rides on every request so agent packages never need to know about it.
        var languageInstructions = CSweet.Application.Localization.AgentLanguageInstructions.For(
            await CSweet.Infrastructure.Localization.WorkspaceLanguagePolicy.ResolveAsync(_dbContext, session.BusinessId, requestToken));
        var combinedInstructions = AgentRequestInstructions.Compose(input.Instructions, systemMessages,
            input.ResponseSchema, caseInstructions?.Text, languageInstructions);
        var runLog = CreateRunLog(
            session,
            identity?.EmployeeId,
            input.ProviderProfileId,
            selectedModel,
            input,
            request.Payload.Span);
        runLog.FallbackPreferenceId = local?.Preference;
        runLog.FallbackFromReceiptId = local?.OriginalReceipt;
        var runStopwatch = Stopwatch.StartNew();
        var reasoningRoute = new ReasoningRoute(profile.ProviderType, selectedModel,
            ProviderReasoningSettings.Read(profile), reasoningDefaults);
        var selectedEffort = reasoningRoute.Resolve(input.ReasoningEffort);
        var options = new ChatOptions
        {
            Temperature = input.Temperature,
            MaxOutputTokens = effectiveMaxOutputTokens,
            Instructions = identity is null
                ? combinedInstructions
                : AgentEmployeeIdentityResolver.ApplyToInstructions(session, identity, combinedInstructions),
            Tools = input.Tools?
                .Select(tool => (AITool)AIFunctionFactory.CreateDeclaration(
                    tool.Name,
                    tool.Description,
                    tool.JsonSchema))
                .ToList(),
            Reasoning = input.ReasoningOutput.HasValue || input.ReasoningEffort.HasValue
                ? new ReasoningOptions
                {
                    Output = input.ReasoningOutput,
                    Effort = input.ReasoningEffort
                }
                : null
        };
        runLog.PromptInstructionCharacters = options.Instructions?.Length ?? 0;
        if (caseInstructions is not null) runLog.PromptMemoryCharacters = (int)Math.Min(int.MaxValue,
            (long)(runLog.PromptMemoryCharacters ?? 0) + caseInstructions.Text.Length);
        runLog.MeasurementKind = "ProviderAttempt";
        runLog.QueueJobId = InferenceExecutionAttribution.Current?.QueueJobId;
        runLog.InferenceSettingsJson = JsonSerializer.Serialize(new
        {
            input.Temperature, MaxOutputTokens = effectiveMaxOutputTokens, MaxContextWindowTokens = effectiveContext,
            RequestBytes = request.Payload.Length, input.ReasoningOutput,
            RequestedReasoningEffort = input.ReasoningEffort?.ToString(),
            ConfiguredReasoningEffort = reasoningRoute.Resolve(null).Effort,
            ReasoningEffort = selectedEffort.Effort, ReasoningSource = selectedEffort.Source,
            ReasoningWarning = selectedEffort.Warning
        });
        // Bind the first diagnostic write to authenticated durable work as well. Full
        // analytics attribution is captured later; caller telemetry cannot supply this ID.
        if (InferenceExecutionAttribution.Current is { } diagnosticAttribution && runLog.OrganizationId is { } diagnosticOrganization)
        {
            var diagnosticWork = await _dbContext.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == diagnosticAttribution.WorkId &&
                x.OrganizationId == diagnosticOrganization.ToString("D") && x.AgentInstallationId == runLog.AgentInstallationId, requestToken);
            if (diagnosticWork is not null) runLog.AgentWorkItemId = diagnosticWork.Id;
        }
        var omitInstructionEvidence = caseInstructions?.Episodes.Count > 0 || _dbContext.RequiresContentFreeModelAudit(runLog);
        runLog.OmitMemoryAuditContent = omitInstructionEvidence;
        runLog.InspectionHostId = ModelStreamRegistry.HostId;
        var capture = new ModelOutputCapture(ModelOutputCapture.SanitizeInput(JsonSerializer.Serialize(new
        {
            request = input, effectiveInstructions = options.Instructions, effectiveMaxOutputTokens, model = selectedModel
        }, JsonOptions))!);
        var nextSample = DateTimeOffset.MinValue;
        DateTimeOffset? savedObservation = null;
        await TryPersistRunLogAsync(runLog, requestToken);
        long? inputTokenCount = null;
        long? outputTokenCount = null;
        var streamSequence = 0;
        var generation = new ModelGenerationTracker(runLog);

        // Older SDKs still serialize with queued jobs, but need an SDK update for
        // short polling and acknowledged-wait deadline accounting.
        try
        {
            using var providerPermit = providerSlotAcquired || _jobs is null ? null :
                await _jobs.AcquireProviderAsync(input.ProviderProfileId, requestToken);
            var instructionReadRecorded = false;
            using var receipt = CSweet.AI.Providers.InferenceReceiptScope.Enter(runLog.Id);
            var needs = (toolCount > 0 ? FallbackModelRequirements.Tools : 0)
                | (input.ResponseSchema.HasValue ? FallbackModelRequirements.StructuredOutput : 0)
                | (hasMediaReferences || messages.Any(m => m.Contents.Any(c => c is DataContent or UriContent)) ? FallbackModelRequirements.Vision : 0);
            using var fallback = hasEmployeeIdentity && hasOrganization && benchmarkModel == null ? attempt.Enter(runLog.Id, needs) : null;
            using var dispatch = new ProviderDispatchScope(
                async token =>
                {
                    await AuthorizeDispatchAsync(session, profile, selectedModel, identity?.EmployeeId, token);
                    if (local != null)
                        await new InferenceBudgetService(_dbContext, _configuration).ValidateLocalAsync(local, organizationId, employeeId, installationId, needs, token);
                    if (caseInstructions is null || instructionInvocation is null) return;
                    var work = await _dbContext.AgentWorkItems.AsNoTracking().SingleAsync(x => x.Id == instructionInvocation.WorkId, token);
                    await new MemoryRecallDispatchEvidence(_dbContext).ValidateCaseInstructionsAsync(caseInstructions, work, employeeId, token);
                    // A server-prepared prompt has not contaminated the agent while it waits for a provider.
                    // Record its provenance only when dispatch is authorized, before any response can reach the agent.
                    if (!instructionReadRecorded && caseInstructions.Episodes.Count > 0)
                    {
                        await new PlatformMemoryReadEvidence(_dbContext).RecordAsync(session, PlatformChatCapabilities.ChatStream,
                            instructionInvocation, caseInstructions.Episodes, null, token);
                        instructionReadRecorded = true;
                    }
                },
                () => runLog.ProviderStartedAt ??= DateTimeOffset.UtcNow);

            IAsyncEnumerator<ChatResponseUpdate>? updates = null;
            string? providerError = null;
            string? providerFailureCode = null;
            var providerRetryable = false;
            try
            {
                _logger.LogInformation(
                    "Starting platform LLM request {RequestId} for agent {AgentId}, installation {InstallationId}, provider {ProviderProfileId}, model {Model}. Messages {MessageCount}, tools {ToolCount}, text units {MessageSize}.",
                    request.RequestId,
                    session.AgentId,
                    session.InstallationId,
                    input.ProviderProfileId,
                    selectedModel,
                    input.Messages.Count,
                    input.Tools?.Count ?? 0,
                    input.Messages.Sum(MessageSize));
                var chatClient = await _providerFactory.CreateAgentChatClientAsync(
                    input.ProviderProfileId,
                    selectedModel, reasoningDefaults,
                    requestToken);
                await CSweet.Infrastructure.Analytics.InferenceAttribution.CaptureAsync(_dbContext, runLog,
                    InferenceExecutionAttribution.Current?.WorkId, requestToken, InferenceExecutionAttribution.Current?.Attempt);
                if (Guid.TryParse(session.RuntimeInstanceId, out var chiefRuntime))
                    await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.BindInferenceAsync(_dbContext, runLog, chiefRuntime, requestToken);
                updates = ModelStreamCoalescer.ReadAsync(DispatchUpdatesAsync(chatClient,
                    messages,
                    options,
                    () => runLog.ProviderStartedAt ??= DateTimeOffset.UtcNow,
                    requestToken), requestToken, update =>
                    {
                        // Sample before batching, while the dispatch still refers to this exact frame.
                        generation.Observe(update, _clock.GetUtcNow(), dispatch.Generation);
                        capture.Observe(update);
                    }).GetAsyncEnumerator(requestToken);
                await TryPersistRunLogAsync(runLog, CancellationToken.None);
                capture.Live = _streams?.Start(runLog, capture.Input);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CompleteRunLog(
                    runLog,
                    runStopwatch,
                    "Cancelled",
                    inputTokenCount,
                    outputTokenCount,
                    "The platform LLM request was cancelled.");
                await PersistTerminalAsync(runLog, capture);
                throw;
            }
            catch (OperationCanceledException) when (requestToken.IsCancellationRequested)
            {
                providerError = "The platform LLM request timed out.";
                providerRetryable = true;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Platform LLM request {RequestId} failed to start for agent {AgentId}, installation {InstallationId}, provider {ProviderProfileId}, model {Model}.",
                    request.RequestId,
                    session.AgentId,
                    session.InstallationId,
                    input.ProviderProfileId,
                    selectedModel);
                providerError = LlmProviderFailureMessage.From(exception);
                providerRetryable = LlmProviderFailureMessage.IsTransient(exception);
                providerFailureCode = LlmProviderFailureMessage.CodeFrom(exception);
            }

            if (providerError is not null || updates is null)
            {
                CompleteRunLog(
                    runLog,
                    runStopwatch,
                    providerFailureCode is "llm.dispatch_denied" or "llm.budget_denied" ? "Denied" : "Failed",
                    inputTokenCount,
                    outputTokenCount,
                    providerError);
                await PersistTerminalAsync(runLog, capture);
                yield return Failure(request.RequestId, providerError ?? "The platform LLM provider could not start the request.", providerRetryable, providerFailureCode);
                yield break;
            }

            ChatFinishReason? finishReason = null;
            var hasUsableContent = false;
            ChatRole? lastRole = null;
            string? lastMessageId = null, lastResponseId = null;
            await using (updates)
            {
                while (true)
                {
                    ChatResponseUpdate? update = null;
                    var moved = false;
                    try
                    {
                        moved = await updates.MoveNextAsync();
                        if (moved)
                        {
                            update = updates.Current;
                        }
                        // Do not release a late answer or tool call derived from an edited/withdrawn instruction.
                        if (caseInstructions is not null) await ProviderDispatchScope.AuthorizeCurrentAsync(requestToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        CompleteRunLog(
                            runLog,
                            runStopwatch,
                            "Cancelled",
                            inputTokenCount,
                            outputTokenCount,
                            "The platform LLM request was cancelled.");
                        await PersistTerminalAsync(runLog, capture);
                        throw;
                    }
                    catch (OperationCanceledException) when (requestToken.IsCancellationRequested)
                    {
                        providerError = "The platform LLM request timed out.";
                        providerRetryable = true;
                    }
                    catch (Exception exception)
                    {
                        _logger.LogWarning(
                            "Platform LLM stream {RequestId} failed for agent {AgentId}, installation {InstallationId}, provider {ProviderProfileId}, model {Model}.",
                            request.RequestId,
                            session.AgentId,
                            session.InstallationId,
                            input.ProviderProfileId,
                            selectedModel);
                        providerError = LlmProviderFailureMessage.From(exception);
                        providerRetryable = LlmProviderFailureMessage.IsTransient(exception);
                        providerFailureCode = LlmProviderFailureMessage.CodeFrom(exception);
                    }

                    if (providerError is not null)
                    {
                        CompleteRunLog(
                            runLog,
                            runStopwatch,
                            providerFailureCode is "llm.dispatch_denied" or "llm.budget_denied" ? "Denied" : "Failed",
                            inputTokenCount,
                            outputTokenCount,
                            providerError);
                        await PersistTerminalAsync(runLog, capture);
                        yield return Failure(request.RequestId, providerError, providerRetryable, providerFailureCode);
                        yield break;
                    }

                    if (!moved || update is null)
                    {
                        break;
                    }

                    var usage = update.Contents.OfType<UsageContent>().FirstOrDefault()?.Details;
                    finishReason = update.FinishReason ?? finishReason;
                    hasUsableContent |= !string.IsNullOrWhiteSpace(update.Text) ||
                        update.Contents.OfType<FunctionCallContent>().Any();
                    if (usage is not null)
                    {
                        inputTokenCount = usage.InputTokenCount ?? inputTokenCount;
                        outputTokenCount = usage.OutputTokenCount ?? outputTokenCount;
                        CaptureAdditionalUsage(runLog, usage.AdditionalCounts);
                        InferenceTokenDetails.Capture(runLog, usage);
                    }
                    var contents = update.Contents
                        .Where(content => content is TextContent or TextReasoningContent or FunctionCallContent or FunctionResultContent)
                        .Select(ToPlatformContent)
                        .ToList();
                    if ((update.MessageId is not null && update.MessageId != lastMessageId) ||
                        (update.ResponseId is not null && update.ResponseId != lastResponseId))
                        lastRole = null;
                    lastMessageId = update.MessageId ?? lastMessageId;
                    lastResponseId = update.ResponseId ?? lastResponseId;
                    var roleChanged = update.Role is { } role && role != lastRole;
                    lastRole = update.Role ?? lastRole;
                    // A counter may arrive between writes. Save it at the next opportunity
                    // even on a usage-only frame, retaining its original observation time.
                    var now = _clock.GetUtcNow();
                    if (now >= nextSample && runLog.GenerationObservedAt is { } observedAt && observedAt != savedObservation)
                    {
                        savedObservation = observedAt;
                        nextSample = now.AddSeconds(2);
                        _dbContext.NotifyGeneration(runLog);
                        await TryPersistRunLogAsync(runLog, CancellationToken.None);
                    }
                    if (contents.Count > 0 || usage is not null || roleChanged || update.FinishReason is not null)
                    {
                        capture.FinishReason = finishReason?.ToString();
                        yield return Success(
                            request.RequestId,
                            new PlatformChatChunk(
                                update.Text,
                                usage?.InputTokenCount,
                                usage?.OutputTokenCount,
                                update.Role?.ToString(),
                                contents,
                                usage is null ? null : ToAdditionalUsage(usage.AdditionalCounts),
                                update.FinishReason?.ToString()),
                            streamSequence++,
                            hasMore: true);
                    }
                }
            }

            // A reasoning-only or truncated generation is not a completed answer. Preserve
            // its streamed evidence and usage, but fail explicitly for the durable caller.
            if (finishReason == ChatFinishReason.Length || !hasUsableContent)
            {
                var exhausted = finishReason == ChatFinishReason.Length;
                var message = exhausted
                    ? "The model exhausted its configured generation capacity before completing its answer. Work remains incomplete."
                    : "The model returned no answer or tool call. Work remains incomplete.";
                CompleteRunLog(runLog, runStopwatch, "Failed", inputTokenCount, outputTokenCount,
                    message);
                await PersistTerminalAsync(runLog, capture);
                yield return Failure(request.RequestId, message, retryable: false,
                    exhausted ? "llm.output_incomplete" : "llm.empty_response");
                yield break;
            }

            CompleteRunLog(
                runLog,
                runStopwatch,
                "Completed",
                inputTokenCount,
                outputTokenCount,
                failureMessage: null);
            if (!await PersistTerminalAsync(runLog, capture))
            {
                yield return Failure(request.RequestId, "Could not commit model evidence.", true, "llm.audit_persistence_failed");
                yield break;
            }

            yield return Success(
                request.RequestId,
                new PlatformChatChunk(
                    null,
                    inputTokenCount,
                    outputTokenCount,
                    null,
                    null,
                    ReadAdditionalUsage(runLog.UsageAdditionalCountsJson)),
                sequence: streamSequence,
                hasMore: false);
        }
        finally
        {
            // Disposing the enumerator while waiting or between updates must close the run too.
            if (runLog.CompletedAt == null)
            {
                CompleteRunLog(runLog, runStopwatch, "Cancelled", inputTokenCount, outputTokenCount,
                    "The model stream was interrupted.");
                await PersistTerminalAsync(runLog, capture);
            }
        }
    }

    private static AgentRunLog CreateRunLog(
        AgentSession session,
        string? employeeId,
        Guid providerProfileId,
        string model,
        PlatformChatRequest input,
        ReadOnlySpan<byte> requestPayload)
    {
        _ = Guid.TryParse(session.BusinessId, out var organizationId);
        _ = Guid.TryParse(employeeId, out var parsedEmployeeId);
        _ = Guid.TryParse(session.InstallationId, out var installationId);

        return new AgentRunLog
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId == Guid.Empty ? null : organizationId,
            EmployeeId = parsedEmployeeId == Guid.Empty ? null : parsedEmployeeId,
            AgentInstallationId = installationId == Guid.Empty ? null : installationId,
            AgentKey = session.AgentId,
            ProviderProfileId = providerProfileId,
            Model = model,
            ConversationId = input.Telemetry?.ConversationId,
            ChatTurnId = input.Telemetry?.ChatTurnId,
            InvocationKind = NormalizeInvocationKind(input.Telemetry?.InvocationKind),
            InvocationSequence = input.Telemetry?.InvocationSequence is > 0
                ? input.Telemetry.InvocationSequence
                : null,
            PromptMessageCharacters = input.Messages.Sum(MessageSize),
            PromptInstructionCharacters = input.Instructions?.Length ?? 0,
            PromptToolCharacters = input.Tools?.Sum(ToolSize) ?? 0,
            PromptMemoryCharacters = Math.Max(0, input.Telemetry?.MemoryCharacterCount ?? 0),
            StartedAt = DateTimeOffset.UtcNow,
            Status = "Running",
            PromptHash = Convert.ToBase64String(SHA256.HashData(requestPayload))
        };
    }

    private static void CompleteRunLog(
        AgentRunLog runLog,
        Stopwatch stopwatch,
        string status,
        long? inputTokenCount,
        long? outputTokenCount,
        string? failureMessage)
    {
        stopwatch.Stop();
        runLog.CompletedAt = DateTimeOffset.UtcNow;
        runLog.Status = status;
        runLog.TokenInputCount = ToNullableInt(inputTokenCount);
        runLog.TokenOutputCount = ToNullableInt(outputTokenCount);
        runLog.ReportedInputTokens = inputTokenCount;
        runLog.ReportedOutputTokens = outputTokenCount;
        runLog.FailureMessage = failureMessage == null ? null : Truncate(AuditPayloadSanitizer.RedactText(failureMessage), 2048);
        runLog.DurationMs = stopwatch.ElapsedMilliseconds;
    }

    private async Task TrackRunAsync(AgentRunLog run, CancellationToken ct)
    {
        if (_dbContext.Entry(run).State != EntityState.Detached) return;
        var previous = await _dbContext.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.Id, ct);
        if (previous == null) _dbContext.AgentRunLogs.Add(run);
        else
        {
            if (previous.MemoryErasedAt != null || previous.CompletedAt != null)
                throw new InvalidOperationException("Model run already closed.");
            _dbContext.Attach(run).OriginalValues.SetValues(previous);
        }
    }

    private async Task TryPersistRunLogAsync(
        AgentRunLog runLog,
        CancellationToken cancellationToken)
    {
        try
        {
            await TrackRunAsync(runLog, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
            foreach (var wake in _dbContext.ApplicationRealtimeOutbox.Local
                .Where(x => x.EventType == CSweet.Contracts.Realtime.AppRealtimeEvents.CurrentActivityChanged).ToArray())
                _dbContext.Entry(wake).State = EntityState.Detached;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (runLog.OrganizationId is { } organization && runLog.AgentInstallationId is { } installation &&
                await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.ChiefAsync(_dbContext, organization, installation, CancellationToken.None) is not null)
                throw new InvalidOperationException("chief.work-card.audit-unavailable: Could not persist Chief inference usage.", exception);
            _dbContext.Entry(runLog).State = EntityState.Detached;
            _logger.LogWarning(
                exception,
                "Could not persist inference usage for agent {AgentId}, installation {InstallationId}, provider {ProviderProfileId}, model {Model}.",
                runLog.AgentKey,
                runLog.AgentInstallationId,
                runLog.ProviderProfileId,
                runLog.Model);
            // Benchmarks require a durable receipt before dispatch. Preserve ordinary inference availability.
            if (runLog.BenchmarkTrialId.HasValue || runLog.FallbackPreferenceId.HasValue) throw;
        }
    }

    private async Task<bool> PersistTerminalAsync(AgentRunLog run, ModelOutputCapture capture)
    {
        var row = ModelEvidenceCodec.Seal(_dbContext, run, capture.Build(run));
        try
        {
            await TrackRunAsync(run, CancellationToken.None);
            _dbContext.ModelRunEvidence.Add(row);
            await ModelEvidenceCodec.CommitAsync(_dbContext, run, (attempt, error) =>
                _logger.LogWarning("Model evidence commit {RunId} attempt {Attempt} failed ({Error}).", run.Id, attempt, error));
            capture.Live?.End(run.Status);
            return true;
        }
        catch (Exception error)
        {
            _logger.LogWarning("Unable to persist terminal evidence for {RunId} ({Error}).", run.Id, error.GetType().Name);
            _dbContext.Entry(row).State = EntityState.Detached;
            _dbContext.Entry(run).State = EntityState.Detached;
            capture.Live?.End("Unavailable");
            return false;
        }
    }

    private static int? ToNullableInt(long? value) => value switch
    {
        null => null,
        > int.MaxValue => int.MaxValue,
        < 0 => 0,
        _ => (int)value.Value
    };

    private static void CaptureAdditionalUsage(
        AgentRunLog runLog,
        IReadOnlyDictionary<string, long>? additionalCounts)
    {
        if (additionalCounts is not { Count: > 0 }) return;
        var bounded = additionalCounts
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .Take(32)
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        runLog.UsageAdditionalCountsJson = JsonSerializer.Serialize(bounded, JsonOptions);
        runLog.TokenCachedInputCount = ToNullableInt(FindAdditionalCount(
            bounded, "cached", "input"));
        runLog.TokenReasoningCount = ToNullableInt(FindAdditionalCount(
            bounded, "reasoning"));
    }

    private static long? FindAdditionalCount(
        IReadOnlyDictionary<string, long> counts,
        params string[] terms)
    {
        foreach (var (key, value) in counts)
        {
            var normalized = new string(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            if (terms.All(term => normalized.Contains(term, StringComparison.Ordinal)))
                return value;
        }
        return null;
    }

    private static IReadOnlyDictionary<string, long>? ReadAdditionalUsage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, long>>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string NormalizeInvocationKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "agent-inference";
        var normalized = new string(value.Trim()
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(80)
            .ToArray());
        return normalized.Length == 0 ? "agent-inference" : normalized;
    }

    private static string? Truncate(string? value, int maximumLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maximumLength
            ? value
            : value[..maximumLength];

    private async Task<bool> IsModelApprovedAsync(
        AgentSession session,
        Guid providerProfileId,
        string selectedModel,
        string defaultModel,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(defaultModel) &&
            string.Equals(selectedModel, defaultModel, StringComparison.Ordinal))
        {
            return true;
        }

        if (!Guid.TryParse(session.InstallationId, out var installationId))
        {
            return false;
        }

        var effective = await _configurations.ResolveInstallationAsync(installationId, cancellationToken);
        return effective.Settings.TryGetValue("llmProviderId", out var providerElement) &&
            providerElement.ValueKind == JsonValueKind.String &&
            Guid.TryParse(providerElement.GetString(), out var configuredProviderId) &&
            configuredProviderId == providerProfileId &&
            effective.Settings.TryGetValue("llmModel", out var modelElement) &&
            modelElement.ValueKind == JsonValueKind.String &&
            string.Equals(modelElement.GetString(), selectedModel, StringComparison.Ordinal);
    }

    private void LogDenied(
        AgentSession session,
        RequestCapability request,
        Guid providerProfileId,
        string? model,
        string reason)
    {
        _logger.LogWarning(
            "Platform LLM request {RequestId} was denied for agent {AgentId}, installation {InstallationId}, provider {ProviderProfileId}, model {Model}: {Reason}",
            request.RequestId,
            session.AgentId,
            session.InstallationId,
            providerProfileId,
            string.IsNullOrWhiteSpace(model) ? "(provider default)" : model,
            reason);
    }

    private static ChatRole ParseRole(string role) => role.ToLowerInvariant() switch
    {
        "system" => ChatRole.System,
        "assistant" => ChatRole.Assistant,
        "tool" => ChatRole.Tool,
        _ => ChatRole.User
    };

    private async Task<List<ChatMessage>> ResolveMessagesAsync(
        Guid organizationId,
        Guid installationId,
        Guid employeeId,
        PlatformChatRequest request,
        CancellationToken cancellationToken)
    {
        var mediaReferences = request.Messages.SelectMany(x => x.Contents ?? [])
            .Where(x => string.Equals(x.Kind, "media_reference", StringComparison.Ordinal))
            .ToList();
        var assetReferences = request.Messages.SelectMany(x => x.Contents ?? [])
            .Where(x => string.Equals(x.Kind, "media_asset_reference", StringComparison.Ordinal)).ToList();
        if (mediaReferences.Count + assetReferences.Count > 8)
            throw new InvalidOperationException("A model request can contain at most 8 media references.");
        if (mediaReferences.Count + assetReferences.Count == 0)
            return request.Messages.Select(ToChatMessageWithoutMedia).ToList();
        var telemetryConversationId = request.Telemetry?.ConversationId;
        if (mediaReferences.Count > 0 && telemetryConversationId is null)
            throw new InvalidOperationException("Attachment model requests require authenticated conversation telemetry.");
        if (mediaReferences.Count > 0 && !await _dbContext.ConversationParticipants.AsNoTracking().AnyAsync(x =>
                x.ConversationId == telemetryConversationId!.Value &&
                x.OrganizationUserId == employeeId && x.LeftAt == null, cancellationToken))
            throw new InvalidOperationException("The agent is not an active participant in the attachment conversation.");

        var framing = request.Telemetry?.InvocationKind == "video-framing";
        if (framing && mediaReferences.Count + assetReferences.Count != 1)
            throw new InvalidOperationException("Video framing requires exactly one authorized reference.");

        async Task<IReadOnlyList<AIContent>> ResolveBinaryAsync(byte[] data, string type)
        {
            if (framing)
            {
                var samples = await CSweet.Infrastructure.GenAi.MediaFinisher.SampleFramesAsync(data,type,cancellationToken);
                return samples.Select(frame => (AIContent)new DataContent(frame,"image/jpeg")).ToArray();
            }
            if (request.Telemetry?.InvocationKind == "visual-review" && type.StartsWith("video/"))
                return [new DataContent(await CSweet.Infrastructure.GenAi.MediaFinisher.ReviewFramesAsync(
                    data,type,cancellationToken), "image/jpeg")];
            return [new DataContent(data,type)];
        }

        var resolved = new Dictionary<Guid, IReadOnlyList<AIContent>>();
        long totalBytes = 0;
        foreach (var reference in mediaReferences)
        {
            if (reference.AttachmentId is not { } attachmentId ||
                reference.MessageId is not { } messageId ||
                reference.ConversationId != telemetryConversationId ||
                string.IsNullOrWhiteSpace(reference.ContentType) ||
                string.IsNullOrWhiteSpace(reference.Sha256) ||
                reference.SizeBytes is not > 0)
                throw new InvalidOperationException("The attachment reference is incomplete or does not match this conversation.");
            var source = await ResolveAttachmentAsync(organizationId, attachmentId, cancellationToken)
                ?? throw new InvalidOperationException("The referenced attachment is unavailable.");
            await using (source)
            {
                var descriptor = source.Descriptor;
                if (source.ConversationId != telemetryConversationId || descriptor.MessageId != messageId ||
                    !string.Equals(descriptor.ContentType, reference.ContentType, StringComparison.OrdinalIgnoreCase) ||
                    descriptor.SizeBytes != reference.SizeBytes ||
                    !string.Equals(descriptor.Sha256, reference.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The attachment reference failed association or metadata verification.");
                if (descriptor.SizeBytes > 25L * 1024 * 1024 ||
                    (totalBytes += descriptor.SizeBytes) > 50L * 1024 * 1024)
                    throw new InvalidOperationException("The attachment reference exceeds the model attachment size limit.");
                using var buffer = new MemoryStream((int)descriptor.SizeBytes);
                await source.Content.CopyToAsync(buffer, cancellationToken);
                var bytes = buffer.ToArray();
                if (bytes.LongLength != descriptor.SizeBytes ||
                    !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                        descriptor.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The attachment content failed size or digest verification.");
                resolved[attachmentId] = descriptor.ContentType is "text/plain" or "text/markdown"
                    ? [new TextContent($"<attachment name=\"{descriptor.FileName}\" type=\"{descriptor.ContentType}\">\n{new UTF8Encoding(false, true).GetString(bytes)}\n</attachment>")]
                    : await ResolveBinaryAsync(bytes,descriptor.ContentType);
            }
        }

        var resolvedAssets = new Dictionary<Guid, IReadOnlyList<AIContent>>();
        foreach (var reference in assetReferences)
        {
            if (reference.AssetId is not { } assetId || reference.WorkstreamId is not { } workstreamId ||
                string.IsNullOrWhiteSpace(reference.OpaqueReference) || string.IsNullOrWhiteSpace(reference.ContentType) ||
                string.IsNullOrWhiteSpace(reference.Sha256) || reference.SizeBytes is not > 0)
                throw new InvalidOperationException("The project media reference is incomplete.");
            var parts = reference.OpaqueReference.Split('.', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4 || parts[0] != "csweet-media-ref" || parts[1] != "v1" ||
                !Guid.TryParseExact(parts[2], "N", out var grantId))
                throw new InvalidOperationException("The project media reference is malformed.");
            byte[] secret;
            try
            {
                var encoded = parts[3].Replace('-', '+').Replace('_', '/');
                secret = Convert.FromBase64String(encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '='));
            }
            catch (FormatException) { throw new InvalidOperationException("The project media reference is malformed."); }
            var now = DateTimeOffset.UtcNow;
            var grant = await _dbContext.MediaAssetReferenceGrants.SingleOrDefaultAsync(x => x.Id == grantId &&
                x.OrganizationId == organizationId && x.AgentInstallationId == installationId &&
                x.WorkstreamId == workstreamId && x.AssetId == assetId && x.ExpiresAt > now, cancellationToken)
                ?? throw new InvalidOperationException("The project media reference is expired or unauthorized.");
            var secretHash = Convert.ToHexString(SHA256.HashData(secret)).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(secretHash), Encoding.ASCII.GetBytes(grant.SecretHash)))
                throw new InvalidOperationException("The project media reference failed authentication.");
            if (workstreamId == Guid.Empty)
            {
                if (grant.PurposeTypeKey != "media.visual-review.v1" || request.Telemetry?.InvocationKind is not ("visual-review" or "video-framing") ||
                    telemetryConversationId is not Guid chat || !await (
                        from asset in _dbContext.MediaAssets
                        join job in _dbContext.GenAiJobs on asset.GenAiJobId equals job.Id
                        join conversation in _dbContext.CoreConversations on job.ConversationId equals conversation.Id
                        where asset.Id == assetId && asset.OrganizationId == organizationId && asset.WorkstreamId == null &&
                            asset.CreatingAgentInstallationId == installationId && job.OrganizationId == organizationId &&
                            job.AgentInstallationId == installationId && job.WorkstreamId == null && conversation.Id == chat &&
                            conversation.ArchivedAt == null && conversation.OrganizationId == organizationId &&
                            conversation.Participants.Any(p => p.OrganizationUserId == employeeId && p.LeftAt == null) &&
                            conversation.Messages.Any(m => m.Id == job.MessageId)
                        select asset.Id).AnyAsync(cancellationToken))
                    throw new InvalidOperationException("The visual review reference is unavailable in this conversation.");
            }
            else
            {
                var teamIds = await _dbContext.WorkstreamTeamAssignments.AsNoTracking().Where(x => x.WorkstreamId == workstreamId && x.EndsAt == null)
                    .Select(x => x.TeamId).ToListAsync(cancellationToken);
                var projectAuthorized = await _dbContext.Workstreams.AsNoTracking().AnyAsync(x => x.Id == workstreamId &&
                        x.OrganizationId == organizationId && x.AccountableManagerOrganizationUserId == employeeId, cancellationToken) ||
                    await _dbContext.WorkstreamSupervisionAssignments.AsNoTracking().AnyAsync(x => x.WorkstreamId == workstreamId &&
                        x.SupervisorOrganizationUserId == employeeId && x.EndsAt == null, cancellationToken) ||
                    await _dbContext.TeamMemberships.AsNoTracking().AnyAsync(x => teamIds.Contains(x.TeamId) &&
                        x.OrganizationUserId == employeeId && x.EndedAt == null, cancellationToken);
                if (!projectAuthorized) throw new InvalidOperationException("The agent is no longer authorized for the referenced Workstream.");
            }
            var opened = await _mediaAssets.OpenReadAsync(assetId, organizationId, cancellationToken)
                ?? throw new InvalidOperationException("The referenced project media is unavailable.");
            await using var content = opened.Content;
            var descriptor = opened.Asset;
            if (descriptor.SizeBytes != reference.SizeBytes || descriptor.SizeBytes > 25L * 1024 * 1024 ||
                (totalBytes += descriptor.SizeBytes) > 50L * 1024 * 1024 ||
                !string.Equals(descriptor.ContentType, reference.ContentType, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(descriptor.Sha256, reference.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The project media reference failed metadata or size verification.");
            using var buffer = new MemoryStream((int)descriptor.SizeBytes);
            await content.CopyToAsync(buffer, cancellationToken); var bytes = buffer.ToArray();
            if (bytes.LongLength != descriptor.SizeBytes || !string.Equals(
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), descriptor.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The project media content failed digest verification.");
            resolvedAssets[assetId] = descriptor.ContentType is "text/plain" or "text/markdown"
                ? [new TextContent($"<project-media name=\"{descriptor.FileName}\" type=\"{descriptor.ContentType}\">\n{new UTF8Encoding(false, true).GetString(bytes)}\n</project-media>")]
                : await ResolveBinaryAsync(bytes,descriptor.ContentType);
            grant.LastUsedAt = now;
        }
        if (assetReferences.Count > 0) await _dbContext.SaveChangesAsync(cancellationToken);

        return request.Messages.Select(message => new ChatMessage(
            ParseRole(message.Role),
            message.Contents is { Count: > 0 }
                ? message.Contents.SelectMany(content =>
                    string.Equals(content.Kind, "media_reference", StringComparison.Ordinal) && content.AttachmentId is { } id
                        ? resolved[id]
                        : string.Equals(content.Kind, "media_asset_reference", StringComparison.Ordinal) && content.AssetId is { } assetId
                            ? resolvedAssets[assetId]
                            : new[] { ToAiContent(content) }).ToList()
                : [new TextContent(message.Text ?? string.Empty)])).ToList();
    }

    private async Task<ResolvedConversationAttachment?> ResolveAttachmentAsync(
        Guid organizationId,
        Guid attachmentId,
        CancellationToken cancellationToken)
    {
        foreach (var resolver in _attachmentResolvers)
            if (await resolver.ResolveAsync(organizationId, attachmentId, cancellationToken) is { } resolved)
                return resolved;
        return null;
    }

    private static ChatMessage ToChatMessageWithoutMedia(PlatformChatMessage message) => new(
        ParseRole(message.Role),
        message.Contents is { Count: > 0 }
            ? message.Contents.Select(ToAiContent).ToList()
            : [new TextContent(message.Text ?? string.Empty)]);

    private static AIContent ToAiContent(PlatformChatContent content) => content.Kind switch
    {
        "text" => new TextContent(content.Text ?? string.Empty),
        "reasoning" => new TextReasoningContent(content.Text ?? string.Empty)
        {
            ProtectedData = content.ProtectedData
        },
        "function_call" when !string.IsNullOrWhiteSpace(content.CallId) &&
            !string.IsNullOrWhiteSpace(content.Name) => new FunctionCallContent(
                content.CallId,
                content.Name,
                content.Arguments?.ToDictionary(
                    argument => argument.Key,
                    argument => (object?)argument.Value.Clone(),
                    StringComparer.Ordinal) ?? new Dictionary<string, object?>()),
        "function_result" when !string.IsNullOrWhiteSpace(content.CallId) =>
            new FunctionResultContent(content.CallId, content.Result?.Clone()),
        _ => throw new InvalidOperationException(
            $"The broker request contains unsupported or incomplete '{content.Kind}' content.")
    };

    internal static PlatformChatContent ToPlatformContent(AIContent content) => content switch
    {
        TextContent text => new PlatformChatContent("text", Text: text.Text),
        TextReasoningContent reasoning => new PlatformChatContent(
            "reasoning",
            Text: reasoning.Text,
            ProtectedData: reasoning.ProtectedData),
        FunctionCallContent call => new PlatformChatContent(
            "function_call",
            CallId: call.CallId,
            Name: call.Name,
            Arguments: call.Arguments?.ToDictionary(
                argument => argument.Key,
                argument => SerializeElement(argument.Value),
                StringComparer.Ordinal)),
        FunctionResultContent result => new PlatformChatContent(
            "function_result",
            CallId: result.CallId,
            Result: SerializeElement(result.Result)),
        _ => throw new NotSupportedException(
            $"Platform LLM responses do not support {content.GetType().Name} content.")
    };

    private static IReadOnlyDictionary<string, long>? ToAdditionalUsage(
        AdditionalPropertiesDictionary<long>? counts) =>
        counts is null ? null : counts.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    private static JsonElement SerializeElement(object? value) =>
        value is JsonElement element
            ? element.Clone()
            : JsonSerializer.SerializeToElement(value, value?.GetType() ?? typeof(object), JsonOptions);

    private static int ContentSize(PlatformChatContent content) =>
        (content.Text?.Length ?? 0) +
        (content.CallId?.Length ?? 0) +
        (content.Name?.Length ?? 0) +
        (content.Arguments?.Sum(argument => argument.Key.Length + argument.Value.GetRawText().Length) ?? 0) +
        (content.Result?.GetRawText().Length ?? 0);

    private static int MessageSize(PlatformChatMessage message) =>
        message.Contents is { Count: > 0 }
            ? message.Contents.Sum(ContentSize)
            : message.Text?.Length ?? 0;

    private static int ToolSize(PlatformChatTool tool) =>
        tool.Name.Length + tool.Description.Length + tool.JsonSchema.GetRawText().Length;

    private static CapabilityResult Success(
        string requestId,
        PlatformChatChunk chunk,
        int sequence,
        bool hasMore) => new()
    {
        RequestId = requestId,
        Succeeded = true,
        ContentType = "application/json",
        Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(chunk, JsonOptions)),
        Sequence = sequence,
        HasMore = hasMore
    };

    private static CapabilityResult Failure(string requestId, string error, bool retryable = false, string? failureCode = null) => new()
    {
        RequestId = requestId,
        Succeeded = false,
        ContentType = "application/json",
        Error = error,
        FailureCode = failureCode ?? (retryable ? "llm.provider_unavailable" : "llm.request_failed"),
        Retryable = retryable,
        HasMore = false
    };
}
