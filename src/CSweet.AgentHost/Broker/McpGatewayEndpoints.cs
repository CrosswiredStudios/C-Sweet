using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using CSweet.Application.Setup;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CSweet.AgentHost.Broker;

public static class McpGatewayEndpoints
{
    private const string ProtocolVersion = "2025-06-18";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapCSweetMcpGateway(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/mcp", HandlePostAsync)
            .RequireRateLimiting("mcp-session")
            .DisableAntiforgery();
        endpoints.MapGet("/mcp", () => Results.NotFound());
        endpoints.MapDelete("/mcp", () => Results.NoContent());
        return endpoints;
    }

    private static async Task<IResult> HandlePostAsync(
        HttpContext http,
        McpAgentSessionService sessions,
        AgentWorkInbox inbox,
        McpToolCatalog catalog,
        CSweetDbContext db,
        IPlatformCapabilityDispatcher dispatcher,
        IAgentRuntimeSignalService runtimeSignals,
        ConnectorReadExecutor connectorReads,
        RemoteMcpAccountService remoteMcp,
        PlatformLlmJobService llmJobs,
        IAuditEventWriter audit,
        IOptions<McpGatewayOptions> gatewayOptions,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var limits = gatewayOptions.Value;
        if (http.Request.ContentLength is > 0 && http.Request.ContentLength > limits.MaximumRequestBytes)
            return RpcError(null, -32600, $"The MCP request exceeds the configured {limits.MaximumRequestBytes}-byte limit.", StatusCodes.Status413PayloadTooLarge);
        var body = await ReadLimitedBodyAsync(http.Request.Body, limits.MaximumRequestBytes, cancellationToken);
        if (body is null)
            return RpcError(null, -32600, $"The MCP request exceeds the configured {limits.MaximumRequestBytes}-byte limit.", StatusCodes.Status413PayloadTooLarge);

        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException)
        {
            return RpcError(null, -32700, "Invalid JSON.", StatusCodes.Status400BadRequest);
        }

        using (document)
        {
            var root = document.RootElement;
            var id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : (JsonElement?)null;
            if (!root.TryGetProperty("method", out var methodElement) ||
                methodElement.ValueKind != JsonValueKind.String)
                return RpcError(id, -32600, "A JSON-RPC method is required.", StatusCodes.Status400BadRequest);
            var method = methodElement.GetString()!;
            try
            {
                if (method == "initialize")
                    return await InitializeAsync(
                        id,
                        root,
                        http,
                        sessions,
                        audit,
                        loggerFactory.CreateLogger("CSweet.AgentHost.Broker.McpGateway"),
                        cancellationToken);

                var token = ReadBearerToken(http.Request.Headers.Authorization);
                var authenticated = http.Features.Get<McpIngressPolicy.Authentication>();
                var session = authenticated is not null ? authenticated.Session : token is null
                    ? null
                    : await sessions.AuthenticateAsync(
                        token,
                        http.Request.Headers["Mcp-Session-Id"].FirstOrDefault(),
                        cancellationToken);
                if (session is null)
                    return RpcError(id, -32001, "The MCP session is invalid, expired, or revoked.", StatusCodes.Status401Unauthorized);

                http.Response.Headers["Mcp-Session-Id"] = session.SessionId;
                if (method is "csweet/llm/start" or "csweet/llm/read" or "csweet/llm/cancel")
                {
                    if (!session.Grant.RequestedCapabilities.Contains(CSweet.Agent.SDK.PlatformCapabilities.LlmChatStream))
                        throw new UnauthorizedAccessException("This installation has no inference grant.");
                    var p = RequiredParameters(root);
                    if (method == "csweet/llm/start")
                    {
                        var tool = await catalog.FindAsync(p.GetProperty("name").GetString()!, session, db, cancellationToken);
                        if (tool?.Capability != CSweet.Agent.SDK.PlatformCapabilities.LlmChatStream || tool.ProviderInstallationId.HasValue)
                            throw new UnauthorizedAccessException("Only platform inference supports queued requests.");
                        var arguments = p.GetProperty("arguments");
                        JsonSchemaValidator.Validate(arguments, tool.InputSchema);
                        var jobId = await llmJobs.StartAsync(session, p.GetProperty("workId").GetGuid(),
                            p.GetProperty("attempt").GetInt32(), p.GetProperty("leaseToken").GetString()!,
                            p.GetProperty("key").GetString()!, arguments, cancellationToken);
                        return Results.Json(Success(id, new { jobId }));
                    }
                    var requestedJob = p.GetProperty("jobId").GetGuid();
                    if (method == "csweet/llm/cancel")
                    {
                        llmJobs.Cancel(session, requestedJob);
                        return Results.Json(Success(id, new { }));
                    }
                    return Results.Json(Success(id, await llmJobs.ReadAsync(session, requestedJob,
                        p.GetProperty("after").GetInt32(), cancellationToken)));
                }
                var result = method switch
                {
                    "ping" => Results.Json(Success(id, new { })),
                    "tools/list" => await ListToolsAsync(id, session, catalog, db, cancellationToken),
                    "tools/call" => await CallToolAsync(
                        id,
                        root,
                        session,
                        catalog,
                        db,
                        dispatcher,
                        connectorReads,
                        remoteMcp,
                        inbox,
                        audit,
                        limits.MaximumInlineTextBytes,
                        loggerFactory.CreateLogger("CSweet.AgentHost.Broker.McpGateway"),
                        cancellationToken),
                    "csweet/tools/call-stream" => await StreamToolAsync(
                        id,
                        root,
                        http,
                        session,
                        catalog,
                        db,
                        dispatcher,
                        audit,
                        loggerFactory.CreateLogger("CSweet.AgentHost.Broker.McpGateway"),
                        cancellationToken),
                    "csweet/session/renew" => await RenewAsync(id, session, sessions, http, cancellationToken),
                    "csweet/work/claim" => await ClaimAsync(id, root, session, inbox, audit, cancellationToken),
                    "csweet/work/renew" => await RenewWorkAsync(id, root, session, inbox, cancellationToken),
                    "csweet/work/progress" => await ProgressAsync(id, root, session, inbox, cancellationToken),
                    "csweet/work/complete" => await CompleteWorkAsync(id, root, session, inbox, audit, cancellationToken),
                    "csweet/work/fail" => await FailWorkAsync(id, root, session, inbox, audit, cancellationToken),
                    "csweet/runtime/complete" => await CompleteRuntimeAsync(
                        id, root, session, runtimeSignals, cancellationToken),
                    _ => RpcError(id, -32601, $"Method '{method}' is not supported.", StatusCodes.Status404NotFound)
                };
                if (method is "csweet/session/renew" or "csweet/runtime/complete")
                    await WriteAuditAsync(audit, session, method, "Completed", null, cancellationToken);
                return result;
            }
            catch (Exception exception) when (LogRejectedWorkRequest(loggerFactory, method, http, exception))
            {
                throw; // Unreachable: the filter only logs.
            }
            catch (Exception exception) when (method == "csweet/work/renew" &&
                WorkExecutionConflictRetry.IsAttemptConflict(exception))
            {
                // Older SDKs already handle 503 for renewals. Never imply a revocation
                // or advertise replay for a general capability mutation.
                return RpcError(id, -32005, "The work lease update conflicted with another write. Retry the same renewal.",
                    StatusCodes.Status503ServiceUnavailable);
            }
            catch (UnauthorizedAccessException exception)
            {
                return RpcError(id, -32003, exception.Message, StatusCodes.Status403Forbidden);
            }
            catch (ArgumentException exception)
            {
                return RpcError(id, -32602, exception.Message, StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception)
            {
                return RpcError(id, -32602, exception.Message, StatusCodes.Status400BadRequest);
            }
            catch (JsonException)
            {
                return RpcError(id, -32602, "The MCP parameters are invalid.", StatusCodes.Status400BadRequest);
            }
        }
    }

