using CSweet.AgentHost.Broker;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using CSweet.Application.Setup;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure;
using CSweet.Infrastructure.Agents;
using CSweet.Memory;
using Microsoft.AspNetCore.RateLimiting;
using CSweet.TrustedServices;

var reconcileWaits = args.FirstOrDefault() == "--reconcile-pipeline-waits";
var reconcileEvidence = args.FirstOrDefault() == "--reconcile-deferred-evidence";
var builder = WebApplication.CreateBuilder(reconcileWaits || reconcileEvidence ? [] : args);

builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, "first-party-agents.json"),
    optional: false,
    reloadOnChange: false);

builder.AddServiceDefaults();
builder.AddCSweetInfrastructure();
builder.Services.AddHostedService<AgentCatalogWarmupService>();
builder.Services.AddScoped<IPlatformCapabilityDispatcher, PlatformCapabilityDispatcher>();
builder.Services.AddScoped<CSweet.Infrastructure.Setup.PluginSetupAssistancePolicy>();
builder.Services.AddScoped<McpToolCatalog>();
builder.Services.AddOptions<McpGatewayOptions>()
    .Bind(builder.Configuration.GetSection(McpGatewayOptions.SectionName))
    .Validate(options => options.MaximumRequestBytes > 0 && options.MaximumInlineTextBytes > 0,
        "MCP gateway limits must be positive.")
    .ValidateOnStart();
