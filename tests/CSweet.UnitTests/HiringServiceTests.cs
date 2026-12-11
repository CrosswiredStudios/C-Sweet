using System.Text.Json;
using CSweet.Application.Core;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Core;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class HiringServiceTests
{
    [Fact]
    public async Task CandidateSearchContext_IsOrganizationScopedAndUsesApprovedCategory()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var recommendationId = Guid.NewGuid();
        db.ResourceChangeRequests.Add(new ResourceChangeRequestRecord
        {
            Id = requestId, OrganizationId = organizationId, Status = ResourceChangeRequestStatus.Approved,
            Roles = [new ResourceChangeRoleRecord
            {
                Id = Guid.NewGuid(), ResourceChangeRequestId = requestId, RoleKey = "gameplay-position",
                RoleCategoryKey = "game-engineer", PreferredSpecializationKeysJson = "[\"video-game-development\"]", IsDesired = true
            }]
        });
        db.WorkforcePlans.Add(new WorkforcePlan
        {
            Id = recommendationId, OrganizationId = organizationId, Title = "Gameplay Engineer",
            RoleKey = "gameplay-position", SourceResourceChangeRequestId = requestId
        });
        await db.SaveChangesAsync();
        var service = new HiringService(db, new RecordingOrganizationUserService(), new TestAuditEventWriter());
        var context = Assert.IsType<HiringCandidateSearchContext>(await service.GetCandidateSearchContextAsync(organizationId, recommendationId));
        Assert.Equal("software-developer", context.RoleCategoryKey);
        Assert.Equal("Gameplay Engineer", context.RoleTitle);
        Assert.Equal(["video-game-development"], context.PreferredSpecializationKeys);
        Assert.Null(await service.GetCandidateSearchContextAsync(Guid.NewGuid(), recommendationId));
        Assert.Null(await service.GetCandidateSearchContextAsync(organizationId, Guid.Empty));
        var plan = await db.WorkforcePlans.SingleAsync();
        plan.SourceResourceChangeRequestId = null;
        plan.RoleKey = "game-engineer";
        await db.SaveChangesAsync();
        context = Assert.IsType<HiringCandidateSearchContext>(await service.GetCandidateSearchContextAsync(organizationId, recommendationId));
        Assert.Equal("software-developer", context.RoleCategoryKey);
        Assert.Empty(context.PreferredSpecializationKeys);
    }
    [Fact]
    public async Task SourceLinkedRecommendation_RequiresTheApprovedPlansRawRoleKey()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        const string roleKey = "gameplay-engineer";
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId,
            Name = "Example",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.ResourceChangeRequests.Add(new ResourceChangeRequestRecord
        {
            Id = requestId,
            OrganizationId = organizationId,
            RequesterOrganizationUserId = Guid.NewGuid(),
            RequesterInstallationId = Guid.NewGuid(),
            ManagerOrganizationUserId = Guid.NewGuid(),
            ConversationId = Guid.NewGuid(),
            ChatTurnId = Guid.NewGuid(),
            ConversationMessageId = Guid.NewGuid(),
            ProductGoal = "Validate gameplay",
            Rationale = "Add the smallest delivery team.",
            IdempotencyKey = "approved-plan",
            Status = ResourceChangeRequestStatus.Approved,
            DeliveryStatus = "Delivered",
            CreatedAt = now,
            UpdatedAt = now,
            DecidedAt = now,
            Roles =
            [
                new ResourceChangeRoleRecord
                {
                    Id = Guid.NewGuid(),
                    ResourceChangeRequestId = requestId,
                    RoleKey = roleKey,
                    Team = "Product",
                    Title = "Gameplay Engineer",
                    Purpose = "Build the validation prototype.",
                    Headcount = 1,
                    Priority = 1,
                    Timing = "Now",
                    ChangeKind = "Add",
                    IsDesired = true
                }
            ]
        });
        await db.SaveChangesAsync();
        var service = new HiringService(
            db,
            new OrganizationUserService(db, new TestAuditEventWriter()),
            new TestAuditEventWriter());
        var chiefInstallationId = Guid.NewGuid();

        var recommendation = await service.UpsertRecommendationAsync(
            organizationId,
            chiefInstallationId,
            new UpsertHiringRecommendationRequest(
                "Gameplay Engineer", "Build the validation prototype.", null, [], null, "source-linked")
            {
                RoleKey = roleKey,
                SourceResourceChangeRequestId = requestId
            });

        Assert.Equal(roleKey, recommendation.RoleKey);
        Assert.Equal(requestId, recommendation.SourceResourceChangeRequestId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpsertRecommendationAsync(
            organizationId,
            chiefInstallationId,
            new UpsertHiringRecommendationRequest(
                "Gameplay Engineer", "Build the validation prototype.", null, [], null, "prefixed-role")
            {
                RoleKey = $"{Guid.NewGuid():N}:{roleKey}",
                SourceResourceChangeRequestId = requestId
            }));
    }

    [Fact]
    public async Task MultiSeatRecommendation_EmitsFulfillmentOnlyAfterEveryUniqueHire()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var sourceRequestId = Guid.NewGuid();
        var first = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = "First QA",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true, CreatedAt = now
        };
        var second = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = "Second QA",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true, CreatedAt = now
        };
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Example", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.AddRange(first, second);
        await db.SaveChangesAsync();
        var service = new HiringService(
            db,
            new OrganizationUserService(db, new TestAuditEventWriter()),
            new TestAuditEventWriter());
        var recommendation = await service.UpsertRecommendationAsync(
            organizationId,
            installationId,
            new UpsertHiringRecommendationRequest("QA Engineer", "Own release quality", null, [], null, "qa-two")
            {
                Headcount = 2,
                RoleKey = "product:qa"
            });
        var plan = await db.WorkforcePlans.SingleAsync(x => x.Id == recommendation.Id);
        plan.SourceResourceChangeRequestId = sourceRequestId;
        await db.SaveChangesAsync();

        var partial = await service.ResolveRecommendationAsync(
            organizationId,
            installationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, first.Id, "first-seat"));
        var duplicate = await service.ResolveRecommendationAsync(
            organizationId,
            installationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, first.Id, "duplicate-employee"));

        Assert.Equal("Pending", partial.Status);
        Assert.Equal(1, partial.FulfilledHeadcount);
        Assert.Equal(1, partial.RemainingHeadcount);
        Assert.Equal(1, duplicate.FulfilledHeadcount);
        Assert.Empty(await db.AgentPlatformEventOutbox.Where(x =>
            x.EventType == HiringEvents.RecommendationFulfilled).ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResolveRecommendationAsync(
            organizationId,
            installationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, second.Id, "first-seat")));

        var fulfilled = await service.ResolveRecommendationAsync(
            organizationId,
            installationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, second.Id, "second-seat"));
        var replay = await service.ResolveRecommendationAsync(
            organizationId,
            installationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, second.Id, "second-seat"));

        Assert.Equal("Approved", fulfilled.Status);
        Assert.Equal(2, fulfilled.FulfilledHeadcount);
        Assert.Equal(0, fulfilled.RemainingHeadcount);
        Assert.Equal(2, replay.FulfilledHeadcount);
        Assert.Equal(2, await db.HiringRecommendationFulfillments.CountAsync());
        var outbox = Assert.Single(await db.AgentPlatformEventOutbox.Where(x =>
            x.EventType == HiringEvents.RecommendationFulfilled).ToListAsync());
        var payload = JsonSerializer.Deserialize<HiringRecommendationFulfilledEvent>(
            outbox.DataJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(payload);
        Assert.Equal(sourceRequestId, payload.SourceResourceChangeRequestId);
        Assert.Equal(new[] { first.Id, second.Id }.Order().ToArray(), payload.ResultOrganizationUserIds.Order().ToArray());
    }

    [Fact]
    public async Task LinkedRecommendation_CarriesTeamSnapshotAndAssignsCompletedHire()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        var manager = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ApplicationUserId = applicationUserId,
            DisplayName = "Manager",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Manager,
            IsActive = true,
            CreatedAt = now
        };
        var hired = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DisplayName = "Contractor",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true,
            CreatedAt = now
        };
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId,
            Name = "Example",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.CoreOrganizationUsers.AddRange(manager, hired);
        await db.SaveChangesAsync();
        var teamService = new TeamService(db, new TestAuditEventWriter(), TimeProvider.System);
        var team = (await teamService.CreateAsync(
            organizationId,
            applicationUserId,
            new CreateTeamRequest("Delivery", null, manager.Id))).Team;
        var service = new HiringService(
            db,
            new OrganizationUserService(db, new TestAuditEventWriter()),
            new TestAuditEventWriter(),
            teams: teamService);

        var recommendation = await service.UpsertRecommendationAsync(
            organizationId,
            Guid.NewGuid(),
            new UpsertHiringRecommendationRequest(
                "QA contractor",
                "Own release evidence",
                null,
                [],
                null,
                "team-hire")
            {
                TeamId = team.Id
            });
        await service.ResolveRecommendationAsync(
            organizationId,
            (await db.WorkforcePlans.SingleAsync()).RequestingInstallationId,
            new ResolveHiringRecommendationRequest(recommendation.Id, hired.Id, "completed"));

        Assert.Equal(team.Id, recommendation.TeamId);
        Assert.Contains(await db.TeamMemberships.ToListAsync(), membership =>
            membership.TeamId == team.Id &&
            membership.OrganizationUserId == hired.Id &&
            membership.EndedAt is null);
    }

    [Fact]
    public async Task RoleBacklog_IsPrioritizedAndScopedToRequestingInstallation()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var firstInstallationId = Guid.NewGuid();
        var secondInstallationId = Guid.NewGuid();
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Example", CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync();
        var service = new HiringService(db, new OrganizationUserService(db, new TestAuditEventWriter()), new TestAuditEventWriter());

        await service.UpsertRecommendationAsync(organizationId, firstInstallationId,
            new("QA Engineer", "Own release quality", null, [], null, "qa-role") { Priority = 20 });
        await service.UpsertRecommendationAsync(organizationId, firstInstallationId,
            new("Product Manager", "Own product definition", null, [], null, "pm-role") { Priority = 1 });
        await service.UpsertRecommendationAsync(organizationId, secondInstallationId,
            new("Sales Lead", "Own revenue", null, [], null, "sales-role") { Priority = 1 });

        var backlog = await service.ListRecommendationsForInstallationAsync(organizationId, firstInstallationId);

        Assert.Collection(backlog,
            item =>
            {
                Assert.Equal("Product Manager", item.Title);
                Assert.Equal(1, item.Priority);
                Assert.Empty(item.Candidates);
                Assert.Equal(
                    $"/organizations/{organizationId:D}/marketplace?role=Product%20Manager&recommendationId={item.Id:D}",
                    item.HiringUrl);
            },
            item => { Assert.Equal("QA Engineer", item.Title); Assert.Equal(20, item.Priority); Assert.Empty(item.Candidates); });

        var hired = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DisplayName = "Product Manager",
            EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            CreatedAt = now
        };
        db.CoreOrganizationUsers.Add(hired);
        await db.SaveChangesAsync();
        var productManager = backlog[0];
        await Assert.ThrowsAsync<ArgumentException>(() => service.ResolveRecommendationAsync(
            organizationId,
            secondInstallationId,
            new(productManager.Id, hired.Id, "wrong-owner")));
        await service.ResolveRecommendationAsync(
            organizationId,
            firstInstallationId,
            new(productManager.Id, hired.Id, "employee-hired"));
        Assert.DoesNotContain(
            await service.ListRecommendationsForInstallationAsync(organizationId, firstInstallationId),
            x => x.Id == productManager.Id);
    }

    [Fact]
    public async Task CurrentStaffWorkflow_RequiresOwnerAndAssignsApprovedRole()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow; var organizationId = Guid.NewGuid(); var applicationUserId = Guid.NewGuid();
        var installationId = Guid.NewGuid(); var workerId = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = applicationUserId,
            DisplayName = "Owner", EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, CreatedAt = now };
        var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId, WorkerId = workerId,
            DisplayName = "Alex", EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Contributor, CreatedAt = now };
        db.CoreOrganizations.Add(new Organization { Id = organizationId, Name = "Example", CreatedAt = now, UpdatedAt = now });
        db.CoreOrganizationUsers.AddRange(owner, employee);
        db.CoreWorkers.Add(new Worker { Id = workerId, OrganizationId = organizationId, Name = "Alex", WorkerType = WorkerType.Human,
            CapabilitiesJson = "[\"operations\"]", IsEnabled = true, CreatedAt = now, UpdatedAt = now });
        var candidate = new WorkforceCandidate { Id = Guid.NewGuid(), OrganizationId = organizationId, Source = "CurrentStaff",
            ExternalCandidateId = workerId.ToString(), DisplayName = "Alex", CapabilitiesJson = "[\"operations\"]",
            Score = .95m, IsHuman = true, IsAvailable = true, ExplanationJson = "{}" };
        db.WorkforceCandidates.Add(candidate);
        await db.SaveChangesAsync();
        var service = new HiringService(db, new OrganizationUserService(db, new TestAuditEventWriter()), new TestAuditEventWriter());
        var recommendation = await service.UpsertRecommendationAsync(organizationId, installationId,
            new("Operations lead", "Own reliable delivery", null, [$"candidate:{candidate.Id:N}"], $"candidate:{candidate.Id:N}", "rec-1"));
        var origin = await AddHiringOriginAsync(db, organizationId, owner, installationId);
        var suggestedAction = new SuggestedUserAction
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OriginatingInstallationId = installationId,
            ConversationId = origin.ConversationId,
            ChatTurnId = origin.ChatTurnId,
            WorkflowType = CSweet.Contracts.Communications.SuggestedUserActionWorkflows.BrowseHiringMarketplace,
            Label = "Browse candidates",
            ParametersJson = JsonSerializer.Serialize(new { recommendationId = recommendation.Id }),
            NavigationUri = $"/organizations/{organizationId:D}/marketplace?role=Operations%20Lead&recommendationId={recommendation.Id:D}",
            IdempotencyKey = "operations-lead-action",
            Status = "Pending",
            CreatedAt = now
        };
        db.SuggestedUserActions.Add(suggestedAction);
        await db.SaveChangesAsync();
        var workflow = await service.StageWorkflowAsync(organizationId, installationId,
            new(recommendation.Id, recommendation.RecommendedCandidateReference!, "Operations Lead", null, [], "workflow-1")
            {
                ConversationId = origin.ConversationId,
                ChatTurnId = origin.ChatTurnId
            });

        var rejected = await service.DecideWorkflowAsync(
            organizationId,
            workflow.Id,
            applicationUserId,
            new(HiringWorkflowDecisionKinds.Reject, "Use the existing reporting structure.", "reject-workflow-1"));
        Assert.Equal("Rejected", rejected?.Status);
        Assert.Equal("Use the existing reporting structure.",
            (await db.StaffingActionProposals.SingleAsync(item => item.Id == workflow.Id)).DecisionComment);
        Assert.Null((await db.CoreOrganizationUsers.SingleAsync(x => x.Id == employee.Id)).RoleId);

        workflow = await service.StageWorkflowAsync(organizationId, installationId,
            new(recommendation.Id, recommendation.RecommendedCandidateReference!, "Operations Lead", null, [], "workflow-2")
            {
                ConversationId = origin.ConversationId,
                ChatTurnId = origin.ChatTurnId
            });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConfirmWorkflowAsync(organizationId, workflow.Id,
            Guid.NewGuid(), new("not-owner")));
        var approved = await service.ConfirmWorkflowAsync(organizationId, workflow.Id, applicationUserId, new("owner-approval"));

        Assert.Equal("Approved", approved?.Status);
        var updated = await db.CoreOrganizationUsers.SingleAsync(x => x.Id == employee.Id);
        Assert.Equal("Operations Lead", (await db.CoreRoles.SingleAsync(x => x.Id == updated.RoleId)).Name);
        var completedAction = await db.SuggestedUserActions.SingleAsync(x => x.Id == suggestedAction.Id);
        Assert.Equal("Completed", completedAction.Status);
        Assert.Equal(employee.Id, completedAction.ResultOrganizationUserId);
        Assert.NotNull(completedAction.CompletedAt);
        var completionEvent = Assert.Single(await db.ApplicationRealtimeOutbox.Where(x =>
            x.EventType == CSweet.Contracts.Communications.SuggestedUserActionEvents.Completed).ToListAsync());
        Assert.Equal(origin.ConversationId, completionEvent.ChatId);
        using var completionPayload = JsonDocument.Parse(completionEvent.DataJson);
        Assert.Equal(suggestedAction.Id, completionPayload.RootElement.GetProperty("actionId").GetGuid());
        Assert.Equal(employee.Id, completionPayload.RootElement.GetProperty("resultOrganizationUserId").GetGuid());
    }

    [Fact]
    public async Task WithdrawRecommendation_CancelsPendingMarketplaceSuggestion()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var owner = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = "Owner",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, CreatedAt = now
        };
        db.CoreOrganizations.Add(new Organization { Id = organizationId, Name = "Example", CreatedAt = now, UpdatedAt = now });
        db.CoreOrganizationUsers.Add(owner);
        await db.SaveChangesAsync();
        var service = new HiringService(db, new OrganizationUserService(db, new TestAuditEventWriter()), new TestAuditEventWriter());
        var recommendation = await service.UpsertRecommendationAsync(organizationId, installationId,
            new("Creative Director", "Own the game vision", null, [], null, "creative-director"));
        var other = await service.UpsertRecommendationAsync(organizationId, installationId,
            new("Software Developer", "Build the demo", null, [], null, "software-developer"));
        var origin = await AddHiringOriginAsync(db, organizationId, owner, installationId);
        var pending = new SuggestedUserAction
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OriginatingInstallationId = installationId,
            ConversationId = origin.ConversationId,
            ChatTurnId = origin.ChatTurnId,
            WorkflowType = CSweet.Contracts.Communications.SuggestedUserActionWorkflows.BrowseHiringMarketplace,
            Label = "Browse candidates",
            ParametersJson = JsonSerializer.Serialize(new { role = "Creative Director", recommendationId = recommendation.Id }),
            NavigationUri = $"/organizations/{organizationId:D}/marketplace?role=Creative%20Director&recommendationId={recommendation.Id:D}",
            IdempotencyKey = "creative-director-action",
            Status = CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending,
            CreatedAt = now
        };
        var untouched = new SuggestedUserAction
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            OriginatingInstallationId = installationId,
            ConversationId = origin.ConversationId,
            ChatTurnId = origin.ChatTurnId,
            WorkflowType = CSweet.Contracts.Communications.SuggestedUserActionWorkflows.BrowseHiringMarketplace,
            Label = "Browse candidates",
            ParametersJson = JsonSerializer.Serialize(new { role = "Software Developer", recommendationId = other.Id }),
            NavigationUri = $"/organizations/{organizationId:D}/marketplace?role=Software%20Developer&recommendationId={other.Id:D}",
            IdempotencyKey = "software-developer-action",
            Status = CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending,
            CreatedAt = now.AddSeconds(1)
        };
        db.SuggestedUserActions.AddRange(pending, untouched);
        await db.SaveChangesAsync();

        await service.WithdrawRecommendationAsync(organizationId, installationId,
            new(recommendation.Id, "The demo needs a software developer instead.", "withdraw-creative-director"));

        await db.Entry(pending).ReloadAsync();
        await db.Entry(untouched).ReloadAsync();
        Assert.Equal(CSweet.Contracts.Communications.SuggestedUserActionStatuses.Cancelled, pending.Status);
        Assert.Null(pending.SupersededAt);
        Assert.Equal(CSweet.Contracts.Communications.SuggestedUserActionStatuses.Pending, untouched.Status);
        var cancelledEvent = Assert.Single(
            await db.ApplicationRealtimeOutbox.ToListAsync(),
            x => x.EventType == CSweet.Contracts.Communications.SuggestedUserActionEvents.Cancelled);
        Assert.Contains(pending.Id.ToString("D"), cancelledEvent.Subject, StringComparison.Ordinal);
        Assert.Equal(CSweet.Domain.Core.ProposalStatus.Cancelled,
            (await db.WorkforcePlans.SingleAsync(x => x.Id == recommendation.Id)).Status);
    }

    [Fact]
    public async Task EmbeddedAgentWorkflow_PreviewsPinsInstallsAndHiresConfiguredRepository()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        var chiefInstallationId = Guid.NewGuid();
        var repositoryUrl = "https://github.com/CrosswiredStudios/CSweet.Agent.ProductManager";
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId,
            Name = "Product Company",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ApplicationUserId = applicationUserId,
            DisplayName = "Owner",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner,
            CreatedAt = now
        });
        var candidate = new WorkforceCandidate
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Source = "CSweetEmbeddedCatalog",
            ExternalCandidateId = Guid.NewGuid().ToString("D"),
            DisplayName = "Product Manager",
            CapabilitiesJson = "[\"product.strategy\",\"product.discovery\",\"product.roadmap\"]",
            Score = .95m,
            IsAvailable = true,
            ExplanationJson = JsonSerializer.Serialize(new { repositoryUrl })
        };
        db.WorkforceCandidates.Add(candidate);
        await db.SaveChangesAsync();
        var ownerId = await db.CoreOrganizationUsers
            .Where(user => user.OrganizationId == organizationId)
            .Select(user => user.Id)
            .SingleAsync();

        var preview = new RecordingImportPreview(db, repositoryUrl);
        var installations = new RecordingInstallationService(organizationId);
        var definitions = new RecordingDefinitionService { IsAvailableForHire = false };
        var organizationUsers = new RecordingOrganizationUserService();
        var service = new HiringService(
            db,
            organizationUsers,
            new TestAuditEventWriter(),
            preview,
            installations,
            agentDefinitions: definitions);
        var recommendation = await service.UpsertRecommendationAsync(
            organizationId,
            chiefInstallationId,
            new(
                "Product Manager",
                "Own customer discovery and product outcomes",
                null,
                [$"candidate:{candidate.Id:N}"],
                $"candidate:{candidate.Id:N}",
                "product-manager-first-hire")
            {
                Priority = 1
            });
        var owner = await db.CoreOrganizationUsers.SingleAsync(user => user.Id == ownerId);
        var origin = await AddHiringOriginAsync(db, organizationId, owner, chiefInstallationId);
        await Assert.ThrowsAsync<ArgumentException>(() => service.StageWorkflowAsync(
            organizationId,
            chiefInstallationId,
            new(
                recommendation.Id,
                recommendation.RecommendedCandidateReference!,
                "Product Manager",
                null,
                [],
                "install-product-manager-without-manager")));
        var workflow = await service.StageWorkflowAsync(
            organizationId,
            chiefInstallationId,
            new(
                recommendation.Id,
                recommendation.RecommendedCandidateReference!,
                "Product Manager",
                ownerId,
                [],
                "install-product-manager")
            {
                ConversationId = origin.ConversationId,
                ChatTurnId = origin.ChatTurnId
            });

        var pending = await service.StartAsync(
            organizationId,
            workflow.Id,
            applicationUserId,
            new("approve-product-manager")
            {
                ConfigurationSettings = new Dictionary<string, JsonElement>
                {
                    ["llmModel"] = JsonSerializer.SerializeToElement("retained-after-build")
                }
            });
        Assert.Equal(AgentHireOperationStatuses.Building, pending?.Status);
        Assert.Equal(definitions.DefinitionId, pending?.AgentDefinitionId);
        Assert.Equal(0, organizationUsers.CreateCount);
        Assert.Single(await service.ListForUserAsync(applicationUserId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DismissAsync(pending!.Id, applicationUserId));

        definitions.CompleteBuild();
        Assert.True(await service.ProcessNextAsync("unit-test-worker"));
        Assert.False(await service.ProcessNextAsync("competing-unit-test-worker"));
        var approved = await service.GetForUserAsync(pending!.Id, applicationUserId);
        var duplicate = await service.StartAsync(
            organizationId,
            workflow.Id,
            applicationUserId,
            new("approve-product-manager-retry"));

        Assert.Equal(AgentHireOperationStatuses.Succeeded, approved?.Status);
        Assert.Equal(approved, duplicate);
        Assert.Single(preview.Requests);
        Assert.Equal(repositoryUrl, preview.Requests[0].RepositoryUrl);
        Assert.NotNull(definitions.Request);
        Assert.Equal(1, definitions.ImportCount);
        Assert.Equal(preview.RequestedCapabilities, definitions.Request!.GrantedRequestedCapabilities);
        Assert.Equal(preview.ProvidedCapabilities, definitions.Request.GrantedCapabilities);
        Assert.Equal(definitions.DefinitionId, organizationUsers.CreatedRequest?.AgentDefinitionId);
        Assert.Equal(0, installations.InstallCount);
        Assert.Equal("C-Sweet Product Manager", organizationUsers.CreatedRequest?.DisplayName);
        Assert.Equal("retained-after-build", organizationUsers.CreatedRequest!.ConfigurationOverrides["llmModel"].GetString());
        Assert.Equal(1, organizationUsers.CreateCount);
        await service.DismissAsync(approved!.Id, applicationUserId);
        Assert.Empty(await service.ListForUserAsync(applicationUserId));
    }

    [Theory]
    [InlineData("product-manager", "product-manager")]
    [InlineData("game-engineer", "software-developer")]
    [InlineData("software-developer", "game-engineer")]
    public async Task MarketplacePreview_LinksAndValidatesPendingRecommendation(
        string approvedRoleCategory, string candidateRoleCategory)
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var foreignOrganizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        var owner = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = applicationUserId,
            DisplayName = "Owner", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true, CreatedAt = now
        };
        var productManager = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            DisplayName = "Product manager", EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Manager, IsActive = true, CreatedAt = now
        };
        var approvedRequestId = Guid.NewGuid();
        const string approvedRoleKey = "product-manager-hire";
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Example", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizations.Add(new Organization
        {
            Id = foreignOrganizationId, Name = "Other Example", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.AddRange(owner, productManager);
        db.ResourceChangeRequests.Add(new ResourceChangeRequestRecord
        {
            Id = approvedRequestId,
            OrganizationId = organizationId,
            RequesterOrganizationUserId = productManager.Id,
            RequesterInstallationId = Guid.NewGuid(),
            ManagerOrganizationUserId = owner.Id,
            ConversationId = Guid.NewGuid(),
            ChatTurnId = Guid.NewGuid(),
            ConversationMessageId = Guid.NewGuid(),
            ProductGoal = "Expand the product team",
            Rationale = "Add the approved product role.",
            IdempotencyKey = "approved-product-hire",
            Status = ResourceChangeRequestStatus.Approved,
            DeliveryStatus = "Delivered",
            CreatedAt = now,
            UpdatedAt = now,
            DecidedAt = now,
            Roles =
            [
                new ResourceChangeRoleRecord
                {
                    Id = Guid.NewGuid(),
                    ResourceChangeRequestId = approvedRequestId,
                    RoleKey = approvedRoleKey,
                    RoleCategoryKey = approvedRoleCategory,
                    Team = "Product",
                    Title = "Product Manager",
                    Purpose = "Own product outcomes.",
                    Headcount = 1,
                    Priority = 1,
                    Timing = "Now",
                    ReportsToOrganizationUserId = productManager.Id,
                    ChangeKind = "Add",
                    IsDesired = true
                }
            ]
        });
        await db.SaveChangesAsync();
        var repositoryUrl = "https://github.com/CrosswiredStudios/CSweet.Agent.ProductManager";
        var available = new CSweet.Agent.SDK.AvailableAgent(
            "first-party:product-manager", "com.csweet.product-manager",
            CSweet.Agent.SDK.AgentCatalogSource.FirstPartyCatalog, [],
            CSweet.Agent.SDK.AgentAvailabilityState.AvailableToInstall, null,
            "C-Sweet Product Manager", "Own product outcomes.", "C-Sweet", "Product",
            ["Product Manager"], ["product"], ["product.strategy"], null, null, null, 0,
            null, repositoryUrl, .99m, "First-party verified", RoleCategoryKeys: [candidateRoleCategory]);
        var mismatchedService = new HiringService(
            db,
            new RecordingOrganizationUserService(),
            new TestAuditEventWriter(),
            new RecordingImportPreview(db, repositoryUrl),
            new RecordingInstallationService(organizationId),
            new RecordingAgentCatalog(available with { RoleCategoryKeys = ["software-architect"] }),
            new RecordingDefinitionService());
        var organizationUsers = new RecordingOrganizationUserService();
        var service = new HiringService(
            db,
            organizationUsers,
            new TestAuditEventWriter(),
            new RecordingImportPreview(db, repositoryUrl),
            new RecordingInstallationService(organizationId),
            new RecordingAgentCatalog(available),
            new RecordingDefinitionService());
        var recommendation = await service.UpsertRecommendationAsync(
            organizationId,
            Guid.NewGuid(),
            new UpsertHiringRecommendationRequest(
                "Product Manager", "Own product outcomes", null, [], null, "linked-marketplace")
            {
                RoleKey = approvedRoleKey,
                SourceResourceChangeRequestId = approvedRequestId
            });
        var foreignRecommendation = await service.UpsertRecommendationAsync(
            foreignOrganizationId,
            Guid.NewGuid(),
            new UpsertHiringRecommendationRequest(
                "Product Manager", "Own product outcomes", null, [], null, "foreign-marketplace"));

        await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "invalid-recommendation")
            {
                RecommendationId = Guid.NewGuid()
            }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "foreign-recommendation")
            {
                RecommendationId = foreignRecommendation.Id
            }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "wrong-team")
            {
                RecommendationId = recommendation.Id,
                TeamId = Guid.NewGuid()
            }));
        await Assert.ThrowsAsync<ArgumentException>(() => mismatchedService.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "mismatched-role")
            {
                RecommendationId = recommendation.Id
            }));
        var overriddenPreview = await service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Project Manager", "Avery", owner.Id, "overridden-role")
            {
                RecommendationId = recommendation.Id
            });
        Assert.Equal("Project Manager", overriddenPreview.RoleTitle);
        var overriddenWorkflow = await db.StaffingActionProposals
            .SingleAsync(x => x.Id == overriddenPreview.WorkflowId);
        Assert.Equal(recommendation.Id, overriddenWorkflow.WorkforcePlanId);
        Assert.Equal("Product Manager", (await db.WorkforcePlans.SingleAsync(x => x.Id == recommendation.Id)).Title);
        var preview = await service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "linked-preview")
            {
                RecommendationId = recommendation.Id
            });

        Assert.Equal(productManager.Id, preview.ReportsToOrganizationUserId);

        var workflow = await db.StaffingActionProposals.SingleAsync(x => x.Id == preview.WorkflowId);
        var linkedCandidateId = Guid.Parse(workflow.CandidateId[10..]);
        var candidate = await db.WorkforceCandidates.SingleAsync(x => x.Id == linkedCandidateId);
        Assert.Equal(recommendation.Id, workflow.WorkforcePlanId);
        Assert.Equal(recommendation.Id, candidate.WorkforcePlanId);
        var anotherRecommendation = await service.UpsertRecommendationAsync(
            organizationId,
            Guid.NewGuid(),
            new UpsertHiringRecommendationRequest(
                "Product Manager", "Own another product outcome", null, [], null, "another-marketplace"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "linked-preview")
            {
                RecommendationId = anotherRecommendation.Id
            }));

        var completedRecommendation = await db.WorkforcePlans.SingleAsync(x => x.Id == recommendation.Id);
        completedRecommendation.Status = ProposalStatus.Approved;
        completedRecommendation.FulfilledHeadcount = completedRecommendation.Headcount;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewMarketplaceHireAsync(
            organizationId,
            applicationUserId,
            new PreviewMarketplaceHireRequest(
                available.AgentReference, "Product Manager", "Avery", owner.Id, "completed-recommendation")
            {
                RecommendationId = recommendation.Id
            }));

        completedRecommendation.Status = ProposalStatus.Pending;
        completedRecommendation.FulfilledHeadcount = 0;
        var package = await db.AgentPackageVersions.SingleAsync();
        package.ManifestJson = JsonSerializer.Serialize(new PluginManifest
        {
            RolePolicy = new PluginRolePolicy { DeclaredRoleKeys = [candidateRoleCategory] }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync();
        var hired = await service.StartAsync(organizationId, preview.WorkflowId, applicationUserId,
            new("confirm-family-member")
            {
                ConfigurationSettings = new Dictionary<string, JsonElement>
                {
                    ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),
                    ["llmModel"] = JsonSerializer.SerializeToElement("test-model"),
                    ["responseTone"] = JsonSerializer.SerializeToElement("balanced")
                }
            });
        Assert.Equal(AgentHireOperationStatuses.Succeeded, hired?.Status);
        Assert.Equal(recommendation.Id, hired?.RecommendationId);
        Assert.Equal(productManager.Id, organizationUsers.CreatedRequest!.ReportsToOrganizationUserId);
        Assert.Equal(approvedRoleCategory, organizationUsers.CreatedRequest.RoleCategoryKey);
        Assert.Equal(recommendation.Id, workflow.WorkforcePlanId);
        Assert.Equal(ProposalStatus.Approved, completedRecommendation.Status);
        Assert.Equal(1, completedRecommendation.FulfilledHeadcount);
    }

    [Fact]
    public async Task MarketplacePreview_UsesCatalogImportAndSharedConfirmationOrchestrator()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Product Company", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ApplicationUserId = applicationUserId,
            DisplayName = "Owner",
            EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner,
            CreatedAt = now
        });
        await db.SaveChangesAsync();
        var ownerId = await db.CoreOrganizationUsers
            .Where(user => user.OrganizationId == organizationId)
            .Select(user => user.Id)
            .SingleAsync();
        var repositoryUrl = "https://github.com/CrosswiredStudios/CSweet.Agent.ProductManager";
        var agent = new CSweet.Agent.SDK.AvailableAgent(
            "first-party:product-manager",
            "com.csweet.product-manager",
            CSweet.Agent.SDK.AgentCatalogSource.FirstPartyCatalog,
            [],
            CSweet.Agent.SDK.AgentAvailabilityState.AvailableToInstall,
            null,
            "C-Sweet Product Manager",
            "Own product outcomes.",
            "C-Sweet",
            "Product",
            ["Product Manager"],
            ["product"],
            ["product.strategy"],
            null,
            null,
            null,
            0,
            null,
            repositoryUrl,
            .99m,
            "First-party verified");
        var import = new RecordingImportPreview(db, repositoryUrl);
        var installations = new RecordingInstallationService(organizationId);
        var definitions = new RecordingDefinitionService();
        var organizationUsers = new RecordingOrganizationUserService(db) { ThrowAfterPersistedCreate = true };
        var service = new HiringService(
            db,
            organizationUsers,
            new TestAuditEventWriter(),
            import,
            installations,
            new RecordingAgentCatalog(agent),
            definitions);
        IAgentHireOrchestrator orchestrator = service;

        await Assert.ThrowsAsync<ArgumentException>(() => orchestrator.PreviewAsync(
            organizationId,
            applicationUserId,
            new("first-party:product-manager", "Product Manager", "   ", ownerId, "marketplace-preview-blank-name")));
        await Assert.ThrowsAsync<ArgumentException>(() => orchestrator.PreviewAsync(
            organizationId,
            applicationUserId,
            new("first-party:product-manager", "Product Manager", new string('a', 161), ownerId, "marketplace-preview-long-name")));
        await Assert.ThrowsAsync<ArgumentException>(() => orchestrator.PreviewAsync(
            organizationId,
            applicationUserId,
            new("first-party:product-manager", "Product Manager", "Avery", null, "marketplace-preview-without-manager")));
        var preview = await orchestrator.PreviewAsync(
            organizationId,
            applicationUserId,
            new("first-party:product-manager", "Product Manager", "  Avery  ", ownerId, "marketplace-preview"));
        var package = await db.AgentPackageVersions.SingleAsync(x => x.Id == Guid.Parse("7547f772-e46b-4918-a290-f4fba1f04457"));
        package.ManifestDigest = "tampered";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.ConfirmAsync(
            organizationId, preview.WorkflowId, applicationUserId, new("tampered-confirm")));
        package.ManifestDigest = new string('b', 64);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.ConfirmAsync(
            organizationId,
            preview.WorkflowId,
            applicationUserId,
            new("marketplace-confirm")
            {
                ConfigurationSettings = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString("D")),
                    ["llmModel"] = JsonSerializer.SerializeToElement("test-model"),
                    ["responseTone"] = JsonSerializer.SerializeToElement("concise")
                }
            }));
        var confirmed = Assert.Single(await service.ListForUserAsync(applicationUserId));
        var duplicate = await orchestrator.ConfirmAsync(
            organizationId,
            preview.WorkflowId,
            applicationUserId,
            new("marketplace-confirm-retry"));

        Assert.Equal("Pending", preview.Status);
        Assert.Equal(AgentHireOperationStatuses.Succeeded, confirmed?.Status);
        Assert.Equal(confirmed, duplicate);
        Assert.False(confirmed?.RequiresSetup);
        Assert.Single(import.Requests);
        Assert.Equal(3, preview.ConfigurationFields.Count);
        var tone = preview.ConfigurationFields.Single(field => field.Key == "responseTone");
        Assert.Equal("Controls response detail.", tone.Description);
        Assert.Equal(["concise", "balanced", "detailed"], tone.Options!.Select(option => option.Value).ToArray());
        Assert.Equal("Avery", preview.EmployeeDisplayName);
        Assert.Equal(0, installations.InstallCount);
        Assert.Equal(1, definitions.ImportCount);
        Assert.Equal(1024, definitions.Request!.MemoryMb);
        Assert.True(definitions.Request.ReuseExistingDefinition);
        Assert.Equal("test-model", organizationUsers.CreatedRequest!.ConfigurationOverrides["llmModel"].GetString());
        Assert.Equal("concise", organizationUsers.CreatedRequest.ConfigurationOverrides["responseTone"].GetString());
        Assert.Equal("Avery", organizationUsers.CreatedRequest?.DisplayName);
        Assert.Equal(definitions.DefinitionId, organizationUsers.CreatedRequest?.AgentDefinitionId);
        Assert.Equal(1, organizationUsers.CreateCount);
        var interruptedOperation = await db.AgentHireOperations.SingleAsync();
        interruptedOperation.Status = AgentHireOperationStatus.Failed;
        interruptedOperation.Error = "A stale worker response";
        await db.SaveChangesAsync();
        var reconciled = Assert.Single(await service.ListForUserAsync(applicationUserId));
        Assert.Equal(AgentHireOperationStatuses.Succeeded, reconciled.Status);
        Assert.Equal(1, organizationUsers.CreateCount);
    }

    [Fact]
    public async Task MarketplacePreview_UsesAliasForAlreadyInstalledAgent()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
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
            CreatedAt = now
        };
        var package = new AgentPackageVersion
        {
            Id = Guid.NewGuid(),
            AgentId = "com.csweet.product-manager",
            AgentName = "C-Sweet Product Manager",
            Version = "1.4.0",
            PublisherId = "com.csweet",
            PublisherName = "C-Sweet",
            ManifestDigest = new string('b', 64),
            RuntimeType = "dotnet-project",
            ImportedAt = now
        };
        var installationId = Guid.NewGuid();
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Product Company", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.Add(owner);
        db.AgentInstallations.Add(new AgentInstallation
        {
            Id = installationId,
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = package.Id,
            PackageVersion = package,
            BusinessId = organizationId.ToString("D"),
            CreatedAt = now,
            UpdatedAt = now,
            Grant = new AgentInstallationGrant
            {
                Id = Guid.NewGuid(),
                AgentInstallationId = installationId,
                ApprovedAt = now
            }
        });
        await db.SaveChangesAsync();
        var agent = new CSweet.Agent.SDK.AvailableAgent(
            $"installed:{installationId:D}",
            package.AgentId,
            CSweet.Agent.SDK.AgentCatalogSource.Installed,
            [],
            CSweet.Agent.SDK.AgentAvailabilityState.InstalledEnabled,
            installationId,
            package.AgentName,
            "Own product outcomes.",
            package.PublisherName,
            "Product",
            ["Product Manager"],
            ["product"],
            ["product.strategy"],
            null,
            null,
            null,
            0,
            null,
            null,
            1m,
            "Installed");
        var organizationUsers = new RecordingOrganizationUserService();
        IAgentHireOrchestrator orchestrator = new HiringService(
            db,
            organizationUsers,
            new TestAuditEventWriter(),
            agentCatalog: new RecordingAgentCatalog(agent));

        var preview = await orchestrator.PreviewAsync(
            organizationId,
            applicationUserId,
            new(agent.AgentReference, "Product Manager", "Riley", owner.Id, "marketplace-installed-preview"));
        var confirmed = await orchestrator.ConfirmAsync(
            organizationId,
            preview.WorkflowId,
            applicationUserId,
            new("marketplace-installed-confirm"));
        var duplicate = await orchestrator.ConfirmAsync(
            organizationId,
            preview.WorkflowId,
            applicationUserId,
            new("marketplace-installed-confirm-retry"));

        Assert.Equal("C-Sweet Product Manager", preview.AgentName);
        Assert.Equal("Riley", preview.EmployeeDisplayName);
        Assert.Equal(AgentHireOperationStatuses.Succeeded, confirmed?.Status);
        Assert.Equal(confirmed, duplicate);
        Assert.Equal("Riley", organizationUsers.CreatedRequest?.DisplayName);
        Assert.Equal(installationId, organizationUsers.CreatedRequest?.AgentInstallationId);
        Assert.Equal(1, organizationUsers.CreateCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarketplacePreview_HiresAnotherEmployeeFromStaffedAgentPackage(bool hasDefinition)
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var organizationId = Guid.NewGuid();
        var applicationUserId = Guid.NewGuid();
        var owner = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = applicationUserId,
            DisplayName = "Owner", EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, CreatedAt = now
        };
        var definitions = new RecordingDefinitionService();
        var package = new AgentPackageVersion
        {
            Id = Guid.NewGuid(), AgentId = "com.csweet.product-manager",
            AgentName = "C-Sweet Product Manager", Version = "1.4.0",
            PublisherId = "com.csweet", PublisherName = "C-Sweet",
            ManifestDigest = new string('b', 64), PackageDigest = new string('c', 64),
            ArtifactSignature = "signed", Status = AgentPackageVersionStatus.Built,
            ManifestJson = "{\"runtime\":{\"supportsMultipleInstallations\":true}}",
            RuntimeType = "dotnet-project", ImportedAt = now
        };
        var definition = new AgentDefinition
        {
            Id = definitions.DefinitionId, PackageVersionId = package.Id,
            AgentId = package.AgentId, IsAvailableForHire = true,
            Status = AgentDefinitionStatus.Available,
            DefaultRequiredCapabilitiesJson = "[\"tool.coding\"]",
            CreatedAt = now, UpdatedAt = now
        };
        var installationId = Guid.NewGuid();
        var installation = new AgentInstallation
        {
            Id = installationId, InstallationKey = installationId,
            AgentDefinitionId = hasDefinition ? definition.Id : null, PackageVersionId = package.Id,
            PackageVersion = package, BusinessId = organizationId.ToString("D"),
            CreatedAt = now, UpdatedAt = now,
            Grant = new AgentInstallationGrant
            {
                Id = Guid.NewGuid(), AgentInstallationId = installationId, ApprovedAt = now
            }
        };
        var firstEmployee = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = "First PM",
            EmployeeType = EmployeeType.Agent, PermissionLevel = OrganizationPermissionLevel.Contributor,
            AgentInstallationId = installationId, ReportsToOrganizationUserId = owner.Id,
            IsActive = true, CreatedAt = now
        };
        db.CoreOrganizations.Add(new Organization
        {
            Id = organizationId, Name = "Product Company", CreatedAt = now, UpdatedAt = now
        });
        db.CoreOrganizationUsers.AddRange(owner, firstEmployee);
        if (hasDefinition) db.AgentDefinitions.Add(definition);
        db.AgentInstallations.Add(installation);
        await db.SaveChangesAsync();
        if (hasDefinition) definitions.SeedExisting(package.Id);
        var agent = new CSweet.Agent.SDK.AvailableAgent(
            $"installed:{installationId:N}", package.AgentId,
            CSweet.Agent.SDK.AgentCatalogSource.Installed, [],
            CSweet.Agent.SDK.AgentAvailabilityState.InstalledEnabled,
            installationId, package.AgentName, "Own product outcomes.", package.PublisherName,
            "Product", ["Product Manager"], ["product"], ["product.strategy"],
            null, null, null, 0, null, null, 1m, "Installed");
        var organizationUsers = new RecordingOrganizationUserService();
        IAgentHireOrchestrator orchestrator = new HiringService(
            db, organizationUsers, new TestAuditEventWriter(),
            agentCatalog: new RecordingAgentCatalog(agent), agentDefinitions: definitions);

        var preview = await orchestrator.PreviewAsync(
            organizationId, applicationUserId,
            new(agent.AgentReference, "Product Manager", "Second PM", owner.Id, "second-pm-preview"));
        var confirmed = await orchestrator.ConfirmAsync(
            organizationId, preview.WorkflowId, applicationUserId, new("second-pm-confirm"));

        Assert.Equal("Second PM", preview.EmployeeDisplayName);
        Assert.Contains("another employee", preview.InstallationConsequence);
        Assert.Equal(hasDefinition ? ["tool.coding"] : [], preview.RequestedCapabilities);
        Assert.Equal(AgentHireOperationStatuses.Succeeded, confirmed?.Status);
        Assert.Equal(definition.Id, organizationUsers.CreatedRequest?.AgentDefinitionId);
        Assert.Null(organizationUsers.CreatedRequest?.AgentInstallationId);
        Assert.Equal("Second PM", organizationUsers.CreatedRequest?.DisplayName);
        Assert.Equal(hasDefinition ? 0 : 1, definitions.ImportCount);
        Assert.Equal(1, organizationUsers.CreateCount);
    }

    private static CSweetDbContext CreateDb() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(Guid ConversationId, Guid ChatTurnId)> AddHiringOriginAsync(
        CSweetDbContext db,
        Guid organizationId,
        OrganizationUser owner,
        Guid installationId)
    {
        var now = DateTimeOffset.UtcNow;
        var requester = new OrganizationUser
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            AgentInstallationId = installationId,
            ReportsToOrganizationUserId = owner.Id,
            DisplayName = "Hiring agent",
            EmployeeType = EmployeeType.Agent,
            PermissionLevel = OrganizationPermissionLevel.Contributor,
            IsActive = true,
            CreatedAt = now
        };
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            AgentOrganizationUserId = requester.Id,
            InitiatedByOrganizationUserId = owner.Id,
            Kind = ConversationKind.DirectHumanAgent,
            CreatedAt = now,
            UpdatedAt = now,
            Participants =
            [
                new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = owner.Id, JoinedAt = now },
                new ConversationParticipant { Id = Guid.NewGuid(), OrganizationUserId = requester.Id, JoinedAt = now }
            ]
        };
        var message = new ConversationMessage
        {
            Id = Guid.NewGuid(), ConversationId = conversation.Id, Sequence = 1,
            Role = ConversationRole.User, Content = "Submit the hiring request.",
            SenderOrganizationUserId = owner.Id, CreatedAt = now
        };
        var turn = new ChatTurn
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ConversationId = conversation.Id,
            TargetAgentOrganizationUserId = requester.Id, UserMessageId = message.Id, UserMessage = message,
            Status = ChatTurnStatus.Running, CreatedAt = now, UpdatedAt = now
        };
        db.AddRange(requester, conversation, message, turn);
        await db.SaveChangesAsync();
        return (conversation.Id, turn.Id);
    }

    private sealed class RecordingImportPreview(CSweetDbContext db, string repositoryUrl) : IAgentImportPreviewService
    {
        public string CommitSha { get; } = new('a', 40);
        public IReadOnlyList<string> ProvidedCapabilities { get; } =
            ["assistant.converse.v1", "product-management.plan.v1"];
        public IReadOnlyList<string> RequestedCapabilities { get; } =
            ["platform.llm.chat-stream.v1", "platform.business-profile.read.v1"];
        public List<PreviewAgentImportRequest> Requests { get; } = [];

        public async Task<AgentImportPreviewResponse> PreviewAsync(
            PreviewAgentImportRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var importId = Guid.Parse("7547f772-e46b-4918-a290-f4fba1f04457");
            if (!await db.AgentPackageVersions.AnyAsync(x => x.Id == importId, cancellationToken))
            {
                var source = new AgentPackageSource
                {
                    Id = Guid.NewGuid(), RepositoryUrl = repositoryUrl
                };
                db.AgentPackageSources.Add(source);
                db.AgentPackageVersions.Add(new AgentPackageVersion
                {
                    Id = importId, PackageSourceId = source.Id, PackageSource = source,
                    CommitSha = CommitSha, ManifestDigest = new string('b', 64),
                    AgentId = "com.csweet.product-manager"
                });
                await db.SaveChangesAsync(cancellationToken);
            }
            return new AgentImportPreviewResponse(
                importId,
                repositoryUrl,
                CommitSha,
                new string('b', 64),
                "com.csweet.product-manager",
                "C-Sweet Product Manager",
                "1.0.0",
                "com.csweet",
                "C-Sweet",
                "dotnet-project",
                "src/CSweet.Agents.ProductManager/CSweet.Agents.ProductManager.csproj",
                "net10.0",
                "AlwaysOn",
                ProvidedCapabilities,
                ["com.csweet.agent.onboarded.v1"],
                ["com.csweet.assistant.response.created.v1"],
                [],
                [],
                [],
                "Previewed")
            {
                RequestedCapabilities = RequestedCapabilities,
                ConfigurationFields =
                [
                    new PluginConfigurationField
                    {
                        Key = "llmProviderId", Type = "provider", Label = "LLM provider", Required = true
                    },
                    new PluginConfigurationField
                    {
                        Key = "llmModel", Type = "model", Label = "Model", Required = true
                    },
                    new PluginConfigurationField
                    {
                        Key = "responseTone",
                        Type = "select",
                        Label = "Response tone",
                        Required = true,
                        Description = "Controls response detail.",
                        Options =
                        [
                            new("concise", "Concise"),
                            new("balanced", "Balanced"),
                            new("detailed", "Detailed")
                        ]
                    }
                ]
            };
        }
    }

    private sealed class RecordingAgentCatalog(CSweet.Agent.SDK.AvailableAgent agent, bool empty = false,
        IReadOnlyList<CSweet.Agent.SDK.AvailableAgent>? candidates = null)
        : CSweet.Application.Agents.IAgentCatalogService
    {
        public Task<CSweet.Agent.SDK.AvailableAgentSearchResult> GetAvailableAgentsAsync(
            Guid? organizationId,
            CSweet.Agent.SDK.AvailableAgentSearchQuery query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new CSweet.Agent.SDK.AvailableAgentSearchResult(empty ? [] : candidates ?? [agent], []));

        public Task<CSweet.Agent.SDK.AvailableAgent?> ResolveAsync(
            Guid? organizationId,
            string agentReference,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<CSweet.Agent.SDK.AvailableAgent?>(
                (candidates ?? [agent]).SingleOrDefault(x => x.AgentReference == agentReference));
    }

    private sealed class RecordingInstallationService(Guid organizationId) : IAgentInstallationService
    {
        public Guid InstallationId { get; } = Guid.NewGuid();
        public InstallAgentRequest? Request { get; private set; }
        public int InstallCount { get; private set; }
        private AgentInstallationResponse? _installed;

        public Task<AgentInstallationResponse> InstallAsync(
            Guid importId,
            InstallAgentRequest request,
            CancellationToken cancellationToken = default)
        {
            InstallCount++;
            Request = request;
            var now = DateTimeOffset.UtcNow;
            _installed = new AgentInstallationResponse(
                InstallationId,
                importId,
                organizationId.ToString("D"),
                "com.csweet.product-manager",
                "C-Sweet Product Manager",
                "1.0.0",
                "C-Sweet",
                new string('a', 40),
                true,
                request.GrantedCapabilities,
                request.GrantedSubscriptions,
                request.GrantedPublications,
                request.GrantedPermissions,
                request.GrantedNetworkAccess,
                request.MemoryMb,
                request.CpuPercent,
                new AgentScheduleResponse(
                    Guid.NewGuid(),
                    request.ActivationMode,
                    request.TickFrequencySeconds,
                    null,
                    null,
                    null,
                    null,
                    request.MaxRuntimeSeconds,
                    0,
                    0,
                    null,
                    request.OverlapPolicy,
                    true),
                now,
                now);
            return Task.FromResult(_installed);
        }

        public Task<IReadOnlyList<AgentInstallationResponse>> ListAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse?> GetAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(installationId == InstallationId ? _installed : null);
        public Task<AgentInstallationResponse> UpdateScheduleAsync(Guid installationId, UpdateAgentScheduleRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> RunNowAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> RetryBuildAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> RetryStartupAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> DisableAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> UpdateAsync(Guid installationId, UpdateAgentInstallationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> ApproveUpdateAsync(Guid stagedRevisionId, InstallAgentRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentInstallationResponse> EnableAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<RemoveAgentInstallationResponse> RemoveAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<AgentRuntimeRunResponse>> ListRunsAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgentBuildLogResponse?> GetBuildLogAsync(Guid installationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingDefinitionService : IAgentDefinitionService
    {
        public Guid DefinitionId { get; init; } = Guid.NewGuid();
        public InstallAgentRequest? Request { get; private set; }
        public int ImportCount { get; private set; }
        public bool IsAvailableForHire { get; set; } = true;
        public bool BuildFailed { get; set; }
        private Guid PackageVersionId { get; set; }

        public Task<AgentDefinitionResponse> ImportAsync(
            Guid importId, InstallAgentRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            ImportCount++;
            PackageVersionId = importId;
            return Task.FromResult(Response());
        }

        public Task<IReadOnlyList<AgentDefinitionResponse>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgentDefinitionResponse>>([]);

        public Task<AgentDefinitionResponse?> GetAsync(Guid definitionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AgentDefinitionResponse?>(definitionId == DefinitionId && PackageVersionId != Guid.Empty
                ? Response()
                : null);

        public Task<AgentDefinitionResponse> UpdateAsync(
            Guid definitionId, UpdateAgentDefinitionRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RemoveAgentDefinitionResponse> RemoveAsync(
            Guid definitionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AgentDefinitionResponse> RetryBuildAsync(
            Guid definitionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Response());

        public void CompleteBuild() => IsAvailableForHire = true;
        public void SeedExisting(Guid packageVersionId) => PackageVersionId = packageVersionId;

        private AgentDefinitionResponse Response()
        {
            var now = DateTimeOffset.UtcNow;
            var status = IsAvailableForHire ? AgentDefinitionStatus.Available :
                BuildFailed ? AgentDefinitionStatus.BuildFailed : AgentDefinitionStatus.Building;
            var buildStatus = IsAvailableForHire ? AgentBuildStatus.Succeeded :
                BuildFailed ? AgentBuildStatus.Failed : AgentBuildStatus.Queued;
            return new AgentDefinitionResponse(
                DefinitionId, PackageVersionId, "com.csweet.product-manager", "C-Sweet Product Manager", "1.0.0",
                "C-Sweet", new string('a', 40), status.ToString(), IsAvailableForHire,
                Request?.ActivationMode ?? "OnDemand", Request?.TickFrequencySeconds ?? 300,
                Request?.OverlapPolicy ?? "Skip", Request?.MaxRuntimeSeconds ?? 86_400,
                Request?.MemoryMb ?? 1024, Request?.CpuPercent ?? 100, 1, now, now,
                new AgentBuildSummaryResponse(Guid.NewGuid(), buildStatus.ToString(), 1, now, now,
                    IsAvailableForHire ? now : null, false, null, []));
        }
    }

    private sealed class RecordingOrganizationUserService(CSweetDbContext? db = null) : IOrganizationUserService
    {
        public CreateOrganizationUserRequest? CreatedRequest { get; private set; }
        public bool PersistSuccessfulCreate { get; init; }
        public int CreateCount { get; private set; }
        public bool ThrowAfterPersistedCreate { get; set; }

        public async Task<CoreActionResponse> CreateAsync(
            Guid organizationId,
            CreateOrganizationUserRequest request,
            CancellationToken cancellationToken = default,
            Guid? hiringApplicationUserId = null,
            string hiringSource = "Manual")
        {
            CreateCount++;
            CreatedRequest = request;
            if (ThrowAfterPersistedCreate)
            {
                if (db is null || !request.AgentDefinitionId.HasValue)
                    throw new InvalidOperationException("The test hire requires a database and definition.");
                ThrowAfterPersistedCreate = false;
                var installation = new AgentInstallation
                {
                    Id = Guid.NewGuid(), AgentDefinitionId = request.AgentDefinitionId,
                    PackageVersionId = Guid.Parse("7547f772-e46b-4918-a290-f4fba1f04457"),
                    BusinessId = organizationId.ToString("D"), CreatedAt = DateTimeOffset.UtcNow
                };
                db.AgentInstallations.Add(installation);
                var employeeId = Guid.NewGuid();
                db.CoreOrganizationUsers.Add(new OrganizationUser
                {
                    Id = employeeId, OrganizationId = organizationId,
                    ReportsToOrganizationUserId = request.ReportsToOrganizationUserId,
                    RoleId = request.RoleId, AgentInstallationId = installation.Id,
                    AgentInstallation = installation, DisplayName = request.DisplayName,
                    EmployeeType = EmployeeType.Agent,
                    PermissionLevel = OrganizationPermissionLevel.Contributor,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
                {
                    Id = Guid.NewGuid(), OrganizationId = organizationId,
                    EventType = HiringEvents.EmployeeHired,
                    IdempotencyKey = $"employee-hired:{employeeId:D}",
                    DataJson = JsonSerializer.Serialize(new EmployeeHiredEvent(
                        organizationId, employeeId, "Agent", request.RoleId, null, installation.Id,
                        null, request.ReportsToOrganizationUserId, null, hiringSource, DateTimeOffset.UtcNow)),
                    OccurredAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync(cancellationToken);
                throw new InvalidOperationException("The employee committed before the response failed.");
            }
            var resultUserId = Guid.NewGuid();
            var resultInstallationId = request.AgentInstallationId ?? Guid.NewGuid();
            if (PersistSuccessfulCreate && db is not null)
            {
                if (!request.AgentInstallationId.HasValue)
                {
                    var definition = await db.AgentDefinitions.SingleAsync(x => x.Id == request.AgentDefinitionId, cancellationToken);
                    db.AgentInstallations.Add(new AgentInstallation { Id = resultInstallationId, InstallationKey = resultInstallationId,
                        AgentDefinitionId = definition.Id, PackageVersionId = definition.PackageVersionId, BusinessId = organizationId.ToString("D") });
                }
                db.CoreOrganizationUsers.Add(new OrganizationUser { Id = resultUserId, OrganizationId = organizationId,
                    ReportsToOrganizationUserId = request.ReportsToOrganizationUserId, RoleId = request.RoleId,
                    AgentInstallationId = resultInstallationId, DisplayName = request.DisplayName,
                    EmployeeType = EmployeeType.Agent, PermissionLevel = OrganizationPermissionLevel.Contributor, CreatedAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync(cancellationToken);
            }
            return new CoreActionResponse(
                true,
                null,
                "Created",
                OrganizationUser: new OrganizationUserResponse(
                    resultUserId,
                    organizationId,
                    request.ReportsToOrganizationUserId,
                    request.RoleId,
                    null,
                    request.DisplayName,
                    null,
                    request.EmployeeType,
                    request.PermissionLevel,
                    DateTimeOffset.UtcNow)
                {
                    AgentInstallationId = resultInstallationId
                });
        }

        public Task<IReadOnlyList<OrganizationUserResponse>> ListByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<OrganizationUserResponse?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<CoreActionResponse> UpdateRoleAsync(Guid organizationId, Guid id, UpdateOrganizationUserRoleRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<CoreActionResponse> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