    private static async Task<IResult> InitializeAsync(
        JsonElement? id,
        JsonElement root,
        HttpContext http,
        McpAgentSessionService sessions,
        IAuditEventWriter audit,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var workloadToken = ReadBearerToken(http.Request.Headers.Authorization)
            ?? throw new UnauthorizedAccessException("A workload token is required.");
        var parameters = RequiredParameters(root);
        var client = parameters.GetProperty("clientInfo");
        var metadata = parameters.GetProperty("_meta").GetProperty("csweet");
        var issue = await sessions.EstablishAsync(
            workloadToken,
            metadata.GetProperty("runtimeInstanceId").GetGuid(),
            metadata.GetProperty("tickId").GetGuid(),
            metadata.GetProperty("installationId").GetGuid(),
            metadata.GetProperty("businessId").GetString()!,
            metadata.GetProperty("agentId").GetString()!,
            client.GetProperty("version").GetString()!,
            cancellationToken);
        http.Response.Headers["Mcp-Session-Id"] = issue.Session.SessionId;
        // The session is already durably established. Audit-ledger serialization can be
        // briefly contended by unrelated organization activity, so it must not hold the
        // guest's startup handshake open until the runtime deadline expires.
        RegisterAuditAfterResponse(http, audit, issue.Session, logger);
        return Results.Json(Success(id, new
        {
            protocolVersion = ProtocolVersion,
            capabilities = new { tools = new { listChanged = true } },
            serverInfo = new { name = "csweet-agent-runtime", version = "2.0.0" },
            _meta = new
            {
                csweet = new
                {
                    sessionId = issue.Session.SessionId,
                    accessToken = issue.AccessToken,
                    expiresAt = issue.ExpiresAt,
                    grantRevision = issue.Session.Grant.Revision,
                    identity = issue.Identity,
                    configuration = issue.Configuration,
                    llmJobs = true
                }
            }
        }));
    }

    private static void RegisterAuditAfterResponse(
        HttpContext http,
        IAuditEventWriter audit,
        AgentSession session,
        ILogger logger)
    {
        http.Response.OnCompleted(async () =>
        {
            try
            {
                await WriteAuditAsync(
                    audit,
                    session,
                    "initialize",
                    "Established",
                    null,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Could not append the MCP session establishment audit event for runtime {RuntimeInstanceId}.",
                    session.RuntimeInstanceId);
            }
        });
    }

    private static async Task<IResult> ListToolsAsync(
        JsonElement? id,
        AgentSession session,
        McpToolCatalog catalog,
        CSweetDbContext db,
        CancellationToken cancellationToken)
    {
        var tools = (await catalog.ListAsync(session, db, cancellationToken)).Select(tool => new
        {
            name = tool.Name,
            description = tool.Description,
            inputSchema = tool.InputSchema,
            outputSchema = tool.OutputSchema,
            annotations = new
            {
                readOnlyHint = tool.ExecutionPolicy == McpToolExecutionPolicy.ReadOnly,
                destructiveHint = false,
                idempotentHint = tool.ExecutionPolicy != McpToolExecutionPolicy.ApprovalCreating,
                openWorldHint = tool.Name.Contains("search", StringComparison.Ordinal)
            },
            _meta = new
            {
                csweet = new
                {
                    capability = tool.Capability,
                    riskClass = tool.RiskClass,
                    scopeResolver = tool.ScopeResolver,
                    maximumInputBytes = tool.MaximumInputBytes,
                    maximumOutputBytes = tool.MaximumOutputBytes,
                    quotaClass = tool.QuotaClass,
                    approvalBehavior = tool.ApprovalBehavior,
                    owningService = tool.OwningService,
                    grantRevision = session.Grant.Revision,
                    modelVisible = tool.ModelVisible
                }
            }
        });
        return Results.Json(Success(id, new
        {
            tools,
            _meta = new { csweet = new { grantRevision = session.Grant.Revision } }
        }));
    }

