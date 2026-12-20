using CSweet.Domain.Core;
using CSweet.Domain.Communications;
using CSweet.Infrastructure.Auth;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSweet.Infrastructure.Persistence;

internal static class CoreConfigurations
{
    public static void Apply(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organization>(ConfigureCoreOrganization);
        modelBuilder.Entity<OrganizationUser>(ConfigureOrganizationUser);
        modelBuilder.Entity<OrganizationTeam>(ConfigureOrganizationTeam);
        modelBuilder.Entity<TeamMembership>(ConfigureTeamMembership);
        modelBuilder.Entity<Role>(ConfigureRole);
        modelBuilder.Entity<StrategicObjective>(ConfigureStrategicObjective);
        modelBuilder.Entity<Worker>(ConfigureWorker);
        modelBuilder.Entity<WorkTask>(ConfigureWorkTask);
        modelBuilder.Entity<TaskRun>(ConfigureTaskRun);
        modelBuilder.Entity<Artifact>(ConfigureArtifact);
        modelBuilder.Entity<Approval>(ConfigureApproval);
        modelBuilder.Entity<ArtifactRevision>(ConfigureArtifactRevision);
        modelBuilder.Entity<ArtifactFolder>(ConfigureArtifactFolder);
        modelBuilder.Entity<ArtifactPackage>(ConfigureArtifactPackage);
        modelBuilder.Entity<ArtifactPackageMember>(ConfigureArtifactPackageMember);
        modelBuilder.Entity<ArtifactAccessRequest>(ConfigureArtifactAccessRequest);
        modelBuilder.Entity<ArtifactReviewJob>(ConfigureArtifactReviewJob);
        modelBuilder.Entity<ArtifactReview>(ConfigureArtifactReview);
        modelBuilder.Entity<ConversationMessageArtifact>(ConfigureConversationMessageArtifact);
        modelBuilder.Entity<Conversation>(ConfigureConversation);
        modelBuilder.Entity<ConversationParticipant>(ConfigureConversationParticipant);
        modelBuilder.Entity<ConversationMessage>(ConfigureConversationMessage);
        modelBuilder.Entity<ConversationMessageMention>(ConfigureConversationMessageMention);
        modelBuilder.Entity<ConversationMessageAttachment>(ConfigureConversationMessageAttachment);
        modelBuilder.Entity<SuggestedUserAction>(ConfigureSuggestedUserAction);
        modelBuilder.Entity<ChatTurn>(ConfigureChatTurn);
        modelBuilder.Entity<ChatTurnTraceEvent>(ConfigureChatTurnTraceEvent);
        modelBuilder.Entity<ExecutiveDecision>(ConfigureExecutiveDecision);
        modelBuilder.Entity<MemoryCaptureOutboxItem>(ConfigureMemoryCaptureOutbox);
        modelBuilder.Entity<MemoryEpisodeEnrichmentJob>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SourceJson).IsRequired();
            entity.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
            entity.Property(x => x.LeaseToken).IsConcurrencyToken();
            entity.Property(x => x.RetryGeneration).IsConcurrencyToken();
            entity.Property(x => x.AcceptedExtractionJson).HasColumnType("jsonb");
            entity.Property(x => x.LastError).HasMaxLength(80);
            entity.Property(x => x.SupersededAt).IsConcurrencyToken();
            entity.HasIndex(x => x.EpisodeId).IsUnique().HasFilter("\"SupersededAt\" IS NULL");
            entity.HasIndex(x => new { x.EpisodeId, x.InputGeneration }).IsUnique();
            entity.HasIndex(x => x.PreviousJobId).IsUnique().HasFilter("\"PreviousJobId\" IS NOT NULL");
            entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
            entity.HasIndex(x => new { x.OrganizationId, x.LastAttemptAt });
        });
        modelBuilder.Entity<MemoryEpisodeExtractionReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.JobId, x.LeaseToken }).IsUnique();
            entity.HasOne<MemoryEpisodeEnrichmentJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MemoryEpisodeRetryReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.JobId, x.OperationId }).IsUnique();
            entity.HasIndex(x => new { x.JobId, x.RetryGeneration }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.CreatedAt });
        });
        modelBuilder.Entity<MemoryEpisodeReextractionReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PreviousJobHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PreviousAcceptedHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.OrganizationId, x.OperationId }).IsUnique();
            entity.HasIndex(x => x.PreviousJobId).IsUnique();
            entity.HasIndex(x => x.JobId).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EpisodeId, x.InputGeneration }).IsUnique();
        });
        modelBuilder.Entity<MemoryExtractionInputReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EvidenceJson).IsRequired();
            entity.Property(x => x.ReceiptHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.JobId, x.LeaseToken }).IsUnique();
            entity.HasIndex(x => x.OrganizationId);
            entity.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MemoryEnrichmentProviderLease>(entity =>
        {
            entity.HasKey(x => x.ProviderId);
            entity.Property(x => x.LeaseToken).IsConcurrencyToken();
            entity.HasIndex(x => x.ExpiresAt);
        });
        modelBuilder.Entity<MemoryCaptureExclusion>(entity =>
        {
            entity.HasKey(x => x.SourceMessageId);
            entity.Property(x => x.ReasonCode).HasMaxLength(80).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.ExcludedAt });
        });
        modelBuilder.Entity<MemorySourceInvalidation>(entity =>
        {
            entity.HasKey(x => x.SourceMessageId);
            entity.Property(x => x.ReasonCode).HasMaxLength(80).IsRequired();
            entity.HasIndex(x => x.PreviousConversationId);
        });
        modelBuilder.Entity<MemorySourceReconciliationCheckpoint>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(80);
        });
        modelBuilder.Entity<MemoryCaptureRetryReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.JobId, x.OperationId }).IsUnique();
            entity.HasIndex(x => new { x.JobId, x.RetryGeneration }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.CreatedAt });
        });
        modelBuilder.Entity<MemoryTransferReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Action).HasMaxLength(16).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(24).IsRequired();
            entity.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.OperationId }).IsUnique();
            entity.HasIndex(x => new { x.PackageId, x.Action }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.CreatedAt });
        });
        modelBuilder.Entity<MemoryReviewReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RecordKind).HasMaxLength(24).HasDefaultValue("Claim").IsRequired();
            // Preserve established physical columns and historical claim receipts during this additive upgrade.
            entity.Property(x => x.MemoryId).HasColumnName("ClaimId");
            entity.Property(x => x.ResultMemoryId).HasColumnName("ResultClaimId");
            entity.Property(x => x.Action).HasMaxLength(16).IsRequired();
            entity.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.OperationId }).IsUnique();
            entity.HasIndex(x => new { x.RecordKind, x.MemoryId, x.PreviousRevision }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.CreatedAt });
        });
        modelBuilder.Entity<MemoryErasureReceipt>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(x => x.InventoryJson).HasMaxLength(262144).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.OperationId }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.CreatedAt });
            entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.ActorApplicationUserId,
                x.ActorOrganizationUserId, x.CreatedAt, x.Id }).HasDatabaseName("IX_MemoryErasureReceipts_ActorHistory");
        });
        modelBuilder.Entity<AgentMemoryNamespaceRegistration>(ConfigureAgentMemoryNamespace);
        modelBuilder.Entity<AgentMemoryRecallUse>(ConfigureAgentMemoryRecallUse);
        modelBuilder.Entity<CommunicationConnection>(ConfigureCommunicationConnection);
        modelBuilder.Entity<ManagedExternalResource>(ConfigureManagedExternalResource);
        modelBuilder.Entity<ExternalIdentityLink>(ConfigureExternalIdentityLink);
        modelBuilder.Entity<ExternalIdentityLinkCode>(ConfigureExternalIdentityLinkCode);
        modelBuilder.Entity<ExternalMessageReference>(ConfigureExternalMessageReference);
        modelBuilder.Entity<CommunicationDelivery>(ConfigureCommunicationDelivery);
        modelBuilder.Entity<CommunicationIngressReceipt>(ConfigureCommunicationIngressReceipt);
        modelBuilder.Entity<ExternalIdentity>(ConfigureExternalIdentity);
        modelBuilder.Entity<UserNotification>(ConfigureUserNotification);
        modelBuilder.Entity<NotificationPreference>(ConfigureNotificationPreference);
        modelBuilder.Entity<CommunicationEventOutboxItem>(ConfigureCommunicationEventOutbox);
        modelBuilder.Entity<AgentOnboardingEventOutboxItem>(ConfigureAgentOnboardingEventOutbox);
        modelBuilder.Entity<ApplicationRealtimeOutboxItem>(ConfigureApplicationRealtimeOutbox);
        modelBuilder.Entity<AgentPlatformEventOutboxItem>(ConfigureAgentPlatformEventOutbox);
        ConfigureWorkforcePlatform(modelBuilder);
    }

    static void ConfigureOrganizationUser(EntityTypeBuilder<OrganizationUser> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Email).HasMaxLength(256);
        entity.Property(x => x.EmployeeType).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.PermissionLevel).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.Revision).IsConcurrencyToken();

        entity.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(x => x.ApplicationUserId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(x => x.ReportsToOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.ReportsToOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_CoreOrganizationUsers_Manager");

        entity.HasOne(x => x.Role)
            .WithMany()
            .HasForeignKey(x => x.RoleId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.Worker)
            .WithMany()
            .HasForeignKey(x => x.WorkerId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AgentInstallation)
            .WithMany()
            .HasForeignKey(x => x.AgentInstallationId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasIndex(x => x.AgentInstallationId)
            .IsUnique()
            .HasFilter("\"AgentInstallationId\" IS NOT NULL");
        entity.HasIndex(x => new { x.OrganizationId, x.ApplicationUserId })
            .IsUnique()
            .HasFilter("\"ApplicationUserId\" IS NOT NULL");
    }

    static void ConfigureCoreOrganization(EntityTypeBuilder<Organization> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasColumnType("text").IsRequired();
        entity.Property(x => x.Industry).HasColumnType("text");
        entity.Property(x => x.Mission).HasColumnType("text");
        entity.Property(x => x.Stage).HasMaxLength(80);
        entity.Property(x => x.PrimaryGoal).HasColumnType("text");
        entity.Property(x => x.ConstraintsJson).HasMaxLength(65536);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
    }

    static void ConfigureOrganizationTeam(EntityTypeBuilder<OrganizationTeam> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TeamKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.NormalizedName).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Description).HasColumnType("text").IsRequired();
        entity.Property(x => x.Revision).IsConcurrencyToken();
        entity.HasIndex(x => new { x.OrganizationId, x.TeamKey }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.NormalizedName })
            .IsUnique()
            .HasFilter("\"ArchivedAt\" IS NULL");
        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.LeadOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.LeadOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    static void ConfigureTeamMembership(EntityTypeBuilder<TeamMembership> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.SourceType).HasMaxLength(80).IsRequired();
        entity.HasIndex(x => new { x.TeamId, x.OrganizationUserId }).IsUnique();
        entity.HasIndex(x => x.ExclusiveAgentEmployeeId)
            .IsUnique()
            .HasFilter("\"ExclusiveAgentEmployeeId\" IS NOT NULL");
        entity.HasIndex(x => new { x.OrganizationId, x.OrganizationUserId, x.EndedAt });
        entity.HasOne(x => x.Team)
            .WithMany(x => x.Memberships)
            .HasForeignKey(x => x.TeamId)
            .OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.OrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.OrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.TeamRole)
            .WithMany()
            .HasForeignKey(x => x.TeamRoleId)
            .OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureWorkforcePlatform(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BusinessProfile>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.OrganizationId).IsUnique();
            entity.Property(x => x.BusinessType).HasMaxLength(160); entity.Property(x => x.Description).HasColumnType("text");
            entity.Property(x => x.TargetCustomersJson).HasColumnType("jsonb"); entity.Property(x => x.OfferingsJson).HasColumnType("jsonb");
            entity.Property(x => x.JurisdictionsJson).HasColumnType("jsonb"); entity.Property(x => x.ToolsJson).HasColumnType("jsonb");
            entity.Property(x => x.ProvenanceJson).HasColumnType("jsonb"); entity.Property(x => x.TimeZone).HasMaxLength(128).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne(x => x.Organization).WithOne().HasForeignKey<BusinessProfile>(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<FinancialOperatingProfile>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.OrganizationId).IsUnique(); entity.Property(x => x.BaseCurrency).HasMaxLength(8).IsRequired();
            entity.Property(x => x.RoutingPreference).HasMaxLength(40).IsRequired(); entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne(x => x.Organization).WithOne().HasForeignKey<FinancialOperatingProfile>(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BusinessOnboardingOperation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.BusinessName).HasColumnType("text").IsRequired();
            entity.Property(x => x.Industry).HasColumnType("text");
            entity.Property(x => x.MissionStatement).HasColumnType("text");
            entity.Property(x => x.ChiefDisplayName).HasMaxLength(160);
            entity.Property(x => x.ChiefAgentInstallRequestJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.ResultActionUri).HasMaxLength(2048);
            entity.Property(x => x.Error).HasMaxLength(2048);
            entity.Property(x => x.LeaseOwner).HasMaxLength(256);
            entity.HasIndex(x => new { x.InitiatedByApplicationUserId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.LeaseUntil });
            entity.HasIndex(x => new { x.InitiatedByApplicationUserId, x.DismissedAt, x.UpdatedAt });
            entity.HasOne<AgentDefinition>().WithMany().HasForeignKey(x => x.ChiefAgentDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.ResultOrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<BusinessDiscoveryAssessment>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.OrganizationId).IsUnique(); entity.Property(x => x.ConfirmedFactsJson).HasColumnType("jsonb");
            entity.Property(x => x.AssumptionsJson).HasColumnType("jsonb"); entity.Property(x => x.MissingQuestionsJson).HasColumnType("jsonb");
            entity.Property(x => x.SelectedPatternsJson).HasColumnType("jsonb"); entity.Property(x => x.NextQuestion).HasColumnType("text"); entity.Property(x => x.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<LeadershipAssignment>(entity =>
        {
            entity.HasKey(x => x.Id); entity.Property(x => x.PositionKey).HasMaxLength(80).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.PositionKey }).IsUnique().HasFilter("\"EndsAt\" IS NULL");
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.OrganizationUserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Workstream>(entity =>
        {
            entity.Property(x => x.IconArtifactId).IsConcurrencyToken();
            entity.HasKey(x => x.Id); entity.Property(x => x.Name).HasColumnType("text").IsRequired(); entity.Property(x => x.Outcome).HasColumnType("text").IsRequired();
            entity.HasIndex(x => x.SourceProposalId).IsUnique().HasFilter("\"SourceProposalId\" IS NOT NULL");
            entity.ToTable(table => table.HasCheckConstraint(
                "CK_Workstreams_ExecutionRequiresManager",
                "\"Status\" NOT IN ('Approved', 'Active') OR \"AccountableManagerOrganizationUserId\" IS NOT NULL"));
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired(); entity.Property(x => x.LifecycleStage).HasMaxLength(80).IsRequired();
            entity.Property(x => x.ManagerTitle).HasMaxLength(160).IsRequired(); entity.Property(x => x.SuccessCriteriaJson).HasColumnType("jsonb");
            entity.Property(x => x.RequiredCapabilitiesJson).HasColumnType("jsonb"); entity.Property(x => x.RisksJson).HasColumnType("jsonb"); entity.Property(x => x.BudgetCurrency).HasMaxLength(8);
            entity.Property(x => x.ProfileKey).HasMaxLength(200); entity.Property(x => x.ProfileDefinitionDigest).HasMaxLength(64);
            entity.Property(x => x.ProfileDataJson).HasColumnType("jsonb"); entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.Status });
            entity.HasIndex(x => new { x.OrganizationId, x.ProfileKey, x.Status });
        });
        ConfigureWorkstreamGovernance(modelBuilder);
        ConfigureDeliveryEvidence(modelBuilder);
        modelBuilder.Entity<ActionProposal>(entity =>
        {
            entity.HasKey(x => x.Id); entity.Property(x => x.ActionType).HasMaxLength(160).IsRequired(); entity.Property(x => x.Summary).HasColumnType("text").IsRequired();
            entity.Property(x => x.PayloadJson).HasColumnType("jsonb"); entity.Property(x => x.RiskClass).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired(); entity.Property(x => x.IdempotencyKey).HasMaxLength(256).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        });
        modelBuilder.Entity<Budget>(entity =>
        {
            entity.HasKey(x => x.Id); entity.Property(x => x.ScopeType).HasConversion<string>().HasMaxLength(24).IsRequired(); entity.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.ScopeType, x.ScopeId, x.PeriodStart, x.PeriodEnd });
        });
        modelBuilder.Entity<BudgetReservation>(entity =>
        {
            entity.HasKey(x => x.Id); entity.Property(x => x.Currency).HasMaxLength(8).IsRequired(); entity.Property(x => x.Purpose).HasMaxLength(1024).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired(); entity.Property(x => x.IdempotencyKey).HasMaxLength(256).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique(); entity.HasOne<Budget>().WithMany().HasForeignKey(x => x.BudgetId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ManagementCycle>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.OrganizationId).IsUnique(); entity.Property(x => x.TimeZone).HasMaxLength(128).IsRequired();
            entity.Property(x => x.DailyCheckInLocalTime).HasMaxLength(5).IsRequired(); entity.Property(x => x.DailyDueLocalTime).HasMaxLength(5).IsRequired();
            entity.Property(x => x.WeeklyReviewDay).HasMaxLength(16).IsRequired(); entity.Property(x => x.WeeklyReviewLocalTime).HasMaxLength(5).IsRequired();
            entity.Property(x => x.QuietHoursStart).HasMaxLength(5).IsRequired(); entity.Property(x => x.QuietHoursEnd).HasMaxLength(5).IsRequired();
            entity.Property(x => x.ExecutiveBriefingCadence).HasMaxLength(16).IsRequired();
            entity.Property(x => x.ExecutiveBriefingWeeklyDay).HasMaxLength(16).IsRequired();
            entity.Property(x => x.ExecutiveBriefingLocalTime).HasMaxLength(5).IsRequired();
        });
        modelBuilder.Entity<BusinessPattern>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.PatternKey, x.Version }).IsUnique();
            entity.Property(x => x.PatternKey).HasMaxLength(160).IsRequired(); entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
            entity.Property(x => x.LifecycleStage).HasMaxLength(80).IsRequired(); entity.Property(x => x.Provenance).HasMaxLength(256).IsRequired();
            entity.Property(x => x.ApplicableBusinessTypesJson).HasColumnType("jsonb"); entity.Property(x => x.JurisdictionsJson).HasColumnType("jsonb");
            entity.Property(x => x.WorkstreamsJson).HasColumnType("jsonb"); entity.Property(x => x.TeamRecipeJson).HasColumnType("jsonb");
            entity.Property(x => x.RisksJson).HasColumnType("jsonb"); entity.Property(x => x.FinancialConsiderationsJson).HasColumnType("jsonb");
        });
        modelBuilder.Entity<WorkforcePlan>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Status }); entity.Property(x => x.Objective).HasColumnType("text").IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.RequestingInstallationId, x.IdempotencyKey }).IsUnique();
            entity.Property(x => x.Title).HasColumnType("text").IsRequired(); entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Priority).HasDefaultValue(50).IsRequired();
            entity.Property(x => x.RoleKey).HasMaxLength(160);
            entity.Property(x => x.Headcount).HasDefaultValue(1).IsRequired();
            entity.Property(x => x.FulfilledHeadcount).HasDefaultValue(0).IsRequired().IsConcurrencyToken();
            entity.HasOne<OrganizationTeam>()
                .WithMany()
                .HasForeignKey(x => x.TeamId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(x => new { x.OrganizationId, x.RequestingInstallationId, x.RoleKey })
                .HasFilter("\"RoleKey\" IS NOT NULL");
            entity.Property(x => x.AssignmentsJson).HasColumnType("jsonb"); entity.Property(x => x.RejectedAlternativesJson).HasColumnType("jsonb");
            entity.Property(x => x.Currency).HasMaxLength(8); entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        });
        modelBuilder.Entity<HiringRecommendationFulfillment>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Source).HasMaxLength(32).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.HasIndex(x => new { x.WorkforcePlanId, x.ResultOrganizationUserId }).IsUnique();
            entity.HasIndex(x => new { x.WorkforcePlanId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => x.StaffingActionProposalId).IsUnique()
                .HasFilter("\"StaffingActionProposalId\" IS NOT NULL");
            entity.HasOne<WorkforcePlan>().WithMany().HasForeignKey(x => x.WorkforcePlanId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.ResultOrganizationUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<StaffingActionProposal>().WithMany().HasForeignKey(x => x.StaffingActionProposalId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WorkforceCandidate>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Source, x.ExternalCandidateId });
            entity.Property(x => x.Source).HasMaxLength(80).IsRequired(); entity.Property(x => x.ExternalCandidateId).HasMaxLength(256).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(256).IsRequired(); entity.Property(x => x.CapabilitiesJson).HasColumnType("jsonb");
            entity.Property(x => x.ExplanationJson).HasColumnType("jsonb"); entity.Property(x => x.Currency).HasMaxLength(8);
        });
        modelBuilder.Entity<ResourceNeed>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Status }); entity.Property(x => x.RequiredCapabilitiesJson).HasColumnType("jsonb");
            entity.Property(x => x.BusinessOutcome).HasColumnType("text").IsRequired(); entity.Property(x => x.Urgency).HasMaxLength(32).IsRequired(); entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
        });
        modelBuilder.Entity<StaffingActionProposal>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Status }); entity.Property(x => x.ActionType).HasMaxLength(80).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.RequestingInstallationId, x.IdempotencyKey }).IsUnique(); entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.CandidateSource).HasMaxLength(80).IsRequired(); entity.Property(x => x.CandidateId).HasMaxLength(256).IsRequired();
            entity.Property(x => x.PayloadJson).HasColumnType("jsonb"); entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(x => x.DecisionComment).HasColumnType("text");
            entity.HasIndex(x => x.ConversationMessageId).IsUnique().HasFilter("\"ConversationMessageId\" IS NOT NULL");
        });
        modelBuilder.Entity<AgentHireOperation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.WorkflowId).IsUnique();
            entity.HasIndex(x => new { x.Status, x.LeaseUntil });
            entity.HasIndex(x => new { x.InitiatedByOrganizationUserId, x.DismissedAt });
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.Error).HasColumnType("text");
            entity.Property(x => x.LeaseOwner).HasMaxLength(160);
            entity.HasOne<StaffingActionProposal>().WithOne().HasForeignKey<AgentHireOperation>(x => x.WorkflowId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AgentDefinition>().WithMany().HasForeignKey(x => x.AgentDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Responsibility>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.OrganizationUserId, x.Status });
            entity.Property(x => x.Title).HasColumnType("text").IsRequired(); entity.Property(x => x.Outcome).HasColumnType("text").IsRequired(); entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
        });
        modelBuilder.Entity<ManagementCheckInRequestRecord>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Status, x.DueAt });
            entity.Property(x => x.CheckInType).HasMaxLength(64).IsRequired(); entity.Property(x => x.TopicsJson).HasColumnType("jsonb"); entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasMaxLength(256); entity.Property(x => x.TriggerType).HasMaxLength(32);
            entity.Property(x => x.FailureCode).HasMaxLength(80); entity.Property(x => x.FailureMessage).HasMaxLength(2048);
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
        });
        modelBuilder.Entity<ManagementStatusReportRecord>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.ManagementCheckInRequestId).IsUnique(); entity.Property(x => x.Summary).HasMaxLength(4096).IsRequired();
            entity.Property(x => x.OutcomesJson).HasColumnType("jsonb"); entity.Property(x => x.BlockersJson).HasColumnType("jsonb");
            entity.Property(x => x.RisksJson).HasColumnType("jsonb"); entity.Property(x => x.DecisionsJson).HasColumnType("jsonb");
            entity.Property(x => x.Markdown).HasMaxLength(8192); entity.Property(x => x.ImmediateActionsJson).HasColumnType("jsonb");
            entity.Property(x => x.ConversationTopicsJson).HasColumnType("jsonb"); entity.Property(x => x.Severity).HasMaxLength(16).IsRequired();
        });
        modelBuilder.Entity<ExecutiveBriefingDeliveryRecord>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => x.ManagementCheckInRequestId).IsUnique();
            entity.HasIndex(x => new { x.Status, x.LastAttemptAt }); entity.Property(x => x.Channel).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired(); entity.Property(x => x.PayloadJson).HasColumnType("jsonb");
            entity.Property(x => x.FailureCode).HasMaxLength(80); entity.Property(x => x.FailureMessage).HasMaxLength(2048);
            entity.HasOne<ManagementCheckInRequestRecord>().WithOne().HasForeignKey<ExecutiveBriefingDeliveryRecord>(x => x.ManagementCheckInRequestId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ManagementStatusReportRecord>().WithOne().HasForeignKey<ExecutiveBriefingDeliveryRecord>(x => x.ManagementStatusReportId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.RecipientOrganizationUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ConversationMessage>().WithMany().HasForeignKey(x => x.ConversationMessageId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<UserNotification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<ResourceNeedReportRecord>(entity =>
        {
            entity.HasKey(x => x.Id); entity.HasIndex(x => new { x.OrganizationId, x.Status, x.ReportedAt }); entity.Property(x => x.Capability).HasMaxLength(256).IsRequired();
            entity.Property(x => x.BusinessOutcome).HasColumnType("text").IsRequired(); entity.Property(x => x.Urgency).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Evidence).HasMaxLength(4096).IsRequired(); entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
        });
        modelBuilder.Entity<ResourceChangeRequestRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.OrganizationId, x.RequesterInstallationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.ManagerOrganizationUserId, x.Status });
            entity.Property(x => x.ProductGoal).HasColumnType("text").IsRequired();
            entity.Property(x => x.TeamKey).HasMaxLength(200);
            entity.Property(x => x.TeamName).HasColumnType("text");
            entity.Property(x => x.TeamDescription).HasColumnType("text");
            entity.Property(x => x.Rationale).HasColumnType("text").IsRequired();
            entity.Property(x => x.AssumptionsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.ConstraintsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.AlternativesConsideredJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.ExpectedEffect).HasColumnType("text");
            entity.HasIndex(x => new { x.OrganizationId, x.RequesterOrganizationUserId, x.RevisesRequestId }).IsUnique()
                .HasFilter("\"RevisesRequestId\" IS NOT NULL");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.DeliveryStatus).HasMaxLength(32).IsRequired();
            entity.Property(x => x.DecisionComment).HasColumnType("text");
            entity.Property(x => x.DecisionIdempotencyKey).HasMaxLength(160);
            entity.HasOne<OrganizationTeam>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Workstream>().WithMany().HasForeignKey(x => x.WorkstreamId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConversationMessage>().WithMany().HasForeignKey(x => x.ConversationMessageId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ResourceChangeRoleRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.ResourceChangeRequestId, x.RoleKey }).IsUnique();
            entity.Property(x => x.RoleKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.RoleCategoryKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.PreferredSpecializationKeysJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Team).HasColumnType("text").IsRequired();
            entity.Property(x => x.Title).HasColumnType("text").IsRequired();
            entity.Property(x => x.Purpose).HasColumnType("text").IsRequired();
            entity.Property(x => x.Timing).HasColumnType("text").IsRequired();
            entity.Property(x => x.RequiredCapabilitiesJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.ReportsToRoleKey).HasMaxLength(160);
            entity.Property(x => x.ChangeKind).HasMaxLength(24).IsRequired();
            entity.Property(x => x.PreviousRoleJson).HasColumnType("jsonb");
            entity.HasOne<OrganizationTeam>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(x => x.Request).WithMany(x => x.Roles).HasForeignKey(x => x.ResourceChangeRequestId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<StaffingCorrection>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.SourceRequestId, x.RoleKey, x.Status });
            entity.Property(x => x.RoleKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Reason).HasColumnType("text").IsRequired();
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne<ResourceChangeRequestRecord>().WithMany().HasForeignKey(x => x.SourceRequestId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkforcePlan>().WithMany().HasForeignKey(x => x.RecommendationId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<StaffingReplenishmentRequestRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.OrganizationId, x.RequesterInstallationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.OrganizationId, x.ManagerOrganizationUserId, x.Status });
            entity.HasIndex(x => new { x.SourceResourceChangeRequestId, x.DecisionFingerprint });
            entity.Property(x => x.GapsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.OperationalImpact).HasColumnType("text").IsRequired();
            entity.Property(x => x.InterimControlsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.DecisionFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.DecisionComment).HasColumnType("text");
            entity.Property(x => x.DecisionIdempotencyKey).HasMaxLength(160);
            entity.HasOne<ResourceChangeRequestRecord>().WithMany().HasForeignKey(x => x.SourceResourceChangeRequestId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrganizationTeam>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    static void ConfigureRole(EntityTypeBuilder<Role> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Description).HasColumnType("text").IsRequired();
        entity.Property(x => x.ResponsibilitiesJson).HasMaxLength(65536).IsRequired();
        entity.Property(x => x.AuthorityLevel).HasConversion<string>().HasMaxLength(32).IsRequired();

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique();
    }

    static void ConfigureStrategicObjective(EntityTypeBuilder<StrategicObjective> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Title).HasColumnType("text").IsRequired();
        entity.Property(x => x.Description).HasColumnType("text").IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureWorker(EntityTypeBuilder<Worker> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
        entity.Property(x => x.Description).HasColumnType("text").IsRequired();
        entity.Property(x => x.WorkerType).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.ExecutionMode).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.CapabilitiesJson).HasMaxLength(65536).IsRequired();
        entity.Property(x => x.CostModelJson).HasMaxLength(65536);
        entity.Property(x => x.EndpointConfigurationJson).HasMaxLength(65536);

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureWorkTask(EntityTypeBuilder<WorkTask> entity)
    {
        entity.Property(x => x.Revision).IsConcurrencyToken();
        entity.Property<long>("MemoryAudienceRevision").HasDefaultValue(1L).ValueGeneratedOnAddOrUpdate();
        entity.HasKey(x => x.Id);
        entity.ToTable(table =>
        {
            table.HasCheckConstraint(
                "CK_CoreWorkTasks_Kind",
                "\"Kind\" IN ('Initiative', 'Epic', 'Story', 'Task', 'Bug')");
            table.HasCheckConstraint(
                "CK_CoreWorkTasks_Status",
                "\"Status\" IN ('Backlog', 'Ready', 'Assigned', 'Running', 'WaitingForApproval', 'Completed', 'Failed', 'Cancelled', 'Blocked')");
            table.HasCheckConstraint(
                "CK_CoreWorkTasks_Priority",
                "\"Priority\" IN ('Low', 'Medium', 'High', 'Critical')");
        });
        entity.Property(x => x.Title).HasColumnType("text").IsRequired();
        entity.Property(x => x.Description).HasColumnType("text").IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.Priority).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.EstimatePoints).HasPrecision(8, 2);
        entity.Property(x => x.DevelopmentBriefJson).HasColumnType("text");
        entity.Property(x => x.PlanningSpecificationJson).HasColumnType("text");
        entity.Property(x => x.TypeKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.ProposalArtifactDigest).HasMaxLength(128);
        entity.Property(x => x.ProposalItemKey).HasMaxLength(300);
        entity.Property(x => x.EstimateProvenanceJson).HasColumnType("jsonb");
        entity.Property(x => x.DeliverySpecificationJson).HasColumnType("text");
        entity.Property(x => x.QualityBriefJson).HasColumnType("text");
        entity.Property(x => x.MergeStatus).HasMaxLength(24).IsRequired();
        entity.Property(x => x.MergeCommitSha).HasMaxLength(128);
        entity.Property(x => x.QualityFindingFingerprint).HasMaxLength(128);
        entity.Property(x => x.Identifier).HasMaxLength(32);
        entity.Property(x => x.ResultSummary).HasColumnType("text");
        entity.Property(x => x.WaitingReason).HasColumnType("text");
        entity.Property(x => x.WaitingDependencyJson).HasColumnType("jsonb");
        entity.Property(x => x.BlockReason).HasColumnType("text");
        entity.Property(x => x.CreationIdempotencyKey).HasMaxLength(160);
        entity.Property(x => x.CorrelationId).HasMaxLength(160);
        entity.Property(x => x.CausationId).HasMaxLength(160);
        entity.Property(x => x.PersonalWorkContextJson).HasColumnType("jsonb");
        entity.Property(x => x.StructuredMentionsJson).HasColumnType("text").IsRequired();
        entity.HasIndex(x => new { x.BoardId, x.Identifier }).IsUnique()
            .HasFilter("\"Identifier\" IS NOT NULL");
        entity.HasIndex(x => new { x.BoardId, x.IdentifierSequence }).IsUnique()
            .HasFilter("\"IdentifierSequence\" IS NOT NULL");
        entity.HasIndex(x => new { x.ParentWorkTaskId, x.QualityFindingFingerprint })
            .IsUnique()
            .HasFilter("\"QualityFindingFingerprint\" IS NOT NULL");
        entity.HasIndex(x => new { x.BoardColumnId, x.BoardRank });
        entity.HasIndex(x => new { x.SprintId, x.BoardRank });
        entity.HasIndex(x => new { x.BoardId, x.ArchivedAt, x.Status, x.BoardRank });
        entity.HasIndex(x => new { x.BoardId, x.TypeKey, x.PlanningRevision });
        entity.HasIndex(x => new { x.CreatedByOrganizationUserId, x.CreationIdempotencyKey })
            .IsUnique()
            .HasFilter("\"CreationIdempotencyKey\" IS NOT NULL");

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(x => x.Board)
            .WithMany()
            .HasForeignKey(x => x.BoardId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(x => x.BoardColumn)
            .WithMany()
            .HasForeignKey(x => x.BoardColumnId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(x => x.Sprint)
            .WithMany()
            .HasForeignKey(x => x.SprintId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.ParentWorkTask)
            .WithMany(x => x.ChildWorkTasks)
            .HasForeignKey(x => x.ParentWorkTaskId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(x => x.StrategicObjective)
            .WithMany()
            .HasForeignKey(x => x.StrategicObjectiveId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AssignedRole)
            .WithMany()
            .HasForeignKey(x => x.AssignedRoleId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AssignedWorker)
            .WithMany()
            .HasForeignKey(x => x.AssignedWorkerId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AssignedEmployee)
            .WithMany()
            .HasForeignKey(x => x.AssignedEmployeeId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AssignedAgentInstallation)
            .WithMany()
            .HasForeignKey(x => x.AssignedAgentInstallationId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.AccountableOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.AccountableOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(x => x.CreatedByOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.CreatedByOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne<Conversation>()
            .WithMany()
            .HasForeignKey(x => x.SourceConversationId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne<ConversationMessage>()
            .WithMany()
            .HasForeignKey(x => x.SourceMessageId)
            .OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureTaskRun(EntityTypeBuilder<TaskRun> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.InputJson).HasMaxLength(65536);
        entity.Property(x => x.OutputJson).HasMaxLength(65536);
        entity.Property(x => x.FailureMessage).HasMaxLength(4096);
        entity.Property(x => x.CostCurrency).HasMaxLength(8);

        entity.HasOne(x => x.Task)
            .WithMany()
            .HasForeignKey(x => x.TaskId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(x => x.Worker)
            .WithMany()
            .HasForeignKey(x => x.WorkerId)
            .OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureWorkstreamGovernance(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkstreamProfileDefinitionRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(200).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
            entity.Property(x => x.MetadataSchemaJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.DefinitionJson).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.LifecyclePolicyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.DefaultBoardProfileKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.AuthorityPolicyKey).HasMaxLength(200);
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ProviderPackageId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProviderPackageVersion).HasMaxLength(64).IsRequired();
            entity.Property(x => x.DefinitionDigest).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.Key, x.Version }).IsUnique();
            entity.HasIndex(x => x.DefinitionDigest).IsUnique();
        });
        modelBuilder.Entity<WorkstreamTeamAssignmentRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.WorkstreamId, x.TeamId, x.StartsAt }).IsUnique();
            entity.HasIndex(x => x.WorkstreamId).IsUnique().HasFilter("\"EndsAt\" IS NULL");
        });
        modelBuilder.Entity<WorkstreamSupervisionAssignment>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RoleKey).HasMaxLength(160).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.WorkstreamId, x.SupervisorOrganizationUserId, x.RoleKey })
                .IsUnique().HasFilter("\"EndsAt\" IS NULL");
            entity.HasIndex(x => new { x.SupervisorOrganizationUserId, x.EndsAt });
        });
        modelBuilder.Entity<WorkstreamAuthorityEnvelopeRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.WorkstreamId).IsUnique();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.AuthorizedStaffingRoleKeysJson).HasColumnType("jsonb");
            entity.Property(x => x.HumanRequiredActionKeysJson).HasColumnType("jsonb");
            entity.Property(x => x.AgentAuthorizedActionKeysJson).HasColumnType("jsonb");
        });
        modelBuilder.Entity<WorkstreamMilestoneRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
            entity.Property(x => x.LifecycleStage).HasMaxLength(80).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.RequiredEvidenceTypeKeysJson).HasColumnType("jsonb");
            entity.Property(x => x.RequiredReviewerRoleKeysJson).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.WorkstreamId, x.Key }).IsUnique();
        });
        modelBuilder.Entity<WorkstreamGateRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
            entity.Property(x => x.LifecycleStage).HasMaxLength(80).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.RequiredEvidenceTypeKeysJson).HasColumnType("jsonb");
            entity.Property(x => x.RequiredReviewerRoleKeysJson).HasColumnType("jsonb");
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.Property(x => x.FindingsJson).HasColumnType("jsonb");
            entity.Property(x => x.SubmissionSummary).HasColumnType("text");
            entity.Property(x => x.DecisionRationale).HasColumnType("text");
            entity.HasIndex(x => new { x.WorkstreamId, x.Key }).IsUnique();
        });
        modelBuilder.Entity<WorkstreamDecisionRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Summary).HasColumnType("text").IsRequired();
            entity.Property(x => x.AuthorityRuleKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.RecommendedOptionId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.SelectedOptionId).HasMaxLength(100);
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.BlockingImpact).HasColumnType("text").IsRequired();
            entity.Property(x => x.Rationale).HasColumnType("text");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.OptionsJson).HasColumnType("jsonb");
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.Property(x => x.TypeDataJson).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.OrganizationId, x.RequestedByOrganizationUserId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.WorkstreamId, x.Status, x.DueAt });
        });
    }

    static void ConfigureDeliveryEvidence(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ToolchainAdapterDefinitionRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(200).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(256).IsRequired();
            entity.Property(x => x.ProviderPackageId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProviderPackageVersion).HasMaxLength(64).IsRequired();
            entity.Property(x => x.DefinitionDigest).HasMaxLength(64).IsRequired();
            entity.Property(x => x.DefinitionJson).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.Key, x.Version, x.ProviderPackageId, x.ProviderPackageVersion }).IsUnique();
        });
        modelBuilder.Entity<ToolchainCertificationRunRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EnvironmentProfileKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.EnvironmentImageDigest).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProviderPackageDigest).HasMaxLength(71).IsRequired();
            entity.Property(x => x.DefinitionDigest).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ChecksJson).HasColumnType("jsonb");
            entity.Property(x => x.FirstManifestHash).HasMaxLength(64);
            entity.Property(x => x.SecondManifestHash).HasMaxLength(64);
            entity.Property(x => x.RevocationReason).HasMaxLength(2048);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.ToolchainDefinitionId, x.ProviderInstallationId, x.EnvironmentImageDigest, x.CreatedAt });
        });
        modelBuilder.Entity<ToolchainInstallationEligibilityRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EnvironmentProfileKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.EnvironmentImageDigest).HasMaxLength(200).IsRequired();
            entity.Property(x => x.RevocationReason).HasMaxLength(2048);
            entity.HasIndex(x => new { x.OrganizationId, x.ToolchainDefinitionId, x.ProviderInstallationId }).IsUnique();
        });
        modelBuilder.Entity<DeliveryBuildRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SourceRevision).HasMaxLength(200).IsRequired();
            entity.Property(x => x.RecipeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.TargetKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.CertificationFixtureKey).HasMaxLength(200);
            entity.Property(x => x.CertificationFixtureResource).HasMaxLength(1000);
            entity.Property(x => x.ConfigurationJson).HasColumnType("jsonb");
            entity.Property(x => x.DefinitionDigest).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.OutputsJson).HasColumnType("jsonb");
            entity.Property(x => x.ProvenanceJson).HasColumnType("jsonb");
            entity.Property(x => x.FailureCode).HasMaxLength(200);
            entity.Property(x => x.FailureSummary).HasMaxLength(4096);
            entity.Property(x => x.CancellationReason).HasMaxLength(2048);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.RequestedByOrganizationUserId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.WorkstreamId, x.CreatedAt });
            entity.HasIndex(x => new { x.CertificationRunId, x.CertificationPass });
        });
        modelBuilder.Entity<DeliveryValidationRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.Summary).HasMaxLength(4096).IsRequired();
            entity.Property(x => x.FindingsJson).HasColumnType("jsonb");
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.BuildId, x.TypeKey });
        });
        modelBuilder.Entity<PreviewSessionRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Mode).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.AccessReference).HasMaxLength(2048);
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.BuildId, x.ExpiresAt });
        });
        modelBuilder.Entity<EvaluationSessionRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ConsentPolicyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.PlanJson).HasColumnType("jsonb");
            entity.Property(x => x.ReportJson).HasColumnType("jsonb");
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.CreatedByOrganizationUserId, x.IdempotencyKey }).IsUnique();
        });
        modelBuilder.Entity<ReleaseReadinessRecord>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TypeKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.EvidenceJson).HasColumnType("jsonb");
            entity.Property(x => x.FindingsJson).HasColumnType("jsonb");
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => new { x.OrganizationId, x.WorkstreamId, x.TypeKey }).IsUnique();
        });
    }

    static void ConfigureArtifact(EntityTypeBuilder<Artifact> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Type).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.Title).HasColumnType("text").IsRequired();
        entity.Property(x => x.Content).HasColumnType("text").IsRequired();
        entity.Property(x => x.ApprovalStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.CreatorDisplayName).HasMaxLength(160).IsRequired();
        entity.Property(x => x.CreatorAgentId).HasMaxLength(200);
        entity.Property(x => x.CreatorAgentVersion).HasMaxLength(64);
        entity.Property(x => x.DocumentType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.DocumentStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.ArchivedAt, x.UpdatedAt });
        entity.HasIndex(x => new { x.OrganizationId, x.FolderId });
        entity.HasIndex(x => new { x.OrganizationId, x.PackageId });
        entity.HasIndex(x => new { x.OrganizationId, x.WorkstreamId, x.DocumentType });

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(x => x.Task)
            .WithMany()
            .HasForeignKey(x => x.TaskId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.TaskRun)
            .WithMany()
            .HasForeignKey(x => x.TaskRunId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(x => x.Folder).WithMany().HasForeignKey(x => x.FolderId).OnDelete(DeleteBehavior.SetNull);
        entity.HasOne(x => x.Package).WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.SetNull);
        entity.HasOne(x => x.CreatedByOrganizationUser).WithMany().HasForeignKey(x => x.CreatedByOrganizationUserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.StewardOrganizationUser).WithMany().HasForeignKey(x => x.StewardOrganizationUserId).OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureArtifactRevision(EntityTypeBuilder<ArtifactRevision> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Content).HasColumnType("text").IsRequired();
        entity.Property(x => x.ContentSha256).HasMaxLength(64).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.CreatorDisplayName).HasMaxLength(160).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.HasIndex(x => new { x.ArtifactId, x.Number }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasOne(x => x.Artifact).WithMany(x => x.Revisions).HasForeignKey(x => x.ArtifactId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureArtifactFolder(EntityTypeBuilder<ArtifactFolder> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasMaxLength(160).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.ParentFolderId, x.Name }).IsUnique().HasFilter("\"ArchivedAt\" IS NULL");
        entity.HasOne(x => x.ParentFolder).WithMany().HasForeignKey(x => x.ParentFolderId).OnDelete(DeleteBehavior.Restrict);
    }

    static void ConfigureArtifactPackage(EntityTypeBuilder<ArtifactPackage> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Name).HasColumnType("text").IsRequired();
        entity.Property(x => x.PackageType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.LastSubmissionIdempotencyKey).HasMaxLength(200);
        entity.Property(x => x.LastDecisionIdempotencyKey).HasMaxLength(200);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.ArchivedAt, x.UpdatedAt });
        entity.HasIndex(x => new { x.OrganizationId, x.WorkstreamId, x.PackageType });
    }

    static void ConfigureArtifactPackageMember(EntityTypeBuilder<ArtifactPackageMember> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.RequiredDocumentType).HasMaxLength(160).IsRequired();
        entity.HasIndex(x => new { x.PackageId, x.ArtifactId }).IsUnique();
        entity.HasIndex(x => new { x.PackageId, x.Position }).IsUnique();
        entity.HasOne(x => x.Package).WithMany(x => x.Members).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.Artifact).WithMany().HasForeignKey(x => x.ArtifactId).OnDelete(DeleteBehavior.Restrict);
    }

    static void ConfigureArtifactAccessRequest(EntityTypeBuilder<ArtifactAccessRequest> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.SubjectKind).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.ActionsJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.Justification).HasColumnType("text").IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.ArtifactId, x.SubjectKind, x.SubjectId, x.Status });
        entity.HasOne(x => x.Artifact).WithMany().HasForeignKey(x => x.ArtifactId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureArtifactReviewJob(EntityTypeBuilder<ArtifactReviewJob> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(2048);
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
    }

    static void ConfigureArtifactReview(EntityTypeBuilder<ArtifactReview> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.RevisionDigest).HasMaxLength(64).IsRequired();
        entity.Property(x => x.RubricTypeKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.Disposition).HasMaxLength(40).IsRequired();
        entity.Property(x => x.FindingsJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.Comment).HasColumnType("text");
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.ArtifactId, x.RevisionId, x.CreatedAt });
    }

    static void ConfigureConversationMessageArtifact(EntityTypeBuilder<ConversationMessageArtifact> entity)
    {
        entity.HasKey(x => x.Id);
        entity.HasIndex(x => new { x.MessageId, x.ArtifactId }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.ConversationId });
        entity.HasOne(x => x.Message).WithMany(x => x.Artifacts).HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.Artifact).WithMany().HasForeignKey(x => x.ArtifactId).OnDelete(DeleteBehavior.Restrict);
    }

    static void ConfigureApproval(EntityTypeBuilder<Approval> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.Comment).HasColumnType("text");

        entity.HasOne(x => x.Artifact)
            .WithMany()
            .HasForeignKey(x => x.ArtifactId)
            .OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.ArtifactRevision).WithMany()
            .HasForeignKey(x => x.ArtifactRevisionId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    static void ConfigureConversation(EntityTypeBuilder<Conversation> entity)
    {
        entity.Property(x => x.MemoryAudienceRevision).HasDefaultValue(1L).ValueGeneratedOnAddOrUpdate();
        entity.Property(x => x.DirectParticipantKey).HasMaxLength(65);
        entity.HasIndex(x => new { x.OrganizationId, x.DirectParticipantKey }).IsUnique()
            .HasFilter("\"ArchivedAt\" IS NULL AND \"DirectParticipantKey\" IS NOT NULL");
        entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.MergedIntoConversationId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Title).HasColumnType("text");
        entity.Property(x => x.Description).HasColumnType("text");
        entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();

        entity.HasOne(x => x.Organization)
            .WithMany()
            .HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(x => x.AgentOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.AgentOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasIndex(x => new { x.OrganizationId, x.AgentOrganizationUserId });
        entity.HasIndex(x => new { x.OrganizationId, x.ArchivedAt, x.UpdatedAt });
        entity.HasIndex(x => new { x.OrganizationId, x.InitiatedByOrganizationUserId, x.AgentOrganizationUserId })
            .IsUnique()
            .HasFilter("\"IsDeletionProtected\" = TRUE AND \"AgentOrganizationUserId\" IS NOT NULL");
    }

    static void ConfigureConversationParticipant(EntityTypeBuilder<ConversationParticipant> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.LastReadMessageSequence).HasDefaultValue(0L);
        entity.HasOne(x => x.Conversation).WithMany(x => x.Participants).HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.OrganizationUser).WithMany().HasForeignKey(x => x.OrganizationUserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasIndex(x => new { x.ConversationId, x.OrganizationUserId }).IsUnique();
    }

    static void ConfigureConversationMessage(EntityTypeBuilder<ConversationMessage> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Sequence).ValueGeneratedOnAdd();
        entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.Content).HasColumnType("text").IsRequired();
        entity.Property(x => x.DeliveryIntent).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.SourceProvider).HasMaxLength(32).IsRequired();
        entity.Property(x => x.SourceChannelExternalId).HasMaxLength(128);
        entity.Property(x => x.IdempotencyKey).HasMaxLength(256);

        entity.HasOne(x => x.Conversation)
            .WithMany(x => x.Messages)
            .HasForeignKey(x => x.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(x => new { x.ConversationId, x.CreatedAt });
        entity.HasIndex(x => x.Sequence).IsUnique();
        entity.HasIndex(x => x.ChatTurnId);
        entity.HasIndex(x => x.CoordinationSessionId);
        entity.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
    }

    static void ConfigureConversationMessageMention(EntityTypeBuilder<ConversationMessageMention> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.DisplayText).HasMaxLength(161).IsRequired();
        entity.HasIndex(x => new { x.MessageId, x.MentionedOrganizationUserId, x.Offset }).IsUnique();
        entity.HasIndex(x => new { x.MentionedOrganizationUserId, x.CreatedAt });
        entity.HasOne(x => x.Message)
            .WithMany(x => x.Mentions)
            .HasForeignKey(x => x.MessageId)
            .OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.MentionedOrganizationUser)
            .WithMany()
            .HasForeignKey(x => x.MentionedOrganizationUserId)
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Conversation>()
            .WithMany()
            .HasForeignKey(x => x.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureConversationMessageAttachment(EntityTypeBuilder<ConversationMessageAttachment> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.FileName).HasMaxLength(260).IsRequired();
        entity.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        entity.HasIndex(x => new { x.MessageId, x.MediaAssetId }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.ConversationId });
        entity.HasOne(x => x.Message).WithMany(x => x.Attachments)
            .HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.MediaAsset).WithMany()
            .HasForeignKey(x => x.MediaAssetId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Conversation>().WithMany()
            .HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureSuggestedUserAction(EntityTypeBuilder<SuggestedUserAction> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.WorkflowType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Label).HasColumnType("text").IsRequired();
        entity.Property(x => x.Description).HasColumnType("text");
        entity.Property(x => x.ParametersJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.NavigationUri).HasMaxLength(2048).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Status).HasMaxLength(24).IsRequired();
        entity.Property(x => x.SupersededByRole).HasMaxLength(160);
        entity.HasIndex(x => new { x.OriginatingInstallationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => x.ConversationMessageId);
        entity.HasIndex(x => x.ChatTurnId);
        entity.HasIndex(x => x.ConversationMessageId);
        entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<ConversationMessage>().WithMany().HasForeignKey(x => x.ConversationMessageId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<ChatTurn>().WithMany().HasForeignKey(x => x.ChatTurnId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.ResultOrganizationUserId).OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureAgentPlatformEventOutbox(EntityTypeBuilder<AgentPlatformEventOutboxItem> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.EventType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(2048);
        entity.HasIndex(x => new { x.OrganizationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
    }

    static void ConfigureChatTurn(EntityTypeBuilder<ChatTurn> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.PartialResponse).HasMaxLength(131072).IsRequired();
        entity.Property(x => x.ErrorCode).HasMaxLength(64);
        entity.Property(x => x.ErrorMessage).HasMaxLength(4096);
        entity.Property(x => x.LeaseOwner).HasMaxLength(160);
        entity.HasIndex(x => new { x.Status, x.CreatedAt });
        entity.HasIndex(x => new { x.ConversationId, x.CreatedAt });
        entity.HasIndex(x => x.UserMessageId).IsUnique();
        entity.HasOne(x => x.Conversation).WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.UserMessage).WithMany().HasForeignKey(x => x.UserMessageId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(x => x.AssistantMessage).WithMany().HasForeignKey(x => x.AssistantMessageId).OnDelete(DeleteBehavior.SetNull);
    }

    static void ConfigureChatTurnTraceEvent(EntityTypeBuilder<ChatTurnTraceEvent> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Category).HasMaxLength(32).IsRequired();
        entity.Property(x => x.EventType).HasMaxLength(64).IsRequired();
        entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
        entity.Property(x => x.Title).HasColumnType("text").IsRequired();
        entity.Property(x => x.Summary).HasMaxLength(8192);
        entity.Property(x => x.DetailsJson).HasColumnType("jsonb");
        entity.Property(x => x.Sensitivity).HasMaxLength(32).IsRequired();
        entity.HasIndex(x => new { x.ChatTurnId, x.Sequence }).IsUnique();
        entity.HasOne(x => x.ChatTurn).WithMany(x => x.TraceEvents).HasForeignKey(x => x.ChatTurnId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureExecutiveDecision(EntityTypeBuilder<ExecutiveDecision> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Prompt).HasColumnType("text").IsRequired();
        entity.Property(x => x.OptionsJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.RecommendedOptionId).HasMaxLength(80).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.SelectedOptionId).HasMaxLength(80);
        entity.Property(x => x.FreeTextAnswer).HasColumnType("text");
        entity.Property(x => x.AnswerIdempotencyKey).HasMaxLength(200);
        entity.HasIndex(x => new { x.RequestingInstallationId, x.IdempotencyKey }).IsUnique();
        entity.HasIndex(x => new { x.ConversationId, x.RequestingInstallationId, x.Status })
            .IsUnique().HasFilter("\"Status\" = 'Pending' AND (\"OptionsJson\" ->> 'workstreamDecisionId') IS NULL");
        entity.HasIndex(x => x.ChatTurnId);
        entity.HasOne(x => x.Conversation).WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.ChatTurn).WithMany().HasForeignKey(x => x.ChatTurnId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(x => x.ConversationMessage).WithMany().HasForeignKey(x => x.ConversationMessageId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureMemoryCaptureOutbox(EntityTypeBuilder<MemoryCaptureOutboxItem> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(2048);
        entity.Property(x => x.LeaseToken).IsConcurrencyToken();
        entity.Property(x => x.RetryGeneration).HasDefaultValue(0).IsConcurrencyToken();
        entity.Property(x => x.AcceptedExtractionJson).HasColumnType("jsonb");
        entity.HasIndex(x => x.ConversationMessageId).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
        entity.HasOne(x => x.ConversationMessage)
            .WithMany()
            .HasForeignKey(x => x.ConversationMessageId)
            .OnDelete(DeleteBehavior.Cascade);

    }

    static void ConfigureAgentMemoryNamespace(EntityTypeBuilder<AgentMemoryNamespaceRegistration> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.PartitionKey).HasMaxLength(1024).IsRequired();
        entity.Property(x => x.Scope).HasMaxLength(32).IsRequired();
        entity.HasIndex(x => x.PartitionKey).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.UserId });
    }

    static void ConfigureAgentMemoryRecallUse(EntityTypeBuilder<AgentMemoryRecallUse> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Layer).HasMaxLength(32).IsRequired();
        entity.HasIndex(x => new { x.OrganizationId, x.EmployeeId, x.MemoryId, x.UsedAt });
        entity.HasIndex(x => new { x.ConversationId, x.UsedAt });
    }

    static void ConfigureCommunicationConnection(EntityTypeBuilder<CommunicationConnection> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ProviderKey).HasMaxLength(80).IsRequired();
        entity.Property(x => x.ManagedRootExternalId).HasMaxLength(128);
        entity.Property(x => x.WorkspaceMode).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.WorkspaceExternalId).HasMaxLength(128).IsRequired();
        entity.Property(x => x.ConfigurationJson).HasColumnType("jsonb").IsRequired();
        entity.HasIndex(x => new { x.PluginInstallationId, x.OrganizationId, x.ProviderKey, x.WorkspaceExternalId }).IsUnique();
        entity.HasIndex(x => new { x.OrganizationId, x.ProviderKey });
    }

    static void ConfigureManagedExternalResource(EntityTypeBuilder<ManagedExternalResource> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.Purpose).HasMaxLength(96).IsRequired();
        entity.Property(x => x.ExternalId).HasMaxLength(128).IsRequired();
        entity.Property(x => x.ParentExternalId).HasMaxLength(128);
        entity.Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
        entity.Property(x => x.MetadataJson).HasColumnType("jsonb").IsRequired();
        entity.HasIndex(x => new { x.ConnectionId, x.ExternalId }).IsUnique();
        entity.HasIndex(x => new { x.ConnectionId, x.OrganizationUserId, x.Kind });
    }

    static void ConfigureExternalIdentityLink(EntityTypeBuilder<ExternalIdentityLink> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ExternalUserId).HasMaxLength(128).IsRequired();
        entity.HasIndex(x => new { x.ConnectionId, x.ExternalUserId }).IsUnique();
        entity.HasIndex(x => new { x.ConnectionId, x.OrganizationUserId }).IsUnique();
    }

    static void ConfigureExternalIdentityLinkCode(EntityTypeBuilder<ExternalIdentityLinkCode> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.CodeHash).HasMaxLength(64).IsRequired();
        entity.HasIndex(x => x.CodeHash).IsUnique();
        entity.HasIndex(x => new { x.ConnectionId, x.ExpiresAt });
    }

    static void ConfigureExternalMessageReference(EntityTypeBuilder<ExternalMessageReference> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ChannelExternalId).HasMaxLength(128).IsRequired();
        entity.Property(x => x.MessageExternalId).HasMaxLength(128).IsRequired();
        entity.Property(x => x.ThreadExternalId).HasMaxLength(128);
        entity.HasIndex(x => new { x.ConnectionId, x.MessageExternalId }).IsUnique();
    }

    static void ConfigureCommunicationDelivery(EntityTypeBuilder<CommunicationDelivery> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(256).IsRequired();
        entity.Property(x => x.PayloadJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.LeaseOwner).HasMaxLength(160);
        entity.Property(x => x.ExternalReceiptId).HasMaxLength(256);
        entity.Property(x => x.LastError).HasMaxLength(4096);
        entity.HasIndex(x => x.IdempotencyKey).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
    }

    static void ConfigureCommunicationIngressReceipt(EntityTypeBuilder<CommunicationIngressReceipt> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ProviderKey).HasMaxLength(80).IsRequired();
        entity.Property(x => x.IdempotencyKey).HasMaxLength(256).IsRequired();
        entity.Property(x => x.ErrorCode).HasMaxLength(80);
        entity.Property(x => x.ResultMessage).HasMaxLength(2048).IsRequired();
        entity.HasIndex(x => new { x.PluginInstallationId, x.IdempotencyKey }).IsUnique();
    }

    static void ConfigureExternalIdentity(EntityTypeBuilder<ExternalIdentity> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ProviderKey).HasMaxLength(80).IsRequired();
        entity.Property(x => x.ExternalUserId).HasMaxLength(128).IsRequired();
        entity.HasIndex(x => new { x.PluginInstallationId, x.ProviderKey, x.ExternalUserId }).IsUnique();
        entity.HasIndex(x => new { x.PluginInstallationId, x.ApplicationUserId });
    }

    static void ConfigureUserNotification(EntityTypeBuilder<UserNotification> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.Category).HasMaxLength(80).IsRequired();
        entity.Property(x => x.Title).HasColumnType("text").IsRequired();
        entity.Property(x => x.Body).HasMaxLength(8192).IsRequired();
        entity.Property(x => x.ActionUri).HasMaxLength(2048);
        entity.Property(x => x.DeduplicationKey).HasMaxLength(256);
        entity.HasIndex(x => new { x.RecipientOrganizationUserId, x.ReadAt, x.CreatedAt });
        entity.HasIndex(x => new { x.OrganizationId, x.DeduplicationKey }).IsUnique().HasFilter("\"DeduplicationKey\" IS NOT NULL");
    }

    static void ConfigureNotificationPreference(EntityTypeBuilder<NotificationPreference> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ProviderKey).HasMaxLength(80).IsRequired();
        entity.Property(x => x.MinimumSeverity).HasConversion<string>().HasMaxLength(16).IsRequired();
        entity.Property(x => x.QuietHoursStart).HasMaxLength(5);
        entity.Property(x => x.QuietHoursEnd).HasMaxLength(5);
        entity.Property(x => x.TimeZoneId).HasMaxLength(128).IsRequired();
        entity.HasIndex(x => new { x.OrganizationUserId, x.ProviderKey }).IsUnique();
    }

    static void ConfigureCommunicationEventOutbox(EntityTypeBuilder<CommunicationEventOutboxItem> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Sequence).ValueGeneratedOnAdd();
        entity.Property(x => x.EventType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Subject).HasMaxLength(256).IsRequired();
        entity.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.DeliveredInstallationIdsJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(4096);
        entity.HasIndex(x => x.Sequence).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt, x.Sequence });
        entity.HasIndex(x => new { x.OrganizationId, x.ChatId, x.Sequence });
    }

    static void ConfigureAgentOnboardingEventOutbox(EntityTypeBuilder<AgentOnboardingEventOutboxItem> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(2048);
        entity.HasIndex(x => x.AgentOrganizationUserId).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
        entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.AgentOrganizationUserId).OnDelete(DeleteBehavior.Cascade);
        entity.HasOne<OrganizationUser>().WithMany().HasForeignKey(x => x.HiringOrganizationUserId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
    }

    static void ConfigureApplicationRealtimeOutbox(EntityTypeBuilder<ApplicationRealtimeOutboxItem> entity)
    {
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Sequence).ValueGeneratedOnAdd();
        entity.Property(x => x.EventType).HasMaxLength(160).IsRequired();
        entity.Property(x => x.Subject).HasMaxLength(256).IsRequired();
        entity.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.RecipientOrganizationUserIdsJson).HasColumnType("jsonb").IsRequired();
        entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        entity.Property(x => x.LastError).HasMaxLength(4096);
        entity.HasIndex(x => x.Sequence).IsUnique();
        entity.HasIndex(x => new { x.Status, x.NextAttemptAt, x.Sequence });
        entity.HasIndex(x => new { x.OrganizationId, x.ChatId, x.Sequence });
        entity.HasIndex(x => new { x.RecipientOrganizationUserId, x.Sequence });
    }
}