builder.Services.AddScoped<IPlatformCapabilityHandler, ConnectorActionCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ProjectHealthCapabilityHandler>();
builder.Services.AddHostedService<ProjectHealthWorker>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AgentWorkInbox>();
builder.Services.AddScoped<AgentWorkRouter>();
builder.Services.AddScoped<McpAgentSessionService>();
builder.Services
    .AddOptions<AgentOnboardingDeliveryOptions>()
    .Bind(builder.Configuration.GetSection(AgentOnboardingDeliveryOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddHostedService<ManagementReviewScheduler>();
builder.Services.AddHostedService<AgentAttentionScheduler>();
builder.Services.AddHostedService<AgentOnboardingEventDispatcher>();
builder.Services.AddScoped<CSweet.Infrastructure.Setup.PluginSetupObligationDispatcher>();
builder.Services.AddHostedService<PluginSetupObligationWorker>();
builder.Services.AddHostedService<PluginConnectionCleanupWorker>();
builder.Services.AddHostedService<PluginAccountSetupWorker>();
builder.Services.AddHostedService<ConnectorActionWorker>();
builder.Services.AddScoped<ConnectorActionEventDispatcher>();
builder.Services.AddSingleton<AgentPlatformEventWake>();
builder.Services.AddHostedService<AgentPlatformEventListener>();
builder.Services.AddHostedService<AgentPlatformEventDispatcher>();
builder.Services.AddHostedService<PersonalTodoReconciliationWorker>();
builder.Services.AddHostedService<WorkTrackingWorker>();
builder.Services.AddHostedService<BusinessCalendarWorker>();
builder.Services.AddScoped<IAgentRuntimeSignalService, AgentRuntimeSignalService>();
builder.Services.AddScoped<AgentEmployeeIdentityResolver>();
builder.Services.AddScoped<PlatformLlmCapabilityHandler>();
var llmQueue = builder.Configuration.GetSection(PlatformLlmJobOptions.SectionName).Get<PlatformLlmJobOptions>() ?? new();
if (llmQueue.MaximumQueuedRequests < 1 ||
    llmQueue.GenerationTimeoutSeconds < 0 || llmQueue.ProviderSilenceTimeoutSeconds < 0 || llmQueue.MaximumRequestBytes < 0 ||
    llmQueue.MaximumMessageCount < 0 || llmQueue.MaximumMessageCharacters < 0 || llmQueue.MaximumToolCount < 1)
    throw new InvalidOperationException("The LLM queue limits are invalid.");
builder.Services.AddSingleton(llmQueue);
builder.Services.AddScoped<IPlatformLlmJobExecutor, PlatformLlmJobExecutor>();
builder.Services.AddSingleton<ModelStreamRegistry>();
builder.Services.AddHostedService(services => services.GetRequiredService<ModelStreamRegistry>());
builder.Services.AddSingleton<PlatformLlmJobService>();
builder.Services.AddHostedService(services => services.GetRequiredService<PlatformLlmJobService>());
builder.Services.AddScoped<IPlatformCapabilityHandler, PlatformGenAiCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, GenericMediaCapabilityHandler>();
builder.Services.AddHostedService<CSweet.Infrastructure.GenAi.GenAiJobWorker>();
builder.Services.AddSingleton<IMemoryStore>(_ => new PostgreSqlMemoryStore(
    builder.Configuration.GetConnectionString("Postgres")
    ?? builder.Configuration.GetConnectionString("csweet")
    ?? throw new InvalidOperationException("A PostgreSQL connection is required for platform memory.")));
builder.Services.AddScoped<PlatformMemoryCapabilityHandler>();
builder.Services.AddScoped<IPlatformMemoryReadEvidence, PlatformMemoryReadEvidence>();
builder.Services.AddScoped<PlatformWebProxyCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ResearchCapabilityHandler>();
builder.Services.AddScoped<CSweet.Infrastructure.Setup.ExecutionCheckpointStore>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ExecutionCheckpointCapabilityHandler>();
builder.Services.AddHostedService<ExecutionCheckpointCleanupService>();
builder.Services.AddHttpClient("searxng-research").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<PlatformWebSocketCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, LlmPlatformCapabilityAdapter>();
builder.Services.AddScoped<IPlatformCapabilityHandler, MemoryPlatformCapabilityAdapter>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WebPlatformCapabilityAdapter>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WebSocketPlatformCapabilityAdapter>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkforcePlatformCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkstreamGovernanceCapabilityHandler>();
builder.Services.AddScoped<DeliveryEvidenceCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler>(services => services.GetRequiredService<DeliveryEvidenceCapabilityHandler>());
 builder.Services.AddScoped<WorkManagementCapabilityHandler>();
builder.Services.AddHostedService<ToolchainCertificationWorker>();
builder.Services.AddHostedService<ProjectPipelineWorker>();
builder.Services.AddHostedService<ResourceFulfillmentWorker>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ResourceFulfillmentCapabilityHandler>();
builder.Services.AddHostedService<AgentCoordinationRecoveryDispatcher>();
builder.Services.AddScoped<CSweet.Agent.SDK.IWorkforceCatalogProvider>(services =>
    services.GetRequiredService<CSweet.Infrastructure.Marketplace.MarketplaceDiscoveryClient>());
if (builder.Environment.IsDevelopment() &&
    builder.Configuration.GetValue<bool>("DevelopmentMarketplace:Enabled"))
    builder.Services.AddScoped<CSweet.Agent.SDK.IWorkforceCatalogProvider, DevelopmentWorkforceMarketplaceProvider>();
builder.Services.AddScoped<IPlatformCapabilityHandler, CommunicationHubCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, AgentCoordinationCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, DelegationCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, AgentOnboardingCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ChiefLeadershipCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ManagementReportCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, CompanyReportingCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, PluginOperationsCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkIssueCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkRecoveryCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, PlatformMediaTransferCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkManagementCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, PersonalTodoCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, WorkDeliveryCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, CalendarCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ArtifactCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, InfrastructurePlatformCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ComputeCapabilityHandler>();
var agentBrokerKey = builder.Configuration["CSweet:SourceControl:AgentBrokerKeyBase64"];
var coreBrokerBaseUrl = builder.Configuration["CSweet:SourceControl:CoreBrokerBaseUrl"];
if (HasValidBrokerConfiguration(agentBrokerKey, coreBrokerBaseUrl, out var coreBrokerUri))
{
    builder.Services.AddTransient<AgentBrokerAuthenticationHandler>();
    builder.Services.AddHttpClient<CoreWorkspaceBrokerClient>(client =>
        client.BaseAddress = coreBrokerUri)
        .AddHttpMessageHandler<AgentBrokerAuthenticationHandler>();
    builder.Services.AddTransient<ITrustedGitHostClient>(services =>
        services.GetRequiredService<CoreWorkspaceBrokerClient>());
}
else
{
    builder.Services.AddSingleton<ITrustedGitHostClient, UnavailableTrustedGitHostClient>();
}
builder.Services.AddScoped<GitWorkspaceCapabilityHandler>();
builder.Services.AddScoped<IPlatformCapabilityHandler>(services => services.GetRequiredService<GitWorkspaceCapabilityHandler>());
builder.Services.AddScoped<IPlatformCapabilityHandler, TaskDeliveryCapabilityHandler>();
builder.Services.AddScoped<ProjectCapabilityPolicy>();
builder.Services.AddScoped<IPlatformCapabilityHandler, ProjectIntakeCapabilityHandler>();
builder.Services.AddScoped<IAgentMemoryIdentityResolver, AgentMemoryIdentityResolver>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        // Anonymous ingress replenishes in ten-second segments. Authenticated work is
        // governed by its grants and provider admission, not this request counter.
        context.HttpContext.Response.Headers.RetryAfter = "10";
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("mcp-session", new McpIngressPolicy());
});

