using CSweet.Application.PersonalAssistant;
using CSweet.Infrastructure.PersonalAssistant;
using CSweet.Application.Core;
using CSweet.Application.Agents;
using CSweet.Application.Communications;
using CSweet.Application.Notifications;
using CSweet.Application.Auth;
using CSweet.Application.BusinessOnboarding;
using CSweet.Application.Llm;
using CSweet.Application.Planning;
using CSweet.Application.Setup;
using CSweet.AI.AgentFramework;
using CSweet.AI.Providers;
using CSweet.Infrastructure.BusinessOnboarding;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Notifications;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Planning;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.GenAi;
using CSweet.Application.GenAi;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Marketplace;
using CSweet.Infrastructure.Agents;
using CSweet.Application.Security;
using CSweet.Application.Marketplace;
using CSweet.Application.WorkManagement;
using CSweet.Application.SourceControl;
using CSweet.Application.Analytics;
using CSweet.Application.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CSweet.Memory;
using CSweet.Communications.Abstractions;
using CSweet.Infrastructure.WorkManagement;
using CSweet.Infrastructure.SourceControl;
using CSweet.Infrastructure.Analytics;
using CSweet.Infrastructure.Infrastructure;
using CSweet.TrustedServices;
using CSweet.AgentBroker;
using CSweet.ExecutionArtifacts;

namespace CSweet.Infrastructure;

public static class DependencyInjection
{
    public static IHostApplicationBuilder AddCSweetInfrastructure(this IHostApplicationBuilder builder)
    {
        var connectionString = builder.Configuration.GetConnectionString("Postgres")
            ?? builder.Configuration.GetConnectionString("csweet");

        builder.Services.AddDbContext<CSweetDbContext>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseNpgsql(connectionString);
                return;
            }

