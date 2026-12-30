using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Domain.Planning;
using CSweet.Domain.Setup;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Realtime;
using CSweet.Domain.Notifications;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using CSweet.Infrastructure.Setup;
using System.Text.Json;

namespace CSweet.Infrastructure.Persistence;

public sealed partial class CSweetDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>, IDataProtectionKeyContext
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    public CSweetDbContext(DbContextOptions<CSweetDbContext> options, IDataProtectionProvider? auditProtection = null, TimeProvider? executionClock = null,
        IOptions<ExecutionFleetOptions>? fleetOptions = null, IOptions<AgentRuntimeManagerOptions>? runtimeOptions = null)
        : base(options)
    {
        AuditProtection = auditProtection;
        EvidenceProtection = auditProtection;
        ExecutionClock = executionClock ?? TimeProvider.System;
        if (fleetOptions?.Value is { PublicLaunchEnabled: false, CombinedOfficeEnrollmentId: { } enrollment })
        {
            CombinedOfficeEnrollmentId = enrollment;
            combinedOfficeRuntime = runtimeOptions?.Value;
        }
    }

    private TimeProvider ExecutionClock { get; }
    private readonly AgentRuntimeManagerOptions? combinedOfficeRuntime;
    internal Guid? CombinedOfficeEnrollmentId { get; }

    internal IQueryable<ExecutionNode> OfficesForPlacement(DateTimeOffset now)
    {
        if (CombinedOfficeEnrollmentId is not { } enrollment) return ExecutionNodes;
        var builder = ExecutionFleetService.NormalizeDigest(combinedOfficeRuntime?.BuilderGuestImageDigest);
        var runtime = ExecutionFleetService.NormalizeDigest(combinedOfficeRuntime?.RuntimeGuestImageDigest);
        var suite = combinedOfficeRuntime?.RequiredCertificationSuiteVersion;
        if (enrollment == Guid.Empty || !ExecutionFleetService.IsSha256(builder) ||
            !ExecutionFleetService.IsSha256(runtime) || string.IsNullOrWhiteSpace(suite))
            return ExecutionNodes.Where(node => false);

        var certified = ExecutionNodeProviders.Where(p => p.ProviderId == "hyperv-gen2" && p.IsAvailable &&
            p.CertificationSuiteVersion == suite && p.CertifiedAt <= now &&
            (p.CertificationExpiresAt == null || p.CertificationExpiresAt > now) &&
            p.CertificationEvidenceDigest.Length == 71 && p.CertificationEvidenceDigest.StartsWith("sha256:") &&
            (p.BrokerProtocolVersion == "1.0" || p.BrokerProtocolVersion == "1.1"));
        return ExecutionNodes.Where(node => node.OperatingSystem == "windows" &&
            node.ProtocolVersion == "1.0" && node.ApprovedAt != null && node.RevokedAt == null &&
            node.CertificateThumbprint != "" && node.CertificateExpiresAt > now &&
            ExecutionNodeEnrollments.Any(e => e.Id == enrollment && e.Status == ExecutionEnrollmentStatus.Approved &&
                e.ApprovedAt != null && e.ExecutionNodeId == node.Id) &&
            certified.Any(p => p.ExecutionNodeId == node.Id && p.SupportsBuilderWorkloads && p.GuestImageDigest == builder) &&
            certified.Any(p => p.ExecutionNodeId == node.Id && p.SupportsRuntimeWorkloads && p.GuestImageDigest == runtime));
    }

    internal IDataProtectionProvider? AuditProtection { get; }
    internal IDataProtectionProvider? EvidenceProtection { get; init; }

    public DbSet<SourceControlBusinessSettings> SourceControlBusinessSettings => Set<SourceControlBusinessSettings>();

    public DbSet<TaskDeliveryReview> TaskDeliveryReviews => Set<TaskDeliveryReview>();
    public DbSet<WorkOutcomeRecord> WorkOutcomeRecords => Set<WorkOutcomeRecord>();
    public DbSet<WorkDeliveryPlan> WorkDeliveryPlans => Set<WorkDeliveryPlan>();
    public DbSet<WorkTaskIntegrationReceipt> WorkTaskIntegrationReceipts => Set<WorkTaskIntegrationReceipt>();
    public DbSet<WorkDeliveryExecution> WorkDeliveryExecutions => Set<WorkDeliveryExecution>();
    public DbSet<WorkDeliveryPromotion> WorkDeliveryPromotions => Set<WorkDeliveryPromotion>();
    public DbSet<WorkDeliveryMutationReceipt> WorkDeliveryMutationReceipts => Set<WorkDeliveryMutationReceipt>();
    public DbSet<TaskMergePreference> TaskMergePreferences => Set<TaskMergePreference>();

    public DbSet<ProjectIntake> ProjectIntakes => Set<ProjectIntake>();
    public DbSet<ProjectParticipant> ProjectParticipants => Set<ProjectParticipant>();
    public DbSet<ProjectDeliveryBinding> ProjectDeliveryBindings => Set<ProjectDeliveryBinding>();
    public DbSet<ProjectManagerReservation> ProjectManagerReservations => Set<ProjectManagerReservation>();
    public DbSet<LegacyProjectComputeAuthorization> LegacyProjectComputeAuthorizations => Set<LegacyProjectComputeAuthorization>();
    public DbSet<LegacyDevelopmentAuthorization> LegacyDevelopmentAuthorizations => Set<LegacyDevelopmentAuthorization>();

    // Setup entities
    public DbSet<SystemConfiguration> SystemConfigurations => Set<SystemConfiguration>();
    public DbSet<LlmProviderProfile> LlmProviderProfiles => Set<LlmProviderProfile>();
    public DbSet<ModelCapabilityTest> ModelCapabilityTests => Set<ModelCapabilityTest>();
    public DbSet<GenAiProviderProfile> GenAiProviderProfiles => Set<GenAiProviderProfile>();
    public DbSet<GenAiOperationConfiguration> GenAiOperationConfigurations => Set<GenAiOperationConfiguration>();
    public DbSet<GenAiOperationDefault> GenAiOperationDefaults => Set<GenAiOperationDefault>();
    public DbSet<GenAiJob> GenAiJobs => Set<GenAiJob>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<MediaAssetChunk> MediaAssetChunks => Set<MediaAssetChunk>();
    public DbSet<MediaUploadSession> MediaUploadSessions => Set<MediaUploadSession>();
    public DbSet<OnboardingStep> OnboardingSteps => Set<OnboardingStep>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<AuditEventEmployee> AuditEventEmployees => Set<AuditEventEmployee>();
    public DbSet<AuditEventPayload> AuditEventPayloads => Set<AuditEventPayload>();
    public DbSet<ModelRunEvidence> ModelRunEvidence => Set<ModelRunEvidence>();
    public DbSet<AgentRunLog> AgentRunLogs => Set<AgentRunLog>();
    public DbSet<ModelPriceVersion> ModelPrices => Set<ModelPriceVersion>();
    public DbSet<InferenceRequestDecision> InferenceRequestDecisions => Set<InferenceRequestDecision>();
    public DbSet<InferenceSpend> InferenceSpends => Set<InferenceSpend>();
    public DbSet<ProviderInferenceLimit> ProviderInferenceLimits => Set<ProviderInferenceLimit>();
    public DbSet<InferenceSupplierReceipt> InferenceSupplierReceipts => Set<InferenceSupplierReceipt>();
    public DbSet<InferenceChargeCorrection> InferenceChargeCorrections => Set<InferenceChargeCorrection>();
    public DbSet<InferenceFallbackPreference> InferenceFallbackPreferences => Set<InferenceFallbackPreference>();
    public DbSet<InferenceBudgetProposal> InferenceBudgetProposals => Set<InferenceBudgetProposal>();
    public DbSet<ModelPriceRefresh> ModelPriceRefreshes => Set<ModelPriceRefresh>();
    public DbSet<AgentRuntimeGlobalSettings> AgentRuntimeGlobalSettings => Set<AgentRuntimeGlobalSettings>();
    public DbSet<ExecutionPool> ExecutionPools => Set<ExecutionPool>();
    public DbSet<ExecutionNode> ExecutionNodes => Set<ExecutionNode>();
    public DbSet<ExecutionNodeProvider> ExecutionNodeProviders => Set<ExecutionNodeProvider>();
    public DbSet<ExecutionNodeEnrollment> ExecutionNodeEnrollments => Set<ExecutionNodeEnrollment>();
    public DbSet<LocalOfficeSetupSession> LocalOfficeSetupSessions => Set<LocalOfficeSetupSession>();
    public DbSet<ExecutionWorkloadAssignment> ExecutionWorkloadAssignments => Set<ExecutionWorkloadAssignment>();
    public DbSet<ExecutionAssignmentAttempt> ExecutionAssignmentAttempts => Set<ExecutionAssignmentAttempt>();
    public DbSet<AgentPackageSource> AgentPackageSources => Set<AgentPackageSource>();
    public DbSet<AgentPackageVersion> AgentPackageVersions => Set<AgentPackageVersion>();
    public DbSet<AgentDefinition> AgentDefinitions => Set<AgentDefinition>();
    public DbSet<AgentDefinitionConfiguration> AgentDefinitionConfigurations => Set<AgentDefinitionConfiguration>();
    public DbSet<AgentInstallation> AgentInstallations => Set<AgentInstallation>();
    public DbSet<AgentInstallationGrant> AgentInstallationGrants => Set<AgentInstallationGrant>();
    public DbSet<AgentInstallationConfiguration> AgentInstallationConfigurations => Set<AgentInstallationConfiguration>();
    public DbSet<AgentSchedule> AgentSchedules => Set<AgentSchedule>();
    public DbSet<AgentBuildJob> AgentBuildJobs => Set<AgentBuildJob>();
    public DbSet<AgentRuntimeInstance> AgentRuntimeInstances => Set<AgentRuntimeInstance>();
    public DbSet<AgentRuntimeEvent> AgentRuntimeEvents => Set<AgentRuntimeEvent>();
    public DbSet<McpAgentSession> McpAgentSessions => Set<McpAgentSession>();
    public DbSet<AgentWorkItem> AgentWorkItems => Set<AgentWorkItem>();
    public DbSet<WorkloadResourceProfile> WorkloadResourceProfiles => Set<WorkloadResourceProfile>();
    public DbSet<AgentWorkAttempt> AgentWorkAttempts => Set<AgentWorkAttempt>();
    public DbSet<AgentWorkProgress> AgentWorkProgress => Set<AgentWorkProgress>();
    public DbSet<AgentCapabilityBinding> AgentCapabilityBindings => Set<AgentCapabilityBinding>();
    public DbSet<PluginOrganizationGrant> PluginOrganizationGrants => Set<PluginOrganizationGrant>();
    public DbSet<PluginSecret> PluginSecrets => Set<PluginSecret>();
    public DbSet<PluginConnection> PluginConnections => Set<PluginConnection>();
    public DbSet<PluginAccountGroup> PluginAccountGroups => Set<PluginAccountGroup>();
    public DbSet<PluginAccountUpgrade> PluginAccountUpgrades => Set<PluginAccountUpgrade>();
    public DbSet<PluginAccountSetupSession> PluginAccountSetupSessions => Set<PluginAccountSetupSession>();
    public DbSet<PluginAccountOperator> PluginAccountOperators => Set<PluginAccountOperator>();
    public DbSet<PluginAccountRevocationJob> PluginAccountRevocationJobs => Set<PluginAccountRevocationJob>();
    public DbSet<PluginAccountDeletion> PluginAccountDeletions => Set<PluginAccountDeletion>();
    public DbSet<PluginAccountDataCopy> PluginAccountDataCopies => Set<PluginAccountDataCopy>();
    public DbSet<PluginAccountAdministration> PluginAccountAdministrations => Set<PluginAccountAdministration>();
    public DbSet<PluginAccountCleanupReceipt> PluginAccountCleanupReceipts => Set<PluginAccountCleanupReceipt>();
    public DbSet<PluginAccountResource> PluginAccountResources => Set<PluginAccountResource>();
    public DbSet<PluginAccountResourceAuthorization> PluginAccountResourceAuthorizations => Set<PluginAccountResourceAuthorization>();
    public DbSet<PluginAccountBusinessGrant> PluginAccountBusinessGrants => Set<PluginAccountBusinessGrant>();
    public DbSet<PluginOAuthAttempt> PluginOAuthAttempts => Set<PluginOAuthAttempt>();
    public DbSet<PluginOperationalState> PluginOperationalStates => Set<PluginOperationalState>();
    public DbSet<PluginProviderProfile> PluginProviderProfiles => Set<PluginProviderProfile>();
    public DbSet<PluginStandingPolicy> PluginStandingPolicies => Set<PluginStandingPolicy>();
    public DbSet<ConnectorProfileApproval> ConnectorProfileApprovals => Set<ConnectorProfileApproval>();
    public DbSet<ConnectorExecution> ConnectorExecutions => Set<ConnectorExecution>();
    public DbSet<PluginSetupObligation> PluginSetupObligations => Set<PluginSetupObligation>();
    public DbSet<SourceControlConnection> SourceControlConnections => Set<SourceControlConnection>();
    public DbSet<SourceControlCredential> SourceControlCredentials => Set<SourceControlCredential>();
    public DbSet<SourceControlRepository> SourceControlRepositories => Set<SourceControlRepository>();
    public DbSet<RepositoryProvisioningPolicy> RepositoryProvisioningPolicies => Set<RepositoryProvisioningPolicy>();
    public DbSet<SourceControlRepositoryTemplate> SourceControlRepositoryTemplates => Set<SourceControlRepositoryTemplate>();
    public DbSet<RepositoryProvisioningRequest> RepositoryProvisioningRequests => Set<RepositoryProvisioningRequest>();
    public DbSet<SourceControlApproval> SourceControlApprovals => Set<SourceControlApproval>();
    public DbSet<TeamRepositoryPolicy> TeamRepositoryPolicies => Set<TeamRepositoryPolicy>();
    public DbSet<SourceControlOnboardingSession> SourceControlOnboardingSessions => Set<SourceControlOnboardingSession>();
    public DbSet<SourceControlWorkspace> SourceControlWorkspaces => Set<SourceControlWorkspace>();
    public DbSet<SourceControlPublication> SourceControlPublications => Set<SourceControlPublication>();
    public DbSet<SourceControlValidation> SourceControlValidations => Set<SourceControlValidation>();
    public DbSet<SourceControlMergeAuthorization> SourceControlMergeAuthorizations => Set<SourceControlMergeAuthorization>();
    public DbSet<SourceControlMergeJob> SourceControlMergeJobs => Set<SourceControlMergeJob>();
    public DbSet<PlatformGitHubAppCredential> PlatformGitHubAppCredentials => Set<PlatformGitHubAppCredential>();
    public DbSet<GitHubCatalogCredential> GitHubCatalogCredentials => Set<GitHubCatalogCredential>();
    public DbSet<PlatformSourceControlSetupSession> PlatformSourceControlSetupSessions => Set<PlatformSourceControlSetupSession>();

    // Planning entities
    public DbSet<PlanningTask> PlanningTasks => Set<PlanningTask>();
    public DbSet<PlanningWorkflow> PlanningWorkflows => Set<PlanningWorkflow>();

    // Core business domain entities
    public DbSet<Domain.Core.Organization> CoreOrganizations => Set<Domain.Core.Organization>();
    public DbSet<OrganizationUser> CoreOrganizationUsers => Set<OrganizationUser>();
    public DbSet<OrganizationTeam> OrganizationTeams => Set<OrganizationTeam>();
    public DbSet<TeamMembership> TeamMemberships => Set<TeamMembership>();
    public DbSet<Role> CoreRoles => Set<Role>();
    public DbSet<StrategicObjective> CoreStrategicObjectives => Set<StrategicObjective>();
    public DbSet<Worker> CoreWorkers => Set<Worker>();
    public DbSet<WorkTask> CoreWorkTasks => Set<WorkTask>();
    public DbSet<WorkBoard> WorkBoards => Set<WorkBoard>();
    public DbSet<WorkBoardColumn> WorkBoardColumns => Set<WorkBoardColumn>();
    public DbSet<WorkSprint> WorkSprints => Set<WorkSprint>();
    public DbSet<WorkSprintSnapshot> WorkSprintSnapshots => Set<WorkSprintSnapshot>();
    public DbSet<WorkSprintMetricPoint> WorkSprintMetricPoints =>
        Set<WorkSprintMetricPoint>();
    public DbSet<WorkSprintMutationReceipt> WorkSprintMutationReceipts =>
        Set<WorkSprintMutationReceipt>();
    public DbSet<WorkBoardUserPreference> WorkBoardUserPreferences => Set<WorkBoardUserPreference>();
    public DbSet<WorkItemMutationReceipt> WorkItemMutationReceipts => Set<WorkItemMutationReceipt>();
    public DbSet<WorkItemComment> WorkItemComments => Set<WorkItemComment>();
    public DbSet<WorkItemActivity> WorkItemActivities => Set<WorkItemActivity>();
    public DbSet<WorkItemApproval> WorkItemApprovals => Set<WorkItemApproval>();
    public DbSet<WorkItemDependency> WorkItemDependencies => Set<WorkItemDependency>();
    public DbSet<WorkQualityRun> WorkQualityRuns => Set<WorkQualityRun>();
    public DbSet<WorkOrchestrationPolicy> WorkOrchestrationPolicies => Set<WorkOrchestrationPolicy>();
    public DbSet<WorkOrchestrationPolicyRevision> WorkOrchestrationPolicyRevisions => Set<WorkOrchestrationPolicyRevision>();
    public DbSet<WorkOrchestrationStage> WorkOrchestrationStages => Set<WorkOrchestrationStage>();
    public DbSet<WorkOrchestrationTransition> WorkOrchestrationTransitions => Set<WorkOrchestrationTransition>();
    public DbSet<WorkItemStageAssignment> WorkItemStageAssignments => Set<WorkItemStageAssignment>();
    public DbSet<WorkSprintExecution> WorkSprintExecutions => Set<WorkSprintExecution>();
    public DbSet<WorkItemExecution> WorkItemExecutions => Set<WorkItemExecution>();
    public DbSet<WorkStageExecution> WorkStageExecutions => Set<WorkStageExecution>();
    public DbSet<WorkExecutionAttempt> WorkExecutionAttempts => Set<WorkExecutionAttempt>();
    public DbSet<WorkOrchestrationEvent> WorkOrchestrationEvents => Set<WorkOrchestrationEvent>();
    public DbSet<ScopedActionGrant> ScopedActionGrants => Set<ScopedActionGrant>();
    public DbSet<TaskRun> CoreTaskRuns => Set<TaskRun>();
    public DbSet<Artifact> CoreArtifacts => Set<Artifact>();
    public DbSet<Approval> CoreApprovals => Set<Approval>();
    public DbSet<ArtifactRevision> ArtifactRevisions => Set<ArtifactRevision>();
    public DbSet<ArtifactFolder> ArtifactFolders => Set<ArtifactFolder>();
    public DbSet<ArtifactPackage> ArtifactPackages => Set<ArtifactPackage>();
    public DbSet<ArtifactPackageMember> ArtifactPackageMembers => Set<ArtifactPackageMember>();
    public DbSet<ArtifactAccessRequest> ArtifactAccessRequests => Set<ArtifactAccessRequest>();
    public DbSet<ArtifactReviewJob> ArtifactReviewJobs => Set<ArtifactReviewJob>();
    public DbSet<ArtifactReview> ArtifactReviews => Set<ArtifactReview>();
    public DbSet<ConversationMessageArtifact> ConversationMessageArtifacts => Set<ConversationMessageArtifact>();
    public DbSet<BusinessProfile> BusinessProfiles => Set<BusinessProfile>();
    public DbSet<FinancialOperatingProfile> FinancialOperatingProfiles => Set<FinancialOperatingProfile>();
    public DbSet<BusinessDiscoveryAssessment> BusinessDiscoveryAssessments => Set<BusinessDiscoveryAssessment>();
    public DbSet<LeadershipAssignment> LeadershipAssignments => Set<LeadershipAssignment>();
    public DbSet<Workstream> Workstreams => Set<Workstream>();
    public DbSet<WorkstreamProfileDefinitionRecord> WorkstreamProfileDefinitions => Set<WorkstreamProfileDefinitionRecord>();
    public DbSet<WorkstreamTeamAssignmentRecord> WorkstreamTeamAssignments => Set<WorkstreamTeamAssignmentRecord>();
    public DbSet<WorkstreamSupervisionAssignment> WorkstreamSupervisionAssignments => Set<WorkstreamSupervisionAssignment>();
    public DbSet<WorkstreamAuthorityEnvelopeRecord> WorkstreamAuthorityEnvelopes => Set<WorkstreamAuthorityEnvelopeRecord>();
    public DbSet<WorkstreamMilestoneRecord> WorkstreamMilestones => Set<WorkstreamMilestoneRecord>();
    public DbSet<WorkstreamGateRecord> WorkstreamGates => Set<WorkstreamGateRecord>();
    public DbSet<WorkstreamDecisionRecord> WorkstreamDecisions => Set<WorkstreamDecisionRecord>();
    public DbSet<ToolchainAdapterDefinitionRecord> ToolchainAdapterDefinitions => Set<ToolchainAdapterDefinitionRecord>();
    public DbSet<ToolchainCertificationRunRecord> ToolchainCertificationRuns => Set<ToolchainCertificationRunRecord>();
    public DbSet<ToolchainInstallationEligibilityRecord> ToolchainInstallationEligibilities => Set<ToolchainInstallationEligibilityRecord>();
    public DbSet<DeliveryBuildRecord> DeliveryBuilds => Set<DeliveryBuildRecord>();
    public DbSet<DeliveryValidationRecord> DeliveryValidations => Set<DeliveryValidationRecord>();
    public DbSet<PreviewSessionRecord> PreviewSessions => Set<PreviewSessionRecord>();
    public DbSet<EvaluationSessionRecord> EvaluationSessions => Set<EvaluationSessionRecord>();
    public DbSet<ReleaseReadinessRecord> ReleaseReadinessRecords => Set<ReleaseReadinessRecord>();
    public DbSet<MediaAssetReferenceGrantRecord> MediaAssetReferenceGrants => Set<MediaAssetReferenceGrantRecord>();
    public DbSet<ActionProposal> ActionProposals => Set<ActionProposal>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<BudgetReservation> BudgetReservations => Set<BudgetReservation>();
    public DbSet<ManagementCycle> ManagementCycles => Set<ManagementCycle>();
    public DbSet<BusinessPattern> BusinessPatterns => Set<BusinessPattern>();
    public DbSet<ChiefHiringPolicy> ChiefHiringPolicies => Set<ChiefHiringPolicy>();
    public DbSet<ChiefHiringPolicyRevision> ChiefHiringPolicyRevisions => Set<ChiefHiringPolicyRevision>();
    public DbSet<HiringPlanDelegation> HiringPlanDelegations => Set<HiringPlanDelegation>();
    public DbSet<WorkforcePlan> WorkforcePlans => Set<WorkforcePlan>();
    public DbSet<HiringRecommendationFulfillment> HiringRecommendationFulfillments => Set<HiringRecommendationFulfillment>();
    public DbSet<WorkforceCandidate> WorkforceCandidates => Set<WorkforceCandidate>();
    public DbSet<ResourceNeed> ResourceNeeds => Set<ResourceNeed>();
    public DbSet<StaffingActionProposal> StaffingActionProposals => Set<StaffingActionProposal>();
    public DbSet<AgentHireOperation> AgentHireOperations => Set<AgentHireOperation>();
    public DbSet<BusinessOnboardingOperation> BusinessOnboardingOperations => Set<BusinessOnboardingOperation>();
    public DbSet<Responsibility> Responsibilities => Set<Responsibility>();
    public DbSet<ManagementCheckInRequestRecord> ManagementCheckInRequests => Set<ManagementCheckInRequestRecord>();
    public DbSet<ManagementStatusReportRecord> ManagementStatusReports => Set<ManagementStatusReportRecord>();
    public DbSet<ResourceNeedReportRecord> ResourceNeedReports => Set<ResourceNeedReportRecord>();
    public DbSet<ResourceChangeRequestRecord> ResourceChangeRequests => Set<ResourceChangeRequestRecord>();
    public DbSet<StaffingCorrection> StaffingCorrections => Set<StaffingCorrection>();
    public DbSet<StaffingReplenishmentRequestRecord> StaffingReplenishmentRequests => Set<StaffingReplenishmentRequestRecord>();
    public DbSet<ResourceChangeRoleRecord> ResourceChangeRoles => Set<ResourceChangeRoleRecord>();
    public DbSet<ExecutiveBriefingDeliveryRecord> ExecutiveBriefingDeliveries => Set<ExecutiveBriefingDeliveryRecord>();

    // Conversation entities
    public DbSet<Conversation> CoreConversations => Set<Conversation>();
    public DbSet<ConversationMessage> CoreConversationMessages => Set<ConversationMessage>();
    public DbSet<ConversationMessageMention> ConversationMessageMentions => Set<ConversationMessageMention>();
    public DbSet<ConversationMessageAttachment> ConversationMessageAttachments => Set<ConversationMessageAttachment>();
    public DbSet<SuggestedUserAction> SuggestedUserActions => Set<SuggestedUserAction>();
    public DbSet<ChatTurn> ChatTurns => Set<ChatTurn>();
    public DbSet<ChatTurnTraceEvent> ChatTurnTraceEvents => Set<ChatTurnTraceEvent>();
    public DbSet<ExecutiveDecision> ExecutiveDecisions => Set<ExecutiveDecision>();
    public DbSet<ConversationParticipant> ConversationParticipants => Set<ConversationParticipant>();
    public DbSet<Domain.Communications.AgentCoordinationSession> AgentCoordinationSessions => Set<Domain.Communications.AgentCoordinationSession>();
    public DbSet<Domain.Communications.AgentCoordinationTurn> AgentCoordinationTurns => Set<Domain.Communications.AgentCoordinationTurn>();
    public DbSet<CommunicationConnection> CommunicationConnections => Set<CommunicationConnection>();
    public DbSet<ManagedExternalResource> ManagedExternalResources => Set<ManagedExternalResource>();
    public DbSet<ExternalIdentityLink> ExternalIdentityLinks => Set<ExternalIdentityLink>();
    public DbSet<ExternalIdentityLinkCode> ExternalIdentityLinkCodes => Set<ExternalIdentityLinkCode>();
    public DbSet<ExternalMessageReference> ExternalMessageReferences => Set<ExternalMessageReference>();
    public DbSet<CommunicationDelivery> CommunicationDeliveries => Set<CommunicationDelivery>();
    public DbSet<CommunicationIngressReceipt> CommunicationIngressReceipts => Set<CommunicationIngressReceipt>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<CommunicationEventOutboxItem> CommunicationEventOutbox => Set<CommunicationEventOutboxItem>();
    public DbSet<AgentOnboardingEventOutboxItem> AgentOnboardingEventOutbox => Set<AgentOnboardingEventOutboxItem>();
    public DbSet<AgentPlatformEventOutboxItem> AgentPlatformEventOutbox => Set<AgentPlatformEventOutboxItem>();
    public DbSet<ApplicationRealtimeOutboxItem> ApplicationRealtimeOutbox => Set<ApplicationRealtimeOutboxItem>();
    public DbSet<MemoryCaptureOutboxItem> MemoryCaptureOutbox => Set<MemoryCaptureOutboxItem>();
    public DbSet<MemoryEpisodeEnrichmentJob> MemoryEpisodeEnrichmentJobs => Set<MemoryEpisodeEnrichmentJob>();
    public DbSet<MemoryEpisodeExtractionReceipt> MemoryEpisodeExtractionReceipts => Set<MemoryEpisodeExtractionReceipt>();
    public DbSet<MemoryEpisodeRetryReceipt> MemoryEpisodeRetryReceipts => Set<MemoryEpisodeRetryReceipt>();
    public DbSet<MemoryEpisodeReextractionReceipt> MemoryEpisodeReextractionReceipts => Set<MemoryEpisodeReextractionReceipt>();
    public DbSet<MemoryExtractionInputReceipt> MemoryExtractionInputReceipts => Set<MemoryExtractionInputReceipt>();
    public DbSet<MemoryTransferReceipt> MemoryTransferReceipts => Set<MemoryTransferReceipt>();
    public DbSet<WorkInstructionPublication> WorkInstructionPublications => Set<WorkInstructionPublication>();
    public DbSet<MemoryReviewReceipt> MemoryReviewReceipts => Set<MemoryReviewReceipt>();
    public DbSet<MemoryErasureReceipt> MemoryErasureReceipts => Set<MemoryErasureReceipt>();
    public DbSet<MemoryCaptureRetryReceipt> MemoryCaptureRetryReceipts => Set<MemoryCaptureRetryReceipt>();
    public DbSet<MemoryCaptureExclusion> MemoryCaptureExclusions => Set<MemoryCaptureExclusion>();
    public DbSet<MemorySourceInvalidation> MemorySourceInvalidations => Set<MemorySourceInvalidation>();
    public DbSet<MemorySourceReconciliationCheckpoint> MemorySourceReconciliationCheckpoints => Set<MemorySourceReconciliationCheckpoint>();
    public DbSet<MemoryEnrichmentProviderLease> MemoryEnrichmentProviderLeases => Set<MemoryEnrichmentProviderLease>();
    public DbSet<AgentMemoryNamespaceRegistration> AgentMemoryNamespaces => Set<AgentMemoryNamespaceRegistration>();
    public DbSet<AgentMemoryRecallUse> AgentMemoryRecallUses => Set<AgentMemoryRecallUse>();
    public DbSet<AgentMemoryReadReceipt> AgentMemoryReadReceipts => Set<AgentMemoryReadReceipt>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<RootRecoveryCode> RootRecoveryCodes => Set<RootRecoveryCode>();
    public DbSet<EmailDeliveryProfile> EmailDeliveryProfiles => Set<EmailDeliveryProfile>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyNewAgentLimitsAsync(default).GetAwaiter().GetResult();
        var waitSources = ChangedPersonalWaitSources();
        var holders = ChangedEvidenceHolders();
        var documents = ChangedEvidenceDocuments();
        using var internetTransaction = (holders.Length > 0 || documents.Length > 0 || waitSources.Length > 0 || HasRuntimeGrantChanges() || HasProviderDataWrites() || HasCompletedInferenceReceipts()) && Database.IsRelational() && Database.CurrentTransaction is null
            ? Database.BeginTransaction() : null;
        CheckEvidenceHoldersAsync(holders, documents, default).GetAwaiter().GetResult();
        CaptureRuntimeInternetRevocationsAsync().GetAwaiter().GetResult();
        CapturePersonalDependencyWakesAsync(waitSources, default).GetAwaiter().GetResult();
        CaptureCoordinationWakesAsync().GetAwaiter().GetResult();
        CaptureWorkLifecycle();
        CaptureTrackedWorkChanges();
        CaptureWorkExecutionAsync().GetAwaiter().GetResult();
        CaptureWorkAuthorityWakesAsync(default).GetAwaiter().GetResult();
        CaptureBenchmarkWakes();
        EnforceAppendOnlyAuditLedger();
        AssignDirectParticipantKeys();
        AssignInMemoryMessageSequences();
        CaptureHiringPlanDelegations();
        CaptureCommunicationEvents();
        CaptureEmployeeDirectoryEvents();
        CaptureAgentPresenceEvents();
        CaptureApplicationNotificationEvents();
        CaptureArtifactEvents();
        CaptureApprovalEvents();
        CaptureBusinessSuggestionsAsync().GetAwaiter().GetResult();
        CaptureHiringRecommendationEvents();
        CaptureProjectResourceEvents();
        CaptureComputeEvents();
        CaptureInferenceCostsAsync(default).GetAwaiter().GetResult();
        CaptureProviderDataAsync().GetAwaiter().GetResult();
        CaptureAgentAuditEvents();
        CaptureProjectHealthSignals();
        var saved = base.SaveChanges(acceptAllChangesOnSuccess);
        internetTransaction?.Commit();
        return saved;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await ApplyNewAgentLimitsAsync(cancellationToken);
        var waitSources = ChangedPersonalWaitSources();
        var holders = ChangedEvidenceHolders();
        var documents = ChangedEvidenceDocuments();
        await using var internetTransaction = (holders.Length > 0 || documents.Length > 0 || waitSources.Length > 0 || HasRuntimeGrantChanges() || HasProviderDataWrites() || HasCompletedInferenceReceipts()) && Database.IsRelational() && Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken) : null;
        await CheckEvidenceHoldersAsync(holders, documents, cancellationToken);
        await CaptureRuntimeInternetRevocationsAsync(cancellationToken);
        await CapturePersonalDependencyWakesAsync(waitSources, cancellationToken);
        await CaptureCoordinationWakesAsync(cancellationToken);
        CaptureWorkLifecycle();
        CaptureTrackedWorkChanges();
        await CaptureWorkExecutionAsync(cancellationToken);
        await CaptureWorkAuthorityWakesAsync(cancellationToken);
        CaptureBenchmarkWakes();
        EnforceAppendOnlyAuditLedger();
        AssignDirectParticipantKeys();
        AssignInMemoryMessageSequences();
        CaptureHiringPlanDelegations();
        CaptureCommunicationEvents();
        CaptureEmployeeDirectoryEvents();
        CaptureAgentPresenceEvents();
        CaptureApplicationNotificationEvents();
        CaptureArtifactEvents();
        CaptureApprovalEvents();
        await CaptureBusinessSuggestionsAsync(cancellationToken);
        CaptureHiringRecommendationEvents();
        CaptureProjectResourceEvents();
        CaptureComputeEvents();
        await CaptureInferenceCostsAsync(cancellationToken);
        await CaptureProviderDataAsync(cancellationToken);
        CaptureAgentAuditEvents();
        CaptureProjectHealthSignals();
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (internetTransaction is not null) await internetTransaction.CommitAsync(cancellationToken);
        return saved;
    }

    private async Task ApplyNewAgentLimitsAsync(CancellationToken ct)
    {
        var groups = ChangeTracker.Entries<OrganizationUser>().Where(x => x.State == EntityState.Added &&
            x.Entity.EmployeeType == EmployeeType.Agent && x.Entity.InferenceBudgetUsd == null && x.Entity.InferenceBudgetRevision == 0)
            .Select(x => x.Entity).GroupBy(x => x.OrganizationId).ToArray();
        foreach (var group in groups)
        {
            var org = await CoreOrganizations.FindAsync([group.Key], ct);
            if (org?.MonthlyLimitPerNewAgentUsd is not decimal limit) continue;
            foreach (var agent in group)
            {
                agent.InferenceBudgetUsd = limit;
                agent.InferenceBudgetMonthly = true;
                agent.InferenceBudgetRevision = 1;
            }
        }
    }

    private void CaptureHiringPlanDelegations()
    {
        foreach (var entry in ChangeTracker.Entries<ResourceChangeRequestRecord>().Where(x =>
                     x.Entity.Status == ResourceChangeRequestStatus.Approved &&
                     (x.State == EntityState.Added || x.State == EntityState.Modified &&
                      x.Property(p => p.Status).OriginalValue != ResourceChangeRequestStatus.Approved)).ToArray())
        {
            var request = entry.Entity;
            var chiefs = CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == request.OrganizationId &&
                x.IsActive && x.AgentInstallationId != null && LeadershipAssignments.Any(a => a.OrganizationUserId == x.Id &&
                    a.OrganizationId == request.OrganizationId && a.PositionKey == LeadershipPositionKeys.ChiefOfStaff && a.EndsAt == null))
                .Select(x => x.AgentInstallationId!.Value).ToArray();
            foreach (var chiefId in chiefs)
            {
                if (HiringPlanDelegations.Local.Any(x => x.ResourceChangeRequestId == request.Id && x.InstallationId == chiefId) ||
                    HiringPlanDelegations.Any(x => x.ResourceChangeRequestId == request.Id && x.InstallationId == chiefId)) continue;
                var policy = ChiefHiringPolicies.AsNoTracking().SingleOrDefault(x => x.OrganizationId == request.OrganizationId && x.InstallationId == chiefId);
                HiringPlanDelegations.Add(new HiringPlanDelegation { Id = Guid.NewGuid(), OrganizationId = request.OrganizationId,
                    ResourceChangeRequestId = request.Id, InstallationId = chiefId,
                    SettingsJson = policy?.SetupComplete == true ? policy.SettingsJson : "{}", CreatedAt = request.DecidedAt ?? DateTimeOffset.UtcNow });
            }
        }
    }

    private void AssignDirectParticipantKeys()
    {
        foreach (var entry in ChangeTracker.Entries<Conversation>().Where(x =>
                     x.State == EntityState.Added && x.Entity.Kind == ConversationKind.DirectHumanAgent))
        {
            var members = entry.Entity.Participants.Where(x => x.LeftAt == null)
                .Select(x => x.OrganizationUserId).Distinct().Order().ToArray();
            if (members.Length == 2)
                entry.Entity.DirectParticipantKey = Conversation.ParticipantKey(members[0], members[1]);
        }
    }
    private void EnforceAppendOnlyAuditLedger()
    {
        ChangeTracker.DetectChanges();
        if (ChangeTracker.Entries<MemoryEpisodeEnrichmentJob>().Any(x => x.State == EntityState.Modified &&
            new[] { nameof(MemoryEpisodeEnrichmentJob.OrganizationId), nameof(MemoryEpisodeEnrichmentJob.EmployeeId),
                nameof(MemoryEpisodeEnrichmentJob.InstallationId), nameof(MemoryEpisodeEnrichmentJob.ReviewerApplicationUserId),
                nameof(MemoryEpisodeEnrichmentJob.EpisodeId), nameof(MemoryEpisodeEnrichmentJob.SourceJson), nameof(MemoryEpisodeEnrichmentJob.SourceHash),
                nameof(MemoryEpisodeEnrichmentJob.InputGeneration), nameof(MemoryEpisodeEnrichmentJob.PreviousJobId) }
                .Any(name => x.Property(name).IsModified)))
            throw new InvalidOperationException("Accepted episode input is immutable.");
        if (ChangeTracker.Entries<MemoryEpisodeExtractionReceipt>().Any(x => x.State == EntityState.Modified ||
            x.State == EntityState.Deleted && !ChangeTracker.Entries<MemoryEpisodeEnrichmentJob>().Any(j => j.Entity.Id == x.Entity.JobId && j.State == EntityState.Deleted)))
            throw new InvalidOperationException("Episode extraction receipts are immutable for the lifetime of their job.");
        if (ChangeTracker.Entries<ChatTurn>().Any(x => x.State == EntityState.Added && x.Entity.MemoryErasedAt != null ||
            x.State == EntityState.Modified && (x.Property(p => p.MemoryErasedAt).IsModified || x.Property(p => p.MemoryErasedAt).OriginalValue != null)))
            throw new InvalidOperationException("Erased chat diagnostics are immutable.");
        if (ChangeTracker.Entries<MemoryExtractionInputReceipt>().Any(x => x.State == EntityState.Modified ||
            x.State == EntityState.Deleted && !ChangeTracker.Entries<MemoryCaptureOutboxItem>()
                .Any(j => j.Entity.Id == x.Entity.JobId && j.State == EntityState.Deleted)))
            throw new InvalidOperationException("Extraction input evidence is immutable for the lifetime of its job.");
        if (ChangeTracker.Entries<AgentWorkItem>().Any(x =>
            x.State == EntityState.Added && x.Entity.MemoryErasedAt is not null ||
            x.State == EntityState.Modified && (x.Property(p => p.MemoryErasedAt).IsModified ||
                x.Property(p => p.MemoryErasedAt).OriginalValue is not null)))
            throw new InvalidOperationException("Erased work is immutable; only the server erasure transaction may create its tombstone.");
        if (ChangeTracker.Entries<AgentRunLog>().Any(x =>
            x.State == EntityState.Added && x.Entity.MemoryErasedAt is not null ||
            x.State == EntityState.Added && x.Entity.MemoryErasureAuditJson is not null ||
            x.State == EntityState.Modified && (x.Property(p => p.MemoryErasureAuditJson).IsModified || x.Property(p => p.MemoryErasedAt).IsModified ||
                x.Property(p => p.MemoryErasedAt).OriginalValue is not null) ||
            x.State == EntityState.Deleted && x.Entity.MemoryErasedAt is not null))
            throw new InvalidOperationException("Erased model diagnostics are immutable; only reviewed cleanup may create their tombstone.");
        if (ChangeTracker.Entries<AgentWorkItem>().Any(x => x.State == EntityState.Modified &&
            (x.Property(p => p.NativeWorkInputReceiptJson).IsModified ||
             x.Property(p => p.NativeWorkInputReceiptJson).OriginalValue is not null &&
             new[] { nameof(AgentWorkItem.Id), nameof(AgentWorkItem.OrganizationId), nameof(AgentWorkItem.AgentInstallationId),
                 nameof(AgentWorkItem.Kind), nameof(AgentWorkItem.Name), nameof(AgentWorkItem.CorrelationId), nameof(AgentWorkItem.CausationId),
                 nameof(AgentWorkItem.SourceType), nameof(AgentWorkItem.SourceId), nameof(AgentWorkItem.IdempotencyKey),
                 nameof(AgentWorkItem.PayloadHash), nameof(AgentWorkItem.ProtectedPayload) }.Any(name => x.Property(name).IsModified))))
            throw new InvalidOperationException("Native work input evidence and its binding are immutable; legacy work cannot be certified retrospectively.");
        if (ChangeTracker.Entries<AgentWorkItem>().Any(x => x.State == EntityState.Modified &&
            (x.Property(p => p.MemoryRecallReceiptJson).IsModified ||
             (x.Property(p => p.MemoryRecallReceiptJson).OriginalValue is not null &&
              (x.Property(p => p.PayloadHash).IsModified || x.Property(p => p.ProtectedPayload).IsModified ||
               x.Property(p => p.SourceType).IsModified || x.Property(p => p.SourceId).IsModified ||
               x.Property(p => p.OrganizationId).IsModified || x.Property(p => p.AgentInstallationId).IsModified)))))
            throw new InvalidOperationException("Queued memory evidence and its work binding are immutable.");
        if (ChangeTracker.Entries().Any(x => x.Entity is AuditEvent or AuditEventEmployee or AuditEventPayload or MemoryCaptureRetryReceipt or MemoryEpisodeRetryReceipt or MemoryEpisodeReextractionReceipt or MemoryCaptureExclusion or MemorySourceInvalidation or MemoryReviewReceipt or MemoryTransferReceipt or MemoryErasureReceipt or PluginAccountCleanupReceipt &&
            x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Security audit ledger records are append-only.");
        foreach(var entry in ChangeTracker.Entries<PluginAccountUpgrade>())
        {
            if(entry.State==EntityState.Added && (entry.Entity.Status!="Pending" || entry.Entity.Revision!=1 || entry.Entity.CompletedAt!=null))
                throw new InvalidOperationException("A compatible upgrade must begin as a pending reviewed intent.");
            if(entry.State==EntityState.Deleted || entry.State==EntityState.Modified &&
                (entry.Property(x=>x.Status).OriginalValue!="Pending" || entry.Properties.Any(p=>p.IsModified &&
                    p.Metadata.Name is not (nameof(PluginAccountUpgrade.Status) or nameof(PluginAccountUpgrade.Revision) or nameof(PluginAccountUpgrade.CompletedAt)))))
                throw new InvalidOperationException("Compatible upgrade authority and terminal receipts are immutable.");
            if(entry.State==EntityState.Modified && (entry.Entity.Status is not ("Completed" or "Cancelled" or "CancelledReviewRequired") ||
                entry.Entity.Revision!=entry.Property(x=>x.Revision).OriginalValue+1 || entry.Entity.CompletedAt is null))
                throw new InvalidOperationException("A compatible upgrade requires a monotonic terminal receipt.");
        }
        if (ChangeTracker.Entries<AgentMemoryReadReceipt>().Any(x => x.State == EntityState.Modified ||
            (x.State == EntityState.Deleted &&
             !ChangeTracker.Entries<AgentRuntimeInstance>().Any(r => r.Entity.Id == x.Entity.RuntimeId && r.State == EntityState.Deleted) &&
             !ChangeTracker.Entries<AgentInstallation>().Any(i => i.Entity.Id == x.Entity.InstallationId && i.State == EntityState.Deleted))))
            throw new InvalidOperationException("Memory read evidence is immutable for the lifetime of its runtime.");
    }

    private void CaptureCommunicationEvents()
    {
        ChangeTracker.DetectChanges();
        var conversations = ChangeTracker.Entries<Conversation>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        var participants = ChangeTracker.Entries<ConversationParticipant>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        var messages = ChangeTracker.Entries<ConversationMessage>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();

        foreach (var entry in conversations)
        {
            var chat = entry.Entity;
            var eventType = entry.State switch
            {
                EntityState.Added => CommunicationEvents.ChatCreated,
                EntityState.Deleted => CommunicationEvents.ChatDeleted,
                EntityState.Modified when entry.Property(x => x.ArchivedAt).IsModified && chat.ArchivedAt.HasValue
                    => CommunicationEvents.ChatArchived,
                EntityState.Modified when HasConversationStateChange(entry) => CommunicationEvents.ChatUpdated,
                _ => null
            };
            if (eventType is not null) QueueCommunicationEvent(chat.OrganizationId, chat.Id, eventType,
                new CommunicationChatEvent(chat.Id, chat.OrganizationId, chat.Kind.ToString(),
                    chat.InitiatedByOrganizationUserId, chat.AgentOrganizationUserId, chat.TeamId, chat.WorkstreamId,
                    chat.Title, chat.Description, chat.IsPrivate, chat.IsDeletionProtected,
                    chat.CreatedAt, chat.UpdatedAt, chat.ArchivedAt));
        }

        foreach (var entry in participants)
        {
            var participant = entry.Entity;
            var eventType = entry.State switch
            {
                EntityState.Added => CommunicationEvents.ParticipantAdded,
                EntityState.Deleted => CommunicationEvents.ParticipantRemoved,
                EntityState.Modified when entry.Property(x => x.LeftAt).IsModified && participant.LeftAt.HasValue
                    => CommunicationEvents.ParticipantRemoved,
                EntityState.Modified when entry.Property(x => x.LeftAt).IsModified && !participant.LeftAt.HasValue
                    => CommunicationEvents.ParticipantAdded,
                EntityState.Modified when entry.Property(x => x.Role).IsModified
                    => CommunicationEvents.ParticipantUpdated,
                EntityState.Modified when entry.Property(x => x.LastReadMessageSequence).IsModified
                    => CommunicationEvents.ReadUpdated,
                _ => null
            };
            if (eventType is null) continue;
            var organizationId = ResolveConversationOrganizationId(participant.ConversationId, participant.Conversation);
            if (!organizationId.HasValue) continue;
            if (eventType == CommunicationEvents.ReadUpdated)
                QueueCommunicationEvent(organizationId.Value, participant.ConversationId, eventType,
                    new CommunicationReadEvent(participant.ConversationId, participant.OrganizationUserId,
                        participant.LastReadMessageSequence, DateTimeOffset.UtcNow));
            else
                QueueCommunicationEvent(organizationId.Value, participant.ConversationId, eventType,
                    new CommunicationParticipantEvent(participant.Id, participant.ConversationId,
                        participant.OrganizationUserId, participant.Role.ToString(), participant.JoinedAt, participant.LeftAt));
        }

        // Decisions are saved after their parent message, often after the UI has already
        // rendered it. They need their own durable refresh event, including cancellation
        // and supersession, without editing or resending the original message.
        foreach (var entry in ChangeTracker.Entries<ExecutiveDecision>().Where(x =>
                     x.State is EntityState.Added or EntityState.Deleted ||
                     (x.State == EntityState.Modified &&
                      (x.Property(y => y.Status).IsModified || x.Property(y => y.OptionsJson).IsModified ||
                       x.Property(y => y.SelectedOptionId).IsModified || x.Property(y => y.FreeTextAnswer).IsModified))).ToList())
        {
            var decision = entry.Entity;
            QueueCommunicationEvent(decision.OrganizationId, decision.ConversationId, CommunicationEvents.DecisionUpdated,
                new CommunicationDecisionEvent(decision.Id, decision.ConversationId, decision.ConversationMessageId,
                    decision.ChatTurnId, entry.State == EntityState.Deleted ? "Deleted" : decision.Status.ToString()));
        }

        foreach (var entry in messages)
        {
            var message = entry.Entity;
            var eventType = entry.State switch
            {
                EntityState.Added => CommunicationEvents.MessageCreated,
                EntityState.Deleted => CommunicationEvents.MessageDeleted,
                EntityState.Modified when HasMessageStateChange(entry) => CommunicationEvents.MessageUpdated,
                _ => null
            };
            if (eventType is null) continue;
            var organizationId = ResolveConversationOrganizationId(message.ConversationId, message.Conversation);
            if (!organizationId.HasValue) continue;
            QueueCommunicationEvent(organizationId.Value, message.ConversationId, eventType,
                new CommunicationMessageEvent(message.Id, message.ConversationId, message.SenderOrganizationUserId,
                    message.ReplyToMessageId, message.Role.ToString(), message.Content, message.CorrelationId,
                    message.CausationId, message.DeliveryIntent.ToString(), message.SourceProvider,
                    message.SourceChannelExternalId, message.CreatedAt));
        }
    }

    private void AssignInMemoryMessageSequences()
    {
        if (Database.ProviderName != "Microsoft.EntityFrameworkCore.InMemory") return;
        var added = ChangeTracker.Entries<ConversationMessage>()
            .Where(x => x.State == EntityState.Added && x.Entity.Sequence == 0)
            .Select(x => x.Entity).ToList();
        if (added.Count == 0) return;
        var next = CoreConversationMessages.AsNoTracking().Select(x => (long?)x.Sequence).Max() ?? 0;
        foreach (var message in added) message.Sequence = ++next;
    }

    private static bool HasConversationStateChange(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<Conversation> entry) =>
        entry.Property(x => x.Kind).IsModified || entry.Property(x => x.AgentOrganizationUserId).IsModified ||
        entry.Property(x => x.TeamId).IsModified || entry.Property(x => x.WorkstreamId).IsModified ||
        entry.Property(x => x.Title).IsModified || entry.Property(x => x.Description).IsModified ||
        entry.Property(x => x.IsPrivate).IsModified || entry.Property(x => x.IsDeletionProtected).IsModified ||
        entry.Property(x => x.ArchivedAt).IsModified;

    private static bool HasMessageStateChange(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<ConversationMessage> entry) =>
        entry.Property(x => x.SenderOrganizationUserId).IsModified || entry.Property(x => x.ReplyToMessageId).IsModified ||
        entry.Property(x => x.Role).IsModified || entry.Property(x => x.Content).IsModified ||
        entry.Property(x => x.DeliveryIntent).IsModified || entry.Property(x => x.SourceProvider).IsModified ||
        entry.Property(x => x.SourceChannelExternalId).IsModified;

    private Guid? ResolveConversationOrganizationId(Guid chatId, Conversation? navigation)
    {
        if (navigation is not null) return navigation.OrganizationId;
        var local = CoreConversations.Local.FirstOrDefault(x => x.Id == chatId);
        if (local is not null) return local.OrganizationId;
        return CoreConversations.AsNoTracking().Where(x => x.Id == chatId).Select(x => (Guid?)x.OrganizationId).SingleOrDefault();
    }

    internal void QueueCommunicationEvent<T>(Guid organizationId, Guid chatId, string eventType, T data)
    {
        var now = DateTimeOffset.UtcNow;
        var dataJson = JsonSerializer.Serialize(data, EventJsonOptions);
        CommunicationEventOutbox.Add(new CommunicationEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ChatId = chatId,
            EventType = eventType, Subject = CommunicationEvents.Subject(organizationId, chatId),
            DataJson = dataJson, Status = CommunicationEventOutboxStatus.Pending,
            NextAttemptAt = now, OccurredAt = now
        });
        QueueApplicationRealtimeEvent(organizationId, null, chatId, eventType,
            CommunicationEvents.Subject(organizationId, chatId), dataJson, now,
            ResolveRealtimeRecipients(chatId));
    }

    private void CaptureApplicationNotificationEvents()
    {
        var notifications = ChangeTracker.Entries<UserNotification>()
            .Where(x => x.State == EntityState.Added ||
                (x.State == EntityState.Modified && (x.Property(y => y.ReadAt).IsModified || x.Property(y => y.DismissedAt).IsModified ||
                    x.Property(y => y.ActionUri).IsModified)))
            .ToList();
        foreach (var entry in notifications)
        {
            var item = entry.Entity;
            var eventType = entry.State == EntityState.Added
                ? AppRealtimeEvents.NotificationCreated : AppRealtimeEvents.NotificationUpdated;
            var data = new AppNotificationEvent(item.Id, item.OrganizationId, item.RecipientOrganizationUserId,
                item.OriginatingAgentOrganizationUserId, item.Severity.ToString(), item.Category, item.Title,
                item.Body, item.ActionUri, item.CreatedAt, item.ReadAt, item.DismissedAt);
            QueueApplicationRealtimeEvent(item.OrganizationId, item.RecipientOrganizationUserId, null, eventType,
                $"organizations/{item.OrganizationId:D}/notifications/{item.Id:D}",
                JsonSerializer.Serialize(data, EventJsonOptions), DateTimeOffset.UtcNow);
        }
    }

    private void CaptureHiringRecommendationEvents()
    {
        ChangeTracker.DetectChanges();
        var organizations = ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(x => x.Entity switch
            {
                WorkforcePlan plan => (Guid?)plan.OrganizationId,
                ChiefHiringPolicy policy => policy.OrganizationId,
                HiringPlanDelegation delegation => delegation.OrganizationId,
                // An available employee can replace a hiring card without changing the plan.
                TeamMembership membership => membership.OrganizationId,
                OrganizationTeam team => team.OrganizationId,
                WorkstreamTeamAssignmentRecord assignment => assignment.OrganizationId,
                _ => null
            })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        foreach (var organizationId in organizations)
        {
            QueueApplicationRealtimeEvent(organizationId, null, null, AppRealtimeEvents.HiringRecommendationsChanged,
                $"organizations/{organizationId:D}/dashboard/hiring",
                JsonSerializer.Serialize(new { organizationId }, EventJsonOptions),
                DateTimeOffset.UtcNow, ResolveActiveOrganizationRecipients(organizationId));
        }
    }

    private void CaptureApprovalEvents()
    {
        ChangeTracker.DetectChanges();
        var organizations = ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(x => x.Entity switch
            {
                ResourceChangeRequestRecord request => (Guid?)request.OrganizationId,
                ActionProposal proposal => proposal.OrganizationId,
                StaffingActionProposal proposal => proposal.OrganizationId,
                SourceControlApproval approval => approval.OrganizationId,
                InferenceBudgetProposal budget => budget.OrganizationId,
                InferenceChargeCorrection charge => charge.OrganizationId,
                AgentWorkItem work when (work.Status == AgentWorkStatus.WaitingForBudget ||
                    x.State == EntityState.Modified && x.Property(nameof(AgentWorkItem.Status)).IsModified &&
                    x.Property(nameof(AgentWorkItem.Status)).OriginalValue is AgentWorkStatus.WaitingForBudget) && Guid.TryParse(work.OrganizationId, out var org) => org,
                RepositoryProvisioningRequest request => request.OrganizationId,
                SourceControlMergeJob job => job.OrganizationId,
                Artifact artifact => artifact.OrganizationId,
                ArtifactAccessRequest request => request.OrganizationId,
                OrganizationUser user => user.OrganizationId,
                _ => null
            })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        foreach (var organizationId in organizations)
        {
            QueueApplicationRealtimeEvent(organizationId, null, null, AppRealtimeEvents.ApprovalChanged,
                $"organizations/{organizationId:D}/approvals",
                JsonSerializer.Serialize(new { organizationId }, EventJsonOptions),
                DateTimeOffset.UtcNow, ResolveActiveOrganizationRecipients(organizationId));
        }
    }

    private void CaptureArtifactEvents()
    {
        ChangeTracker.DetectChanges();
        var changedOrganizations = ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(x => x.Entity switch
            {
                Artifact artifact => (Guid?)artifact.OrganizationId,
                ArtifactRevision revision => revision.OrganizationId,
                ArtifactFolder folder => folder.OrganizationId,
                ArtifactPackage package => package.OrganizationId,
                ArtifactPackageMember member => member.Package?.OrganizationId,
                ArtifactAccessRequest request => request.OrganizationId,
                ArtifactReviewJob job => job.OrganizationId,
                ConversationMessageArtifact association => association.OrganizationId,
                _ => null
            })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        foreach (var organizationId in changedOrganizations)
        {
            var occurredAt = DateTimeOffset.UtcNow;
            QueueApplicationRealtimeEvent(organizationId, null, null, AppRealtimeEvents.DocumentChanged,
                $"organizations/{organizationId:D}/documents",
                JsonSerializer.Serialize(new DocumentChangedEvent(organizationId, "Changed"), EventJsonOptions),
                occurredAt, ResolveActiveOrganizationRecipients(organizationId));
        }
    }

    private void CaptureProjectResourceEvents()
    {
        ChangeTracker.DetectChanges();
        var events = ChangeTracker.Entries<AgentPlatformEventOutboxItem>()
            .Where(x => x.State == EntityState.Added && IsProjectResourceEvent(x.Entity.EventType))
            .Select(x => x.Entity)
            .ToList();
        foreach (var item in events)
        {
            var workstreamId = TryReadWorkstreamId(item.DataJson);
            if (!workstreamId.HasValue) continue;
            QueueApplicationRealtimeEvent(item.OrganizationId, null, null, item.EventType,
                $"organizations/{item.OrganizationId:D}/projects/{workstreamId:D}", item.DataJson,
                item.OccurredAt, ResolveProjectInspectionRecipients(item.OrganizationId, workstreamId.Value));
        }
    }

    private static bool IsProjectResourceEvent(string eventType) =>
        eventType.StartsWith("com.csweet.workstream.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.work.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.decision.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.artifact.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.build.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.validation.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.evaluation-session.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.media-job.", StringComparison.Ordinal) ||
        eventType.StartsWith("com.csweet.release-readiness.", StringComparison.Ordinal);

    private static Guid? TryReadWorkstreamId(string dataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(dataJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("context", out var context) && !root.TryGetProperty("Context", out context))
                return null;
            if (!context.TryGetProperty("workstreamId", out var value) && !context.TryGetProperty("WorkstreamId", out value))
                return null;
            return value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var parsed)
                ? parsed : null;
        }
        catch (JsonException) { return null; }
    }

    private IReadOnlyCollection<Guid> ResolveProjectInspectionRecipients(Guid organizationId, Guid workstreamId)
    {
        var recipients = CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.IsActive &&
                x.PermissionLevel >= OrganizationPermissionLevel.Manager)
            .Select(x => x.Id).ToHashSet();
        var managerId = Workstreams.AsNoTracking().Where(x => x.Id == workstreamId)
            .Select(x => x.AccountableManagerOrganizationUserId).SingleOrDefault();
        if (managerId.HasValue) recipients.Add(managerId.Value);
        recipients.UnionWith(WorkstreamSupervisionAssignments.AsNoTracking()
            .Where(x => x.WorkstreamId == workstreamId && x.EndsAt == null)
            .Select(x => x.SupervisorOrganizationUserId));
        var teamIds = WorkstreamTeamAssignments.AsNoTracking()
            .Where(x => x.WorkstreamId == workstreamId && x.EndsAt == null)
            .Select(x => x.TeamId);
        recipients.UnionWith(TeamMemberships.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.EndedAt == null && teamIds.Contains(x.TeamId))
            .Select(x => x.OrganizationUserId));
        return recipients;
    }

    private void CaptureEmployeeDirectoryEvents()
    {
        ChangeTracker.DetectChanges();
        var entries = ChangeTracker.Entries<OrganizationUser>()
            .Where(entry => IsEmployeeDirectoryChange(entry))
            .ToList();

        foreach (var entry in entries)
        {
            var employee = entry.Entity;
            if (entry.State == EntityState.Added && !employee.IsActive) continue;

            var changeKind = entry.State switch
            {
                EntityState.Added => "Created",
                EntityState.Deleted => "Deactivated",
                EntityState.Modified when entry.Property(x => x.IsActive).IsModified && employee.IsActive
                    => "Activated",
                EntityState.Modified when entry.Property(x => x.IsActive).IsModified
                    => "Deactivated",
                _ => "Updated"
            };
            var occurredAt = DateTimeOffset.UtcNow;
            var data = new EmployeeDirectoryChangedEvent(employee.OrganizationId, employee.Id, changeKind);
            QueueApplicationRealtimeEvent(
                employee.OrganizationId,
                null,
                null,
                AppRealtimeEvents.EmployeeDirectoryChanged,
                $"organizations/{employee.OrganizationId:D}/employees/{employee.Id:D}",
                JsonSerializer.Serialize(data, EventJsonOptions),
                occurredAt,
                ResolveActiveOrganizationRecipients(employee.OrganizationId));
        }
    }

    private static bool IsEmployeeDirectoryChange(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<OrganizationUser> entry) =>
        entry.State is EntityState.Added or EntityState.Deleted ||
        entry.State == EntityState.Modified &&
        (entry.Property(x => x.IsActive).IsModified ||
         entry.Property(x => x.DisplayName).IsModified ||
         entry.Property(x => x.EmployeeType).IsModified ||
         entry.Property(x => x.ReportsToOrganizationUserId).IsModified ||
         entry.Property(x => x.RoleId).IsModified);

    private IReadOnlyCollection<Guid> ResolveActiveOrganizationRecipients(Guid organizationId)
    {
        var recipients = CoreOrganizationUsers.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.IsActive)
            .Select(x => x.Id)
            .ToHashSet();
        foreach (var entry in ChangeTracker.Entries<OrganizationUser>()
                     .Where(x => x.Entity.OrganizationId == organizationId))
        {
            if (entry.State == EntityState.Deleted || !entry.Entity.IsActive)
                recipients.Remove(entry.Entity.Id);
            else if (entry.State is EntityState.Added or EntityState.Modified)
                recipients.Add(entry.Entity.Id);
        }
        return recipients;
    }

    private void QueueApplicationRealtimeEvent(Guid? organizationId, Guid? recipientOrganizationUserId,
        Guid? chatId, string eventType, string subject, string dataJson, DateTimeOffset occurredAt,
        IReadOnlyCollection<Guid>? recipientOrganizationUserIds = null)
    {
        ApplicationRealtimeOutbox.Add(new ApplicationRealtimeOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            RecipientOrganizationUserId = recipientOrganizationUserId,
            RecipientOrganizationUserIdsJson = JsonSerializer.Serialize(recipientOrganizationUserIds ?? [], EventJsonOptions),
            ChatId = chatId,
            EventType = eventType, Subject = subject, DataJson = dataJson,
            Status = ApplicationRealtimeOutboxStatus.Pending, NextAttemptAt = occurredAt, OccurredAt = occurredAt
        });
    }

    private IReadOnlyCollection<Guid> ResolveRealtimeRecipients(Guid chatId)
    {
        var recipients = ConversationParticipants.AsNoTracking()
            .Where(x => x.ConversationId == chatId && x.LeftAt == null)
            .Select(x => x.OrganizationUserId).ToHashSet();
        foreach (var entry in ChangeTracker.Entries<ConversationParticipant>().Where(x => x.Entity.ConversationId == chatId))
        {
            if (entry.State == EntityState.Added && entry.Entity.LeftAt == null)
                recipients.Add(entry.Entity.OrganizationUserId);
            else if (entry.State is EntityState.Modified or EntityState.Deleted)
                recipients.Add(entry.Entity.OrganizationUserId);
        }
        return recipients;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<CSweet.Domain.Compute.ComputeImageInventory>(b =>
        {
            b.HasKey(x => new { x.OrganizationId, x.ImageDigest });
            b.Property(x => x.ImageDigest).HasMaxLength(71);
        });
        modelBuilder.Entity<ProjectSoftwarePolicy>(b =>
        {
            b.HasKey(x => x.WorkstreamId);
            b.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<ProjectSoftware>(b =>
        {
            b.HasIndex(x => new { x.WorkstreamId, x.Identity }).IsUnique().HasFilter("\"State\" = 'Pending'");
            b.HasIndex(x => new { x.OrganizationId, x.State, x.WorkstreamId });
            b.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<SoftwareAudit>().HasIndex(x => new { x.SubjectId, x.Revision }).IsUnique();
        modelBuilder.Entity<ProjectBuildAttempt>(b =>
        {
            b.HasIndex(x => new { x.RunId, x.Retry }).IsUnique();
            b.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<ProjectPipeline>(b =>
        {
            b.Property(x => x.Engine).HasDefaultValue("Recipe");
            b.HasIndex(x => new { x.WorkstreamId, x.Revision }).IsUnique();
            b.HasIndex(x => x.WorkstreamId).IsUnique().HasFilter("\"Status\" = 'Active'");
            b.Property(x => x.Status).IsConcurrencyToken();
        });
        modelBuilder.Entity<PipelineRun>(b =>
        {
            b.HasIndex(x => new { x.PipelineId, x.TriggerId, x.CommitSha }).IsUnique();
            b.HasIndex(x => new { x.Status, x.DueAt });
            b.HasIndex(x => new { x.WorkstreamId, x.CreatedAt });
            b.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<PipelineSite>().HasKey(x => x.BuildId);
        modelBuilder.Entity<ProjectEnvironments>(b =>
        {
            b.HasKey(x => x.WorkstreamId);
            b.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<QualityReservation>(b =>
        {
            b.HasIndex(x => new { x.StageId, x.Digest, x.InstallationId }).IsUnique();
            b.Property(x => x.TransferAttempt).IsConcurrencyToken();
            b.Property(x => x.Transferred).IsConcurrencyToken();
            b.HasIndex(x => new { x.WorkstreamId, x.Status, x.CreatedAt });
            b.Property(x => x.Status).IsConcurrencyToken();
        });
        modelBuilder.Entity<AffairsRegister>(b =>
        {
            b.ToTable("AffairsRegisters").HasKey(x => x.OrganizationId);
            b.Property(x => x.OrganizationId).ValueGeneratedNever();
            b.Property(x => x.Revision).IsConcurrencyToken();
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AffairsOriginal>(b =>
        {
            b.ToTable("AffairsOriginals").HasKey(x => x.Id);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AffairsAccess>(b =>
        {
            b.ToTable("AffairsAccess").HasKey(x => x.Id);
            b.HasIndex(x => new { x.OrganizationId, x.At });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CampaignWorkspace>(b =>
        {
            b.ToTable("CampaignWorkspaces").HasKey(x => x.OrganizationId);
            b.Property(x => x.Revision).IsConcurrencyToken();
            b.HasIndex(x => x.NextReview);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CampaignLink>(b =>
        {
            b.ToTable("CampaignLinks");
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CampaignSignal>(b =>
        {
            b.ToTable("CampaignSignals");
            b.HasOne<CampaignLink>().WithMany().HasForeignKey(x => x.LinkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.OrganizationId, x.Key }).IsUnique();
        });
        modelBuilder.Entity<FinanceDelivery>(delivery =>
        {
            delivery.HasKey(d => new { d.OrganizationId, d.MemberKey, d.Currency, d.Recipient, d.Source, d.External });
            delivery.Property(d => d.Currency).HasMaxLength(3);
            delivery.Property(d => d.Ready).IsConcurrencyToken();
            delivery.HasIndex(d => new { d.Ready, d.Due });
            delivery.HasIndex(d => new { d.Recipient, d.External, d.Ready, d.Due });
            delivery.HasOne<FinanceBook>().WithMany()
                .HasForeignKey(d => new { d.OrganizationId, d.MemberKey, d.Currency }).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<FinanceBook>(book =>
        {
            book.HasKey(x => new { x.OrganizationId, x.MemberKey, x.Currency });
            book.Property(x => x.Currency).HasMaxLength(3);
            book.Property(x => x.Revision).IsConcurrencyToken();
            book.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<FinanceRecord>(item =>
        {
            item.HasKey(x => x.Id);
            item.ToTable("FinanceRecord", t => t.HasCheckConstraint("CK_FinanceRecord_Owner",
                """("BusinessId" IS NOT NULL AND "BusinessId" = "OrganizationId" AND "OwnerId" IS NULL) OR ("OwnerId" IS NOT NULL AND "BusinessId" IS NULL)"""));
            item.HasOne<BankConnection>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            item.HasOne<PersonalBankConnection>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.OwnerId }).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PersonalBankConnection>(bank =>
        {
            bank.HasKey(x => new { x.OrganizationId, x.OwnerId });
            bank.HasOne<OrganizationUser>().WithOne().HasForeignKey<PersonalBankConnection>(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            bank.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<BankConnection>(bank =>
        {
            bank.HasKey(x => x.OrganizationId);
            bank.HasOne<Organization>().WithOne().HasForeignKey<BankConnection>(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            bank.Property(x => x.Revision).IsConcurrencyToken();
            bank.HasIndex(x => x.NextAttempt);
        });
        modelBuilder.Entity<ProviderInferenceLimit>().HasKey(x => new { x.OrganizationId, x.ProviderId });
        modelBuilder.Entity<ProviderInferenceLimit>().HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<InferenceFallbackPreference>().HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.Revision });
        modelBuilder.Entity<InferenceSupplierReceipt>().HasOne<InferenceSpend>().WithOne().HasForeignKey<InferenceSupplierReceipt>(x => x.Id).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InferenceSupplierReceipt>().HasIndex(x => new { x.OrganizationId, x.ProviderProfileId, x.SupplierReference }).IsUnique();
        modelBuilder.Entity<InferenceChargeCorrection>().HasOne<InferenceSpend>().WithMany().HasForeignKey(x => x.SpendId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InferenceChargeCorrection>().HasIndex(x => new { x.OrganizationId, x.SpendId, x.Status });
        modelBuilder.Entity<InferenceSpend>().HasIndex(x => new { x.OrganizationId, x.ReservedAt, x.Id });
        modelBuilder.Entity<InferenceRequestDecision>().HasIndex(x => new { x.OrganizationId, x.WorkId, x.Interruption });
        modelBuilder.Entity<InferenceSpend>().HasOne<InferenceRequestDecision>().WithOne().HasForeignKey<InferenceSpend>(x => x.OneTimeDecisionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<InferenceSpend>().HasIndex(x => new { x.RunLogId, x.Attempt }).IsUnique();
        modelBuilder.Entity<InferenceSpend>().HasIndex(x => new { x.OrganizationId, x.ProjectId });
        modelBuilder.Entity<InferenceBudgetProposal>().HasIndex(x => new { x.OrganizationId, x.Status });
        modelBuilder.Entity<WorkOutcomeRecord>(e =>
        {
            e.HasKey(x => new { x.OrganizationId, x.WorkstreamId, x.Key, x.Revision });
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.DataJson).HasColumnType("text");
        });
        ConfigureIssues(modelBuilder);
        ConfigureChiefLeadership(modelBuilder);
        ConfigureResourceCleanup(modelBuilder);
        ConfigurePersonalAssistant(modelBuilder);
        ConfigureBusinessImport(modelBuilder);
        ConfigurePluginAccounts(modelBuilder);
        modelBuilder.Entity<ChiefHiringPolicy>().HasIndex(x => new { x.OrganizationId, x.InstallationId }).IsUnique();
        modelBuilder.Entity<ChiefHiringPolicy>().Property(x => x.Revision).IsConcurrencyToken();
        modelBuilder.Entity<ChiefHiringPolicyRevision>().HasIndex(x => new { x.OrganizationId, x.InstallationId, x.Revision }).IsUnique();
        modelBuilder.Entity<HiringPlanDelegation>().HasIndex(x => new { x.ResourceChangeRequestId, x.InstallationId }).IsUnique();
        ConfigureProjectHealth(modelBuilder);
        ConfigureInstallationLink(modelBuilder);
        ConfigureDelegation(modelBuilder);
        ConfigureEfficiency(modelBuilder);
        ConfigureBenchmarks(modelBuilder);
        ComputeConfigurations.Apply(modelBuilder);
        BusinessCalendarConfiguration.Apply(modelBuilder);
        modelBuilder.ApplyConfiguration(new ConnectorExecutionConfiguration());
        modelBuilder.ApplyConfiguration(new ConnectorProfileApprovalConfiguration());
        modelBuilder.Entity<PluginSetupObligation>().HasIndex(x => x.InstallationId).IsUnique();
        SourceControlModelConfiguration.Configure(modelBuilder);
        ProjectIntakeModelConfiguration.Configure(modelBuilder);

        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            entity.Property(x => x.CreatedAt).IsRequired();
            entity.Property(x => x.PreferredLanguage).HasMaxLength(16);
            entity.Property(x => x.TimeZoneId).HasMaxLength(64);
            entity.HasIndex(x => x.IsInitialAdministrator)
                .IsUnique()
                .HasFilter("\"IsInitialAdministrator\" = TRUE");
        });

        modelBuilder.Entity<RootRecoveryCode>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CodeHash).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(x => x.ApplicationUserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.ApplicationUserId, x.UsedAt });
        });

        modelBuilder.Entity<EmailDeliveryProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ProviderKey).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Host).HasMaxLength(253).IsRequired();
            entity.Property(x => x.UserName).HasMaxLength(320);
            entity.Property(x => x.EncryptedPassword).HasMaxLength(4096);
            entity.Property(x => x.FromAddress).HasMaxLength(320).IsRequired();
            entity.Property(x => x.FromName).HasMaxLength(160).IsRequired();
            entity.Property(x => x.PublicAppUrl).HasMaxLength(2048).IsRequired();
            entity.HasIndex(x => x.IsDefault)
                .IsUnique()
                .HasFilter("\"IsDefault\" = TRUE");
        });

        // Apply planning entity configurations
        PlanningConfigurations.Apply(modelBuilder);

        // Apply core business domain entity configurations
        CoreConfigurations.Apply(modelBuilder);
        CompanyDashboardConfigurations.Apply(modelBuilder);
        WorkManagementConfigurations.Apply(modelBuilder);
        modelBuilder.Entity<SystemConfiguration>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExecutionOnboardingMode).HasConversion<string>().HasMaxLength(16).IsRequired();
        });

        modelBuilder.Entity<LlmProviderProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ProviderType).HasConversion<string>().HasMaxLength(64).IsRequired();
            entity.Property(x => x.BaseUrl).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.ApiKeySecretName).HasMaxLength(256);
            entity.Property(x => x.DefaultChatModel).HasMaxLength(256).IsRequired();
            entity.Property(x => x.DefaultEmbeddingModel).HasMaxLength(256);
            entity.Property(x => x.MaximumConcurrentRequests).HasDefaultValue(LlmProviderProfile.DefaultMaximumConcurrentRequests);
        });

        modelBuilder.Entity<ModelCapabilityTest>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FailureMessage).HasMaxLength(2048);
            entity.HasOne(x => x.ProviderProfile)
                .WithMany()
                .HasForeignKey(x => x.ProviderProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GenAiProviderProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ProviderType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(x => x.BaseUrl).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.ApiKeySecretName).HasMaxLength(256);
        });

        modelBuilder.Entity<GenAiOperationConfiguration>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(x => x.OperationTypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ModelId).HasMaxLength(512);
            entity.Property(x => x.TemplateJson).HasColumnType("text");
            entity.Property(x => x.OutputSelector).HasMaxLength(512);
            entity.Property(x => x.DefaultsJson).HasColumnType("text");
            entity.HasOne(x => x.ProviderProfile).WithMany().HasForeignKey(x => x.ProviderProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.ProviderProfileId, x.OperationTypeKey, x.Name }).IsUnique();
        });

        modelBuilder.Entity<GenAiOperationDefault>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.HasIndex(x => x.OperationType).IsUnique();
            entity.HasOne(x => x.OperationConfiguration).WithMany().HasForeignKey(x => x.OperationConfigurationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GenAiJob>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(x => x.OperationTypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.PromptHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.RequestJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.ProviderJobId).HasMaxLength(512);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.ErrorCode).HasMaxLength(160);
            entity.Property(x => x.ErrorMessage).HasMaxLength(2048);
            entity.Property(x => x.LeaseOwner).HasMaxLength(64);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne(x => x.OperationConfiguration).WithMany().HasForeignKey(x => x.OperationConfigurationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.AgentInstallationId, x.OperationType, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(x => new { x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.OrganizationId, x.WorkstreamId, x.CreatedAt });
        });

        modelBuilder.Entity<MediaAsset>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(x => x.StorageKey).HasMaxLength(512).IsRequired();
            entity.Property(x => x.ProvenanceJson).HasColumnType("jsonb").IsRequired();
            entity.HasIndex(x => x.StorageKey).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
            entity.HasIndex(x => new { x.OrganizationId, x.WorkstreamId, x.CreatedAt });
            entity.HasOne(x => x.GenAiJob).WithMany().HasForeignKey(x => x.GenAiJobId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MediaAssetChunk>(entity =>
        {
            entity.HasKey(x => new { x.MediaAssetId, x.Offset });
            entity.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(x => x.AssetSha256).HasMaxLength(64).IsRequired();
            entity.HasOne<MediaAsset>().WithMany().HasForeignKey(x => x.MediaAssetId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaUploadSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ExpectedSha256).HasMaxLength(64);
            entity.HasIndex(x => new { x.OrganizationId, x.Status, x.ExpiresAt });
            entity.HasOne(x => x.MediaAsset).WithMany().HasForeignKey(x => x.MediaAssetId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MediaAssetReferenceGrantRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.PurposeTypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.SecretHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.AgentInstallationId, x.ExpiresAt });
            entity.HasIndex(x => new { x.AssetId, x.WorkstreamId });
        });

        modelBuilder.Entity<OnboardingStep>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(80).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
            entity.HasIndex(x => x.Key).IsUnique();
        });

        modelBuilder.Entity<AuditEvent>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Sequence).ValueGeneratedOnAdd();
            entity.Property(x => x.Category).HasMaxLength(48).IsRequired();
            entity.Property(x => x.Direction).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Outcome).HasMaxLength(48).IsRequired();
            entity.Property(x => x.EventType).HasMaxLength(160).IsRequired();
            entity.Property(x => x.EntityType).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Summary).HasMaxLength(1024);
            entity.Property(x => x.ExternalMessageId).HasMaxLength(200);
            entity.Property(x => x.ExternalRequestId).HasMaxLength(200);
            entity.Property(x => x.CorrelationId).HasMaxLength(200);
            entity.Property(x => x.ActorKind).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ActorDisplayName).HasMaxLength(256);
            entity.Property(x => x.ActorAgentId).HasMaxLength(256);
            entity.Property(x => x.ActorSessionId).HasMaxLength(128);
            entity.Property(x => x.ActorPackageId).HasMaxLength(256);
            entity.Property(x => x.ActorPackageVersion).HasMaxLength(80);
            entity.Property(x => x.RemotePeer).HasMaxLength(256);
            entity.Property(x => x.TargetKind).HasMaxLength(32);
            entity.Property(x => x.TargetDisplayName).HasMaxLength(256);
            entity.Property(x => x.TargetAgentId).HasMaxLength(256);
            entity.Property(x => x.TargetSessionId).HasMaxLength(128);
            entity.Property(x => x.ContentType).HasMaxLength(160);
            entity.Property(x => x.ErrorCode).HasMaxLength(160);
            entity.Property(x => x.ErrorMessage).HasMaxLength(2048);
            entity.Property(x => x.PayloadSha256).HasMaxLength(64);
            entity.Property(x => x.PreviousRecordHash).HasMaxLength(64);
            entity.Property(x => x.RecordHash).HasMaxLength(64);
            entity.HasIndex(x => x.Sequence).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.Sequence });
            entity.HasIndex(x => new { x.OrganizationId, x.Category, x.Sequence });
            entity.HasIndex(x => new { x.OrganizationId, x.OccurredAt, x.Sequence });
            entity.HasIndex(x => x.TraceId);
            entity.HasIndex(x => x.ParentEventId);
            entity.HasIndex(x => x.CorrelationId);
            entity.HasIndex(x => new { x.EntityType, x.EntityId });
        });

        modelBuilder.Entity<AuditEventEmployee>(entity =>
        {
            entity.HasKey(x => new { x.AuditEventId, x.EmployeeId, x.Role });
            entity.Property(x => x.Role).HasMaxLength(32);
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.AuditEventId });
            entity.HasOne<AuditEvent>().WithMany().HasForeignKey(x => x.AuditEventId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AuditEventPayload>(entity =>
        {
            entity.HasKey(x => x.AuditEventId);
            entity.HasOne<AuditEvent>().WithOne().HasForeignKey<AuditEventPayload>(x => x.AuditEventId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ModelPriceRefresh>().HasKey(x => x.Provider);
        modelBuilder.Entity<ModelPriceVersion>().HasIndex(x => new { x.Provider, x.Model, x.ObservedAt }).IsUnique();
        modelBuilder.Entity<ModelRunEvidence>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne<AgentRunLog>().WithOne().HasForeignKey<ModelRunEvidence>(x => x.Id).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentRunLog>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.MemoryErasedAt).IsConcurrencyToken();
            entity.HasIndex(x => x.AgentWorkItemId);
            entity.Property(x => x.MemoryErasureAuditJson).HasMaxLength(262144);
            entity.Property(x => x.AgentKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Model).HasMaxLength(512);
            entity.Property(x => x.Status).HasMaxLength(80).IsRequired();
            entity.Property(x => x.InvocationKind).HasMaxLength(80).IsRequired();
            entity.Property(x => x.PromptHash).HasMaxLength(512).IsRequired();
            entity.Property(x => x.FailureMessage).HasMaxLength(2048);
            entity.HasIndex(x => new { x.OrganizationId, x.StartedAt });
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.StartedAt });
            entity.HasIndex(x => new { x.ChatTurnId, x.InvocationSequence });
        });

        modelBuilder.Entity<AgentRuntimeGlobalSettings>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DefaultActivationMode).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultOverlapPolicy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultRestartPolicy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultNetworkPolicy).HasMaxLength(64).IsRequired();
            entity.Property(x => x.AllowedPackageFeedHosts).HasMaxLength(2048);
            entity.Property(x => x.BlockedNetworkCidrs).HasMaxLength(2048);
            entity.HasOne<ExecutionPool>()
                .WithMany()
                .HasForeignKey(x => x.DefaultBuildExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ExecutionPool>()
                .WithMany()
                .HasForeignKey(x => x.DefaultRuntimeExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExecutionPool>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.RequiredLabelsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.AllowedBusinessIdsJson).HasColumnType("jsonb").IsRequired();
            entity.HasIndex(x => x.Name).IsUnique();
            entity.HasIndex(x => x.IsDefaultBuildPool)
                .IsUnique()
                .HasFilter("\"IsDefaultBuildPool\" = TRUE");
            entity.HasIndex(x => x.IsDefaultRuntimePool)
                .IsUnique()
                .HasFilter("\"IsDefaultRuntimePool\" = TRUE");
        });

        modelBuilder.Entity<ExecutionNode>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
            entity.Property(x => x.MachineName).HasMaxLength(255).IsRequired();
            entity.Property(x => x.OperatingSystem).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Architecture).HasMaxLength(32).IsRequired();
            entity.Property(x => x.NodeVersion).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ProtocolVersion).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.WorkPauseReason).HasConversion<string>().HasMaxLength(16);
            entity.Property(x => x.CertificateThumbprint).HasMaxLength(256).IsRequired();
            entity.Property(x => x.CertificateSerialNumber).HasMaxLength(256).IsRequired();
            entity.Property(x => x.CertificateSigningRequestPem).HasMaxLength(16 * 1024).IsRequired();
            entity.Property(x => x.IssuedCertificateBase64).HasMaxLength(16 * 1024);
            entity.Property(x => x.ComputeTemplateId).HasMaxLength(64);
            entity.Property(x => x.ComputeCapacityJson).HasColumnType("jsonb");
            entity.Property(x => x.LabelsJson).HasColumnType("jsonb").IsRequired();
            entity.HasIndex(x => x.CertificateThumbprint).IsUnique();
            entity.HasIndex(x => new { x.ExecutionPoolId, x.Status });
            entity.HasOne(x => x.ExecutionPool)
                .WithMany(x => x.Nodes)
                .HasForeignKey(x => x.ExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExecutionNodeProvider>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProviderId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ProviderVersion).HasMaxLength(64).IsRequired();
            entity.Property(x => x.BrokerProtocolVersion).HasMaxLength(32).IsRequired();
            entity.Property(x => x.GuestImageDigest).HasMaxLength(128).IsRequired();
            entity.Property(x => x.CertificationSuiteVersion).HasMaxLength(128).IsRequired();
            entity.Property(x => x.CertificationEvidenceDigest).HasMaxLength(128).IsRequired();
            entity.Property(x => x.UnavailableReason).HasMaxLength(1024);
            entity.HasIndex(x => new { x.ExecutionNodeId, x.ProviderId, x.GuestImageDigest }).IsUnique();
            entity.HasOne(x => x.ExecutionNode)
                .WithMany(x => x.Providers)
                .HasForeignKey(x => x.ExecutionNodeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExecutionNodeEnrollment>(entity =>
        {
            entity.Property(e => e.OfficeLinkId).HasMaxLength(64);
            entity.HasIndex(e => e.OfficeLinkId).IsUnique();
            entity.Property(e => e.SealedEnrollmentToken).HasMaxLength(400);
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ReceiptHash).HasMaxLength(64);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.ReceiptHash).IsUnique();
            entity.HasIndex(x => new { x.ExecutionPoolId, x.Status, x.ExpiresAt });
            entity.HasOne(x => x.ExecutionPool)
                .WithMany()
                .HasForeignKey(x => x.ExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.ExecutionNode)
                .WithMany()
                .HasForeignKey(x => x.ExecutionNodeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LocalOfficeSetupSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.HandoffSecretHash).HasMaxLength(64).IsRequired().IsConcurrencyToken();
            entity.Property(x => x.MachineBindingHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.OperatingSystem).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Architecture).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ControlPlaneOrigin).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.ControlPlaneCertificateSha256).HasMaxLength(64);
            entity.Property(x => x.PresetKey).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired().IsConcurrencyToken();
            entity.Property(x => x.ErrorCode).HasMaxLength(128);
            entity.Property(x => x.TargetVersion).HasMaxLength(64);
            entity.Property(x => x.UpdatePhase).HasMaxLength(32).IsConcurrencyToken();
            entity.Property(x => x.PreparationReceiptHash).HasMaxLength(64).IsConcurrencyToken();
            entity.Property(x => x.CancellationRequestedAt).IsConcurrencyToken();
            entity.Property(x => x.WorkRestoredAt).IsConcurrencyToken();
            entity.Property(x => x.ErrorMessage).HasMaxLength(2048);
            entity.Property(x => x.RecoveryAction).HasMaxLength(16).IsRequired();
            entity.Property(x => x.SetupReceiptHash).HasMaxLength(64);
            entity.HasIndex(x => x.HandoffSecretHash).IsUnique();
            entity.HasIndex(x => x.CreatedByUserId).IsUnique()
                .HasFilter("\"Status\" IN ('Created', 'Redeemed', 'Connected', 'RecoveryRequired', 'RemovalInProgress')");
            entity.HasIndex(x => new { x.CreatedByUserId, x.CreatedAt });
            entity.HasIndex(x => x.ExecutionNodeEnrollmentId).IsUnique();
            entity.HasIndex(x => x.UpgradeOfficeId).IsUnique()
                .HasFilter("\"UpgradeOfficeId\" IS NOT NULL AND \"Status\" IN ('Created', 'Redeemed')");
            entity.HasIndex(x => x.ExecutionNodeId).IsUnique();
            entity.HasOne(x => x.ExecutionNodeEnrollment)
                .WithMany()
                .HasForeignKey(x => x.ExecutionNodeEnrollmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.ExecutionNode)
                .WithMany()
                .HasForeignKey(x => x.ExecutionNodeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExecutionAssignmentAttempt>(entity =>
        {
            entity.HasKey(x => new { x.AssignmentId, x.FencingEpoch });
            entity.Property(x => x.ProviderId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ProviderInstanceId).HasMaxLength(256).IsConcurrencyToken();
            entity.Property(x => x.StoppedAt).IsConcurrencyToken();
            entity.HasOne<ExecutionWorkloadAssignment>().WithMany().HasForeignKey(x => x.AssignmentId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ExecutionNode>().WithMany().HasForeignKey(x => x.ExecutionNodeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OfficeUpdateJob>(entity =>
        {
            entity.HasKey(x => new { x.SessionId, x.AssignmentId });
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(x => x.RecoveredAt).IsConcurrencyToken();
            entity.Property(x => x.RecoveryError).HasMaxLength(512);
            entity.HasOne(x => x.Session).WithMany(x => x.UpdateJobs).HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExecutionWorkloadAssignment>(entity =>
        {
            entity.ToTable(table => table.HasCheckConstraint(
                "CK_ExecutionWorkloadAssignments_ExactlyOneWorkload",
                "(\"WorkloadKind\" = 'Builder' AND \"AgentBuildJobId\" IS NOT NULL AND \"AgentRuntimeInstanceId\" IS NULL AND \"DeliveryBuildId\" IS NULL) OR " +
                "(\"WorkloadKind\" = 'Runtime' AND \"AgentBuildJobId\" IS NULL AND \"AgentRuntimeInstanceId\" IS NOT NULL AND \"DeliveryBuildId\" IS NULL) OR " +
                "(\"WorkloadKind\" = 'ToolchainBuild' AND \"AgentBuildJobId\" IS NULL AND \"AgentRuntimeInstanceId\" IS NOT NULL AND \"DeliveryBuildId\" IS NOT NULL)"));
            entity.HasKey(x => x.Id);
            entity.Property(x => x.WorkloadKind).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(x => x.BusinessId).HasMaxLength(128);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.ProviderId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.GuestImageDigest).HasMaxLength(128).IsRequired();
            entity.Property(x => x.ArtifactDigest).HasMaxLength(128);
            entity.Property(x => x.SpecificationJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.SpecificationDigest).HasMaxLength(71).IsRequired();
            entity.Property(x => x.AssignmentTokenHash).HasMaxLength(64).IsRequired().IsConcurrencyToken();
            entity.Property(x => x.ArtifactGrantTransferHash).HasMaxLength(64).IsConcurrencyToken();
            entity.Property(x => x.FencingEpoch).IsConcurrencyToken();
            entity.Property(x => x.FailureCode).HasMaxLength(128);
            entity.Property(x => x.SanitizedFailure).HasMaxLength(2048);
            entity.Property(x => x.ProviderInstanceId).HasMaxLength(256);
            entity.Property(x => x.ResultArtifactLocator).HasMaxLength(2048);
            entity.Property(x => x.ResultArtifactDigest).HasMaxLength(128);
            entity.Property(x => x.ResultArtifactSignature).HasMaxLength(4096);
            entity.Property(x => x.ResultArtifactFormatVersion).HasMaxLength(64);
            entity.Property(x => x.ResultArtifactOperatingSystem).HasMaxLength(64);
            entity.Property(x => x.ResultArtifactArchitecture).HasMaxLength(64);
            entity.Property(x => x.ResultLogExcerpt).HasMaxLength(64 * 1024);
            entity.HasIndex(x => new { x.ExecutionPoolId, x.Status, x.QueuedAt });
            entity.HasIndex(x => x.AgentBuildJobId)
                .IsUnique()
                .HasFilter("\"AgentBuildJobId\" IS NOT NULL AND \"Status\" IN ('Pending','Assigned','Starting','Running','Stopping')");
            entity.HasIndex(x => x.AgentRuntimeInstanceId)
                .IsUnique()
                .HasFilter("\"AgentRuntimeInstanceId\" IS NOT NULL AND \"Status\" IN ('Pending','Assigned','Starting','Running','Stopping')");
            entity.HasIndex(x => x.DeliveryBuildId)
                .IsUnique()
                .HasFilter("\"DeliveryBuildId\" IS NOT NULL AND \"Status\" IN ('Pending','Assigned','Starting','Running','Stopping')");
            entity.HasOne(x => x.ExecutionPool)
                .WithMany()
                .HasForeignKey(x => x.ExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.ExecutionNode)
                .WithMany(x => x.Assignments)
                .HasForeignKey(x => x.ExecutionNodeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.AgentBuildJob)
                .WithMany(x => x.ExecutionAssignments)
                .HasForeignKey(x => x.AgentBuildJobId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.AgentRuntimeInstance)
                .WithMany(x => x.ExecutionAssignments)
                .HasForeignKey(x => x.AgentRuntimeInstanceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentPackageSource>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RepositoryUrl).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.Host).HasMaxLength(253).IsRequired();
            entity.Property(x => x.RepositoryOwner).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RepositoryName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.DefaultBranch).HasMaxLength(255).IsRequired();
            entity.Property(x => x.SourceType).HasMaxLength(32).IsRequired();
            entity.Property(x => x.SourceArchivePath).HasMaxLength(2048);
            entity.HasIndex(x => x.RepositoryUrl).IsUnique();
        });

        modelBuilder.Entity<AgentPackageVersion>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CommitSha).HasMaxLength(40).IsRequired();
            entity.Property(x => x.ManifestDigest).HasMaxLength(64).IsRequired();
            entity.Property(x => x.CapabilityDescriptorsDigest).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ManifestJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.PluginKind).HasConversion<string>().HasMaxLength(40).IsRequired();
            entity.Property(x => x.ManifestFileName).HasMaxLength(80).IsRequired();
            entity.Property(x => x.AgentId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.AgentName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Version).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PublisherId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.PublisherName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.RuntimeType).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ProjectPath).HasMaxLength(1024);
            entity.Property(x => x.TargetFramework).HasMaxLength(64);
            entity.Property(x => x.DefaultActivationMode).HasMaxLength(32);
            entity.Property(x => x.WarningsJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.PackageDigest).HasMaxLength(64);
            entity.Property(x => x.PackagePath).HasMaxLength(2048);
            entity.Property(x => x.ArtifactSignature).HasMaxLength(4096);
            entity.Property(x => x.ArtifactFormatVersion).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ArtifactOperatingSystem).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ArtifactArchitecture).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ReleaseTag).HasMaxLength(64);
            entity.Property(x => x.ReleaseAssetName).HasMaxLength(512);
            entity.Property(x => x.ReleaseAssetUrl).HasMaxLength(2048);
            entity.Property(x => x.ReleaseBundleDigest).HasMaxLength(128);
            entity.HasIndex(x => new { x.PackageSourceId, x.CommitSha, x.ManifestDigest }).IsUnique();
            entity.HasOne(x => x.PackageSource)
                .WithMany()
                .HasForeignKey(x => x.PackageSourceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentInstallation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RevisionStatus).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.HasIndex(x => new { x.InstallationKey, x.RevisionNumber }).IsUnique();
            entity.Property(x => x.BusinessId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Scope).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.SetupState).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.SetupFlowId).HasMaxLength(200);
            entity.Property(x => x.SetupStepId).HasMaxLength(200);
            entity.Property(x => x.SetupDataJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.ConfigurationSyncStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.ConfigurationSyncLastError).HasMaxLength(2048);
            entity.HasOne<ExecutionPool>()
                .WithMany()
                .HasForeignKey(x => x.ExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.PackageVersionId, x.BusinessId });
            entity.HasIndex(x => x.AgentDefinitionId);
            entity.HasOne(x => x.AgentDefinition)
                .WithMany(x => x.Installations)
                .HasForeignKey(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.PackageVersion)
                .WithMany()
                .HasForeignKey(x => x.PackageVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentDefinition>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.AgentId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.DefaultActivationMode).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultOverlapPolicy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.DefaultProvidedCapabilitiesJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.DefaultRequiredCapabilitiesJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.DefaultEventSubscriptionsJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.DefaultNetworkAccessJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.DefaultCapabilityBindingsJson).HasColumnType("text").IsRequired();
            entity.HasIndex(x => new { x.PackageSourceId, x.AgentId }).IsUnique();
            entity.HasOne(x => x.PackageSource).WithMany()
                .HasForeignKey(x => x.PackageSourceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.PackageVersion).WithMany()
                .HasForeignKey(x => x.PackageVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentDefinitionConfiguration>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SchemaVersion).HasMaxLength(64).IsRequired();
            entity.Property(x => x.SettingsJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => x.AgentDefinitionId).IsUnique();
            entity.HasOne(x => x.AgentDefinition).WithOne(x => x.Configuration)
                .HasForeignKey<AgentDefinitionConfiguration>(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentInstallationGrant>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.GrantRevision).IsConcurrencyToken();
            entity.Property(x => x.NetworkAccessJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.ProvidedCapabilitiesJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.RequiredCapabilitiesJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.EventSubscriptionsJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.ResourceLimitsJson).HasColumnType("text").IsRequired();
            entity.HasIndex(x => x.AgentInstallationId).IsUnique();
            entity.HasOne(x => x.AgentInstallation)
                .WithOne(x => x.Grant)
                .HasForeignKey<AgentInstallationGrant>(x => x.AgentInstallationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PluginOrganizationGrant>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.PluginInstallationId, x.OrganizationId }).IsUnique();
            entity.HasOne(x => x.PluginInstallation).WithMany()
                .HasForeignKey(x => x.PluginInstallationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PluginSecret>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(160).IsRequired();
            entity.Property(x => x.ProtectedValue).HasMaxLength(8192).IsRequired();
            entity.HasIndex(x => new { x.PluginInstallationId, x.Key }).IsUnique();
            entity.HasOne(x => x.PluginInstallation).WithMany()
                .HasForeignKey(x => x.PluginInstallationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PluginConnection>(entity =>
        {
            entity.Property(x => x.Status).IsConcurrencyToken();
            entity.Property(x => x.UpdatedAt).IsConcurrencyToken();
            entity.Property(x => x.AuthorizationRevision).IsConcurrencyToken().HasDefaultValue(1L);
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DeclarationId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProviderProfile).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.GrantedScopesJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.ExternalAccountId).HasMaxLength(512);
            entity.Property(x => x.ExternalAccountName).HasMaxLength(512);
            entity.Property(x => x.BoundResourceId).HasMaxLength(512);
            entity.HasIndex(x => new { x.AgentInstallationId, x.DeclarationId }).IsUnique()
                .HasFilter("\"AccountGroupId\" IS NULL");
            entity.HasOne<PluginAccountGroup>().WithMany().HasForeignKey(x => x.AccountGroupId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.AgentInstallation).WithMany(x => x.Connections)
                .HasForeignKey(x => x.AgentInstallationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PluginOAuthAttempt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ConsumedAt).IsConcurrencyToken();
            entity.Property(x => x.ConnectionDeclarationId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ScopeSetId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.StateHash).HasMaxLength(128).IsRequired();
            entity.Property(x => x.RedirectUri).HasMaxLength(2048).IsRequired();
            entity.HasIndex(x => x.StateHash).IsUnique();
            entity.HasIndex(x => new { x.AgentInstallationId, x.ExpiresAt });
        });

        modelBuilder.Entity<PluginProviderProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(200);
            entity.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.AuthorizationEndpoint).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.TokenEndpoint).HasMaxLength(2048).IsRequired();
            entity.Property(x => x.RevocationEndpoint).HasMaxLength(2048);
            entity.Property(x => x.ClientId).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.ProtectedClientSecret).HasMaxLength(8192).IsRequired();
        });

        modelBuilder.Entity<PluginStandingPolicy>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ChannelId).HasMaxLength(512).IsRequired();
            entity.Property(x => x.PolicyJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.HasIndex(x => new { x.AgentInstallationId, x.Status });
            entity.HasIndex(x => new { x.OrganizationId, x.AgentInstallationId, x.ChannelId });
        });

        modelBuilder.Entity<PluginOperationalState>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Kind).HasMaxLength(80).IsRequired();
            entity.Property(x => x.ExternalKey).HasMaxLength(256).IsRequired();
            entity.Property(x => x.PayloadJson).HasColumnType("text").IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.AgentInstallationId, x.Kind, x.ExternalKey }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.Kind, x.UpdatedAt });
            entity.HasIndex(x => new { x.Kind, x.AvailableAt });
        });

            modelBuilder.Entity<AgentInstallationConfiguration>(entity =>
            {
                entity.HasKey(x => x.Id);
                entity.Property(x => x.SchemaVersion).HasMaxLength(64).IsRequired();
                entity.Property(x => x.SettingsJson).HasColumnType("text").IsRequired();
                entity.Property(x => x.Revision).IsConcurrencyToken();
                entity.HasIndex(x => x.AgentInstallationId).IsUnique();
                entity.HasOne(x => x.AgentInstallation)
                .WithOne(x => x.Configuration)
                .HasForeignKey<AgentInstallationConfiguration>(x => x.AgentInstallationId)
                .OnDelete(DeleteBehavior.Cascade);
            });

        modelBuilder.Entity<AgentSchedule>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ActivationMode).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.OverlapPolicy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.NextTickAt).IsConcurrencyToken();
            entity.Property(x => x.NextAttentionReviewAt).IsConcurrencyToken();
            entity.Property(x => x.PendingAttentionReason).HasMaxLength(32);
            entity.Property(x => x.PendingAttentionTriggerCategory).HasMaxLength(80);
            entity.HasIndex(x => x.AgentInstallationId).IsUnique();
            entity.HasOne(x => x.AgentInstallation)
                .WithOne(x => x.Schedule)
                .HasForeignKey<AgentSchedule>(x => x.AgentInstallationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentBuildJob>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.SourceWorkspacePath).HasMaxLength(2048);
            entity.Property(x => x.PackagePath).HasMaxLength(2048);
            entity.Property(x => x.PackageDigest).HasMaxLength(64);
            entity.Property(x => x.LogPath).HasMaxLength(2048);
            entity.Property(x => x.FailureMessage).HasMaxLength(2048);
            entity.Property(x => x.StepsJson).HasColumnType("text").IsRequired();
            entity.HasIndex(x => new { x.PackageVersionId, x.Attempt }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.QueuedAt });
            entity.HasOne(x => x.PackageVersion)
                .WithMany(x => x.BuildJobs)
                .HasForeignKey(x => x.PackageVersionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ExecutionPool>()
                .WithMany()
                .HasForeignKey(x => x.ExecutionPoolId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentRuntimeInstance>(entity =>
        {
            entity.Property(x => x.ResourceMeasurementsRecordedAt).IsConcurrencyToken();
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(48).IsRequired().IsConcurrencyToken();
            entity.Property(x => x.MemoryResetRequestedAt).IsConcurrencyToken();
            entity.Property(x => x.MemoryResetReasonCode).HasMaxLength(64);
            entity.Property(x => x.BrokerTokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.IsolationProviderId).HasMaxLength(100);
            entity.Property(x => x.ProviderInstanceId).HasMaxLength(256);
            entity.Property(x => x.Reason).HasMaxLength(2048);
            entity.Property(x => x.LogExcerpt).HasColumnType("text");
            entity.HasIndex(x => x.TickId).IsUnique();
            entity.HasIndex(x => new { x.AgentInstallationId, x.Status });
            entity.HasIndex(x => x.AgentInstallationId)
                .HasDatabaseName("UX_AgentRuntimeInstances_ActiveInstallation")
                .IsUnique()
                .HasFilter("\"DeliveryBuildId\" IS NULL AND \"Status\" IN ('Queued', 'Starting', 'WaitingForMcpSession', 'Running', 'CompletionReported', 'Stopping')");
            entity.HasIndex(x => x.DeliveryBuildId)
                .HasDatabaseName("UX_AgentRuntimeInstances_ActiveDeliveryBuild")
                .IsUnique()
                .HasFilter("\"DeliveryBuildId\" IS NOT NULL AND \"Status\" IN ('Queued', 'Starting', 'WaitingForMcpSession', 'Running', 'CompletionReported', 'Stopping')");
            entity.HasOne(x => x.AgentInstallation)
                .WithMany(x => x.RuntimeInstances)
                .HasForeignKey(x => x.AgentInstallationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentRuntimeEvent>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(48).IsRequired();
            entity.Property(x => x.Reason).HasMaxLength(2048);
            entity.Property(x => x.PayloadJson).HasColumnType("text");
            entity.HasIndex(x => new { x.AgentRuntimeInstanceId, x.OccurredAt });
            entity.HasOne(x => x.AgentRuntimeInstance)
                .WithMany(x => x.Events)
                .HasForeignKey(x => x.AgentRuntimeInstanceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<McpAgentSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OrganizationId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.PackageDigest).HasMaxLength(128).IsRequired();
            entity.Property(x => x.AccessTokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PreviousAccessTokenHash).HasMaxLength(64);
            entity.Property(x => x.RevocationReason).HasMaxLength(1024);
            entity.HasIndex(x => x.AccessTokenHash).IsUnique();
            entity.HasIndex(x => new { x.RuntimeInstanceId, x.RevokedAt });
            entity.HasOne(x => x.RuntimeInstance).WithMany()
                .HasForeignKey(x => x.RuntimeInstanceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.AgentInstallation).WithMany()
                .HasForeignKey(x => x.AgentInstallationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Domain.Communications.AgentCoordinationSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Subject).HasColumnType("text").IsRequired();
            entity.Property(x => x.Objective).HasColumnType("text").IsRequired();
            entity.Property(x => x.SuccessCriteriaJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.SourceKind).HasMaxLength(24).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.FinalSummary).HasColumnType("text");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.LastResumeIdempotencyKey).HasMaxLength(160);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.ConversationId, x.Status });
            entity.HasIndex(x => new { x.OrganizationId, x.SourceConversationId, x.Status });
            entity.HasIndex(x => new { x.OrganizationId, x.SourceWorkItemId, x.Status });
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.SourceConversationId)
                .OnDelete(DeleteBehavior.Restrict).IsRequired(false);
            entity.HasOne<ChatTurn>().WithMany().HasForeignKey(x => x.SourceChatTurnId)
                .OnDelete(DeleteBehavior.Restrict).IsRequired(false);
            entity.HasOne<ConversationMessage>().WithMany().HasForeignKey(x => x.SourceMessageId)
                .OnDelete(DeleteBehavior.Restrict).IsRequired(false);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.InitiatorOrganizationUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.TargetOrganizationUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AgentInstallation>().WithMany().HasForeignKey(x => x.InitiatorInstallationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AgentInstallation>().WithMany().HasForeignKey(x => x.TargetInstallationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.CurrentOrganizationUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<AgentWorkItem>().WithMany().HasForeignKey(x => x.CurrentAgentWorkItemId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Domain.Communications.AgentCoordinationTurn>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Disposition).HasMaxLength(24).IsRequired();
            entity.Property(x => x.Content).HasColumnType("text").IsRequired();
            entity.Property(x => x.ArtifactType).HasMaxLength(200);
            entity.Property(x => x.ArtifactSchemaVersion).HasMaxLength(50);
            entity.Property(x => x.ArtifactKey).HasMaxLength(500);
            entity.Property(x => x.ArtifactPayloadJson);
            entity.Property(x => x.ArtifactDigest).HasMaxLength(64);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            // A later turn may revise the same artifact page. Turn ordinal and idempotency remain unique.
            entity.HasIndex(x => new { x.SessionId, x.ArtifactType, x.ArtifactKey, x.ArtifactPageOrdinal });
            entity.HasIndex(x => new { x.SessionId, x.Ordinal }).IsUnique();
            entity.HasIndex(x => new { x.SessionId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => x.EventId).IsUnique();
            entity.HasOne(x => x.Session).WithMany(x => x.Turns)
                .HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.SpeakerOrganizationUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AgentWorkItem>().WithMany().HasForeignKey(x => x.AgentWorkItemId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ConversationMessage>().WithMany().HasForeignKey(x => x.ConversationMessageId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AgentWorkItem>(entity =>
        {
            entity.Property<DateTimeOffset?>("StaffingExaminedAt");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OrganizationId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired().IsConcurrencyToken();
            entity.Property(x => x.MemoryErasedAt).IsConcurrencyToken();
            entity.Property(x => x.NativeWorkInputReceiptJson).HasMaxLength(32768);
            entity.Property(x => x.Name).HasMaxLength(300).IsRequired();
            entity.Property(x => x.CorrelationId).HasMaxLength(128).IsRequired();
            entity.Property(x => x.CausationId).HasMaxLength(128);
            entity.Property(x => x.SourceType).HasMaxLength(80);
            entity.Property(x => x.SourceId).HasMaxLength(200);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ResultHash).HasMaxLength(64);
            entity.Property(x => x.LastError).HasMaxLength(2048);
            entity.Property(x => x.ResourceProfileKey).HasMaxLength(64);
            entity.Property(x => x.ResourceRecoveryState).HasMaxLength(40);
            entity.Property(x => x.ResourceCheckpointDigest).HasMaxLength(64);
            entity.HasIndex(x => new { x.AgentInstallationId, x.Status, x.AvailableAt });
            entity.HasIndex(x => new { x.AgentInstallationId, x.IdempotencyKey }).IsUnique();
            entity.HasOne(x => x.AgentInstallation).WithMany()
                .HasForeignKey(x => x.AgentInstallationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentMemoryReadReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Capability).HasMaxLength(200).IsRequired();
            entity.Property(x => x.AuthorityHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ReceiptHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.EvidenceJson).IsRequired();
            entity.HasIndex(x => new { x.RuntimeId, x.ReceiptHash }).IsUnique();
            entity.HasIndex(x => new { x.RuntimeId, x.WorkId, x.Attempt });
            entity.HasIndex(x => x.OrganizationId);
            // Work completion/deletion must not erase historical audit/erasure evidence.
            entity.HasOne<AgentRuntimeInstance>().WithMany().HasForeignKey(x => x.RuntimeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkloadResourceProfile>(entity =>
        {
            entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(64);
            entity.Property(x => x.OrganizationId).HasMaxLength(200);
            entity.Property(x => x.CommandClass).HasMaxLength(40);
            entity.Property(x => x.InputFingerprint).HasMaxLength(64);
            entity.Property(x => x.Revision).IsConcurrencyToken();
        });

        modelBuilder.Entity<AgentWorkAttempt>(entity =>
        {
            entity.Property(x => x.LeaseExpiresAt).IsConcurrencyToken();
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FinishedAt).IsConcurrencyToken();
            entity.Property(x => x.LeaseTokenHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.CompletionHash).HasMaxLength(64);
            entity.Property(x => x.Error).HasMaxLength(2048);
            entity.HasIndex(x => new { x.AgentWorkItemId, x.Attempt }).IsUnique();
            entity.HasIndex(x => new { x.RuntimeInstanceId, x.LeaseExpiresAt });
            entity.HasOne(x => x.AgentWorkItem).WithMany(x => x.Attempts)
                .HasForeignKey(x => x.AgentWorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.RuntimeInstance).WithMany()
                .HasForeignKey(x => x.RuntimeInstanceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentWorkProgress>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.AgentWorkAttemptId, x.Sequence }).IsUnique();
            entity.HasOne(x => x.AgentWorkItem).WithMany(x => x.Progress)
                .HasForeignKey(x => x.AgentWorkItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.AgentWorkAttempt).WithMany()
                .HasForeignKey(x => x.AgentWorkAttemptId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentCapabilityBinding>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.OrganizationId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Capability).HasMaxLength(300).IsRequired();
            entity.Property(x => x.Origin).HasMaxLength(32).IsRequired();
            entity.HasIndex(x => new { x.RequesterInstallationId, x.Capability })
                .IsUnique().HasFilter("\"RevokedAt\" IS NULL");
            entity.HasOne(x => x.RequesterInstallation).WithMany()
                .HasForeignKey(x => x.RequesterInstallationId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.ProviderInstallation).WithMany()
                .HasForeignKey(x => x.ProviderInstallationId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
