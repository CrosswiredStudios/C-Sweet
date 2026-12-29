using System.Text.Json;
using CSweet.Application.Notifications;
using CSweet.Contracts.Realtime;
using CSweet.Contracts.Communications;
using CSweet.Domain.Communications;
using CSweet.Domain.Core;
using CSweet.Domain.Notifications;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Notifications;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class ApplicationRealtimeEventTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ModelEvidenceAndActivityWakeRollbackTogether()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseSqlite("Data Source=:memory:").AddInterceptors(new SqliteRealtimeSequenceInterceptor()).Options);
        await db.Database.OpenConnectionAsync(); await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.QueueAudit(new("model.response.chunk", OrganizationId: Guid.NewGuid(), EntityType: "AgentRunLog", EntityId: Guid.NewGuid(),
            Employees: [new(Guid.NewGuid())]));
        await db.SaveChangesAsync();
        Assert.Single(await db.AuditOutbox.ToListAsync());
        Assert.Single(await db.ApplicationRealtimeOutbox.Where(x => x.EventType == AppRealtimeEvents.CurrentActivityChanged).ToListAsync());
        await transaction.RollbackAsync(); db.ChangeTracker.Clear();
        Assert.Empty(await db.AuditOutbox.ToListAsync());
        Assert.Empty(await db.ApplicationRealtimeOutbox.ToListAsync());
    }

    [Theory]
    [InlineData(AppRealtimeEvents.AuditChanged)]
    [InlineData(AppRealtimeEvents.CurrentActivityChanged)]
    public async Task EmployeeActivityHintsRecheckDiagnosticAccessAndOrganizationAtDispatch(string eventType)
    {
        await using var db = CreateDb();
        var org = Guid.NewGuid(); var employee = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true };
        var contributor = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Contributor, IsActive = true };
        var outsider = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), EmployeeType = EmployeeType.Human,
            PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true };
        db.AddRange(owner, contributor, outsider, new OrganizationUser { Id = employee, OrganizationId = org,
            EmployeeType = EmployeeType.Agent, IsActive = true });
        db.ApplicationRealtimeOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, EventType = eventType,
            DataJson = JsonSerializer.Serialize(new { employeeIds = new[] { employee } }), NextAttemptAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
        var publication = Assert.Single(publisher.Publications, x => x.Envelope.EventType == eventType);
        Assert.Contains(owner.Id, publication.RecipientOrganizationUserIds);
        Assert.DoesNotContain(contributor.Id, publication.RecipientOrganizationUserIds);
        Assert.DoesNotContain(outsider.Id, publication.RecipientOrganizationUserIds);
    }

    [Fact]
    public async Task ComputeStateChangesNotifyOnlyCurrentHumanMembersAndIgnoreTimestampOnlyUpdates()
    {
        await using var db = CreateDb();
        var organization = Guid.NewGuid();
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organization,
            EmployeeType = EmployeeType.Human, IsActive = true };
        db.AddRange(owner,
            new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), EmployeeType = EmployeeType.Human, IsActive = true },
            new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organization, EmployeeType = EmployeeType.Human, IsActive = false },
            new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organization, EmployeeType = EmployeeType.Human, IsActive = true, ArchivedAt = DateTimeOffset.UtcNow },
            new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organization, EmployeeType = EmployeeType.Agent, IsActive = true });
        var environment = new CSweet.Domain.Compute.ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = organization,
            InstallationId = Guid.NewGuid(), UpdatedAt = DateTimeOffset.UtcNow, LeaseExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        db.Add(environment);
        await db.SaveChangesAsync();
        var created = Assert.Single(await db.ApplicationRealtimeOutbox.Where(x => x.EventType == AppRealtimeEvents.ComputeChanged).ToListAsync());
        Assert.Equal(organization, created.OrganizationId);
        Assert.Equal(new[] { owner.Id }, JsonSerializer.Deserialize<Guid[]>(created.RecipientOrganizationUserIdsJson));
        Assert.Equal("{}", created.DataJson);
        environment.UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(1);
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged));
        environment.DesiredState = CSweet.Domain.Compute.ComputeDesiredState.Destroyed;
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.ComputeChanged));
    }

    [Fact]
    public async Task CommunicationAndNotificationChanges_AreCapturedAndTenantRouted()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var user = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = Guid.NewGuid(),
            DisplayName = "Owner", EmployeeType = EmployeeType.Human, IsActive = true, CreatedAt = DateTimeOffset.UtcNow
        };
        var chat = new Conversation
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, InitiatedByOrganizationUserId = user.Id,
            Kind = ConversationKind.Team, Title = "Updates", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        chat.Participants.Add(new ConversationParticipant
        {
            Id = Guid.NewGuid(), OrganizationUserId = user.Id, OrganizationUser = user,
            JoinedAt = DateTimeOffset.UtcNow, Role = ConversationParticipantRole.Coordinator
        });
        var notification = new UserNotification
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, RecipientOrganizationUserId = user.Id,
            Severity = NotificationSeverity.Important, Category = "work", Title = "Review needed",
            Body = "A decision is waiting.", CreatedAt = DateTimeOffset.UtcNow
        };
        db.AddRange(user, chat, notification);
        await db.SaveChangesAsync();
        var publisher = new RecordingPublisher();

        var count = await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);

        Assert.True(count >= 2);
        Assert.All(publisher.Publications, x => Assert.Contains(user.Id, x.RecipientOrganizationUserIds));
        Assert.Contains(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.NotificationCreated);
        Assert.Contains(publisher.Publications, x => x.Envelope.EventType == "com.csweet.communication.chat.created.v1");
        Assert.All(await db.ApplicationRealtimeOutbox.ToListAsync(), x => Assert.Equal(ApplicationRealtimeOutboxStatus.Published, x.Status));
    }

    [Fact]
    public async Task RecipientSnapshot_IncludesRemovalEventButExcludesFormerMemberFromFutureMessages()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var user = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            ApplicationUserId = Guid.NewGuid(), DisplayName = "Member", EmployeeType = EmployeeType.Human,
            IsActive = true, CreatedAt = DateTimeOffset.UtcNow };
        var chat = new Conversation { Id = Guid.NewGuid(), OrganizationId = organizationId,
            InitiatedByOrganizationUserId = user.Id, Kind = ConversationKind.Team, Title = "Secure",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var participant = new ConversationParticipant { Id = Guid.NewGuid(), ConversationId = chat.Id,
            OrganizationUserId = user.Id, OrganizationUser = user, Role = ConversationParticipantRole.Member,
            JoinedAt = DateTimeOffset.UtcNow };
        db.AddRange(user, chat, participant);
        await db.SaveChangesAsync();

        participant.LeftAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var removal = await db.ApplicationRealtimeOutbox.OrderByDescending(x => x.Sequence)
            .FirstAsync(x => x.EventType == CommunicationEvents.ParticipantRemoved);
        Assert.Contains(user.Id, JsonSerializer.Deserialize<List<Guid>>(removal.RecipientOrganizationUserIdsJson)!);

        db.CoreConversationMessages.Add(new ConversationMessage { Id = Guid.NewGuid(), ConversationId = chat.Id,
            SenderOrganizationUserId = null, Role = ConversationRole.Assistant, Content = "Private update",
            CorrelationId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var message = await db.ApplicationRealtimeOutbox.OrderByDescending(x => x.Sequence)
            .FirstAsync(x => x.EventType == CommunicationEvents.MessageCreated);
        Assert.DoesNotContain(user.Id, JsonSerializer.Deserialize<List<Guid>>(message.RecipientOrganizationUserIdsJson)!);
    }

    [Fact]
    public async Task EmployeeDirectoryChanges_AreCapturedAndScopedToActiveOrganizationMembers()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var member = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = Guid.NewGuid(),
            DisplayName = "Owner", EmployeeType = EmployeeType.Human, IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var otherOrganizationMember = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), ApplicationUserId = Guid.NewGuid(),
            DisplayName = "Other Owner", EmployeeType = EmployeeType.Human, IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.AddRange(member, otherOrganizationMember);
        await db.SaveChangesAsync();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(new RecordingPublisher());

        var hire = new OrganizationUser
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = "New Hire",
            EmployeeType = EmployeeType.Agent, IsActive = true, CreatedAt = DateTimeOffset.UtcNow
        };
        db.CoreOrganizationUsers.Add(hire);
        await db.SaveChangesAsync();
        var publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);

        var created = Assert.Single(publisher.Publications,
            x => x.Envelope.EventType == AppRealtimeEvents.EmployeeDirectoryChanged);
        var createdData = created.Envelope.Data.Deserialize<EmployeeDirectoryChangedEvent>(JsonOptions);
        Assert.NotNull(createdData);
        Assert.Equal(organizationId, createdData.OrganizationId);
        Assert.Equal(hire.Id, createdData.OrganizationUserId);
        Assert.Equal("Created", createdData.ChangeKind);
        Assert.Contains(member.Id, created.RecipientOrganizationUserIds);
        Assert.Contains(hire.Id, created.RecipientOrganizationUserIds);
        Assert.DoesNotContain(otherOrganizationMember.Id, created.RecipientOrganizationUserIds);

        hire.DisplayName = "Renamed Hire";
        hire.RoleId = Guid.NewGuid();
        await db.SaveChangesAsync();
        publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
        Assert.Equal("Updated", Assert.Single(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.EmployeeDirectoryChanged)
            .Envelope.Data.Deserialize<EmployeeDirectoryChangedEvent>(JsonOptions)!.ChangeKind);

        hire.ReportsToOrganizationUserId = member.Id;
        await db.SaveChangesAsync();
        publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
        var reassigned = Assert.Single(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.EmployeeDirectoryChanged);
        Assert.Equal(new EmployeeDirectoryChangedEvent(organizationId, hire.Id, "Updated"),
            reassigned.Envelope.Data.Deserialize<EmployeeDirectoryChangedEvent>(JsonOptions));
        Assert.Contains(member.Id, reassigned.RecipientOrganizationUserIds);
        Assert.DoesNotContain(otherOrganizationMember.Id, reassigned.RecipientOrganizationUserIds);

        hire.IsActive = false;
        await db.SaveChangesAsync();
        publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
        var deactivated = Assert.Single(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.EmployeeDirectoryChanged);
        Assert.Equal("Deactivated", deactivated.Envelope.Data.Deserialize<EmployeeDirectoryChangedEvent>(JsonOptions)!.ChangeKind);
        Assert.Contains(member.Id, deactivated.RecipientOrganizationUserIds);
        Assert.DoesNotContain(hire.Id, deactivated.RecipientOrganizationUserIds);

        hire.IsActive = true;
        await db.SaveChangesAsync();
        publisher = new RecordingPublisher();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
        var activated = Assert.Single(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.EmployeeDirectoryChanged);
        Assert.Equal("Activated", activated.Envelope.Data.Deserialize<EmployeeDirectoryChangedEvent>(JsonOptions)!.ChangeKind);
        Assert.Contains(hire.Id, activated.RecipientOrganizationUserIds);
    }

    [Fact]
    public async Task GenericProjectEvents_AreLiveRefreshedOnlyToAuthorizedInspectors()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var workstreamId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var manager = User(organizationId, "Manager", OrganizationPermissionLevel.Manager);
        var supervisor = User(organizationId, "Supervisor");
        var teamMember = User(organizationId, "Team member");
        var outsider = User(organizationId, "Outsider");
        db.AddRange(manager, supervisor, teamMember, outsider,
            new Workstream
            {
                Id = workstreamId, OrganizationId = organizationId,
                AccountableManagerOrganizationUserId = manager.Id,
                Name = "Auditable game", Outcome = "Ship it", CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            },
            new WorkstreamSupervisionAssignment
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, WorkstreamId = workstreamId,
                SupervisorOrganizationUserId = supervisor.Id, RoleKey = "creative-director",
                StartsAt = DateTimeOffset.UtcNow
            },
            new WorkstreamTeamAssignmentRecord
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, WorkstreamId = workstreamId,
                TeamId = teamId, StartsAt = DateTimeOffset.UtcNow
            },
            new TeamMembership
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, TeamId = teamId,
                OrganizationUserId = teamMember.Id, SourceType = "Workstream",
                JoinedAt = DateTimeOffset.UtcNow
            });
        await db.SaveChangesAsync();
        db.ApplicationRealtimeOutbox.RemoveRange(db.ApplicationRealtimeOutbox);
        await db.SaveChangesAsync();

        var context = new W.AgentWorkContext(organizationId, workstreamId, teamId, null, null,
            null, null, Guid.NewGuid(), null, "video-game-production.v2");
        var resourceEvent = new W.GenericResourceEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, context,
            "Build", Guid.NewGuid(), 1, "phaser.web-2d.v1", "Published",
            JsonSerializer.SerializeToElement(new { status = "Published" }));
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            EventType = W.WorkstreamEventNames.BuildPublishedV1,
            DataJson = JsonSerializer.Serialize(resourceEvent, JsonOptions),
            IdempotencyKey = Guid.NewGuid().ToString("N"), Status = AgentPlatformEventOutboxStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow, OccurredAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var realtime = Assert.Single(db.ApplicationRealtimeOutbox);
        Assert.Equal(W.WorkstreamEventNames.BuildPublishedV1, realtime.EventType);
        var recipients = JsonSerializer.Deserialize<List<Guid>>(realtime.RecipientOrganizationUserIdsJson)!;
        Assert.Contains(manager.Id, recipients);
        Assert.Contains(supervisor.Id, recipients);
        Assert.Contains(teamMember.Id, recipients);
        Assert.DoesNotContain(outsider.Id, recipients);
    }

    [Fact]
    public async Task NonProjectAgentEvents_AreNotMirroredToProjectRealtime()
    {
        await using var db = CreateDb();
        db.AgentPlatformEventOutbox.Add(new AgentPlatformEventOutboxItem
        {
            Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), EventType = "com.example.unrelated.v1",
            DataJson = "{}", IdempotencyKey = Guid.NewGuid().ToString("N"),
            Status = AgentPlatformEventOutboxStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow, OccurredAt = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync();

        Assert.Empty(db.ApplicationRealtimeOutbox);
    }

    private static OrganizationUser User(Guid organizationId, string name,
        OrganizationPermissionLevel permission = OrganizationPermissionLevel.Contributor) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = organizationId, ApplicationUserId = Guid.NewGuid(),
        DisplayName = name, EmployeeType = EmployeeType.Human, PermissionLevel = permission,
        IsActive = true, CreatedAt = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task ApprovalChanges_AreDurableTenantScopedAndIncludeDecisionsAndDeletion()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var member = User(organizationId, "Manager", OrganizationPermissionLevel.Manager);
        var outsider = User(Guid.NewGuid(), "Other tenant");
        db.AddRange(member, outsider);
        await db.SaveChangesAsync();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(new RecordingPublisher());
        var request = new ResourceChangeRequestRecord
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId,
            ManagerOrganizationUserId = member.Id, Status = ResourceChangeRequestStatus.Pending
        };
        db.Add(request);
        await CheckEventAsync();
        request.Status = ResourceChangeRequestStatus.Approved;
        await CheckEventAsync();
        db.Remove(request);
        await CheckEventAsync();

        async Task CheckEventAsync()
        {
            await db.SaveChangesAsync();
            var publisher = new RecordingPublisher();
            await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
            var publication = Assert.Single(publisher.Publications,
                x => x.Envelope.EventType == AppRealtimeEvents.ApprovalChanged);
            Assert.Equal(organizationId, publication.Envelope.OrganizationId);
            Assert.Contains(member.Id, publication.RecipientOrganizationUserIds);
            Assert.DoesNotContain(outsider.Id, publication.RecipientOrganizationUserIds);
        }
    }
    [Fact]
    public async Task HiringBacklogChangesAreDurableAndScopedWithoutChatSuggestions()
    {
        await using var db = CreateDb();
        var organizationId = Guid.NewGuid();
        var owner = User(organizationId, "Owner");
        var outsider = User(Guid.NewGuid(), "Outsider");
        db.AddRange(owner, outsider);
        await db.SaveChangesAsync();
        await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(new RecordingPublisher());
        var plan = new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = organizationId, Title = "Developer", Headcount = 2 };
        db.WorkforcePlans.Add(plan);
        await CheckAsync();
        plan.Priority = 1;
        await CheckAsync();
        plan.FulfilledHeadcount = 1;
        await CheckAsync();
        plan.Status = ProposalStatus.Cancelled;
        await CheckAsync();
        db.Remove(plan);
        await CheckAsync();
        var membership = new TeamMembership { Id = Guid.NewGuid(), OrganizationId = organizationId,
            TeamId = Guid.NewGuid(), OrganizationUserId = owner.Id };
        db.TeamMemberships.Add(membership);
        await CheckAsync();
        membership.EndedAt = DateTimeOffset.UtcNow;
        await CheckAsync();
        var count = await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.HiringRecommendationsChanged);
        await db.SaveChangesAsync();
        Assert.Equal(count, await db.ApplicationRealtimeOutbox.CountAsync(x => x.EventType == AppRealtimeEvents.HiringRecommendationsChanged));

        async Task CheckAsync()
        {
            await db.SaveChangesAsync();
            var publisher = new RecordingPublisher();
            await new ApplicationRealtimeOutboxDispatcher(db).DispatchBatchAsync(publisher);
            var publication = Assert.Single(publisher.Publications, x => x.Envelope.EventType == AppRealtimeEvents.HiringRecommendationsChanged);
            Assert.Equal(organizationId, publication.Envelope.OrganizationId);
            Assert.Contains(owner.Id, publication.RecipientOrganizationUserIds);
            Assert.DoesNotContain(outsider.Id, publication.RecipientOrganizationUserIds);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiringStateAndRealtimeOutboxRollbackTogether(bool synchronous)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseSqlite("Data Source=:memory:").AddInterceptors(new SqliteRealtimeSequenceInterceptor()).Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.WorkforcePlans.Add(new WorkforcePlan { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), Title = "Developer", IdempotencyKey = "atomic" });
        if (synchronous) db.SaveChanges(); else await db.SaveChangesAsync();
        Assert.Single(await db.WorkforcePlans.ToListAsync());
        Assert.Single(await db.ApplicationRealtimeOutbox.Where(x => x.EventType == AppRealtimeEvents.HiringRecommendationsChanged).ToListAsync());
        await transaction.RollbackAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await db.WorkforcePlans.ToListAsync());
        Assert.Empty(await db.ApplicationRealtimeOutbox.ToListAsync());
    }

    private static CSweetDbContext CreateDb() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // SQLite needs an explicit sequence in place of PostgreSQL's identity column.
    private sealed class SqliteRealtimeSequenceInterceptor : SaveChangesInterceptor
    {
        private long _sequence;
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Assign(eventData.Context!);
            return result;
        }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Assign(eventData.Context!);
            return ValueTask.FromResult(result);
        }
        private void Assign(DbContext context)
        {
            foreach (var entry in context.ChangeTracker.Entries<ApplicationRealtimeOutboxItem>()
                .Where(x => x.State == EntityState.Added && x.Entity.Sequence == 0))
                entry.Entity.Sequence = ++_sequence;
        }
    }

    private sealed class RecordingPublisher : IApplicationRealtimePublisher
    {
        public List<ApplicationRealtimePublication> Publications { get; } = [];
        public Task PublishAsync(ApplicationRealtimePublication publication, CancellationToken cancellationToken = default)
        {
            Publications.Add(publication);
            return Task.CompletedTask;
        }
    }
}