    /// <summary>Routes by the installed package's declared kind, never by a provider identity.</summary>
    private static async Task<bool> IsReviewedRemoteMcpProviderAsync(CSweetDbContext db, Guid provider, CancellationToken cancellationToken)
    {
        var manifestJson = await db.AgentInstallations.AsNoTracking().Where(x => x.Id == provider)
            .Select(x => x.PackageVersion!.ManifestJson).SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrEmpty(manifestJson)) return false;
        // Read kind exactly as the tool catalog does, so routing and catalog exposure cannot disagree.
        return JsonSerializer.Deserialize<CSweet.Contracts.Plugins.PluginManifest>(manifestJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Kind == "remote-mcp";
    }

    internal static async Task<IResult> CallToolAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        McpToolCatalog catalog,
        CSweetDbContext db,
        IPlatformCapabilityDispatcher dispatcher,
        ConnectorReadExecutor connectorReads,
        RemoteMcpAccountService remoteMcp,
        AgentWorkInbox inbox,
        IAuditEventWriter audit,
        int maximumInlineTextBytes,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var parameters = RequiredParameters(root);
        var name = parameters.GetProperty("name").GetString()
            ?? throw new JsonException();
        var tool = await catalog.FindAsync(name, session, db, cancellationToken)
            ?? throw new UnauthorizedAccessException("The tool is not in the current installation grant.");
        var arguments = parameters.TryGetProperty("arguments", out var value)
            ? value
            : JsonDocument.Parse("{}").RootElement.Clone();

        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Capability = tool.Capability,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(arguments, JsonOptions))
        };
        var auditContext = await CurrentCapabilityAuditContextAsync(db, session, cancellationToken);
        var startedEventId = await audit.AppendAsync(new AuditEventWriteRequest(
            "agent.capability.started", "AgentCapability", Outcome: "Running",
            OrganizationId: RuntimeAuditIdentity.OrganizationId(session), EntityType: "Capability",
            EntityId: auditContext.AttemptId,
            Summary: $"{session.AgentId} invoked {tool.Name} ({tool.Capability}).",
            CorrelationId: request.RequestId, ExternalRequestId: request.RequestId,
            MetadataJson: JsonSerializer.Serialize(new { efficiencyKind = tool.Capability.StartsWith("platform.llm.", StringComparison.OrdinalIgnoreCase) ? "ModelControl" : "Tool", capability = tool.Capability, toolName = tool.Name, activityDescription = tool.ActivityDescription,
                activityWorkItemId = auditContext.WorkItemId, activityConversationId = CapabilityConversationId(tool, arguments) }),
            Actor: RuntimeAuditIdentity.Actor(session), ContentType: "application/json", Payload: request.Payload.Span.ToArray()), cancellationToken);
        try
        {
        var inputFailure = ValidateToolInput(request.RequestId, arguments, tool.InputSchema, tool.Capability);
        CapabilityResult? terminal;
        if (inputFailure is not null)
            terminal = inputFailure;
        else if (tool.ProviderInstallationId is { } remoteProvider && await IsReviewedRemoteMcpProviderAsync(db, remoteProvider, cancellationToken))
        {
            var result = await remoteMcp.ReadAsync(Guid.Parse(session.BusinessId), Guid.Parse(session.InstallationId),
                tool.Capability, arguments, cancellationToken);
            terminal = new CapabilityResult { RequestId = request.RequestId, Succeeded = true,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(result, JsonOptions)) };
        }
        else if (tool.ProviderInstallationId is { } connectorId && await db.AgentInstallations.AnyAsync(x =>
                x.Id == connectorId && x.PackageVersion!.PluginKind == PluginKind.Connector, cancellationToken))
        {
            var key = arguments.TryGetProperty("idempotencyKey", out var connectorKey) && connectorKey.ValueKind == JsonValueKind.String
                ? connectorKey.GetString()! : request.RequestId;
            var result = await connectorReads.ExecuteAsync(Guid.Parse(session.BusinessId), Guid.Parse(session.InstallationId),
                tool.Capability, arguments, key, cancellationToken);
            terminal = new CapabilityResult { RequestId = request.RequestId, Succeeded = true,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(result, JsonOptions)) };
        }
        else if (tool.ProviderInstallationId is { } providerInstallationId)
        {
            var timeout = TimeSpan.FromSeconds(Math.Clamp(tool.ExecutionTimeoutSeconds, 1, 900));
            var callerKey = arguments.ValueKind == JsonValueKind.Object &&
                            arguments.TryGetProperty("idempotencyKey", out var idempotency) &&
                            idempotency.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(idempotency.GetString())
                ? idempotency.GetString()!
                : request.RequestId;
            var work = await inbox.EnqueueAsync(
                session.BusinessId,
                providerInstallationId,
                AgentWorkKind.Capability,
                tool.Capability,
                arguments,
                $"mcp-call:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{session.InstallationId}:{tool.Capability}:{callerKey}")))}",
                DateTimeOffset.UtcNow.Add(timeout),
                request.RequestId,
                sourceType: "AgentInstallation",
                sourceId: session.InstallationId,
                cancellationToken: cancellationToken);
            try
            {
                var providerValue = await inbox.WaitForResultAsync<JsonElement>(
                    work.Id,
                    TimeSpan.FromMilliseconds(250),
                    cancellationToken);
                terminal = new CapabilityResult
                {
                    RequestId = request.RequestId,
                    Succeeded = true,
                    Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(providerValue, JsonOptions))
                };
            }
            catch (AgentWorkReportedFailureException exception)
            {
                terminal = new CapabilityResult
                {
                    RequestId = request.RequestId,
                    Succeeded = false,
                    Error = exception.Message,
                    FailureCode = exception.FailureCode ?? "provider.rejected",
                    Retryable = exception.Retryable
                };
            }
        }
        else
        {
            terminal = null;
            var streamed = new List<CapabilityResult>();
            await foreach (var result in dispatcher.InvokeAsync(session, request, cancellationToken))
            {
                terminal = result;
                streamed.Add(result);
            }
            if (streamed.Count > 1 &&
                string.Equals(tool.Capability, CSweet.Agent.SDK.PlatformCapabilities.LlmChatStream, StringComparison.Ordinal))
                terminal = AggregateLlmStream(request.RequestId, streamed);
        }
        if (terminal is null)
            throw new InvalidOperationException("The platform capability returned no result.");

        if (!terminal.Succeeded)
        {
            logger.LogWarning(
                "Platform capability {Capability} ({ToolName}) failed for agent {AgentId}, installation {InstallationId}, request {RequestId}: {Error}",
                tool.Capability,
                tool.Name,
                session.AgentId,
                session.InstallationId,
                request.RequestId,
                string.IsNullOrWhiteSpace(terminal.Error)
                    ? "No failure reason was supplied by the capability handler."
                    : terminal.Error);
        }

        JsonNode? structured = null;
        string? contractViolation = null;
        if (!terminal.Payload.IsEmpty)
        {
            structured = JsonNode.Parse(terminal.Payload.Span);
            if (tool.OutputSchema is { } outputSchema && structured is not null)
                contractViolation = FindOutputContractViolation(terminal.Succeeded,
                    JsonSerializer.SerializeToElement(structured, JsonOptions), outputSchema);
        }
        await WriteCapabilityAuditAsync(
            audit, session, tool, request, terminal, cancellationToken, startedEventId);
        if (contractViolation is not null)
        {
            // The handler has already committed its effect, so reporting a failure would invite a
            // retry of work that happened. Return the saved result, tell the agent it must not
            // retry, and record the platform defect for the operator.
            logger.LogError(
                "Platform contract violation: capability {Capability} ({ToolName}) succeeded for agent {AgentId}, installation {InstallationId}, request {RequestId}, but its result does not match the declared output schema: {Violation}. The result was returned to the agent marked {FailureCode}; correct the tool's output declaration.",
                tool.Capability, tool.Name, session.AgentId, session.InstallationId, request.RequestId,
                contractViolation, ContractViolationCode);
            await WriteContractViolationAuditAsync(audit, session, tool, request, contractViolation, startedEventId);
        }
        return Results.Json(Success(id, new
        {
            content = new[] { new { type = "text", text = GetToolResponseText(terminal, maximumInlineTextBytes) } },
            structuredContent = structured,
            isError = !terminal.Succeeded,
            _meta = ResultMetadata(terminal, structured, contractViolation)
        }));
        }
        catch (Exception error)
        {
            await WriteCapabilityAuditAsync(audit, session, tool, request,
                new CapabilityResult { RequestId = request.RequestId, Succeeded = false, Error = error.Message,
                    FailureCode = error is OperationCanceledException ? "cancelled" : "capability_failed" },
                CancellationToken.None, startedEventId);
            throw;
        }
    }

    internal static CapabilityResult? ValidateToolInput(string requestId, JsonElement arguments, JsonElement schema,
        string? capability = null)
    {
        try { JsonSchemaValidator.Validate(arguments, schema); return null; }
        catch (InvalidOperationException error)
        {
            // A valid MCP tools/call envelope with invalid tool arguments is a tool failure,
            // not a transport failure. Existing SDKs consume this nonretryable result metadata.
            return new CapabilityResult { RequestId = requestId, Succeeded = false,
                Error = error.Message, FailureCode = "platform.capability.validation_failed", Retryable = false };
        }
    }

    private static async Task<IResult> StreamToolAsync(
        JsonElement? id,
        JsonElement root,
        HttpContext http,
        AgentSession session,
        McpToolCatalog catalog,
        CSweetDbContext db,
        IPlatformCapabilityDispatcher dispatcher,
        IAuditEventWriter audit,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var parameters = RequiredParameters(root);
        var name = parameters.GetProperty("name").GetString()
            ?? throw new JsonException();
        var tool = await catalog.FindAsync(name, session, db, cancellationToken)
            ?? throw new UnauthorizedAccessException("The tool is not in the current installation grant.");
        if (tool.ProviderInstallationId.HasValue)
            throw new InvalidOperationException("Provider-bound tools do not support the private streaming call.");

        var arguments = parameters.TryGetProperty("arguments", out var value)
            ? value
            : JsonDocument.Parse("{}").RootElement.Clone();
        var request = new RequestCapability
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Capability = tool.Capability,
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(arguments, JsonOptions))
        };

        var auditContext = await CurrentCapabilityAuditContextAsync(db, session, cancellationToken);
        var startedEventId = await audit.AppendAsync(new AuditEventWriteRequest(
            "agent.capability.started", "AgentCapability", Outcome: "Running",
            OrganizationId: RuntimeAuditIdentity.OrganizationId(session), EntityType: "Capability",
            EntityId: auditContext.AttemptId,
            Summary: $"{session.AgentId} invoked {tool.Name} ({tool.Capability}).",
            CorrelationId: request.RequestId, ExternalRequestId: request.RequestId,
            MetadataJson: JsonSerializer.Serialize(new { efficiencyKind = tool.Capability.StartsWith("platform.llm.", StringComparison.OrdinalIgnoreCase) ? "ModelControl" : "Tool", capability = tool.Capability, toolName = tool.Name, activityDescription = tool.ActivityDescription,
                activityWorkItemId = auditContext.WorkItemId, activityConversationId = CapabilityConversationId(tool, arguments) }),
            Actor: RuntimeAuditIdentity.Actor(session), ContentType: "application/json", Payload: request.Payload.Span.ToArray()), cancellationToken);
        try
        {
        JsonSchemaValidator.Validate(arguments, tool.InputSchema);
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache, no-transform";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.StartAsync(cancellationToken);

        CapabilityResult? terminal = null;
        var expectedSequence = 0;
        await foreach (var result in dispatcher.InvokeAsync(session, request, cancellationToken))
        {
            if (result.Sequence != expectedSequence)
                throw new InvalidOperationException("The platform capability returned an out-of-order stream.");
            expectedSequence++;
            terminal = result;
            await WriteStreamFrameAsync(http, result, cancellationToken);
        }

        if (terminal is null)
            throw new InvalidOperationException("The platform capability returned no result.");
        if (terminal.HasMore)
            throw new InvalidOperationException("The platform capability stream ended without a terminal frame.");
        if (!terminal.Succeeded)
        {
            logger.LogWarning(
                "Streaming platform capability {Capability} ({ToolName}) failed for agent {AgentId}, installation {InstallationId}, request {RequestId}: {Error}",
                tool.Capability, tool.Name, session.AgentId, session.InstallationId, request.RequestId,
                terminal.Error ?? "No failure reason was supplied by the capability handler.");
        }
        await WriteCapabilityAuditAsync(audit, session, tool, request, terminal, cancellationToken, startedEventId);
        return Results.Empty;
        }
        catch (Exception error)
        {
            await WriteCapabilityAuditAsync(audit, session, tool, request,
                new CapabilityResult { RequestId = request.RequestId, Succeeded = false, Error = error.Message,
                    FailureCode = error is OperationCanceledException ? "cancelled" : "capability_failed" },
                CancellationToken.None, startedEventId);
            throw;
        }
    }

    private static async Task WriteStreamFrameAsync(
        HttpContext http,
        CapabilityResult result,
        CancellationToken cancellationToken)
    {
        JsonNode? structured = null;
        if (!result.Payload.IsEmpty)
            structured = JsonNode.Parse(result.Payload.Span);
        var frame = JsonSerializer.Serialize(new
        {
            sequence = result.Sequence,
            hasMore = result.HasMore,
            structuredContent = structured,
            isError = !result.Succeeded,
            error = result.Error,
            failureCode = result.FailureCode,
            retryable = result.Retryable
        }, JsonOptions);
        await http.Response.WriteAsync($"id: {result.Sequence}\nevent: capability\ndata: {frame}\n\n", cancellationToken);
        await http.Response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Capability handlers report refusals as a <c>PlatformCapabilityError</c> payload ({"code":"Denied",...}) without a
    /// failure code. Without one the runtime sees a generic "capability.failed": the agent cannot tell a refusal from an
    /// outage and the ticket only says execution stopped unexpectedly. Carry the error code as platform.capability.*.
    /// </summary>
    internal static string? FailureCodeFromPayload(JsonNode? payload)
    {
        if (payload is not JsonObject error || error["code"] is not JsonValue value || !value.TryGetValue<string>(out var code) ||
            string.IsNullOrWhiteSpace(code) || code.Length > 64 || !code.All(char.IsLetter)) return null;
        var snake = string.Concat(code.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
        return "platform.capability." + snake;
    }

    /// <summary>
    /// Logs a rejected work-protocol request (claim, renew, progress, complete, fail, inference)
    /// before it is turned into an RPC error. The agent often treats these as best-effort, so without
    /// this record the first failure in a chain is invisible. Always returns false so the exception
    /// continues to its normal handler.
    /// </summary>
    internal static bool LogRejectedWorkRequest(ILoggerFactory loggerFactory, string method, HttpContext http, Exception exception)
    {
        if (!method.StartsWith("csweet/work/", StringComparison.Ordinal) &&
            !method.StartsWith("csweet/llm/", StringComparison.Ordinal) ||
            exception is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
            return false;
        loggerFactory.CreateLogger("CSweet.AgentHost.Broker.McpGateway").LogWarning(
            "The MCP gateway rejected '{Method}' for session {SessionId}: {ExceptionType}: {Reason}",
            method, http.Request.Headers["Mcp-Session-Id"].FirstOrDefault(), exception.GetType().Name, exception.Message);
        return false;
    }

    internal const string ContractViolationCode = "platform.contract_violation";

    internal static void ValidateSuccessfulToolOutput(bool succeeded, JsonElement payload, JsonElement schema)
    {
        // Error envelopes have their own shape; validating them as success hides the real denial.
        if (succeeded) JsonSchemaValidator.Validate(payload, schema);
    }

    /// <summary>Returns why a successful result breaks its declared output schema, or null when it conforms.</summary>
    internal static string? FindOutputContractViolation(bool succeeded, JsonElement payload, JsonElement schema)
    {
        try { ValidateSuccessfulToolOutput(succeeded, payload, schema); return null; }
        catch (InvalidOperationException error) { return error.Message; }
    }

    /// <summary>
    /// Builds the MCP result metadata. A failure carries its code and retry hint. A success whose
    /// payload breaks the tool's declared output schema is still a success, because the effect is
    /// committed, but it carries a non-retryable contract-violation marker so the agent continues
    /// when it can read the result and escalates instead of retrying when it cannot.
    /// </summary>
    internal static object? ResultMetadata(CapabilityResult terminal, JsonNode? structured, string? contractViolation) =>
        !terminal.Succeeded
            ? new
            {
                csweet = new
                {
                    failureCode = terminal.FailureCode ?? FailureCodeFromPayload(structured) ?? "capability.failed",
                    retryable = terminal.Retryable == true
                }
            }
            : contractViolation is null
                ? null
                : new
                {
                    csweet = new
                    {
                        contractViolation = new
                        {
                            code = ContractViolationCode,
                            message = $"The platform saved this result, but it does not match the tool's declared output schema: {contractViolation}",
                            retryable = false
                        }
                    }
                };

    private static Task<Guid> WriteContractViolationAuditAsync(
        IAuditEventWriter audit,
        AgentSession session,
        McpToolDescriptor tool,
        RequestCapability request,
        string violation,
        Guid? parentEventId) =>
        audit.AppendAsync(new AuditEventWriteRequest(
            "platform.capability.contract-violation",
            "AgentCapability",
            "Internal",
            "Failed",
            RuntimeAuditIdentity.OrganizationId(session),
            "Capability",
            Summary: $"{tool.Name} ({tool.Capability}) returned a result that breaks its declared output schema. The agent received the saved result marked non-retryable.",
            MetadataJson: JsonSerializer.Serialize(new { toolName = tool.Name, tool.Capability, tool.OwningService, violation }, JsonOptions),
            ExternalRequestId: request.RequestId,
            CorrelationId: request.RequestId,
            ParentEventId: parentEventId,
            Actor: RuntimeAuditIdentity.Actor(session),
            Target: new AuditTarget("PlatformService", tool.OwningService),
            ErrorCode: ContractViolationCode,
            ErrorMessage: violation),
            CancellationToken.None);
    internal static string GetToolResponseText(CapabilityResult result, int maximumInlineTextBytes = int.MaxValue)
    {
        if (!result.Payload.IsEmpty && result.Payload.Length <= maximumInlineTextBytes)
            return result.Payload.ToStringUtf8();
        if (!result.Payload.IsEmpty)
            return $"The capability returned {result.Payload.Length} bytes in structuredContent.";
        if (!string.IsNullOrWhiteSpace(result.Error))
            return result.Error;
        return result.Succeeded
            ? string.Empty
            : "The platform capability failed without an error message.";
    }

    private static CapabilityResult AggregateLlmStream(
        string requestId,
        IReadOnlyList<CapabilityResult> results)
    {
        var chunks = results
            .Where(x => x.Succeeded && !x.Payload.IsEmpty)
            .Select(x => JsonSerializer.Deserialize<CSweet.Agent.SDK.PlatformChatChunk>(x.Payload.Span, JsonOptions))
            .Where(x => x is not null)
            .Cast<CSweet.Agent.SDK.PlatformChatChunk>()
            .ToList();
        var failure = results.LastOrDefault(x => !x.Succeeded);
        if (failure is not null)
            return failure;
        var contents = chunks.SelectMany(x => x.Contents ?? []).ToList();
        var text = string.Concat(chunks.Select(x => x.Text));
        var inputTokens = chunks.Select(x => x.InputTokenCount).LastOrDefault(x => x.HasValue);
        var outputTokens = chunks.Select(x => x.OutputTokenCount).LastOrDefault(x => x.HasValue);
        var role = chunks.Select(x => x.Role).LastOrDefault(x => !string.IsNullOrWhiteSpace(x));
        var additional = chunks.Select(x => x.AdditionalUsageCounts).LastOrDefault(x => x is not null);
        var aggregate = new CSweet.Agent.SDK.PlatformChatChunk(
            string.IsNullOrEmpty(text) ? null : text,
            inputTokens,
            outputTokens,
            role,
            contents,
            additional);
        return new CapabilityResult
        {
            RequestId = requestId,
            Succeeded = true,
            ContentType = "application/json",
            Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(aggregate, JsonOptions)),
            Sequence = 0,
            HasMore = false
        };
    }

    private static async Task<IResult> RenewAsync(
        JsonElement? id,
        AgentSession session,
        McpAgentSessionService sessions,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var issue = await sessions.RenewAsync(session, cancellationToken);
        http.Response.Headers["Mcp-Session-Id"] = issue.Session.SessionId;
        return Results.Json(Success(id, new
        {
            _meta = new
            {
                csweet = new
                {
                    accessToken = issue.AccessToken,
                    expiresAt = issue.ExpiresAt,
                    grantRevision = issue.Session.Grant.Revision
                }
            }
        }));
    }

    internal static async Task<IResult> ClaimAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        AgentWorkInbox inbox,
        IAuditEventWriter audit,
        CancellationToken cancellationToken)
    {
        var parameters = RequiredParameters(root);
        var waitSeconds = parameters.TryGetProperty("waitSeconds", out var wait)
            ? Math.Clamp(wait.GetInt32(), 0, 25)
            : 25;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(waitSeconds);
        ClaimedAgentWork? work;
        do
        {
            work = await inbox.ClaimAsync(ToPersistedSession(session), cancellationToken);
            if (work is not null || waitSeconds == 0)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        } while (DateTimeOffset.UtcNow < deadline);

        if (work is not null)
        {
            await audit.AppendAsync(new AuditEventWriteRequest(
                "agent.work.claimed",
                "AgentWork",
                "Internal",
                "Accepted",
                RuntimeAuditIdentity.OrganizationId(session),
                "AgentWorkItem",
                work.WorkId,
                $"{session.AgentId} claimed {work.Kind.ToString().ToLowerInvariant()} work '{work.Name}'.",
                JsonSerializer.Serialize(new
                {
                    work.Attempt,
                    kind = work.Kind.ToString(),
                    work.Name,
                    work.LeaseExpiresAt,
                    work.Deadline
                }, JsonOptions),
                ExternalRequestId: id?.ToString(),
                CorrelationId: work.CorrelationId,
                Actor: RuntimeAuditIdentity.Actor(session)),
                cancellationToken);
        }

        return Results.Json(Success(id, new
        {
            work = work is null ? null : new
            {
                workId = work.WorkId,
                attempt = work.Attempt,
                kind = work.Kind.ToString(),
                name = work.Name,
                payload = work.Payload,
                leaseToken = work.LeaseToken,
                leaseExpiresAt = work.LeaseExpiresAt,
                deadline = work.Deadline,
                eventId = work.EventId,
                correlationId = work.CorrelationId,
                resources = work.Resources
            }
        }));
    }

    private static async Task<IResult> RenewWorkAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        AgentWorkInbox inbox,
        CancellationToken cancellationToken)
    {
        var p = RequiredParameters(root);
        var expiry = await inbox.RenewAsync(
            ToPersistedSession(session),
            p.GetProperty("workId").GetGuid(),
            p.GetProperty("attempt").GetInt32(),
            p.GetProperty("leaseToken").GetString()!,
            cancellationToken);
        return Results.Json(Success(id, new { leaseExpiresAt = expiry }));
    }

    private static async Task<IResult> ProgressAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        AgentWorkInbox inbox,
        CancellationToken cancellationToken)
    {
        var p = RequiredParameters(root);
        await inbox.AppendProgressAsync(
            ToPersistedSession(session),
            p.GetProperty("workId").GetGuid(),
            p.GetProperty("attempt").GetInt32(),
            p.GetProperty("leaseToken").GetString()!,
            p.GetProperty("sequence").GetInt64(),
            p.GetProperty("value").Clone(),
            cancellationToken);
        return Results.Json(Success(id, new { accepted = true }));
    }

    private static async Task<IResult> CompleteWorkAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        AgentWorkInbox inbox,
        IAuditEventWriter audit,
        CancellationToken cancellationToken)
    {
        var p = RequiredParameters(root);
        var result = p.GetProperty("result");
        var workId = p.GetProperty("workId").GetGuid();
        var attempt = p.GetProperty("attempt").GetInt32();
        var succeeded = result.GetProperty("succeeded").GetBoolean();
        var errorMessage = result.TryGetProperty("error", out var error) ? error.GetString() : null;
        var failureCode = result.TryGetProperty("failureCode", out var code) && code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;
        var retryable = result.TryGetProperty("retryable", out var retry) &&
            retry.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? retry.GetBoolean()
                : (bool?)null;
        await inbox.CompleteAsync(
            ToPersistedSession(session),
            workId,
            attempt,
            p.GetProperty("leaseToken").GetString()!,
            new AgentWorkCompletion(
                succeeded,
                result.TryGetProperty("value", out var value) ? value.Clone() : null,
                errorMessage,
                failureCode,
                retryable),
            cancellationToken);
        await audit.AppendAsync(new AuditEventWriteRequest(
            succeeded ? "agent.work.completed" : "agent.work.failed",
            "AgentWork",
            "Internal",
            succeeded ? "Completed" : "Failed",
            RuntimeAuditIdentity.OrganizationId(session),
            "AgentWorkItem",
            workId,
            $"{session.AgentId} completed work attempt {attempt} {(succeeded ? "successfully" : "with an error")}.",
            JsonSerializer.Serialize(new { attempt }, JsonOptions),
            ExternalRequestId: id?.ToString(),
            Actor: RuntimeAuditIdentity.Actor(session),
            ErrorCode: succeeded ? null : "agent_reported_failure",
            ErrorMessage: errorMessage),
            cancellationToken);
        return Results.Json(Success(id, new { accepted = true }));
    }

    private static async Task<IResult> FailWorkAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        AgentWorkInbox inbox,
        IAuditEventWriter audit,
        CancellationToken cancellationToken)
    {
        var p = RequiredParameters(root);
        var workId = p.GetProperty("workId").GetGuid();
        var attempt = p.GetProperty("attempt").GetInt32();
        var errorMessage = p.GetProperty("error").GetString() ?? "Agent work failed.";
        await inbox.FailAsync(
            ToPersistedSession(session),
            workId,
            attempt,
            p.GetProperty("leaseToken").GetString()!,
            errorMessage,
            cancellationToken);
        await audit.AppendAsync(new AuditEventWriteRequest(
            "agent.work.failed",
            "AgentWork",
            "Internal",
            "Failed",
            RuntimeAuditIdentity.OrganizationId(session),
            "AgentWorkItem",
            workId,
            $"{session.AgentId} failed work attempt {attempt}.",
            JsonSerializer.Serialize(new { attempt }, JsonOptions),
            ExternalRequestId: id?.ToString(),
            Actor: RuntimeAuditIdentity.Actor(session),
            ErrorCode: "agent_work_failed",
            ErrorMessage: errorMessage),
            cancellationToken);
        return Results.Json(Success(id, new { accepted = true }));
    }

    private static async Task<IResult> CompleteRuntimeAsync(
        JsonElement? id,
        JsonElement root,
        AgentSession session,
        IAgentRuntimeSignalService runtimeSignals,
        CancellationToken cancellationToken)
    {
        var payload = RequiredParameters(root).GetRawText();
        await runtimeSignals.RecordCompletionAsync(
            Guid.Parse(session.RuntimeInstanceId),
            Guid.Parse(session.TickId),
            Guid.Parse(session.InstallationId),
            payload,
            cancellationToken);
        return Results.Json(Success(id, new { accepted = true }));
    }

    private static CSweet.Domain.Setup.McpAgentSession ToPersistedSession(AgentSession session) => new()
    {
        Id = Guid.Parse(session.SessionId),
        RuntimeInstanceId = Guid.Parse(session.RuntimeInstanceId),
        TickId = Guid.Parse(session.TickId),
        AgentInstallationId = Guid.Parse(session.InstallationId),
        OrganizationId = session.BusinessId,
        GrantRevision = session.Grant.Revision
    };

    private static JsonElement RequiredParameters(JsonElement root) =>
        root.TryGetProperty("params", out var parameters) &&
        parameters.ValueKind == JsonValueKind.Object
            ? parameters
            : throw new JsonException();

    private static async Task<byte[]?> ReadLimitedBodyAsync(
        Stream stream,
        int maximumRequestBytes,
        CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
                return buffer.ToArray();
            if (buffer.Length + read > maximumRequestBytes)
                return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
    }

    private static string? ReadBearerToken(string? authorization)
    {
        const string prefix = "Bearer ";
        return authorization?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
            ? authorization[prefix.Length..].Trim()
            : null;
    }

    private static object Success(JsonElement? id, object result) =>
        new { jsonrpc = "2.0", id, result };

    private static IResult RpcError(JsonElement? id, int code, string message, int status) =>
        Results.Json(new { jsonrpc = "2.0", id, error = new { code, message } }, statusCode: status);

    private static Task<Guid> WriteAuditAsync(
        IAuditEventWriter audit,
        AgentSession session,
        string operation,
        string outcome,
        string? error,
        CancellationToken cancellationToken)
    {
        var (eventType, category, summary) = operation switch
        {
            "initialize" => ("mcp.session.established", "Mcp", $"{session.AgentId} established an MCP runtime session."),
            "csweet/session/renew" => ("mcp.session.renewed", "Mcp", $"{session.AgentId} renewed its MCP runtime session."),
            "csweet/runtime/complete" => ("agent.runtime.completed", "AgentRuntime", $"{session.AgentId} reported runtime completion."),
            _ => ("mcp.runtime.operation", "Mcp", $"{session.AgentId} completed {operation}.")
        };
        return audit.AppendAsync(new AuditEventWriteRequest(
            eventType,
            category,
            "Internal",
            outcome,
            RuntimeAuditIdentity.OrganizationId(session),
            "McpMethod",
            Summary: summary,
            Actor: RuntimeAuditIdentity.Actor(session),
            ErrorCode: error is null ? null : "operation_failed",
            ErrorMessage: error),
            cancellationToken);
    }

    internal static Guid? CapabilityConversationId(McpToolDescriptor tool, JsonElement arguments) =>
        tool.Capability == "communication.message.send.v1" && arguments.ValueKind == JsonValueKind.Object &&
        arguments.TryGetProperty("chatId", out var chat) && chat.ValueKind == JsonValueKind.String && chat.TryGetGuid(out var id) ? id : null;

    private static async Task<(Guid? AttemptId, Guid? WorkItemId)> CurrentCapabilityAuditContextAsync(CSweetDbContext db, AgentSession session, CancellationToken token)
    {
        if (!Guid.TryParse(session.RuntimeInstanceId, out var runtime) || !Guid.TryParse(session.InstallationId, out var installation)) return (null, null);
        if (Guid.TryParse(session.BusinessId, out var chiefOrganization))
            await CSweet.Infrastructure.WorkManagement.ChiefWorkCards.RequireActiveAsync(db, chiefOrganization, installation, runtime, token);
        var now = DateTimeOffset.UtcNow;
        var active = await db.AgentWorkAttempts.AsNoTracking().Where(x => x.RuntimeInstanceId == runtime &&
            x.FinishedAt == null && x.LeaseExpiresAt > now && x.AgentWorkItem!.AgentInstallationId == installation &&
            x.AgentWorkItem.OrganizationId == session.BusinessId).Select(x => x.Id).Take(2).ToArrayAsync(token);
        // Ambiguous concurrent execution is explicitly uncorrelated, never attributed by employee or proximity.
        if (active.Length != 1 || !Guid.TryParse(session.BusinessId, out var organization)) return (null, null);
        var workItem = await db.WorkExecutionContexts.AsNoTracking().Where(x => x.Id == active[0] && x.OrganizationId == organization)
            .Select(x => x.WorkItemId ?? x.RootWorkItemId).SingleOrDefaultAsync(token);
        return (active[0], workItem);
    }

    private static Task<Guid> WriteCapabilityAuditAsync(
        IAuditEventWriter audit,
        AgentSession session,
        McpToolDescriptor tool,
        RequestCapability request,
        CapabilityResult result,
        CancellationToken cancellationToken,
        Guid? parentEventId = null)
    {
        var input = request.Payload.Span;
        var output = result.Payload.Span;
        return audit.AppendAsync(new AuditEventWriteRequest(
            "agent.capability.executed",
            "AgentCapability",
            "Internal",
            result.Succeeded ? "Completed" : "Failed",
            RuntimeAuditIdentity.OrganizationId(session),
            "Capability",
            Summary: $"{session.AgentId} invoked {tool.Name} ({tool.Capability}).",
            MetadataJson: JsonSerializer.Serialize(new
            {
                toolName = tool.Name,
                activityDescription = tool.ActivityDescription,
                tool.Capability,
                executionPolicy = tool.ExecutionPolicy.ToString(),
                tool.RiskClass,
                tool.ApprovalBehavior,
                tool.OwningService,
                recoverySchema = 1,
                failureCode = result.FailureCode,
                retryable = result.Retryable,
                inputBytes = input.Length,
                inputSha256 = Convert.ToHexString(SHA256.HashData(input)),
                outputBytes = output.Length,
                outputSha256 = Convert.ToHexString(SHA256.HashData(output))
            }, JsonOptions),
            ExternalRequestId: request.RequestId,
            CorrelationId: request.RequestId,
            ParentEventId: parentEventId,
            Actor: RuntimeAuditIdentity.Actor(session),
            Target: new AuditTarget(
                tool.ProviderInstallationId.HasValue ? "AgentInstallation" : "PlatformService",
                tool.OwningService,
                InstallationId: tool.ProviderInstallationId),
            ErrorCode: result.Succeeded ? null : "capability_failed",
            ErrorMessage: result.Error,
            ContentType: "application/json",
            Payload: JsonSerializer.SerializeToUtf8Bytes(new { arguments = AuditBody(input), result = AuditBody(output) })),
            cancellationToken);
    }
    private static object AuditBody(ReadOnlySpan<byte> bytes)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(bytes); }
        catch (JsonException) { return Encoding.UTF8.GetString(bytes); }
    }

}
