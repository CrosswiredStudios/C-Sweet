using CSweet.Application.Core;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class ApprovalDashboardServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArtifactHistoryRetainsTheDecidedRevisionAndFeedbackAfterANewerDraft(bool agent)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "CEO", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = Guid.NewGuid(), DisplayName = "Creative Director", EmployeeType = EmployeeType.Agent };
        var artifact = new Artifact { Id = Guid.NewGuid(), OrganizationId = organizationId,
            Title = "Game brief", Type = ArtifactType.Document, CreatorDisplayName = reviewer.DisplayName,
            CreatedByOrganizationUserId = reviewer.Id, ApprovalStatus = ApprovalStatus.RevisionRequested,
            LatestRevisionId = Guid.NewGuid(), UpdatedAt = DateTimeOffset.UtcNow };
        var revision = Guid.NewGuid();
        var decidedAt = DateTimeOffset.UtcNow.AddHours(-1);
        db.AddRange(owner, reviewer, artifact,
            new Approval { Id = Guid.NewGuid(), ArtifactId = artifact.Id, ArtifactRevisionId = Guid.NewGuid(),
                Status = ApprovalStatus.Approved, DecidedAt = decidedAt.AddHours(-1), CreatedAt = decidedAt.AddHours(-1) },
            new Approval { Id = Guid.NewGuid(), ArtifactId = artifact.Id, ArtifactRevisionId = revision,
                Status = ApprovalStatus.RevisionRequested, Comment = "Clarify scope.", DecidedAt = decidedAt, CreatedAt = decidedAt,
                DecidedByOrganizationUserId = agent ? null : owner.Id, DecidedByAgentInstallationId = agent ? reviewer.AgentInstallationId : null });
        await db.SaveChangesAsync();
        var service = new ApprovalDashboardService(db, new StubResourceChangeService([]), new HiringService(db, null!, null!));
        var item = Assert.Single((await service.GetAsync(organizationId, owner.ApplicationUserId!.Value)).Items);
        Assert.Equal(revision, item.Artifact!.SubmittedRevisionId);
        Assert.Equal(decidedAt, item.DecidedAt);
        Assert.Equal("Clarify scope.", item.DecisionComment);
        Assert.Equal(agent ? reviewer.DisplayName : owner.DisplayName, item.ActualDecisionMaker);
        Assert.Equal(reviewer.Id, item.RequesterOrganizationUserId);
        Assert.False(item.CanDecide);
    }

    [Fact]
    public async Task DeliveredOpenIncidentIsSeparateAttentionAndDisappearsOnlyAfterRecovery()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, ApplicationUserId = Guid.NewGuid(),
            DisplayName = "CEO", EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner };
        var producer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Producer", EmployeeType = EmployeeType.Agent };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org, Name = "Stalled project" };
        var incident = new ProjectIncident { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project.Id,
            ProducerEmployeeId = producer.Id, CurrentRecipientId = owner.Id, Fingerprint = "health-assessment",
            Reason = "Project health check failed", Facts = "The latest check could not finish",
            RecommendedAction = "Retry the check", DetectedAt = now, ReviewAt = now.AddMinutes(5) };
        db.AddRange(new Organization { Id = org, Name = "Studio" }, owner, producer, project, incident);
        await db.SaveChangesAsync();
        var service = new ApprovalDashboardService(db, new StubResourceChangeService([]), new HiringService(db, null!, null!));
        Assert.Empty((await service.GetAsync(org, owner.ApplicationUserId!.Value)).ProjectIncidents);
        var chat = Guid.NewGuid();
        db.ProjectIncidentDeliveries.Add(new() { Id = Guid.NewGuid(), IncidentId = incident.Id, RecipientId = owner.Id,
            SenderId = producer.Id, Revision = 1, DeliveredAt = now, ConversationId = chat });
        await db.SaveChangesAsync();
        var result = await service.GetAsync(org, owner.ApplicationUserId.Value);
        var attention = Assert.Single(result.ProjectIncidents);
        Assert.Equal(0, result.PendingCount); Assert.Empty(result.Items);
        Assert.Equal("Producer", attention.ReporterName); Assert.EndsWith(chat.ToString(), attention.ActionUri);
        db.AddRange(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = owner.Id,
                PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = now.AddDays(-1) },
            new InferenceBudgetProposal { Id = Guid.NewGuid(), OrganizationId = org, ProposedUsd = 5, Status = ProposalStatus.Pending });
        await db.SaveChangesAsync();
        var withSpending = await service.GetAsync(org, owner.ApplicationUserId.Value);
        Assert.Equal(1, withSpending.PendingSpendingCount);
        Assert.Equal(1, withSpending.PendingCount);
        Assert.Single(withSpending.ProjectIncidents);
        owner.PermissionLevel = OrganizationPermissionLevel.Manager; await db.SaveChangesAsync();
        Assert.Empty((await service.GetAsync(org, owner.ApplicationUserId.Value)).ProjectIncidents);
        owner.PermissionLevel = OrganizationPermissionLevel.Owner; incident.CurrentRecipientId = producer.Id;
        await db.SaveChangesAsync(); Assert.Empty((await service.GetAsync(org, owner.ApplicationUserId.Value)).ProjectIncidents);
        incident.CurrentRecipientId = owner.Id; incident.Status = "Resolved"; await db.SaveChangesAsync();
        Assert.Empty((await service.GetAsync(org, owner.ApplicationUserId.Value)).ProjectIncidents);
    }

    [Theory]
    [InlineData("agent-steward", false, false)]
    [InlineData("agent-steward", true, false)]
    [InlineData("human-steward", false, false)]
    [InlineData("human-steward", true, true)]
    [InlineData("owner-steward", false, true)]
    [InlineData("owner-steward", true, false)]
    [InlineData("agent-reviewer", false, false)]
    [InlineData("agent-reviewer", true, false)]
    [InlineData("completed-review", false, false)]
    [InlineData("failed-review", false, false)]
    [InlineData("inactive-reviewer", false, false)]
    [InlineData("stale-review", false, false)]
    [InlineData("stale-review", true, true)]
    [InlineData("foreign-review", true, true)]
    [InlineData("unassigned", false, true)]
    [InlineData("unassigned", true, false)]
    public async Task ArtifactInboxUsesCurrentReviewAssignmentWithoutEscalatingToOwner(
        string routing, bool asManager, bool expected)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "CEO", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Human manager", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Manager };
        var director = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = Guid.NewGuid(), DisplayName = "Creative Director", EmployeeType = EmployeeType.Agent,
            IsActive = routing != "inactive-reviewer" };
        var producer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = Guid.NewGuid(), DisplayName = "Producer", EmployeeType = EmployeeType.Agent };
        var artifact = new Artifact { Id = Guid.NewGuid(), OrganizationId = organizationId,
            Title = "Collaborative game production brief", Type = ArtifactType.Document,
            CreatedByOrganizationUserId = producer.Id, CreatorDisplayName = producer.DisplayName,
            SubmittedRevisionId = Guid.NewGuid(), ApprovalStatus = ApprovalStatus.Pending,
            StewardOrganizationUserId = routing == "unassigned" ? null :
                routing == "agent-steward" ? director.Id : routing == "owner-steward" ? owner.Id : manager.Id };
        db.AddRange(owner, manager, director, producer, artifact);
        if (routing is "agent-reviewer" or "completed-review" or "failed-review" or "inactive-reviewer" or "stale-review" or "foreign-review")
            db.ArtifactReviewJobs.Add(new ArtifactReviewJob { Id = Guid.NewGuid(),
                OrganizationId = routing == "foreign-review" ? Guid.NewGuid() : organizationId,
                ArtifactId = artifact.Id,
                RevisionId = routing == "stale-review" ? Guid.NewGuid() : artifact.SubmittedRevisionId.Value,
                ReviewerOrganizationUserId = director.Id, ReviewerInstallationId = director.AgentInstallationId,
                IdempotencyKey = routing, CreatedAt = DateTimeOffset.UtcNow,
                Status = routing == "completed-review" ? ArtifactReviewJobStatus.Completed :
                    routing == "failed-review" ? ArtifactReviewJobStatus.Failed : ArtifactReviewJobStatus.Pending });
        await db.SaveChangesAsync();
        var service = new ApprovalDashboardService(db, new StubResourceChangeService([]), new HiringService(db, null!, null!));
        var result = await service.GetAsync(organizationId, (asManager ? manager : owner).ApplicationUserId!.Value);
        Assert.Equal(expected ? 1 : 0, result.PendingCount);
        if (expected)
        {
            var item = Assert.Single(result.Items);
            Assert.True(item.CanDecide);
            Assert.Equal(asManager ? manager.DisplayName : owner.DisplayName, item.AssignedTo);
            Assert.Equal(producer.DisplayName, item.RequestedBy);
            Assert.Equal(artifact.SubmittedRevisionId, item.Artifact!.SubmittedRevisionId);
        }
        else Assert.Empty(result.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectorReviewDisplaysExactChangesAndOnlyOffersDecisionToBoundApprover(bool assigned)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid(); var requester = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Owner", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Assigned manager", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Manager };
        var binding = new ConnectorActionApprovalService.Binding(Guid.NewGuid(), new string('a', 64), "channel", "video",
            1, "action-key", "example.video.update.v1", true, manager.Id, "Manager Approval", "write",
            DateTimeOffset.UtcNow.AddHours(1), JsonSerializer.SerializeToElement(new { title = "<script>untrusted</script>" }), "Company channel");
        db.AddRange(owner, manager, new ActionProposal { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = requester, ActionType = ConnectorActionApprovalService.ActionType,
            PayloadJson = JsonSerializer.Serialize(binding, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Summary = "Review changes", IdempotencyKey = "proposal", CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var service = new ApprovalDashboardService(db, new StubResourceChangeService([]), new HiringService(db, null!, null!));
        var result = await service.GetAsync(organizationId, (assigned ? manager : owner).ApplicationUserId!.Value);
        if (!assigned)
        {
            Assert.Empty(result.Items);
            Assert.Equal(0, result.PendingCount);
            return;
        }
        var item = Assert.Single(result.Items);
        Assert.Equal(assigned ? 1 : 0, result.PendingCount);
        Assert.Equal(assigned, item.CanDecide); Assert.Equal(manager.DisplayName, item.AssignedTo);
        Assert.Equal(!assigned, item.CanManageStandingPolicy);
        Assert.Equal("Company channel", item.AgentAction!.AccountName);
        Assert.Equal(binding.ExpiresAt, item.AgentAction.ExpiresAt);
        Assert.Equal(binding.ReviewPayload!.Value.GetProperty("title").GetString(),
            JsonDocument.Parse(item.AgentAction.ReviewPayloadJson!).RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task GetAsync_AggregatesPendingApprovalsAndAssignsManagerDecision()
    {
        await using var db = new CSweetDbContext(
            new DbContextOptionsBuilder<CSweetDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        var organizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        var owner = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ApplicationUserId = applicationUserId,
            DisplayName = "Owner",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var installationId = Guid.NewGuid();
        var productManager = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            AgentInstallationId = installationId,
            ReportsToOrganizationUserId = owner.Id,
            DisplayName = "Product Manager",
            EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var createdAt = DateTimeOffset.UtcNow;
        var hiringTeam = new OrganizationTeam
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, Name = "Product team",
            TeamKey = "product", NormalizedName = "PRODUCT TEAM", LeadOrganizationUserId = productManager.Id
        };
        var candidate = new WorkforceCandidate
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, Source = "CSweetEmbeddedCatalog",
            ExternalCandidateId = Guid.NewGuid().ToString("D"), DisplayName = "Web Game Developer",
            CapabilitiesJson = "[]", ExplanationJson = "{}", Score = .9m, IsAvailable = true
        };
        var resourceChange = new ResourceChangeRequestResponse(
            Guid.NewGuid(),
            organizationId,
            productManager.Id,
            installationId,
            owner.Id,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Technical feasibility spike",
            "Validate the browser experience.",
            2,
            [],
            [],
            [],
            [],
            null,
            "Pending",
            "DeliveredInChat",
            null,
            createdAt,
            null) { TeamId = hiringTeam.Id, TeamName = "Old product team name" };
        db.AddRange(
            owner,
            productManager,
            hiringTeam,
            candidate,
            new ActionProposal
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                AgentInstallationId = installationId,
                ActionType = "update-business-profile",
                Summary = "Update the product focus.",
                PayloadJson = "{}",
                IdempotencyKey = Guid.NewGuid().ToString("N"),
                Status = ProposalStatus.Pending,
                CreatedAt = createdAt
            },
            new StaffingActionProposal
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                RequestingInstallationId = installationId,
                CandidateId = $"candidate:{candidate.Id:N}",
                CandidateSource = candidate.Source,
                ActionType = "install-and-hire",
                PayloadJson = $$"""{"roleTitle":"Web Game Developer","employeeDisplayName":"Web Game Developer","reportsToOrganizationUserId":"{{owner.Id:D}}","teamId":"{{hiringTeam.Id:D}}","requiredGrants":[],"embeddedAgent":null}""",
                IdempotencyKey = Guid.NewGuid().ToString("N"),
                Status = ProposalStatus.Pending,
                CreatedAt = createdAt,
                SubmittedAt = createdAt
            },
            new StaffingActionProposal
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId,
                RequestingInstallationId = Guid.Empty,
                CandidateId = $"candidate:{candidate.Id:N}", CandidateSource = candidate.Source,
                ActionType = "marketplace-install-and-hire", PayloadJson = "{}",
                IdempotencyKey = Guid.NewGuid().ToString("N"), Status = ProposalStatus.Pending,
                CreatedAt = createdAt, SubmittedAt = null
            },
            new Artifact
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                Title = "Product brief",
                Content = "Brief",
                Version = 1,
                SubmittedRevisionId = Guid.NewGuid(),
                ApprovalStatus = ApprovalStatus.Pending,
                CreatedAt = createdAt,
                UpdatedAt = createdAt
            });
        await db.SaveChangesAsync();
        var agentManagedRequest = resourceChange with
        {
            Id = Guid.NewGuid(),
            ManagerOrganizationUserId = productManager.Id,
            ProductGoal = "Producer hiring plan"
        };
        var approvedRequest = agentManagedRequest with
        {
            Id = Guid.NewGuid(),
            Status = "Approved",
            DecidedAt = createdAt,
            DecidedByOrganizationUserId = productManager.Id
        };
        var service = new ApprovalDashboardService(
            db,
            new StubResourceChangeService([resourceChange, agentManagedRequest, approvedRequest]),
            new HiringService(db, null!, null!));

        var result = await service.GetAsync(
            organizationId,
            applicationUserId);

        Assert.Equal(4, result.PendingCount);
        Assert.Equal(5, result.Items.Count);
        Assert.DoesNotContain(result.Items, x => x.Id == agentManagedRequest.Id);
        var decidedApproval = Assert.Single(result.Items, x => x.Id == approvedRequest.Id);
        Assert.False(decidedApproval.CanDecide);
        Assert.Equal("Approved", decidedApproval.Status);
        Assert.Equal(productManager.DisplayName, decidedApproval.ActualDecisionMaker);
        Assert.DoesNotContain(result.Items, item => item.Summary.Contains("draft", StringComparison.OrdinalIgnoreCase));
        var teamApproval = Assert.Single(
            result.Items,
            x => x.Id == resourceChange.Id);
        Assert.True(teamApproval.CanDecide);
        Assert.Equal("Owner", teamApproval.AssignedTo);
        Assert.Equal(productManager.Id, teamApproval.RequesterOrganizationUserId);
        Assert.Equal(hiringTeam.Name, teamApproval.RequestingTeam);
        var workflowApproval = Assert.Single(result.Items, x => x.Kind == ApprovalDashboardKinds.HiringWorkflow);
        Assert.Equal(productManager.Id, workflowApproval.RequesterOrganizationUserId);
        Assert.Equal(hiringTeam.Id, workflowApproval.HiringWorkflow!.TeamId);
        Assert.Equal(hiringTeam.Name, workflowApproval.RequestingTeam);
        Assert.Contains(
            result.Items,
            x => x.Kind == ApprovalDashboardKinds.HiringWorkflow &&
                 x.Title.Contains("Web Game Developer"));
        var artifactApproval = Assert.Single(
            result.Items,
            x => x.Kind == ApprovalDashboardKinds.Artifact);
        Assert.True(artifactApproval.CanDecide);
        var artifactCard = Assert.IsType<ArtifactApprovalCardResponse>(artifactApproval.Artifact);
        Assert.NotNull(artifactCard.SubmittedRevisionId);
        Assert.Equal(
            $"/organizations/{organizationId:D}/documents?artifact={artifactApproval.Id:D}",
            artifactApproval.ActionUri);
    }

    [Theory]
    [InlineData(null, false, true, false)]
    [InlineData(null, true, true, true)]
    [InlineData("{}", false, true, false)]
    [InlineData("{\"approvalMode\":\"Manager Approval\"}", false, true, false)]
    [InlineData("{\"approvalMode\":\"Manager Approval\"}", true, true, true)]
    [InlineData("{\"approvalMode\":\"CEO Approval\"}", false, true, true)]
    [InlineData("{\"approvalMode\":\"CEO Approval\"}", true, true, false)]
    [InlineData("{\"approvalMode\":\"Fully Autonomous\"}", false, true, true)]
    [InlineData(null, true, false, false)]
    public async Task ManagedActionsOnlyAppearForAuthorizedActor(
        string? settings, bool asManager, bool requesterActive, bool expected)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Owner", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner };
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Manager", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Manager };
        var requester = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = Guid.NewGuid(), DisplayName = "Requester", EmployeeType = EmployeeType.Agent,
            ReportsToOrganizationUserId = manager.Id, IsActive = requesterActive };
        var proposal = new ActionProposal { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = requester.AgentInstallationId!.Value, ActionType = "workstream.create.v2",
            PayloadJson = "{}", Summary = "Create Workstream", IdempotencyKey = "create" };
        db.AddRange(owner, manager, requester, proposal);
        if (settings is not null)
            db.Add(new AgentInstallationConfiguration { Id = Guid.NewGuid(),
                AgentInstallationId = requester.AgentInstallationId.Value, SettingsJson = settings });
        await db.SaveChangesAsync();
        var service = new ApprovalDashboardService(db, new StubResourceChangeService([]), new HiringService(db, null!, null!));
        var actor = asManager ? manager : owner;
        var result = await service.GetAsync(organizationId, actor.ApplicationUserId!.Value);
        Assert.Equal(expected, ManagedActionApprovalAuthority.CanDecide(actor,
            requesterActive ? manager.Id : null, settings));
        Assert.Equal(expected ? 1 : 0, result.PendingCount);
        if (expected)
        {
            var item = Assert.Single(result.Items);
            Assert.True(item.CanDecide);
            Assert.Equal(asManager ? manager.DisplayName : owner.DisplayName, item.AssignedTo);
        }
        else Assert.Empty(result.Items);
    }
    private sealed class StubResourceChangeService(
        IReadOnlyList<ResourceChangeRequestResponse> requests) : IResourceChangeService
    {
        public Task<IReadOnlyList<ResourceChangeRequestResponse>> ListForDashboardAsync(
            Guid organizationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(requests);

        public Task<ResourceChangeRequestResponse> ProposeAsync(
            Guid organizationId,
            Guid requesterInstallationId,
            ResourceChangeProposalRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourceChangeReadResponse> ReadForInstallationAsync(
            Guid organizationId,
            Guid installationId,
            ResourceChangeReadRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourceChangeRequestResponse> DecideForInstallationAsync(
            Guid organizationId,
            Guid managerInstallationId,
            ResourceChangeDecisionRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourceChangeRequestResponse> DecideForUserAsync(
            Guid organizationId,
            Guid applicationUserId,
            ResourceChangeDecisionRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