            throw new InvalidOperationException("ConnectionStrings:Postgres or ConnectionStrings:csweet must be configured.");
        });

        builder.Services.AddScoped<BusinessSuggestionService>();
        builder.Services.AddScoped<Finance.BankFeedService>();
        builder.Services.AddHttpClient<Finance.FinanceProviderClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ActivityHeadersPropagator = null
        });
        builder.Services.AddHttpClient<Finance.SimpleFinBridge>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ActivityHeadersPropagator = null
        });
        builder.Services.AddScoped<StaffingCorrectionService>();
        builder.Services.AddScoped<CSweet.Infrastructure.Core.ResourceFulfillmentService>();
        builder.Services.AddScoped<CSweet.Infrastructure.Core.IResourceFulfillmentHandler, CSweet.Infrastructure.Core.NodeToolchainFulfillmentHandler>();
        builder.Services.AddDataProtection()
            .SetApplicationName("CSweet")
            .PersistKeysToDbContext<CSweetDbContext>();

        // Identity's SignInManager depends on the authentication scheme provider even in
        // non-web hosts such as CSweet.Migrator. The API adds the cookie schemes separately.
        builder.Services.AddAuthentication();

        builder.Services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.SignIn.RequireConfirmedAccount = true;
                options.User.RequireUniqueEmail = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddSignInManager()
            .AddEntityFrameworkStores<CSweetDbContext>()
            .AddDefaultTokenProviders();

        builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
        builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
        builder.Services.AddScoped<IUserConfirmation<ApplicationUser>, RootUserConfirmation>();
        builder.Services.AddScoped<IEmailDeliveryConfigurationProvider, EmailDeliveryConfigurationProvider>();
        builder.Services.AddScoped<IAccountEmailSender, SmtpAccountEmailSender>();
        builder.Services.AddScoped<IEmailDeliveryProfileService, EmailDeliveryProfileService>();
        builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();

        builder.Services.AddScoped<ISetupService, SetupService>();
        builder.Services.AddScoped<CSweet.Application.WorkManagement.IBusinessCalendarService, CSweet.Infrastructure.WorkManagement.BusinessCalendarService>();
        builder.Services.AddScoped<IExecutionFleetService, ExecutionFleetService>();
        builder.Services.AddSingleton<OfficeCertificateChallenges>();
        builder.Services.AddScoped<IExecutionPoolAdministrationService, ExecutionPoolAdministrationService>();
        builder.Services.AddOptions<ExecutionFleetOptions>()
            .Bind(builder.Configuration.GetSection(ExecutionFleetOptions.SectionName));
        builder.Services.AddOptions<ExecutionNodeCertificateAuthorityOptions>()
            .Bind(builder.Configuration.GetSection(ExecutionNodeCertificateAuthorityOptions.SectionName));
        builder.Services.AddSingleton<IExecutionNodeCertificateAuthority, ExecutionNodeCertificateAuthority>();
        builder.Services.AddScoped<IExecutionWorkloadOrchestrator, ExecutionWorkloadOrchestrator>();
        builder.Services.AddScoped<ExecutionArtifactGrantLeaseService>();
        var executionBrokerLimits = builder.Configuration
            .GetSection(ExecutionBrokerLimitsOptions.SectionName)
            .Get<ExecutionBrokerLimitsOptions>() ?? new ExecutionBrokerLimitsOptions();
        if (executionBrokerLimits.MaximumRequestCount < 1 || executionBrokerLimits.MaximumRequestBodyBytes < 1 ||
            executionBrokerLimits.MaximumResponseBodyBytes < 1 || executionBrokerLimits.MaximumFrameBytes < 1)
            throw new InvalidOperationException("The execution broker limits are invalid.");
        builder.Services.AddSingleton(executionBrokerLimits);
        builder.Services.AddScoped<IExecutionBrokerSessionRunner, ExecutionBrokerSessionRunner>();
        builder.Services.AddSingleton<IAuditExecutionContextAccessor, AuditExecutionContextAccessor>();
        builder.Services.AddSingleton<IAuditEventWriter, AuditEventWriter>();
        builder.Services.AddSingleton(CSweet.Infrastructure.Compute.ComputePreparationMode.FromHost(builder.Environment, builder.Configuration));
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeDefaultsService>();
        builder.Services.AddScoped<CSweet.Application.Compute.IComputeDefaults>(sp => sp.GetRequiredService<CSweet.Infrastructure.Compute.ComputeDefaultsService>());
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeRegistry>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeGrantAdministration>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputePublicationAccess>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeDependencyAccess>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeBuildInputAccess>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeEvidencePartAccess>();
        builder.Services.AddScoped<CSweet.Application.Compute.IComputeNodeTrust>(sp => sp.GetRequiredService<CSweet.Infrastructure.Compute.ComputeRegistry>());
        builder.Services.AddScoped<CSweet.Application.Compute.IComputeTemplateCatalog>(sp => sp.GetRequiredService<CSweet.Infrastructure.Compute.ComputeRegistry>());
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeBroker>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeFailedProvisionCleanup>();
        builder.Services.AddScoped<CSweet.Application.Compute.IComputeBroker>(sp => sp.GetRequiredService<CSweet.Infrastructure.Compute.ComputeBroker>());
        builder.Services.Configure<CSweet.Infrastructure.Compute.ComputeSigningOptions>(options => options.AutoProvisionDevelopmentCertificate = builder.Environment.IsDevelopment());
        builder.Services.Configure<CSweet.Infrastructure.Compute.ComputeSigningOptions>(builder.Configuration.GetSection(CSweet.Infrastructure.Compute.ComputeSigningOptions.SectionName));
        builder.Services.AddSingleton<CSweet.Application.Compute.IComputeDispatchSigner, CSweet.Infrastructure.Compute.ComputeDispatchSigner>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeDispatchAuthorizer>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeProviderWorkRequestVerifier>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeProviderWorkService>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeProviderResultVerifier>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeResultReconciler>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeMaintenanceVerifier>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeMaintenanceIngestor>();
        builder.Services.AddScoped<CSweet.Infrastructure.Setup.AuditOutboxDispatcher>();
        builder.Services.AddScoped<AuditHistoryImporter>();
        builder.Services.AddHostedService<CSweet.Infrastructure.Setup.AuditOutboxWorker>();
        builder.Services.AddScoped<ISecurityAuditService, SecurityAuditService>();
        builder.Services.AddScoped<IScopedActionAuthorizationService, ScopedActionAuthorizationService>();
        builder.Services.AddScoped<IAgentRuntimeSettingsService, AgentRuntimeSettingsService>();
        var artifactRoot = ResolveAgentRuntimePath(
            builder.Configuration,
            "CSweet:AgentRuntime:Artifacts:RootPath",
            "artifacts");
        var artifactStore = builder.Configuration.GetSection(ArtifactStoreOptions.SectionName)
            .Get<ArtifactStoreOptions>() ?? new ArtifactStoreOptions();
        artifactStore.RootPath = artifactRoot;
        var artifactStoreProvider = artifactStore.ValidatedProvider();
        builder.Services.AddSingleton(artifactStore);
        builder.Services.AddSingleton<IAgentArtifactSigner, DataProtectionAgentArtifactSigner>();
        builder.Services.AddSingleton<FileSystemAgentArtifactStore>();
        if (artifactStoreProvider == "s3")
        {
            var s3 = builder.Configuration.GetSection(S3ArtifactStoreOptions.SectionName)
                .Get<S3ArtifactStoreOptions>() ?? new S3ArtifactStoreOptions();
            s3.Validate();
            builder.Services.AddSingleton(s3);
            builder.Services.AddSingleton<IS3ArtifactObjectClient, AmazonS3ArtifactObjectClient>();
            builder.Services.AddSingleton<IAgentArtifactStore, S3AgentArtifactStore>();
        }
        else
        {
            builder.Services.AddSingleton<IAgentArtifactStore>(services =>
                services.GetRequiredService<FileSystemAgentArtifactStore>());
        }
        var agentHostBroker = builder.Configuration.GetSection(AgentHostBrokerOptions.SectionName)
            .Get<AgentHostBrokerOptions>() ?? new AgentHostBrokerOptions();
        // Aspire gives each named endpoint a concrete, host-reachable address. Prefer that
        // address when available so runtime broker traffic never falls through to DNS for
        // the logical resource name (which is not resolvable by a Windows host process).
        var aspireAgentHostEndpoint = builder.Configuration["AGENTHOST_MCP"];
        if (!string.IsNullOrWhiteSpace(aspireAgentHostEndpoint))
            agentHostBroker.BaseUrl = aspireAgentHostEndpoint;
        var agentHostBaseUri = agentHostBroker.ValidatedBaseUri();
        builder.Services.AddSingleton(agentHostBroker);
        builder.Services.AddHttpClient(nameof(AgentHostBrokerOperationHandler), client =>
        {
            client.BaseAddress = agentHostBaseUri;
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        builder.Services.AddSingleton<IAgentBrokerOperationHandler, AgentHostBrokerOperationHandler>();
        builder.Services.AddScoped<AgentImportPreviewService>();
        builder.Services.AddScoped<AgentCatalogImportPolicy>();
        builder.Services.AddScoped<IAgentImportPreviewService>(sp => sp.GetRequiredService<AgentImportPreviewService>());
        builder.Services.AddScoped<IPluginImportService>(sp => sp.GetRequiredService<AgentImportPreviewService>());
        builder.Services.AddScoped<IPluginArchiveImportService, PluginArchiveImportService>();
        builder.Services.AddScoped<IPluginBundleImportService, PluginBundleImportService>();
        builder.Services.AddSingleton<IPluginManifestReader, PluginManifestReader>();
        builder.Services.AddScoped<IAgentUpdateService, AgentUpdateService>();
        builder.Services.AddScoped<IAgentDefinitionService, AgentDefinitionService>();
        builder.Services.AddScoped<AgentInstallationService>();
        builder.Services.AddScoped<IAgentInstallationService>(sp => sp.GetRequiredService<AgentInstallationService>());
        builder.Services.AddScoped<IBundledAssistantInstallationService>(sp => sp.GetRequiredService<AgentInstallationService>());
        builder.Services.AddScoped<IPluginInstallationService>(sp => sp.GetRequiredService<AgentInstallationService>());
        builder.Services.AddScoped<IBusinessAgentInstallationCleanup>(sp => sp.GetRequiredService<AgentInstallationService>());
        builder.Services.AddScoped<IPluginOrganizationGrantService, PluginOrganizationGrantService>();
        builder.Services.AddScoped<IPluginAuthorizationPolicy, PersistedPluginAuthorizationPolicy>();
        builder.Services.AddScoped<DataProtectionPluginSecretStore>();
        builder.Services.AddScoped<IPluginSecretStore>(sp=>sp.GetRequiredService<DataProtectionPluginSecretStore>());
        builder.Services.AddScoped<IPluginSecretReferenceRebinder>(sp=>sp.GetRequiredService<DataProtectionPluginSecretStore>());
        builder.Services.Configure<PluginConnectionOptions>(builder.Configuration.GetSection(PluginConnectionOptions.SectionName));
        builder.Services.AddScoped<CSweet.Infrastructure.Marketing.CampaignStudioService>();
        builder.Services.PostConfigure<PluginConnectionOptions>(settings => ManagedConnectionHostConfiguration.RequireMatch(
            builder.Configuration[ManagedConnectionHostConfiguration.HashKey], settings.Managed.Enabled,
            settings.Managed.ServiceOrigin, settings.Managed.ReturnUri, settings.Managed.RegistrationPath, settings.Managed.CustomerOwnedProfiles));
        builder.Services.AddScoped<ConnectionServiceSelectionStore>();
        builder.Services.Configure<ConnectionServiceNetworkOptions>(builder.Configuration.GetSection(ConnectionServiceNetworkOptions.Section));
        builder.Services.Configure<ConnectionServiceOwnerOptions>(builder.Configuration.GetSection(ConnectionServiceOwnerOptions.Section));
        builder.Services.AddScoped<ConnectionServiceOwnerGateway>();
        builder.Services.AddHttpClient(nameof(ConnectionServiceOwnerGateway), c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => ConnectionServiceNetworkPolicy.Create(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ConnectionServiceNetworkOptions>>().Value));
        builder.Services.AddScoped<ManagedPluginConnectionGateway>();
        builder.Services.AddScoped<IManagedPluginConnectionGateway>(sp => sp.GetRequiredService<ManagedPluginConnectionGateway>());
        builder.Services.AddHttpClient(nameof(ManagedPluginConnectionGateway), client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(sp => ConnectionServiceNetworkPolicy.Create(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ConnectionServiceNetworkOptions>>().Value));
        builder.Services.Configure<PluginCleanupOptions>(builder.Configuration.GetSection(PluginCleanupOptions.SectionName));
        builder.Services.AddScoped<IPluginCleanupTransport,PluginCleanupTransport>();
        foreach(var store in new[]{"external:backups","external:processors"})
            builder.Services.AddScoped<IPluginAccountDataDeletionParticipant>(sp=>new PluginSignedCleanupParticipant(store,
                sp.GetRequiredService<CSweetDbContext>(),sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PluginCleanupOptions>>(),
                sp.GetRequiredService<IPluginCleanupTransport>(),TimeProvider.System));
        builder.Services.AddHttpClient(nameof(PluginSetupService), client =>
            { client.Timeout = TimeSpan.FromSeconds(30); client.MaxResponseContentBufferSize = 65536; })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        builder.Services.AddHttpClient(nameof(PluginOAuthTokenBroker), client =>
        { client.Timeout = TimeSpan.FromSeconds(30); client.MaxResponseContentBufferSize = 64 * 1024; })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        builder.Services.AddScoped<IPluginOAuthTokenBroker, PluginOAuthTokenBroker>();
        builder.Services.AddScoped<IPluginProviderProfileRegistry, PluginProviderProfileRegistry>();
        builder.Services.AddScoped<IPluginSetupService, PluginSetupService>();
        builder.Services.AddScoped<PluginConnectionCleanupService>();
        builder.Services.AddScoped<PluginAccountService>();
        builder.Services.AddScoped<PluginAccountUpgradeService>();
        builder.Services.AddScoped<PluginAccountDataExposureService>();
        builder.Services.AddScoped<IPluginAccountDataDeletionParticipant, PluginRuntimeDataDeletionParticipant>();
        builder.Services.AddScoped<IPluginAccountDataDeletionParticipant, PluginRetainedEvidenceDeletionParticipant>();
        builder.Services.AddScoped<IPluginAccountDataDeletionParticipant, PluginMemoryDeletionParticipant>();
        builder.Services.AddScoped<ConnectorActionApprovalService>();
        builder.Services.AddScoped<ConnectorBindingService>();
        builder.Services.AddScoped<ConnectorProfileApprovalService>();
        builder.Services.AddScoped<ConnectorCredentialAuthority>();
        builder.Services.AddScoped<ConnectorPlanService>();
        builder.Services.AddScoped<ConnectorStandingPolicyService>();
        builder.Services.AddScoped<IConnectorHttpTransport, ConnectorHttpTransport>();
        builder.Services.AddScoped<IManagedConnectorRelay, ManagedConnectorRelay>();
        builder.Services.AddScoped<IConnectorMediaTransport, ConnectorMediaTransport>();
        builder.Services.AddScoped<ConnectorMediaTransferService>();
        builder.Services.AddScoped<ConnectorReadExecutor>();
        builder.Services.AddScoped<RemoteMcpAccountService>();
        builder.Services.AddScoped<ConnectorMutationExecutor>();
        builder.Services.AddScoped<ConnectorActionService>();
        builder.Services.AddScoped<ConnectorActionDispatchService>();
        builder.Services.AddScoped<ConnectorBootstrapExecutor>();
        builder.Services.AddScoped<IPluginBootstrapCapabilityService, PluginBootstrapCapabilityService>();
        builder.Services.AddScoped<AgentInstallationConfigurationService>();
        builder.Services.AddScoped<IAgentInstallationConfigurationService>(sp =>
            sp.GetRequiredService<AgentInstallationConfigurationService>());
        builder.Services.AddScoped<IAgentConfigurationService>(sp =>
            sp.GetRequiredService<AgentInstallationConfigurationService>());
        builder.Services.AddScoped<IAgentBuildService, AgentBuildService>();
        builder.Services.AddScoped<IGuestImageRegistry, FleetGuestImageRegistry>();
        builder.Services.AddSingleton<InMemoryBuilderArtifactResultStore>();
        builder.Services.AddSingleton<IBuilderArtifactResultStore>(sp => sp.GetRequiredService<InMemoryBuilderArtifactResultStore>());
        builder.Services.AddSingleton<IBuilderArtifactResultPublisher>(sp => sp.GetRequiredService<InMemoryBuilderArtifactResultStore>());
        builder.Services.AddScoped<FleetAgentBuildExecutor>();
        builder.Services.AddScoped<IAgentBuildExecutor>(sp => sp.GetRequiredService<FleetAgentBuildExecutor>());
        builder.Services.AddScoped<IPluginBuildExecutor>(sp => sp.GetRequiredService<FleetAgentBuildExecutor>());
        builder.Services.AddScoped<FleetAgentWorkloadRunner>();
        builder.Services.AddScoped<IAgentWorkloadRunner>(sp => sp.GetRequiredService<FleetAgentWorkloadRunner>());
        builder.Services.AddScoped<IPluginWorkloadRunner>(sp => sp.GetRequiredService<FleetAgentWorkloadRunner>());
        builder.Services.AddScoped<AgentRuntimeManager>();
        builder.Services.AddScoped<IAgentRuntimeManager>(sp => sp.GetRequiredService<AgentRuntimeManager>());
        builder.Services.AddScoped<IAgentRuntimeEligibilityService, AgentRuntimeEligibilityService>();
        builder.Services.AddScoped<IPluginRuntimeManager>(sp => sp.GetRequiredService<AgentRuntimeManager>());
        builder.Services.AddScoped<IAgentInteractiveRuntimeService, AgentInteractiveRuntimeService>();
        builder.Services.AddScoped<IAgentRuntimeSignalService, AgentRuntimeSignalService>();
        builder.Services.AddScoped<IAgentRuntimeCleanupService, AgentRuntimeCleanupService>();
        builder.Services.AddScoped<AgentRuntimeStartupCleanupService>();
        builder.Services.AddOptions<AgentRuntimeManagerOptions>()
            .Bind(builder.Configuration.GetSection(AgentRuntimeManagerOptions.SectionName));
        builder.Services.AddOptions<CSweet.Infrastructure.SourceControl.WorkspaceSyncTransferOptions>()
            .Bind(builder.Configuration.GetSection(CSweet.Infrastructure.SourceControl.WorkspaceSyncTransferOptions.SectionName))
            .Validate(options => options.MaximumArchiveBytes > 0 &&
                                 options.MaximumExpandedBytes > 0 &&
                                 options.MaximumFileCount > 0,
                "Workspace sync transfer limits must be positive.");
        builder.Services.AddOptions<GitHubAgentRepositoryOptions>()
            .Bind(builder.Configuration.GetSection(GitHubAgentRepositoryOptions.SectionName));
        builder.Services.AddHttpClient<GitHubAgentRepositoryClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Agent-Importer/1.0");
            client.Timeout = TimeSpan.FromSeconds(30);
        }).AddHttpMessageHandler<GitHubCatalogAuthenticationHandler>()
            .AddHttpMessageHandler<RepositoryMetadataCacheHandler>();
        builder.Services.AddSingleton<RepositoryMetadataCache>();
        builder.Services.AddTransient<RepositoryMetadataCacheHandler>();
        // A token saved in settings is read here, so API and AgentHost both use it without a restart.
        builder.Services.AddSingleton<IGitHubCatalogCredentialProvider, GitHubCatalogCredentialProvider>();
        builder.Services.AddTransient<GitHubCatalogAuthenticationHandler>();
        builder.Services.AddScoped<IGitHubCatalogAccessService, GitHubCatalogAccessService>();
        builder.Services.AddHttpClient(GitHubCatalogAccessService.HttpClientName, client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Agent-Importer/1.0");
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        builder.Services.AddScoped<IGitHubAgentRepositoryClient>(sp => sp.GetRequiredService<GitHubAgentRepositoryClient>());
        builder.Services.AddScoped<IPluginSourceResolver>(sp => sp.GetRequiredService<GitHubAgentRepositoryClient>());
        builder.Services.AddTransient<GitHubReleaseAssetAuthenticationHandler>();
        builder.Services.AddHttpClient<PrebuiltBundleInstallService>(client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Agent-Importer/1.0");
            client.Timeout = TimeSpan.FromMinutes(15);
        }).AddHttpMessageHandler<GitHubReleaseAssetAuthenticationHandler>();
        builder.Services.AddSingleton<ILlmProviderSecretStore>(_ =>
        {
            if (builder.Environment.IsEnvironment("Testing"))
            {
                return new InMemoryLlmProviderSecretStore();
            }

            return new FileLlmProviderSecretStore(GetLocalStateFilePath(
                builder.Configuration,
                "CSweet:Secrets:FilePath",
                "provider-secrets.json"));
        });
        builder.Services.AddHttpClient<OpenAiCompatibleProviderClient>(client =>
        {
            // Local models may need substantial time for a cold load before the first
            // chat token, especially large BF16 models. Optional probes have their own
            // shorter cancellation windows in LlmConnectionTester.
            client.Timeout = TimeSpan.FromMinutes(3);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddHttpClient<ProviderRequestTestService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(90);
            client.MaxResponseContentBufferSize = 1_000_000;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddHttpClient<DeepSeekAgentPricing>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 1_000_000;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddScoped<ILlmProviderFactory, OpenAiCompatibleLlmProviderFactory>();
        builder.Services.AddScoped<ILlmConnectionTester, LlmConnectionTester>();
        builder.Services.AddScoped<IModelCatalogClient, ModelCatalogClient>();
        builder.Services.AddScoped<ILlmProviderProfileService, LlmProviderProfileService>();
        builder.Services.AddScoped<ILocalLlmProviderDiscoveryService, LocalLlmProviderDiscoveryService>();
        builder.Services.AddScoped<ILlmTokenUsageService, LlmTokenUsageService>();
        builder.Services.AddScoped<IInferenceAnalyticsService, InferenceAnalyticsService>();
        builder.Services.AddScoped<IWorkEfficiencyService, WorkEfficiencyService>();
        builder.Services.AddScoped<IBenchmarkService, BenchmarkService>();
        if (!builder.Environment.IsEnvironment("Testing"))
        {
            builder.Services.AddHostedService<BenchmarkWorker>();
            builder.Services.AddHostedService<WorkExecutionRecoveryWorker>();
        }
        builder.Services.AddHttpClient("GenAi", client =>
        {
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Core/1.0");
        });
        builder.Services.AddScoped<IGenAiProviderAdapter, ComfyUiLocalGenAiProviderAdapter>();
        builder.Services.AddScoped<IGenAiProviderAdapter, ComfyUiCloudGenAiProviderAdapter>();
        builder.Services.AddScoped<IGenAiProviderAdapter, OpenAiGenAiProviderAdapter>();
        builder.Services.AddScoped<IGenAiProviderAdapter, GoogleGeminiGenAiProviderAdapter>();
        builder.Services.AddScoped<IGenAiProviderAdapter, ReplicateGenAiProviderAdapter>();
        builder.Services.AddScoped<IGenAiProviderProfileService, GenAiProviderProfileService>();
        builder.Services.AddScoped<ILocalGenAiProviderDiscoveryService, LocalGenAiProviderDiscoveryService>();
        builder.Services.AddScoped<IGenAiJobService, GenAiJobService>();
        builder.Services.Configure<MediaAssetStorageOptions>(builder.Configuration.GetSection(MediaAssetStorageOptions.SectionName));
        builder.Services.AddSingleton<IMediaAssetStore, FileMediaAssetStore>();
        builder.Services.AddScoped<MediaAssetService>();
        builder.Services.AddScoped<IMediaAssetService>(services => services.GetRequiredService<MediaAssetService>());
        builder.Services.AddScoped<IConversationAttachmentSourceResolver, MediaAssetConversationAttachmentSourceResolver>();
        builder.Services.AddSingleton<IResumableMediaUploadStore, FileResumableMediaUploadStore>();
        builder.Services.AddScoped<IResumableMediaUploadService, ResumableMediaUploadService>();
        builder.Services.AddScoped<IAgentRunLogWriter, AgentRunLogWriter>();
        builder.Services.AddScoped<IAgentRunner, AgentFrameworkAgentRunner>();
        builder.Services.AddScoped<IAgentWorkflowRunner, AgentFrameworkWorkflowRunner>();
        builder.Services.AddOptions<MarketplaceOptions>()
            .Bind(builder.Configuration.GetSection(MarketplaceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddHttpClient<MarketplaceDiscoveryClient>((services, client) =>
        {
            var marketplace = services.GetRequiredService<
                Microsoft.Extensions.Options.IOptions<MarketplaceOptions>>().Value;
            client.BaseAddress = new Uri(
                marketplace.BaseUrl.EndsWith('/') ? marketplace.BaseUrl : $"{marketplace.BaseUrl}/");
            client.Timeout = TimeSpan.FromSeconds(marketplace.TimeoutSeconds);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Core/1.0");
        });
        builder.Services.AddScoped<IMarketplaceDiscoveryService>(
            services => services.GetRequiredService<MarketplaceDiscoveryClient>());
        builder.Services.AddOptions<AgentCatalogOptions>()
            .Bind(builder.Configuration.GetSection(AgentCatalogOptions.SectionName));
        builder.Services.AddScoped<IAgentCatalogProvider, InstalledAgentCatalogProvider>();
        builder.Services.AddScoped<LocalDirectoryAgentCatalogProvider>();
        builder.Services.AddScoped<ILocalAgentSourceArchiveService>(
            services => services.GetRequiredService<LocalDirectoryAgentCatalogProvider>());
        // Local checkouts are a separate origin from the registered GitHub repositories.
        if (builder.Configuration.GetSection(AgentCatalogOptions.SectionName).Get<AgentCatalogOptions>()?.LocalDirectoryEnabled == true)
            builder.Services.AddScoped<IAgentCatalogProvider>(
                services => services.GetRequiredService<LocalDirectoryAgentCatalogProvider>());
        builder.Services.AddScoped<IAgentCatalogProvider, FirstPartyAgentCatalogProvider>();
        builder.Services.AddScoped<IAgentCatalogProvider, MarketplaceAgentCatalogProvider>();
        builder.Services.AddScoped<IAgentCatalogService, AgentCatalogService>();
        builder.Services.AddScoped<IAgentCatalogProfileService, AgentCatalogProfileService>();

        // Planning services
        builder.Services.AddScoped<IPlanningRunService, PlanningRunService>();
        builder.Services.AddScoped<IPlanningWorkflowService, PlanningWorkflowService>();

        // Core business domain services
        builder.Services.Configure<RepositoryOnboardingOptions>(builder.Configuration.GetSection("RepositoryOnboarding"));
        builder.Services.AddScoped<BundledPersonalAssistantInstaller>();
        builder.Services.AddScoped<IPersonalAssistantService, PersonalAssistantService>();
        builder.Services.AddScoped<IPersonalAssistantRuntimeScheduler, PersonalAssistantRuntimeScheduler>();
        builder.Services.AddScoped<IRepositorySourceStore, RepositorySourceStore>();
        builder.Services.AddScoped<IRepositoryOnboardingService, RepositoryOnboardingService>();
        builder.Services.AddScoped<RepositoryOnboardingWorkflow>();
        builder.Services.AddScoped<PersonalAssistantResultObserver>();
        builder.Services.AddScoped<IAgentWorkResultObserver>(services => services.GetRequiredService<PersonalAssistantResultObserver>());
        builder.Services.AddScoped<IBusinessOnboardingService, BusinessOnboardingService>();
        builder.Services.AddScoped<IBusinessOnboardingOperationService>(services =>
            (BusinessOnboardingService)services.GetRequiredService<IBusinessOnboardingService>());
        builder.Services.AddScoped<IOrganizationDataPurgeService, OrganizationDataPurgeService>();
        builder.Services.AddScoped<OrganizationDeletionRecovery>();
        builder.Services.AddScoped<InstallationRuntimeCleanup>();
        builder.Services.AddScoped<BusinessStorageCleanup>();
        builder.Services.AddScoped<CSweet.Infrastructure.Compute.ComputeProviderRetirementService>();
        builder.Services.AddScoped<IBusinessComputeStorageCleanup>(sp => sp.GetRequiredService<CSweet.Infrastructure.Compute.ComputeProviderRetirementService>());
        builder.Services.AddScoped<ResourceCleanupProcessor>();
        builder.Services.AddScoped<CoreOrganizationService>();
        builder.Services.AddScoped<ICoreOrganizationService>(provider => provider.GetRequiredService<CoreOrganizationService>());
        builder.Services.AddScoped<IRoleService, RoleService>();
        builder.Services.AddScoped<IStrategicObjectiveService, StrategicObjectiveService>();
        builder.Services.AddScoped<IWorkerService, WorkerService>();
        builder.Services.AddScoped<IWorkTaskService, WorkTaskService>();
        builder.Services.AddScoped<IWorkBoardService, WorkBoardService>();
        // Collaboration -> hiring -> employees -> personal work comes back to this engine.
        // Resolve collaboration only when a recovery operation needs it, after construction.
        builder.Services.AddScoped<IWorkItemMutationEngine>(services => new WorkItemMutationEngine(
            services.GetRequiredService<CSweetDbContext>(), services.GetRequiredService<TimeProvider>(),
            coordinationFactory: () => services.GetRequiredService<IAgentCoordinationService>()));
        builder.Services.AddScoped<IPersonalTodoService>(services =>
            new PersonalTodoService(services.GetRequiredService<IWorkItemMutationEngine>()));
        builder.Services.AddScoped<IEmployeeHierarchyAccessService, EmployeeHierarchyAccessService>();
        builder.Services.AddScoped<IEmployeeDetailsService, EmployeeDetailsService>();
        builder.Services.AddScoped<IEmployeeAssignedWorkQueryService, EmployeeAssignedWorkQueryService>();
        builder.Services.AddSingleton<IWorkBoardBehavior, StandardBoardBehavior>();
        builder.Services.AddSingleton<IWorkBoardBehavior, HumanPersonalBoardBehavior>();
        builder.Services.AddSingleton<IWorkBoardBehavior, AgentPersonalBoardBehavior>();
        builder.Services.AddScoped<ISoftwareDevelopmentWorkService, SoftwareDevelopmentWorkService>();
        builder.Services.AddScoped<RepositoryProvisioningProcessor>();
        builder.Services.AddScoped<TaskDeliveryService>();
        builder.Services.AddScoped<CSweet.Infrastructure.Core.ProjectWorkPolicy>();
        builder.Services.AddScoped<CSweet.Infrastructure.Core.ProjectSetupService>();
        builder.Services.AddScoped<CSweet.Infrastructure.Core.ProjectIntakeService>();
        builder.Services.AddScoped<SourceControlPlatformSetupService>();
        builder.Services.AddScoped<ISourceControlPlatformSetupService>(services =>
            services.GetRequiredService<SourceControlPlatformSetupService>());
        builder.Services.AddScoped<ISourceControlPlatformConfigurationProvider>(services =>
            services.GetRequiredService<SourceControlPlatformSetupService>());
        builder.Services.AddScoped<InternalRepositoryManagementService>();
        builder.Services.AddScoped<InternalGitAccessService>();
        builder.Services.AddScoped<ISourceControlOnboardingService, SourceControlOnboardingService>();
        builder.Services.AddScoped<ISourceControlApprovalService, SourceControlApprovalService>();
        builder.Services.AddHttpClient<IPlatformGitHubManifestClient, GitHubAppManifestClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Platform-Setup/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddHttpClient<IGitHubUserAuthorizationClient, GitHubUserAuthorizationClient>(client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Core/2.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddSingleton<WorkspaceArtifactValidator>();
        builder.Services.AddScoped<IWorkspaceVolumeBridge, WorkspaceVolumeBridge>();
        builder.Services.AddScoped<IAgentWorkspaceBroker, AgentWorkspaceBroker>();
        builder.Services.AddScoped<PersonalRepositoryBroker>();
        builder.Services.TryAddSingleton<TrustedRequestReplayCache>();
        builder.Services.Configure<AgentBrokerAuthenticationOptions>(options =>
        {
            options.KeyId = builder.Configuration["CSweet:SourceControl:AgentBrokerKeyId"] ?? "agenthost";
            options.SharedKeyBase64 = builder.Configuration["CSweet:SourceControl:AgentBrokerKeyBase64"] ?? string.Empty;
        });
        builder.Services.AddScoped<IWorkBoardGrantService, WorkBoardGrantService>();
        builder.Services.AddScoped<IWorkItemCollaborationService, WorkItemCollaborationService>();
        builder.Services.AddScoped<IWorkInstructionPublicationService, WorkInstructionPublicationService>();
        builder.Services.AddScoped<IWorkSprintService, WorkSprintService>();
        builder.Services.AddScoped<AgentWorkInbox>();
        builder.Services.AddScoped<AgentOnboardingRecoveryService>();
        builder.Services.AddScoped<AgentWorkRouter>();
        builder.Services.AddScoped<IWorkOrchestrationService, WorkOrchestrationService>();
        builder.Services.AddScoped<WorkPulse>();
        builder.Services.AddScoped<WorkOrchestrator>();
        builder.Services.AddScoped<IWorkOrchestrator>(s => s.GetRequiredService<WorkOrchestrator>());
        builder.Services.AddSingleton<DeliveryArchiveCache>();
        builder.Services.AddScoped<WorkDeliveryService>();
        builder.Services.AddScoped<IOutcomeCandidateCheck>(s => s.GetRequiredService<WorkDeliveryService>());
        builder.Services.AddScoped<IWorkDeliveryService>(s => s.GetRequiredService<WorkDeliveryService>());
        var trustedServiceKey = builder.Configuration["CSweet:SourceControl:TrustedServiceKeyBase64"];
        var trustedServiceKeyFile = builder.Configuration["CSweet:SourceControl:TrustedServiceKeyFile"];
        if (string.IsNullOrWhiteSpace(trustedServiceKey) && !string.IsNullOrWhiteSpace(trustedServiceKeyFile))
            trustedServiceKey = TrustedServiceKeyFile.Read(trustedServiceKeyFile);
        var trustedServiceKeyId = builder.Configuration["CSweet:SourceControl:TrustedServiceKeyId"] ?? "core";
        var hasTrustedServiceKey = TryDecodeTrustedServiceKey(trustedServiceKey);
        if (hasTrustedServiceKey)
        {
            builder.Services.Configure<TrustedServiceAuthenticationOptions>(options =>
            {
                options.KeyId = trustedServiceKeyId;
                options.SharedKeyBase64 = trustedServiceKey!;
            });
            builder.Services.AddTransient<TrustedServiceAuthenticationHandler>();
        }

        var gitHostBaseUrl = builder.Configuration["CSweet:SourceControl:GitHostBaseUrl"];
        if (hasTrustedServiceKey && TryGetTrustedServiceUri(gitHostBaseUrl, out var gitHostUri))
        {
            builder.Services.AddHttpClient<TrustedSourceControlHostClient>(client =>
            {
                client.BaseAddress = gitHostUri;
                client.Timeout = TimeSpan.FromMinutes(10);
            })
                .AddHttpMessageHandler<TrustedServiceAuthenticationHandler>();
            builder.Services.AddTransient<ITrustedSourceControlHostClient>(services =>
                services.GetRequiredService<TrustedSourceControlHostClient>());
        }
        else
        {
            builder.Services.AddSingleton<ITrustedSourceControlHostClient,
                UnavailableTrustedSourceControlHostClient>();
        }

        var provisionerHostBaseUrl = builder.Configuration["CSweet:SourceControl:ProvisionerHostBaseUrl"];
        if (hasTrustedServiceKey && TryGetTrustedServiceUri(provisionerHostBaseUrl, out var provisionerHostUri))
        {
            builder.Services.AddHttpClient<TrustedProvisioningHostClient>(client =>
                client.BaseAddress = provisionerHostUri)
                .AddHttpMessageHandler<TrustedServiceAuthenticationHandler>();
            builder.Services.AddTransient<ITrustedProvisioningHostClient>(services =>
                services.GetRequiredService<TrustedProvisioningHostClient>());
        }
        else
        {
            builder.Services.AddSingleton<ITrustedProvisioningHostClient,
                UnavailableTrustedProvisioningHostClient>();
        }
        builder.Services.AddSingleton<ISourceControlDecisionSigner,
            DataProtectionSourceControlDecisionSigner>();
        TrustedActionCatalog.Register(builder.Services);
        builder.Services.AddScoped<ITaskRunService, TaskRunService>();
        builder.Services.AddScoped<IArtifactService, ArtifactService>();
        builder.Services.AddScoped<IArtifactApprovalService, ArtifactApprovalService>();
        builder.Services.AddScoped<IArtifactDocumentService, ArtifactDocumentService>();
        builder.Services.AddScoped<IOrganizationUserService, OrganizationUserService>();
        builder.Services.AddScoped<ITeamService, TeamService>();
        builder.Services.AddScoped<IExecutiveBriefingService, ExecutiveBriefingService>();
        builder.Services.AddScoped<CompanyDashboardService>();
        builder.Services.AddScoped<CurrentActivityService>();
        builder.Services.AddScoped<ModelInspectionAuthorization>();
        builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.BlockedWorkAttentionReader>();
        builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.WorkIssueService>();
        builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.WorkRecoveryService>();
        builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.OverviewIssueReader>();
        builder.Services.AddScoped<CSweet.Infrastructure.WorkManagement.WorkIssueCommissionDispatcher>();
        builder.Services.AddHostedService<CSweet.Infrastructure.WorkManagement.WorkIssueDispatchWorker>();
        builder.Services.AddScoped<DeliveryAcceptanceReview>();
        builder.Services.AddHostedService<DeliveryAcceptanceReviewWorker>();
        builder.Services.AddScoped<ProjectHealthReader>();
        builder.Services.AddScoped<ProjectHealthService>();
        builder.Services.AddScoped<CurrentActivityFeedReader>();
        builder.Services.AddScoped<IConversationService, ConversationService>();
        builder.Services.AddScoped<IChatTurnService, ChatTurnService>();
        builder.Services.AddScoped<HiringService>();
        builder.Services.AddScoped<IHiringAutonomyService>(services => services.GetRequiredService<HiringService>());
        builder.Services.AddScoped<IHiringService>(services => services.GetRequiredService<HiringService>());
        builder.Services.AddScoped<IAgentHireOrchestrator>(services => services.GetRequiredService<HiringService>());
        builder.Services.AddScoped<IAgentHireOperationService>(services => services.GetRequiredService<HiringService>());
        builder.Services.AddScoped<IResourceChangeService, ResourceChangeService>();
        builder.Services.AddScoped<IStaffingReplenishmentService, StaffingReplenishmentService>();
        builder.Services.AddScoped<IAgentAttentionInvalidationService, AgentAttentionInvalidationService>();
        builder.Services.AddScoped<IApprovalDashboardService, ApprovalDashboardService>();
        builder.Services.AddScoped<IManagedActionExecutor, WorkstreamManagedActionExecutor>();
        builder.Services.AddScoped<ManifestInfrastructureProviderGateway>();
        builder.Services.AddScoped<IInfrastructureProviderGateway>(services =>
            services.GetRequiredService<ManifestInfrastructureProviderGateway>());
        builder.Services.AddScoped<InfrastructureChangeExecutionService>();
        builder.Services.AddScoped<IInfrastructureChangeExecutionService>(services =>
            services.GetRequiredService<InfrastructureChangeExecutionService>());
        builder.Services.AddScoped<IManagedActionExecutor>(services =>
            services.GetRequiredService<InfrastructureChangeExecutionService>());
        builder.Services.AddScoped<ICommunicationWorkspaceService, CommunicationWorkspaceService>();
        builder.Services.AddScoped<ICommunicationHubService, CommunicationHubService>();
        builder.Services.AddScoped<IAgentCoordinationService, AgentCoordinationService>();
        builder.Services.AddScoped<ITrackedDelegationService, CSweet.Infrastructure.WorkManagement.TrackedDelegationService>();
        builder.Services.AddScoped<IUserActionService, UserActionService>();
        builder.Services.AddScoped<IUserActionWorkflowResolver, HiringMarketplaceUserActionWorkflowResolver>();
        builder.Services.AddScoped<IUserActionWorkflowResolver, PluginSetupUserActionWorkflowResolver>();
        builder.Services.AddScoped<IUserActionWorkflowResolver, ApprovalUserActionWorkflowResolver>();
        builder.Services.AddScoped<IExecutiveDecisionService, ExecutiveDecisionService>();
        builder.Services.AddScoped<DecisionExplanationService>();
        builder.Services.AddScoped<DecisionFollowUpService>();
        builder.Services.AddScoped<ProjectStatusService>();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<IChiefLeadershipService, ChiefLeadershipService>();
        builder.Services.AddScoped<IAgentCommunicationOnboardingService, AgentCommunicationOnboardingService>();
        builder.Services.AddScoped<IApplicationRealtimeOutboxDispatcher, ApplicationRealtimeOutboxDispatcher>();
        builder.Services.AddScoped<ICommunicationEventOutboxDispatcher, CommunicationEventOutboxDispatcher>();
        builder.Services.AddScoped<ICommunicationRouter, CommunicationRouter>();
        builder.Services.AddScoped<ICommunicationIngressHandler, CommunicationIngressHandler>();
        builder.Services.AddScoped<INotificationService, NotificationService>();
        if (builder.Environment.IsEnvironment("Testing"))
        {
            builder.Services.TryAddSingleton<IMemoryStore>(_ => new SqliteMemoryStore(
                Path.Combine(Path.GetTempPath(), $"csweet-memory-tests-{Environment.ProcessId}.db")));
        }
        else
        {
            builder.Services.TryAddScoped<IMemoryStore>(_ => new PostgreSqlMemoryStore(
                connectionString ?? throw new InvalidOperationException("A PostgreSQL connection is required for memory.")));
        }
        builder.Services.AddScoped<AgentMemoryService>();
        builder.Services.AddScoped<IAgentMemoryService>(services => services.GetRequiredService<AgentMemoryService>());
        builder.Services.AddScoped<IAgentMemoryIngestion>(services => services.GetRequiredService<AgentMemoryService>());
        builder.Services.AddScoped<IAgentMemoryRecoveryService, AgentMemoryRecoveryService>();
        builder.Services.AddScoped<IAgentMemoryIngestionRecoveryService, AgentMemoryIngestionRecoveryService>();
        builder.Services.AddScoped<IAgentMemoryReextractionService, AgentMemoryReextractionService>();
        builder.Services.AddScoped<IAgentMemoryReviewService, AgentMemoryReviewService>();
        builder.Services.AddScoped<IAgentMemorySuppressionService, AgentMemoryReviewService>();
        builder.Services.AddScoped<IAgentMemoryHoldService, AgentMemoryReviewService>();
        builder.Services.AddScoped<IAgentMemoryErasureImpactService, AgentMemoryReviewService>();
        builder.Services.AddScoped<IAgentMemoryTransferService, AgentMemoryTransferService>();
        builder.Services.TryAddSingleton(TimeProvider.System);

        return builder;
    }

    private static string GetLocalStateFilePath(
        IConfiguration configuration,
        string configurationKey,
        string fileName)
    {
        var configuredPath = configuration[configurationKey];
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(GetLocalStateDirectory(), fileName)
            : configuredPath;
        return path;
    }

    private static string GetLocalStateDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(AppContext.BaseDirectory, ".csweet")
            : Path.Combine(localAppData, "CSweet");
    }

    private static string ResolveAgentRuntimePath(
        IConfiguration configuration,
        string configurationKey,
        string childDirectory)
    {
        var configured = configuration[configurationKey];
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var root = OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(commonData)
            ? Path.Combine(commonData, "CSweet", "AgentRuntime")
            : Path.Combine(GetLocalStateDirectory(), "AgentRuntime");
        return Path.Combine(root, childDirectory);
    }

    private static bool TryDecodeTrustedServiceKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            return Convert.FromBase64String(value).Length >= 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryGetTrustedServiceUri(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
             parsed.Scheme.Equals("https+http", StringComparison.OrdinalIgnoreCase)))
        {
            uri = parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri($"{parsed.AbsoluteUri}/");
            return true;
        }
        uri = null!;
        return false;
    }
}
