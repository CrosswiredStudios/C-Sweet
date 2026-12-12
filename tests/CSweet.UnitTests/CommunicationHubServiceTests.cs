using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class CommunicationHubServiceTests
{
    [Fact]
    public async Task Generated_media_replays_once_in_its_authorized_conversation()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var sender = User(organization.Id, "Artist", OrganizationPermissionLevel.Contributor);
        var other = User(organization.Id, "Other", OrganizationPermissionLevel.Manager);
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(), InstallationKey = Guid.NewGuid(), PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString(), IsEnabled = true, RevisionStatus = PluginRevisionStatus.Active,
            SetupState = PluginSetupState.Ready
        };
        sender.EmployeeType = EmployeeType.Agent;
        sender.AgentInstallationId = installation.Id;
        installation.Grant = new AgentInstallationGrant
        {
            Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            RequiredCapabilitiesJson = """["communication.chat.read.v1","communication.message.send.v1"]"""
        };
        db.AddRange(organization, owner, sender, other, installation);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [sender.Id]))).Chat!;
        var different = (await service.CreateAsync(organization.Id, other.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [sender.Id]))).Chat!;
        var job = new GenAiJob { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            OrganizationId = organization.Id, ConversationId = chat.Id, Status = GenAiJobStatus.Succeeded };
        var asset = new MediaAsset { Id = Guid.NewGuid(), OrganizationId = organization.Id, GenAiJobId = job.Id,
            FileName = "example.png", ContentType = "image/png", SizeBytes = 100, Sha256 = new string('a', 64) };
        db.AddRange(job, asset);
        await db.SaveChangesAsync();
        var request = new SendCommunicationMessageRequest("AI-generated image", $"media-result:{job.Id:D}", null, [asset.Id]);
        var sent = await service.SendAsync(organization.Id, chat.Id, sender.Id, request);
        Assert.NotNull(sent);
        db.ChangeTracker.Clear();
        var replay = await CreateService(db).SendAsync(organization.Id, chat.Id, sender.Id, request);
        Assert.Equal(sent.Message.Id, replay!.Message.Id);
        var result = Assert.Single((await service.ListMessagesAsync(organization.Id, chat.Id, owner.Id))!);
        Assert.Equal(asset.Id, Assert.Single(result.Attachments).MediaAssetId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendAsync(organization.Id, different.Id, sender.Id, request));
        Assert.Single(db.ConversationMessageAttachments);
    }

    [Fact]
    public async Task UnambiguousHumanChatApproval_DecidesSolePendingDocumentWithMessageEvidence()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        owner.ApplicationUserId = Guid.NewGuid();
        var collaborator = User(organization.Id, "Collaborator", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, owner, collaborator);
        await db.SaveChangesAsync();

        var audit = new TestAuditEventWriter();
        var documents = new ArtifactDocumentService(db, audit, TimeProvider.System);
        var hub = new CommunicationHubService(
            db, audit, new ChatTurnService(db), artifactDocuments: documents);
        var chat = (await hub.CreateAsync(organization.Id, owner.Id,
            new CreateCommunicationChatRequest("vision", null, true, true, [collaborator.Id]))).Chat!;
        var document = await documents.CreateAsync(organization.Id,
            new(owner.ApplicationUserId.Value),
            new("Game vision", "# Vision", "test.document.v1", "chat-create",
                OriginConversationId: chat.Id));
        await documents.SubmitAsync(organization.Id, new(owner.ApplicationUserId.Value),
            document.Document.Id, new(document.LatestRevision.Id, "chat-submit", chat.Id));

        var sent = await hub.SendAsync(organization.Id, chat.Id, owner.Id,
            new SendCommunicationMessageRequest("I approve", "chat-approve"));

        var refreshed = await documents.GetAsync(organization.Id,
            new(owner.ApplicationUserId.Value), document.Document.Id);
        Assert.Equal("Approved", refreshed!.Document.Status);
        var approval = await db.CoreApprovals.SingleAsync(x => x.ArtifactId == document.Document.Id);
        Assert.Equal(sent!.Message.Id, approval.EvidenceConversationMessageId);
        Assert.Equal(document.LatestRevision.Id, approval.ArtifactRevisionId);
        db.ConversationMessageArtifacts.Add(new ConversationMessageArtifact
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, ConversationId = chat.Id,
            MessageId = sent.Message.Id, ArtifactId = document.Document.Id,
            RevisionId = document.LatestRevision.Id, CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        var messages = await hub.ListMessagesAsync(organization.Id, chat.Id, owner.Id);
        var linkedRevision = Assert.Single(messages!.Single(x => x.Id == sent.Message.Id).Artifacts);
        Assert.Equal("Approved", linkedRevision.Status);
        Assert.Equal(document.LatestRevision.Id, linkedRevision.AcceptedRevisionId);
        Assert.Null(linkedRevision.SubmittedRevisionId);
    }

    [Fact]
    public async Task CreateGroup_ExpandsRoleAudienceAndPersistsMessages()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var department = new Role { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Product",
            Description = "Product department", AuthorityLevel = AuthorityLevel.ExecutionWithApproval,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var manager = User(organization.Id, "Morgan", OrganizationPermissionLevel.Manager);
        var designer = User(organization.Id, "Drew", OrganizationPermissionLevel.Contributor, department.Id);
        var engineer = User(organization.Id, "Ellis", OrganizationPermissionLevel.Contributor, department.Id);
        db.AddRange(organization, department, manager, designer, engineer);
        await db.SaveChangesAsync();
        var audit = new TestAuditEventWriter();
        var service = new CommunicationHubService(
            db, audit, new CSweet.Infrastructure.Core.ChatTurnService(db));

        var created = await service.CreateAsync(organization.Id, manager.Id,
            new CreateCommunicationChatRequest("product-launch", "Launch coordination", false, false,
                [], [department.Id], []));

        Assert.True(created.Succeeded);
        Assert.Equal(3, created.Chat!.Participants.Count);
        Assert.Contains(created.Chat.Participants, x => x.OrganizationUserId == designer.Id);
        var sent = await service.SendAsync(organization.Id, created.Chat.Id, designer.Id,
            new SendCommunicationMessageRequest("Design review is ready.", "design-review-ready"));
        var replay = await service.SendAsync(organization.Id, created.Chat.Id, designer.Id,
            new SendCommunicationMessageRequest("Design review is ready.", "design-review-ready"));
        Assert.NotNull(sent);
        Assert.Equal(sent!.Message.Id, replay!.Message.Id);
        var messages = await service.ListMessagesAsync(organization.Id, created.Chat.Id, engineer.Id);
        Assert.NotNull(messages);
        Assert.Single(messages);
        Assert.Equal("Drew", messages[0].SenderDisplayName);
        var messageAudit = Assert.Single((await db.AuditOutbox.ToListAsync())
            .Select(x => System.Text.Json.JsonSerializer.Deserialize<CSweet.Application.Setup.AuditEventWriteRequest>(x.RequestJson)!),
            x => x.EventType == "communication.message.sent");
        Assert.Equal(sent.Message.Id, messageAudit.EntityId);
        Assert.Equal(designer.Id, messageAudit.Actor?.OrganizationUserId);
        Assert.Contains(messageAudit.Employees!, x => x.EmployeeId == engineer.Id && x.Role == "Recipient");
        Assert.Contains("Design review is ready.", System.Text.Encoding.UTF8.GetString(messageAudit.Payload!.Value.Span));
    }

    [Theory]
    [InlineData("storyboard.pdf", "application/pdf", 4096L)]
    [InlineData("video.webm", "video/webm", 100L * 1024 * 1024)]
    [InlineData("captions.vtt", "text/vtt", 4096L)]
    public async Task AttachmentOnlyMessage_IsIdempotentAndRecoversSanitizedDescriptorFromChatRead(string name, string type, long size)
    {
        await using var db = CreateDb();
        var organization = Organization();
        var sender = User(organization.Id, "Sender", OrganizationPermissionLevel.Manager);
        var recipient = User(organization.Id, "Recipient", OrganizationPermissionLevel.Contributor);
        var asset = new MediaAsset
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, FileName = name,
            ContentType = type, SizeBytes = size, Sha256 = new string('b', 64),
            StorageKey = "private/storage-key-that-must-not-leak", CreatedAt = DateTimeOffset.UtcNow
        };
        db.AddRange(organization, sender, recipient, asset);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, sender.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [recipient.Id]))).Chat!;

        var first = await service.SendAsync(organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest(string.Empty, "attachment-only", null, [asset.Id]));
        var replay = await service.SendAsync(organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest(string.Empty, "attachment-only", null, [asset.Id]));
        db.ChangeTracker.Clear();
        var messages = await service.ListMessagesAsync(organization.Id, chat.Id, recipient.Id);

        Assert.NotNull(first);
        Assert.Equal(first!.Message.Id, replay!.Message.Id);
        var attachment = Assert.Single(Assert.Single(messages!).Attachments);
        Assert.Equal(name, attachment.FileName);
        Assert.Equal(asset.Sha256, attachment.Sha256);
        Assert.Equal(asset.Id, attachment.MediaAssetId);
        Assert.Equal(asset.Id, Assert.Single(first.Message.Attachments).MediaAssetId);
        var descriptor = System.Text.Json.JsonSerializer.Deserialize<CSweet.Agent.SDK.CommunicationAttachment>(
            System.Text.Json.JsonSerializer.Serialize(attachment));
        Assert.Equal(asset.Id, descriptor!.MediaAssetId);
        Assert.NotEqual(descriptor.Id, descriptor.MediaAssetId);
        Assert.DoesNotContain(asset.StorageKey, System.Text.Json.JsonSerializer.Serialize(attachment),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task GroupManagement_IsScopedAndArchivePreservesHistory()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var manager = User(organization.Id, "Manager", OrganizationPermissionLevel.Manager);
        var member = User(organization.Id, "Member", OrganizationPermissionLevel.Contributor);
        var outsider = User(organization.Id, "Outsider", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, manager, member, outsider);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var created = await service.CreateAsync(organization.Id, manager.Id,
            new CreateCommunicationChatRequest("operations", null, false, true, [member.Id]));
        await service.SendAsync(organization.Id, created.Chat!.Id, member.Id, new SendCommunicationMessageRequest("Status update"));

        Assert.Null(await service.ListMessagesAsync(organization.Id, created.Chat.Id, outsider.Id));
        var denied = await service.ArchiveAsync(organization.Id, created.Chat.Id, outsider.Id);
        Assert.False(denied.Succeeded);
        Assert.Equal("not_authorized", denied.ErrorCode);

        var archived = await service.ArchiveAsync(organization.Id, created.Chat.Id, manager.Id);
        Assert.True(archived.Succeeded);
        Assert.NotNull((await db.CoreConversations.SingleAsync()).ArchivedAt);
        Assert.Single(await db.CoreConversationMessages.ToListAsync());
    }

    [Fact]
    public async Task Contributor_CanStartDirectMessageButCannotCreateGroup()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var first = User(organization.Id, "First", OrganizationPermissionLevel.Contributor);
        var second = User(organization.Id, "Second", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var direct = await service.CreateAsync(organization.Id, first.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [second.Id]));
        var group = await service.CreateAsync(organization.Id, first.Id,
            new CreateCommunicationChatRequest("Unauthorized", null, false, false, [second.Id]));

        Assert.True(direct.Succeeded);
        Assert.Equal("Second", direct.Chat!.Title);
        Assert.False(group.Succeeded);
        Assert.Equal("not_authorized", group.ErrorCode);
    }

    [Fact]
    public async Task UnreadSummary_ExcludesOwnMessagesAndAdvancesOnlyThroughDisplayedSequence()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var first = User(organization.Id, "First", OrganizationPermissionLevel.Contributor);
        var second = User(organization.Id, "Second", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, first.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [second.Id]))).Chat!;
        var own = await service.SendAsync(organization.Id, chat.Id, first.Id, new("My message"));
        var received = await service.SendAsync(organization.Id, chat.Id, second.Id, new("Reply"));

        var unread = await service.GetUnreadSummaryAsync(organization.Id, first.Id);
        Assert.Equal(1, unread!.TotalUnreadCount);
        Assert.Equal(1, unread.ChatUnreadCounts[chat.Id]);

        var read = await service.MarkReadAsync(organization.Id, chat.Id, first.Id, received!.Message.Sequence);
        Assert.Equal(0, read!.TotalUnreadCount);
        Assert.True(own!.Message.Sequence < received.Message.Sequence);
        Assert.Contains(await db.CommunicationEventOutbox.ToListAsync(), x => x.EventType == CommunicationEvents.ReadUpdated);
    }

    [Fact]
    public async Task ProtectedAgentConversation_CannotBeModifiedOrArchived()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Programmer", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        var chat = new Conversation
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, InitiatedByOrganizationUserId = owner.Id,
            AgentOrganizationUserId = agent.Id, Kind = ConversationKind.DirectHumanAgent, IsPrivate = true,
            IsDeletionProtected = true, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        chat.Participants.Add(new() { Id = Guid.NewGuid(), OrganizationUserId = owner.Id, Role = ConversationParticipantRole.Coordinator, JoinedAt = DateTimeOffset.UtcNow });
        chat.Participants.Add(new() { Id = Guid.NewGuid(), OrganizationUserId = agent.Id, Role = ConversationParticipantRole.Member, JoinedAt = DateTimeOffset.UtcNow });
        db.AddRange(organization, owner, agent, chat);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var update = await service.UpdateAsync(organization.Id, chat.Id, owner.Id,
            new UpdateCommunicationChatRequest("Changed", null, true, [owner.Id, agent.Id]));
        var archive = await service.ArchiveAsync(organization.Id, chat.Id, owner.Id);

        Assert.Equal("protected_chat_immutable", update.ErrorCode);
        Assert.Equal("protected_chat_delete_denied", archive.ErrorCode);
        Assert.Null(chat.ArchivedAt);
    }

    [Fact]
    public async Task DirectHumanAgentMessage_QueuesDurableTurnAndReusesProtectedChat()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Operator", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        db.AddRange(organization, owner, agent);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var first = await service.CreateAsync(organization.Id, owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [agent.Id]));
        var second = await service.CreateAsync(organization.Id, owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [agent.Id]));
        var sent = await service.SendAsync(organization.Id, first.Chat!.Id, owner.Id,
            new SendCommunicationMessageRequest("Prepare the report.", "report-request"));

        Assert.Equal(first.Chat.Id, second.Chat!.Id);
        Assert.True((await db.CoreConversations.SingleAsync()).IsDeletionProtected);
        Assert.NotNull(sent?.Turn);
        Assert.Equal(owner.Id, sent!.Message.SenderOrganizationUserId);
        Assert.Equal(sent.Turn!.Id, sent.Message.ChatTurnId);
        Assert.Equal(ChatTurnStatus.Queued, (await db.ChatTurns.SingleAsync()).Status);
        Assert.Single(await db.CoreConversationMessages.ToListAsync());
    }

    [Fact]
    public async Task DirectAgentMessage_QueuesExactlyOneTurnForTheOtherAgentAndSupportsReverseDirection()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var architect = User(organization.Id, "Software Architect", OrganizationPermissionLevel.Contributor);
        architect.EmployeeType = EmployeeType.Agent;
        var productManager = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Manager);
        productManager.EmployeeType = EmployeeType.Agent;
        db.AddRange(organization, architect, productManager);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var chat = (await service.CreateAsync(
            organization.Id,
            architect.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [productManager.Id]))).Chat!;
        var first = await service.SendAsync(
            organization.Id,
            chat.Id,
            architect.Id,
            new SendCommunicationMessageRequest("Begin delivery planning.", "architect-kickoff"));
        var duplicate = await service.SendAsync(
            organization.Id,
            chat.Id,
            architect.Id,
            new SendCommunicationMessageRequest("Begin delivery planning.", "architect-kickoff"));

        Assert.NotNull(first?.Turn);
        Assert.Equal(productManager.Id, first!.Turn!.TargetAgentOrganizationUserId);
        Assert.Equal(first.Message.Id, duplicate!.Message.Id);
        Assert.Equal(first.Turn.Id, duplicate.Turn!.Id);
        var firstTurn = await db.ChatTurns.SingleAsync();
        firstTurn.Status = ChatTurnStatus.Completed;
        firstTurn.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var reverse = await service.SendAsync(
            organization.Id,
            chat.Id,
            productManager.Id,
            new SendCommunicationMessageRequest("Clarify the first increment.", "pm-clarification"));

        Assert.NotNull(reverse?.Turn);
        Assert.Equal(architect.Id, reverse!.Turn!.TargetAgentOrganizationUserId);
        Assert.Equal(2, await db.ChatTurns.CountAsync());
        Assert.Equal(2, await db.CoreConversationMessages.CountAsync());
    }

    [Fact]
    public async Task DirectAgentToHumanMessage_RemainsInformational()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var agent = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Manager);
        agent.EmployeeType = EmployeeType.Agent;
        var manager = User(organization.Id, "Manager", OrganizationPermissionLevel.Manager);
        db.AddRange(organization, agent, manager);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(
            organization.Id,
            agent.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [manager.Id]))).Chat!;

        var sent = await service.SendAsync(
            organization.Id,
            chat.Id,
            agent.Id,
            new SendCommunicationMessageRequest("A manager decision is required."));

        Assert.NotNull(sent);
        Assert.Null(sent!.Turn);
        Assert.Empty(await db.ChatTurns.ToListAsync());
    }

    [Fact]
    public async Task GroupMessage_WithAgentParticipant_DoesNotQueueTurn()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var manager = User(organization.Id, "Manager", OrganizationPermissionLevel.Manager);
        var agent = User(organization.Id, "Operator", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        db.AddRange(organization, manager, agent);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, manager.Id,
            new CreateCommunicationChatRequest("operations", null, false, false, [agent.Id]))).Chat!;

        var sent = await service.SendAsync(organization.Id, chat.Id, manager.Id,
            new SendCommunicationMessageRequest("Status update."));

        Assert.NotNull(sent);
        Assert.Null(sent!.Turn);
        Assert.Empty(await db.ChatTurns.ToListAsync());
    }

    [Fact]
    public async Task GetAsync_ReportsSuppressedAgentAsUnhealthy()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(),
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString("D"),
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        installation.Schedule = new AgentSchedule
        {
            Id = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            ActivationMode = ActivationMode.AlwaysOn,
            IsEnabled = true,
            ConsecutiveStartupFailures = 3,
            AutomaticStartSuppressedAt = DateTimeOffset.UtcNow
        };
        installation.PackageVersion = new AgentPackageVersion
        {
            Id = installation.PackageVersionId, Status = AgentPackageVersionStatus.Built
        };
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        runtime.TransitionTo(
            AgentRuntimeStatus.Failed,
            DateTimeOffset.UtcNow,
            "The authenticated guest broker protocol was rejected.");
        agent.AgentInstallationId = installation.Id;
        agent.AgentInstallation = installation;
        db.AddRange(organization, owner, agent, installation, runtime);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var direct = await service.CreateAsync(
            organization.Id,
            owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [agent.Id]));

        var directChat = Assert.IsType<CommunicationChatResponse>(direct.Chat);
        var hub = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id));

        var person = Assert.Single(hub.People, x => x.Id == agent.Id);
        Assert.Equal(CommunicationPresenceStatuses.Unhealthy, person.PresenceStatus);
        Assert.Contains("suppressed", person.PresenceDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("guest broker protocol", person.PresenceDetail, StringComparison.OrdinalIgnoreCase);
        var refreshedChat = Assert.Single(hub.Chats, x => x.Id == directChat.Id);
        var participant = Assert.Single(refreshedChat.Participants, x => x.OrganizationUserId == agent.Id);
        Assert.Equal(CommunicationPresenceStatuses.Unhealthy, participant.PresenceStatus);
        Assert.Contains("guest broker protocol", participant.PresenceDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(installation.Id, participant.AgentInstallationId);
        Assert.True(participant.CanRetryStartup);
    }

    [Theory]
    [InlineData(ActivationMode.AlwaysOn, CommunicationPresenceStatuses.Starting)]
    [InlineData(ActivationMode.OnDemand, CommunicationPresenceStatuses.ReadyOnDemand)]
    [InlineData(ActivationMode.Scheduled, CommunicationPresenceStatuses.Scheduled)]
    public async Task GetAsync_ReportsActivationModeWhenRuntimeDoesNotExist(
        ActivationMode activationMode,
        string expectedPresence)
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(),
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString("D"),
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            SetupState = PluginSetupState.Ready,
            ConfigurationSyncStatus = AgentConfigurationSyncStatus.PendingNextStart,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        installation.Schedule = new AgentSchedule
        {
            Id = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            ActivationMode = activationMode,
            NextTickAt = activationMode == ActivationMode.Scheduled
                ? DateTimeOffset.UtcNow.AddMinutes(5)
                : null,
            IsEnabled = true
        };
        agent.AgentInstallationId = installation.Id;
        agent.AgentInstallation = installation;
        db.AddRange(organization, owner, agent, installation);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var direct = await service.CreateAsync(
            organization.Id,
            owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [agent.Id]));

        var directChat = Assert.IsType<CommunicationChatResponse>(direct.Chat);
        var hub = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id));

        var person = Assert.Single(hub.People, x => x.Id == agent.Id);
        Assert.Equal(expectedPresence, person.PresenceStatus);
        Assert.False(string.IsNullOrWhiteSpace(person.PresenceDetail));
        var refreshedChat = Assert.Single(hub.Chats, x => x.Id == directChat.Id);
        var participant = Assert.Single(refreshedChat.Participants, x => x.OrganizationUserId == agent.Id);
        Assert.Equal(expectedPresence, participant.PresenceStatus);
    }

    [Fact]
    public async Task GetAsync_ReportsPendingOnDemandActivationWithDurableWorkAndCapacity()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Software QA", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(), InstallationKey = Guid.NewGuid(), PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString("D"), IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active, SetupState = PluginSetupState.Ready,
            ConfigurationSyncStatus = AgentConfigurationSyncStatus.Current,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        installation.Schedule = new AgentSchedule
        {
            Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            ActivationMode = ActivationMode.OnDemand, IsEnabled = true
        };
        agent.AgentInstallationId = installation.Id;
        agent.AgentInstallation = installation;
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow
        };
        runtime.TransitionTo(
            AgentRuntimeStatus.Queued,
            runtime.QueuedAt,
            "Waiting for isolated workload capacity.");
        var now = DateTimeOffset.UtcNow;
        db.AddRange(
            organization, owner, agent, installation, runtime,
            new AgentRuntimeGlobalSettings
            {
                Id = Guid.NewGuid(), GlobalMaxActiveWorkloads = 10,
                PerBusinessMaxActiveWorkloads = 5, UpdatedAt = now
            },
            new AgentWorkItem
            {
                Id = Guid.NewGuid(), OrganizationId = installation.BusinessId,
                AgentInstallationId = installation.Id, Kind = AgentWorkKind.Event,
                Name = "message.received", ProtectedPayload = [1], PayloadHash = "hash",
                CorrelationId = Guid.NewGuid().ToString("N"), IdempotencyKey = "pending-message",
                Status = AgentWorkStatus.Pending, AvailableAt = now, DeadlineAt = now.AddHours(1),
                CreatedAt = now
            });
        await db.SaveChangesAsync();

        var hub = Assert.IsType<CommunicationHubResponse>(
            await CreateService(db).GetAsync(organization.Id, owner.Id));
        var person = Assert.Single(hub.People, x => x.Id == agent.Id);

        Assert.Equal(CommunicationPresenceStatuses.PendingActivation, person.PresenceStatus);
        Assert.Contains("1 durable work", person.PresenceDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0/10 globally", person.PresenceDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0/5 for this business", person.PresenceDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAsync_ReportsRunningAgentAsAvailableWhileConfigurationRefreshes()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(),
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString("D"),
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            SetupState = PluginSetupState.Ready,
            ConfigurationSyncStatus = AgentConfigurationSyncStatus.Refreshing,
            DesiredConfigurationRevision = 2,
            AppliedConfigurationRevision = 1,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        installation.Schedule = new AgentSchedule
        {
            Id = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            ActivationMode = ActivationMode.AlwaysOn,
            IsEnabled = true
        };
        var runtime = new AgentRuntimeInstance
        {
            Id = Guid.NewGuid(),
            TickId = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            QueuedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(5)
        };
        runtime.TransitionTo(AgentRuntimeStatus.Starting, DateTimeOffset.UtcNow.AddMinutes(-1));
        runtime.TransitionTo(AgentRuntimeStatus.WaitingForMcpSession, DateTimeOffset.UtcNow.AddMinutes(-1));
        runtime.TransitionTo(AgentRuntimeStatus.Running, DateTimeOffset.UtcNow.AddMinutes(-1));
        agent.AgentInstallationId = installation.Id;
        agent.AgentInstallation = installation;
        db.AddRange(organization, owner, agent, installation, runtime);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        await service.CreateAsync(
            organization.Id,
            owner.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [agent.Id]));

        var hub = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id));

        var person = Assert.Single(hub.People, x => x.Id == agent.Id);
        Assert.Equal(CommunicationPresenceStatuses.Available, person.PresenceStatus);
        var chat = Assert.Single(hub.Chats, x => x.IsDirect);
        var participant = Assert.Single(chat.Participants, x => x.OrganizationUserId == agent.Id);
        Assert.Equal(CommunicationPresenceStatuses.Available, participant.PresenceStatus);
    }

    [Fact]
    public async Task GetAsync_ReconcilesMissingDirectConversationForExistingAgent()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        owner.ApplicationUserId = Guid.NewGuid();
        var agent = User(organization.Id, "Product Manager", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        agent.ReportsToOrganizationUserId = owner.Id;
        var installation = new AgentInstallation
        {
            Id = Guid.NewGuid(),
            InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(),
            BusinessId = organization.Id.ToString("D"),
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            SetupState = PluginSetupState.Ready,
            ConfigurationSyncStatus = AgentConfigurationSyncStatus.PendingNextStart,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        installation.Schedule = new AgentSchedule
        {
            Id = Guid.NewGuid(),
            AgentInstallationId = installation.Id,
            ActivationMode = ActivationMode.AlwaysOn,
            IsEnabled = true
        };
        agent.AgentInstallationId = installation.Id;
        agent.AgentInstallation = installation;
        db.AddRange(organization, owner, agent, installation);
        await db.SaveChangesAsync();
        var service = new CommunicationHubService(
            db,
            new TestAuditEventWriter(),
            new CSweet.Infrastructure.Core.ChatTurnService(db),
            onboarding: new AgentCommunicationOnboardingService(db));

        var hub = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id));

        Assert.Equal(owner.Id,
            Assert.Single(hub.People, person => person.Id == agent.Id).ReportsToOrganizationUserId);
        var chat = Assert.Single(hub.Chats, item => item.IsDirect);
        Assert.Equal("Product Manager", chat.Title);
        Assert.Equal(CommunicationPresenceStatuses.Starting,
            Assert.Single(chat.Participants, participant => participant.OrganizationUserId == agent.Id).PresenceStatus);
        Assert.Single(await db.CoreConversations.ToListAsync());
        Assert.Single(await db.AgentOnboardingEventOutbox.ToListAsync());
    }

    [Fact]
    public async Task HumanCanInspectAgentPerspective_WithoutGainingAgentMutationAuthority()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var owner = User(organization.Id, "Owner", OrganizationPermissionLevel.Owner);
        var productManager = User(
            organization.Id, "Product Manager", OrganizationPermissionLevel.Manager);
        productManager.EmployeeType = EmployeeType.Agent;
        var architect = User(
            organization.Id, "Software Architect", OrganizationPermissionLevel.Contributor);
        architect.EmployeeType = EmployeeType.Agent;
        var otherHuman = User(
            organization.Id, "Other Human", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, owner, productManager, architect, otherHuman);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var direct = await service.CreateAsync(
            organization.Id,
            productManager.Id,
            new CreateCommunicationChatRequest(
                null, null, true, true, [architect.Id]));
        await service.SendAsync(
            organization.Id,
            direct.Chat!.Id,
            productManager.Id,
            new SendCommunicationMessageRequest("Please review the delivery architecture."));
        await service.SendAsync(
            organization.Id,
            direct.Chat.Id,
            architect.Id,
            new SendCommunicationMessageRequest("Review complete."));

        var self = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id));
        var perspective = Assert.IsType<CommunicationHubResponse>(
            await service.GetAsync(organization.Id, owner.Id, productManager.Id));

        Assert.Empty(self.Chats);
        Assert.Equal(owner.Id, perspective.CurrentOrganizationUserId);
        Assert.Equal(productManager.Id, perspective.ViewedOrganizationUserId);
        Assert.True(perspective.IsReadOnlyPerspective);
        Assert.False(perspective.CanManageChats);
        var inspectedChat = Assert.Single(perspective.Chats);
        Assert.Equal("Software Architect", inspectedChat.Title);
        Assert.False(inspectedChat.CanManage);
        var messages = Assert.IsAssignableFrom<IReadOnlyList<CommunicationHubMessageResponse>>(
            await service.ListMessagesAsync(
                organization.Id,
                inspectedChat.Id,
                owner.Id,
                productManager.Id));
        Assert.Equal(2, messages.Count);

        Assert.Null(await service.ListMessagesAsync(
            organization.Id, inspectedChat.Id, owner.Id));
        Assert.Null(await service.GetAsync(
            organization.Id, owner.Id, otherHuman.Id));
        Assert.Null(await service.GetAsync(
            organization.Id, owner.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task StructuredMentionsPersistAndNotifyOnlyActiveParticipantsOncePerIdentity()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var sender = User(organization.Id, "Morgan", OrganizationPermissionLevel.Manager);
        var agent = User(organization.Id, "Henry", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        agent.AgentInstallationId = Guid.NewGuid();
        var human = User(organization.Id, "Harriet", OrganizationPermissionLevel.Contributor);
        var outsider = User(organization.Id, "Nora", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, sender, agent, human, outsider);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, sender.Id,
            new CreateCommunicationChatRequest("Mentions", null, false, false,
                [agent.Id, human.Id]))).Chat!;
        const string content = "Hi @Henry, please sync with @Harriet. FYI @Nora. Again @Henry.";
        var firstHenry = content.IndexOf("@Henry", StringComparison.Ordinal);
        var harriet = content.IndexOf("@Harriet", StringComparison.Ordinal);
        var nora = content.IndexOf("@Nora", StringComparison.Ordinal);
        var secondHenry = content.LastIndexOf("@Henry", StringComparison.Ordinal);

        await service.SendAsync(organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest(content, "mentions", [
                new(agent.Id, firstHenry, "@Henry".Length),
                new(human.Id, harriet, "@Harriet".Length),
                new(outsider.Id, nora, "@Nora".Length),
                new(agent.Id, secondHenry, "@Henry".Length)
            ]));

        Assert.Equal(4, await db.ConversationMessageMentions.CountAsync());
        var agentEvent = Assert.Single(await db.AgentPlatformEventOutbox.Where(x =>
            x.EventType == CommunicationEvents.MessageMentioned).ToListAsync());
        Assert.Equal(agent.AgentInstallationId, agentEvent.TargetInstallationId);
        var notification = Assert.Single(await db.UserNotifications.Where(x =>
            x.Category == "Mention").ToListAsync());
        Assert.Equal(human.Id, notification.RecipientOrganizationUserId);
        Assert.DoesNotContain(await db.UserNotifications.ToListAsync(), x =>
            x.RecipientOrganizationUserId == outsider.Id);
    }

    [Fact]
    public async Task StructuredMentionsRejectInvisibleOverlappingAndCrossOrganizationIdentities()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var otherOrganization = Organization();
        var sender = User(organization.Id, "Morgan", OrganizationPermissionLevel.Manager);
        var recipient = User(organization.Id, "Henry", OrganizationPermissionLevel.Contributor);
        var foreign = User(otherOrganization.Id, "Henry", OrganizationPermissionLevel.Contributor);
        db.AddRange(organization, otherOrganization, sender, recipient, foreign);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var chat = (await service.CreateAsync(organization.Id, sender.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [recipient.Id]))).Chat!;

        await Assert.ThrowsAsync<ArgumentException>(() => service.SendAsync(
            organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest("Hello Henry", null,
                [new(recipient.Id, 6, 5)])));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SendAsync(
            organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest("@Henry", null,
                [new(recipient.Id, 0, 6), new(recipient.Id, 1, 5)])));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SendAsync(
            organization.Id, chat.Id, sender.Id,
            new SendCommunicationMessageRequest("@Henry", null,
                [new(foreign.Id, 0, 6)])));
        Assert.Empty(await db.CoreConversationMessages.ToListAsync());
    }

    [Fact]
    public async Task DirectAgentChat_ReusesParticipantPairAcrossProjectsAndInitiators()
    {
        await using var db = CreateDb();
        var organization = Organization();
        var director = User(organization.Id, "Director", OrganizationPermissionLevel.Manager);
        var producer = User(organization.Id, "Producer", OrganizationPermissionLevel.Contributor);
        director.EmployeeType = producer.EmployeeType = EmployeeType.Agent;
        var team = new OrganizationTeam { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Game" };
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Game" };
        db.AddRange(organization, director, producer, team, project);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var intro = await service.CreateAsync(organization.Id, producer.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [director.Id]));
        var handoff = await service.CreateAsync(organization.Id, director.Id,
            new CreateCommunicationChatRequest(null, "Refine the project brief", true, true, [producer.Id],
                AudienceWorkstreamIds: [project.Id]) { WorkstreamId = project.Id, TeamId = team.Id });
        Assert.Equal(intro.Chat!.Id, handoff.Chat!.Id);
        Assert.Single(await db.CoreConversations.ToListAsync());
        Assert.Null(handoff.Chat.WorkstreamId);
        Assert.Null(handoff.Chat.TeamId);
    }
    [Fact]
    public async Task MergedChatAddress_ResolvesToCanonicalHistoryAndReadCursor()
    {
        await using var db = CreateDb();
        var org = Organization();
        var first = User(org.Id, "First", OrganizationPermissionLevel.Contributor);
        var second = User(org.Id, "Second", OrganizationPermissionLevel.Contributor);
        db.AddRange(org, first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var canonical = (await service.CreateAsync(org.Id, first.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [second.Id]))).Chat!;
        var alias = new Conversation { Id = Guid.NewGuid(), OrganizationId = org.Id, InitiatedByOrganizationUserId = second.Id,
            Kind = ConversationKind.DirectHumanAgent, ArchivedAt = DateTimeOffset.UtcNow, MergedIntoConversationId = canonical.Id };
        db.Add(alias);
        await db.SaveChangesAsync();
        var sent = await service.SendAsync(org.Id, alias.Id, first.Id, new SendCommunicationMessageRequest("Preserved thread", "aliased-send"));
        Assert.Equal(canonical.Id, sent!.Message.ChatId);
        Assert.True(await service.CanAccessChatAsync(org.Id, alias.Id, second.Id));
        var message = Assert.Single((await service.ListMessagesAsync(org.Id, alias.Id, second.Id))!);
        await service.MarkReadAsync(org.Id, alias.Id, second.Id, message.Sequence);
        var hub = await service.GetAsync(org.Id, second.Id);
        var chat = Assert.Single(hub!.Chats);
        Assert.Contains(alias.Id, chat.MergedConversationIds);
        Assert.Equal(0, chat.UnreadCount);
        Assert.Null(await service.ListMessagesAsync(org.Id, alias.Id, Guid.NewGuid()));
    }
    [Fact]
    public async Task ConcurrentReverseDirectChatRequests_ReturnOneConversationAcrossScopes()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new CSweetDbContext(options);
        var org = Organization();
        var first = User(org.Id, "Director", OrganizationPermissionLevel.Manager);
        var second = User(org.Id, "Producer", OrganizationPermissionLevel.Contributor);
        first.EmployeeType = second.EmployeeType = EmployeeType.Agent;
        db.AddRange(org, first, second);
        await db.SaveChangesAsync();
        var created = await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
        {
            await using var scopeDb = new CSweetDbContext(options);
            return await CreateService(scopeDb).CreateAsync(org.Id, i % 2 == 0 ? first.Id : second.Id,
                new CreateCommunicationChatRequest(null, null, true, true, [i % 2 == 0 ? second.Id : first.Id]));
        }));
        Assert.Single(created.Select(x => x.Chat!.Id).Distinct());
        var stored = await db.CoreConversations.SingleAsync();
        Assert.Equal(Conversation.ParticipantKey(first.Id, second.Id), stored.DirectParticipantKey);
    }

    [Fact]
    public async Task OnboardingReusesChatOriginallyOpenedByAgent()
    {
        await using var db = CreateDb();
        var org = Organization();
        var owner = User(org.Id, "Owner", OrganizationPermissionLevel.Owner);
        var agent = User(org.Id, "Producer", OrganizationPermissionLevel.Contributor);
        agent.EmployeeType = EmployeeType.Agent;
        agent.AgentInstallationId = Guid.NewGuid();
        db.AddRange(org, owner, agent);
        await db.SaveChangesAsync();
        var chat = (await CreateService(db).CreateAsync(org.Id, agent.Id,
            new CreateCommunicationChatRequest(null, null, true, true, [owner.Id]))).Chat!;
        var onboarding = await new AgentCommunicationOnboardingService(db).EnsureAsync(org.Id, agent);
        await db.SaveChangesAsync();
        Assert.True(onboarding.Succeeded);
        Assert.Equal(chat.Id, onboarding.ConversationId);
        Assert.Single(await db.CoreConversations.ToListAsync());
    }
    private static Organization Organization() => new() { Id = Guid.NewGuid(), Name = "Example",
        Status = OrganizationStatus.Active, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
    private static OrganizationUser User(Guid organizationId, string name, OrganizationPermissionLevel permission, Guid? roleId = null) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = organizationId, DisplayName = name, RoleId = roleId,
        EmployeeType = EmployeeType.Human, PermissionLevel = permission, IsActive = true, CreatedAt = DateTimeOffset.UtcNow
    };
    private static CSweetDbContext CreateDb() => new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static CommunicationHubService CreateService(CSweetDbContext db) =>
        new(db, new TestAuditEventWriter(), new CSweet.Infrastructure.Core.ChatTurnService(db));
}
