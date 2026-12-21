using Microsoft.Extensions.Hosting;
using CSweet.WorkerHost;
using CSweet.Infrastructure;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.Communications;

var builder = Host.CreateApplicationBuilder(args);

// Add service defaults (health checks, OpenTelemetry, resilience)
builder.AddServiceDefaults();
builder.AddCSweetInfrastructure();
builder.Services.AddCommunicationPluginRuntime();

builder.Services.AddHostedService<AgentRuntimeStartupCleanupWorker>();
builder.Services.AddHostedService<AgentBuildWorker>();
builder.Services.AddSingleton<AgentScheduleWake>();
builder.Services.AddHostedService<AgentScheduleListener>();
builder.Services.AddHostedService<AgentScheduleWorker>();
builder.Services.AddHostedService<AgentRuntimeCleanupWorker>();
builder.Services.AddHostedService<PluginBootstrapWorker>();
builder.Services.AddHostedService<CommunicationDeliveryWorker>();
builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.TicketFailureExplanationService>();
builder.Services.AddHostedService<TicketFailureExplanationWorker>();
builder.Services.AddHostedService<RepositoryProvisioningWorker>();
builder.Services.AddHostedService<ExecutionFleetReconciliationWorker>();

var host = builder.Build();
host.Run();