var app = builder.Build();

if (reconcileEvidence)
{
    if (args.Length is not (7 or 8) || args.Length == 8 && args[7] != "--preview")
        throw new ArgumentException("Usage: --reconcile-deferred-evidence <organization> <project> <plan> <revision> <correction> <successor> [--preview]");
    await using var scope = app.Services.CreateAsyncScope();
    var delivery = (CSweet.Infrastructure.WorkManagement.WorkDeliveryService)scope.ServiceProvider
        .GetRequiredService<CSweet.Application.WorkManagement.IWorkDeliveryService>();
    var preview = args.Length == 8;
    var changed = await delivery.ReconcileDeferredEvidenceAsync(Guid.Parse(args[1]), Guid.Parse(args[2]),
        Guid.Parse(args[3]), long.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),
        Guid.Parse(args[5]), Guid.Parse(args[6]), preview, CancellationToken.None);
    Console.WriteLine($"Evidence transfers {(preview ? "eligible" : "applied")}: {(changed ? 1 : 0)}");
    return;
}

if (reconcileWaits)
{
    await using (app) await PipelineWaitReconciliation.RunAsync(app.Services, args);
    return;
}

app.UseMiddleware<CSweet.ServiceDefaults.RequestAbortedMiddleware>();
app.Use(async (context, next) =>
{
    if ((context.Request.Path == "/mcp" && HttpMethods.IsPost(context.Request.Method)) ||
        context.Request.Path.StartsWithSegments("/git/workspaces"))
        await McpIngressPolicy.AuthenticateAsync(context,
            context.RequestServices.GetRequiredService<McpAgentSessionService>());
    await next(context);
});
app.UseRateLimiter();
app.MapGet("/internal/model-stream", (HttpContext http, ModelStreamRegistry streams,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection, CancellationToken ct) =>
    streams.ServeAsync(http, protection, ct));
app.MapCSweetMcpGateway();
app.MapAgentWorkspaceGitEndpoints();
app.MapHealthChecks("/health");
app.MapGet("/", () => Results.Ok(new
{
    service = "CSweet.AgentHost",
    status = "ok",
    protocol = "csweet-plugin-v2",
    agentRuntime = "mcp-and-workspace-git"
}));

app.Run();

static bool HasValidBrokerConfiguration(string? key, string? baseUrl, out Uri uri)
{
    uri = null!;
    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(baseUrl))
        return false;
    try
    {
        if (Convert.FromBase64String(key).Length < 32 ||
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https" or "https+http"))
            return false;
        uri = parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");
        return true;
    }
    catch (FormatException)
    {
        return false;
    }
}

public partial class Program;
