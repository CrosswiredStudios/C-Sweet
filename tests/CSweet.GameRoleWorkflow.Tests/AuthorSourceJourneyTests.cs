extern alias Designer;

using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UnitTests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;
using GameDesigner = Designer::CSweet.Agent.GameDesigner.VideoGameDesignerAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed class AuthorSourceJourneyTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("retained")]
    [InlineData("fresh")]
    [InlineData("development")]
    [InlineData("unrelated-denial")]
    [InlineData("wrong-operation")]
    [InlineData("unverified")]
    [InlineData("ambiguous")]
    [InlineData("removed-participant")]
    [InlineData("changed-planning")]
    [InlineData("changed-content")]
    [InlineData("budget-exhausted")]
    [InlineData("paused")]
    [InlineData("changed-assignment")]
    public async Task AuthorSource_access_follows_the_lease_and_recovers_the_original_stage_once(string scenario)
    {
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(true,
            new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        await f.Seed();
        var db = f.Db;
        var key = scenario == "development" ? "development" : "specialist-execution";
        var now = DateTimeOffset.UtcNow;
        var installation = Guid.NewGuid();
        f.Author.EmployeeType = EmployeeType.Agent;
        f.Author.AgentInstallationId = installation;
        var instance = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(),
            AgentInstallationId = installation, QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(30) };
        db.AddRange(instance, new AgentInstallation { Id = installation, BusinessId = f.Org.ToString(), IsEnabled = true,
            InstallationKey = Guid.NewGuid(), RevisionStatus = PluginRevisionStatus.Active, SetupState = PluginSetupState.Ready,
            Grant = new() { Id = Guid.NewGuid(), AgentInstallationId = installation, ProvidedCapabilitiesJson = """["work.execution.run"]""",
                RequiredCapabilitiesJson = """["artifact.read","artifact.create","work.item.read"]""" },
            PackageVersion = new() { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } });
        db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
            WorkstreamId = f.Project, TeamId = f.Board.TeamId!.Value, StartsAt = now });
        db.ScopedActionGrants.AddRange(new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = installation, ScopeKind = GrantScopeKind.Board,
            ScopeId = f.Board.Id, Action = "work.item.read" }, new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org,
            SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = installation, ScopeKind = GrantScopeKind.Organization,
            Action = "artifact.create" });
        var author = await db.WorkItemStageAssignments.SingleAsync(x => x.WorkItemId == f.Task.Id && x.StageKey == "development");
        author.StageKey = key;
        author.PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation;
        author.AgentInstallationId = installation;
        author.RequirementsJson = JsonSerializer.Serialize(new W.WorkAssignmentRequirements("game-designer", [], [], ["work.execution.run"]), Json);
        author.SelectionEvidenceJson = JsonSerializer.Serialize(new W.WorkAssignmentSelectionEvidence(installation, 1,
            new string('a', 64), [], new string('b', 64), now), Json);
        var package = new ArtifactPackage { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            TeamId = f.Board.TeamId, AcceptedAt = now, Status = ArtifactDocumentStatus.Approved };
        var pins = new List<W.ArtifactPackageMemberDigest>();
        foreach (var type in new[] { "plan", "sources" })
        {
            var pin = Guid.NewGuid();
            var draft = Guid.NewGuid();
            var doc = Guid.NewGuid();
            var content = "Approved " + type;
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
            db.CoreArtifacts.Add(new() { Id = doc, OrganizationId = f.Org, WorkstreamId = f.Project, TeamId = f.Board.TeamId,
                DocumentType = type, Title = type, LatestRevisionId = draft, AcceptedRevisionId = pin,
                Revisions = [new() { Id = pin, OrganizationId = f.Org, Content = content, ContentSha256 = hash, Status = ArtifactRevisionStatus.Accepted },
                    new() { Id = draft, OrganizationId = f.Org, Content = "Confidential draft" }] });
            package.Members.Add(new() { Id = Guid.NewGuid(), ArtifactId = doc, AcceptedRevisionId = pin, RequiredDocumentType = type, Position = pins.Count });
            pins.Add(new(doc, pin, type, hash));
        }
        db.ArtifactPackages.Add(package);
        var planning = new W.WorkItemPlanningSpecification(["Describe the launch rule"], ["Rule is explicit"]) {
            DelegationRecommendations = [new(key, "game-designer", ["work.execution.run"], null, true, "Game rules")],
            ArtifactPackageDigest = new(package.Id, 1, W.ArtifactPackageDigestCalculator.Calculate(package.Id, 1, pins), now, pins)
        };
        f.Task.PlanningSpecificationJson = JsonSerializer.Serialize(planning, Json);
        f.Task.Identifier = "GAME-9";
        f.Task.AssignmentRevision = 1;
        await db.SaveChangesAsync();
        await f.Activate(await f.Configure());

        var sprint = new WorkSprint { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, StartedAt = now, Status = WorkSprintStatus.Active };
        f.Task.SprintId = sprint.Id;
        var policy = new WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            Stages = [new() { Id = Guid.NewGuid(), Key = key, Type = WorkOrchestrationStageType.AgentExecution,
                MaximumAttempts = scenario == "budget-exhausted" ? 1 : 3, TimeoutSeconds = 600 },
                new() { Id = Guid.NewGuid(), Key = "quality", Type = WorkOrchestrationStageType.MemberExecution }],
            Transitions = [new() { Id = Guid.NewGuid(), FromStageKey = key, ToStageKey = "quality", OutcomeCode = "completed" }] };
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = key, StageType = WorkOrchestrationStageType.AgentExecution,
            Status = WorkStageExecutionStatus.Pending, OrganizationUserId = f.Author.Id, AgentInstallationId = installation,
            PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation };
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, SprintId = sprint.Id,
            Status = WorkSprintExecutionStatus.Active, PolicyRevisionId = policy.Id, StartedByOrganizationUserId = f.Manager.Id,
            AssignmentSnapshotJson = JsonSerializer.Serialize(await db.WorkItemStageAssignments.Where(a => a.WorkItemId == f.Task.Id)
                .Select(a => new { a.WorkItemId, a.StageKey, a.PrincipalKind, a.OrganizationUserId, a.AgentInstallationId, a.RequirementsJson, a.SelectionEvidenceJson }).ToListAsync(), Json),
            Items = [new() { Id = Guid.NewGuid(), WorkItemId = f.Task.Id, CurrentStageKey = key, Status = WorkItemExecutionStatus.Pending,
                ItemIdentifier = f.Task.Identifier, Stages = [stage] }] };
        db.AddRange(sprint, policy, run);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        string? originalRead = null;
        var wake = new WorkDispatchRecoveryTests.Runtime(db);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(), AgentInstallationId = installation,
            RuntimeInstanceId = instance.Id, TickId = instance.TickId };
        async Task Pulse()
        {
            db.ChangeTracker.Clear();
            await new WorkOrchestrator(db, inbox, null!, wake, [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance).PulseAsync();
            db.ChangeTracker.Clear();
        }
        await Pulse();
        var first = await inbox.ClaimAsync(session, default);
        var initial = await db.WorkStageExecutions.SingleAsync(x => x.Id == stage.Id);
        Assert.True(first != null, $"Initial assignment {initial.Status}, {initial.LastOutcomeCode}, {initial.LastError}");
        var firstAssignment = first.Payload.Deserialize<W.WorkExecutionAssignment>(Json)!;
        Assert.Equal(stage.Id, firstAssignment.StageExecutionId);
        var legacy = scenario is not ("fresh" or "development");
        if (scenario == "removed-participant")
        {
            (await db.ProjectParticipants.SingleAsync(p => p.WorkstreamId == f.Project && p.OrganizationUserId == f.Author.Id))
                .RemovedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        var runtime = new Sdk.AgentTestRuntime();
        _ = new OperatingStateFixture(runtime);
        var audit = new TestAuditEventWriter();
        var broker = new ArtifactCapabilityHandler(db, null!, audit, TimeProvider.System);
        var brokerSession = new AgentSession(session.Id.ToString(), "designer", installation.ToString(), f.Org.ToString(),
            instance.Id.ToString(), instance.TickId.ToString(), new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(),
                new HashSet<string> { Sdk.PlatformCapabilities.ArtifactRead, Sdk.PlatformCapabilities.ArtifactCreate, Sdk.PlatformCapabilities.ArtifactSubmit }, 1));
        var reads = new List<Guid>();
        foreach (var capability in brokerSession.Grant.RequestedCapabilities)
            runtime.RegisterCapability<JsonElement, JsonElement>(capability, async (args, ct) =>
            {
                if (legacy && scenario != "removed-participant" && capability == Sdk.PlatformCapabilities.ArtifactRead)
                {
                    // The retained broker response had no target, but the audit ledger did.
                    if (scenario == "ambiguous")
                        db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = "artifact.access.denied",
                            Outcome = "Denied", EntityType = "Artifact", ActorInstallationId = installation, ActorOrganizationUserId = f.Author.Id,
                            EntityId = pins[1].ArtifactId, OccurredAt = DateTimeOffset.UtcNow, IdentityVerified = true,
                            MetadataJson = """{"action":"artifact.read"}""" });
                    db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = "artifact.access.denied",
                        Outcome = "Denied", EntityType = "Artifact", ActorInstallationId = installation, ActorOrganizationUserId = f.Author.Id,
                        EntityId = scenario == "unrelated-denial" ? Guid.NewGuid() : args.GetProperty("artifactId").GetGuid(),
                        OccurredAt = DateTimeOffset.UtcNow, IdentityVerified = scenario != "unverified",
                        MetadataJson = scenario == "wrong-operation" ? """{"action":"artifact.revise"}""" : """{"action":"artifact.read"}""" });
                    await db.SaveChangesAsync(ct);
                    throw new InvalidOperationException(WorkOrchestrator.LegacyDocumentDenial);
                }
                await foreach (var response in broker.HandleAsync(brokerSession, new() { RequestId = "document", Capability = capability,
                    Payload = JsonPayload.FromUtf8(args.GetRawText()) }, ct))
                {
                    if (scenario == "removed-participant" && !response.Succeeded)
                    {
                        var denial = Assert.Single(audit.Events, e => e.EventType == "artifact.access.denied");
                        db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = denial.EventType,
                            Outcome = denial.Outcome, EntityType = denial.EntityType, ActorInstallationId = installation,
                            ActorOrganizationUserId = f.Author.Id, EntityId = denial.EntityId, OccurredAt = DateTimeOffset.UtcNow,
                            IdentityVerified = true, MetadataJson = denial.MetadataJson });
                        await db.SaveChangesAsync(ct);
                        throw new InvalidOperationException(response.Payload.ToElement().GetRawText());
                    }
                    Assert.True(response.Succeeded, response.Error);
                    var result = response.Payload.ToElement();
                    if (capability == Sdk.PlatformCapabilities.ArtifactRead)
                        reads.Add(Assert.Single(result.GetProperty("revisions").EnumerateArray()).GetProperty("id").GetGuid());
                    return result;
                }
                throw new InvalidOperationException();
            });
        runtime.RegisterCapability<W.CommentOnWorkItemRequest, W.WorkItemComment>(W.WorkManagementCapabilityNames.ItemComment,
            (comment, _) => Task.FromResult(new W.WorkItemComment(Guid.NewGuid(), f.Task.Id, "AgentInstallation",
                installation, "Designer", comment.Body, 1, now, null)));
        runtime.RegisterCapability<JsonElement, object>(Sdk.PlatformCapabilities.LlmChatStream, (input, _) =>
        {
            Assert.Contains("Approved plan", input.GetRawText());
            Assert.Contains("Approved sources", input.GetRawText());
            Assert.DoesNotContain("Confidential draft", input.GetRawText());
            return Task.FromResult<object>(new { text = "Space launches the ball from the serve state.", role = "assistant" });
        });

        async Task<JsonElement> Deliver(ClaimedAgentWork work)
        {
            var host = new AgentTestHost(new GameDesigner(), runtime, businessId: f.Org.ToString(), installationId: installation.ToString());
            var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid()),
                ["llmModel"] = JsonSerializer.SerializeToElement("scripted") };
            var configured = await host.ApplyConfigurationAsync(new(installation, "1.0", settings, settings.Keys.ToArray(), 1, "fixture"));
            Assert.True(configured.Succeeded, configured.Error);
            var result = await host.ExecuteCapabilityAsync(work.Name, work.Payload);
            Assert.True(result.Succeeded, result.Error);
            return result.Value!.Value;
        }

        var claim = first;
        var investigation = Guid.NewGuid();
        var review = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var supervisor = Guid.NewGuid();
        var todos = new PersonalTodoService(db, TimeProvider.System);
        if (legacy)
        {
            var blocked = await Deliver(first);
            var summary = blocked.Deserialize<W.WorkExecutionOutcomeV1>(Json)!.Summary;
            if (scenario == "removed-participant") Assert.Contains(pins[0].ArtifactId.ToString(), summary);
            else Assert.Equal(WorkOrchestrator.LegacyDocumentDenial, summary);
            await inbox.CompleteAsync(session, first.WorkId, first.Attempt, first.LeaseToken, new(true, blocked, null), default);
            await Pulse();
            Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.FindAsync(f.Task.Id))!.Status);
            if (scenario is "retained" or "removed-participant")
            {
                var owner = await db.CoreOrganizationUsers.SingleAsync(u => u.Id == f.Manager.Id);
                var director = await db.CoreOrganizationUsers.SingleAsync(u => u.Id == f.Technical.Id);
                owner.ReportsToOrganizationUserId = director.Id;
                owner.EmployeeType = director.EmployeeType = EmployeeType.Agent;
                owner.AgentInstallationId = manager;
                director.AgentInstallationId = supervisor;
                var decision = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = f.Org,
                    WorkstreamId = f.Project, RequestedByInstallationId = manager, RequestedByOrganizationUserId = owner.Id,
                    Status = "Decided", DecidedByOrganizationUserId = director.Id, UpdatedAt = DateTimeOffset.UtcNow,
                    TypeDataJson = JsonSerializer.Serialize(new { contract = Sdk.RequirementDecisions.Contract,
                        facts = new { boardId = f.Board.Id, workItemId = f.Task.Id, stageId = stage.Id, latestOutcome = blocked } }, Json) };
                db.WorkstreamDecisions.Add(decision);
                await db.SaveChangesAsync();
                await todos.EnsureBoardAsync(f.Org, owner.Id);
                await todos.EnsureBoardAsync(f.Org, director.Id);
                var correlation = $"manager-work-recovery:{investigation:N}:3";
                async Task AddBlocked(Guid id, OrganizationUser agent, W.PersonalTodoWorkContext context, string? route)
                {
                    var board = await db.WorkBoards.Include(b => b.Columns).SingleAsync(b => b.OwnerOrganizationUserId == agent.Id);
                    db.CoreWorkTasks.Add(new() { Id = id, OrganizationId = f.Org, BoardId = board.Id,
                        BoardColumnId = board.Columns.Single(c => c.Category == WorkBoardColumnCategory.Blocked).Id,
                        AssignedEmployeeId = agent.Id, CreatedByOrganizationUserId = agent.Id, AssignedAgentInstallationId = agent.AgentInstallationId,
                        CreationIdempotencyKey = route ?? $"requirement-action:v1:{id:N}", CorrelationId = route, Revision = 3,
                        CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Status = WorkTaskStatus.Blocked,
                        BlockReason = route == null ? "This Producer personal commitment has no supported authoritative correlation." : "Unknown operation",
                        PersonalWorkContextJson = JsonSerializer.Serialize(context, Json) });
                }
                await AddBlocked(investigation, owner, new(f.Project, f.Board.TeamId, f.Board.Id, f.Task.Id, sprint.Id,
                    DecisionId: decision.Id), null);
                await AddBlocked(review, director, new(f.Project, f.Board.TeamId, WorkItemId: investigation, SourceFingerprint: correlation), correlation);
            }
            if (scenario == "paused") (await db.WorkSprintExecutions.FindAsync(run.Id))!.Status = WorkSprintExecutionStatus.Paused;
            if (scenario == "changed-assignment") (await db.CoreWorkTasks.FindAsync(f.Task.Id))!.AssignmentRevision++;
            if (scenario == "changed-planning") (await db.CoreWorkTasks.FindAsync(f.Task.Id))!.PlanningRevision++;
            if (scenario == "changed-content") (await db.ArtifactRevisions.FindAsync(pins[0].AcceptedRevisionId))!.Content = "Other";
            await db.SaveChangesAsync();
            legacy = false;
            await Pulse();
            await Pulse();
            if (scenario != "retained")
            {
                Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.FindAsync(f.Task.Id))!.Status);
                Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
                Assert.False(await db.WorkOrchestrationEvents.AnyAsync(e => e.EventType == WorkOrchestrator.AuthorSourceRecovery));
                if (scenario == "removed-participant")
                {
                    var denied = await new WorkRecoveryService(db, todos, null!, null!).ReadAsync(f.Org,
                        new(f.Technical.Id, supervisor), new(investigation), default);
                    Assert.False(denied.CanResume);
                    Assert.Equal(W.WorkOperationFacts.Stopped, denied.Operation!.State);
                    Assert.Null(denied.Operation.ReceiptId);
                    Assert.Equal(Sdk.PlatformCapabilities.ArtifactRead, denied.FailedCapability);
                    Assert.Contains(pins[0].ArtifactId.ToString(), denied.Explanation);
                    await todos.ReconcileAsync();
                    Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.FindAsync(investigation))!.Status);
                    Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.FindAsync(review))!.Status);
                }
                return;
            }
            var recovery = await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == WorkOrchestrator.AuthorSourceRecovery);
            Assert.Equal(firstAssignment.AttemptId, recovery.AttemptId);
            var message = await db.WorkItemComments.SingleAsync(c => c.IdempotencyKey == recovery.IdempotencyKey);
            Assert.Contains(pins[0].ArtifactId.ToString(), message.Body);
            Assert.Contains("artifact.read", message.Body);
            var facts = await new WorkRecoveryService(db, todos, null!, null!).ReadAsync(f.Org,
                new(f.Technical.Id, supervisor), new(investigation), default);
            Assert.False(facts.CanResume);
            Assert.Equal(W.WorkOperationFacts.Waiting, facts.Operation!.State);
            Assert.Equal(recovery.Id, facts.Operation.ProviderOperationId);
            Assert.Null(facts.Operation.ReceiptId);
            originalRead = facts.Operation.OperationKey;
            Assert.Equal(Sdk.PlatformCapabilities.ArtifactRead, facts.FailedCapability);
            Assert.Contains(pins[0].ArtifactId.ToString(), facts.Explanation);
            claim = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
            Assert.NotEqual(first.WorkId, claim.WorkId);
        }
        var assignment = claim.Payload.Deserialize<W.WorkExecutionAssignment>(Json)!;
        Assert.Equal(stage.Id, assignment.StageExecutionId);
        Assert.Equal(installation, assignment.AgentInstallationId);
        Assert.Equal(f.Task.Id, assignment.ItemId);
        Assert.Equal(scenario == "retained" ? 2 : 1, assignment.Attempt);
        Assert.Equal(assignment.Attempt, wake.Wakes);
        Assert.True(await db.AgentWorkAttempts.AnyAsync(a => a.AgentWorkItemId == claim.WorkId && a.RuntimeInstanceId == instance.Id && a.FinishedAt == null));
        async Task<Guid?> Pin(Guid runtimeId, DateTimeOffset at) => await WorkOrchestrator.AssignedPrerequisiteAsync(
            db, f.Org, f.Author.Id, installation, pins[0].ArtifactId, at, default, runtimeId);
        Assert.Null(await Pin(Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Null(await Pin(instance.Id, claim.LeaseExpiresAt));
        var result = await Deliver(claim);
        var outcome = result.Deserialize<W.WorkExecutionOutcomeV1>(Json)!;
        Assert.True(outcome.OutcomeCode == "completed", outcome.Summary);
        Assert.True(W.WorkArtifactDelivery.TryRead(outcome.Output, out var delivered));
        db.ChangeTracker.Clear();
        var replay = (await Deliver(claim)).Deserialize<W.WorkExecutionOutcomeV1>(Json)!;
        Assert.True(W.WorkArtifactDelivery.TryRead(replay.Output, out var duplicate));
        Assert.Equal(delivered.RevisionId, duplicate.RevisionId);
        Assert.Equal(pins.Select(p => p.AcceptedRevisionId), reads);
        var submitted = await db.CoreArtifacts.SingleAsync(d => d.OriginWorkItemId == f.Task.Id);
        Assert.Equal(delivered.RevisionId, submitted.SubmittedRevisionId);
        Assert.False(await db.ScopedActionGrants.AnyAsync(g => g.Action == "artifact.read" && g.ScopeId != submitted.Id));
        await inbox.CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, result, null), default);
        await Pulse();
        Assert.Null(await Pin(instance.Id, DateTimeOffset.UtcNow));
        var deniedCount = 0;
        await foreach (var denied in broker.HandleAsync(brokerSession, new() { RequestId = "after-lease",
            Capability = Sdk.PlatformCapabilities.ArtifactRead,
            Payload = JsonPayload.FromUtf8(JsonSerializer.Serialize(new { artifactId = pins[0].ArtifactId }, Json)) }, default))
        {
            deniedCount++;
            Assert.False(denied.Succeeded);
            Assert.Contains("Denied", denied.Error);
            Assert.Contains("artifact.read", denied.Error);
            Assert.Contains(pins[0].ArtifactId.ToString(), denied.Error);
            Assert.DoesNotContain(pins[0].AcceptedRevisionId.ToString(), denied.Error);
            Assert.DoesNotContain("Confidential draft", denied.Error);
            Assert.DoesNotContain("Approved plan", denied.Error);
        }
        Assert.Equal(1, deniedCount);
        Assert.Equal("quality", (await db.WorkItemExecutions.SingleAsync()).CurrentStageKey);
        Assert.Single(await db.WorkStageExecutions.Where(s => s.StageKey == "quality").ToListAsync());
        Assert.Equal(assignment.Attempt, await db.WorkExecutionAttempts.CountAsync());
        if (scenario == "retained")
        {
            await todos.ReconcileAsync();
            Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.FindAsync(investigation))!.Status);
            // Materialize the actual broker event in the test ledger, as the production audit writer does.
            var read = audit.Events.Single(e => e.EventType == "artifact.read" && e.EntityId == pins[0].ArtifactId);
            Assert.Contains("assigned-delivery-input", read.MetadataJson);
            db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EntityId = read.EntityId,
                EventType = read.EventType, Outcome = read.Outcome, MetadataJson = read.MetadataJson, EntityType = read.EntityType, IdentityVerified = true,
                ActorInstallationId = installation, ActorOrganizationUserId = f.Author.Id,
                OccurredAt = (await db.WorkExecutionAttempts.SingleAsync(a => a.Id == assignment.AttemptId)).StartedAt!.Value.AddTicks(1) });
            await db.SaveChangesAsync();
            var verified = await new WorkRecoveryService(db, todos, null!, null!).ReadAsync(f.Org,
                new(f.Technical.Id, supervisor), new(investigation), default);
            Assert.Equal(W.WorkOperationFacts.Confirmed, verified.Operation!.State);
            Assert.Equal(originalRead, verified.Operation.OperationKey);
            Assert.NotNull(verified.Operation.ReceiptId);
            Assert.False(verified.CanResume);
            for (var pass = 0; pass < 3; pass++)
            {
                db.ChangeTracker.Clear();
                await new PersonalTodoService(db, TimeProvider.System).ReconcileAsync();
            }
            Assert.Equal(WorkTaskStatus.Cancelled, (await db.CoreWorkTasks.FindAsync(investigation))!.Status);
            Assert.Equal(WorkTaskStatus.Ready, (await db.CoreWorkTasks.FindAsync(review))!.Status);
            Assert.Single(await db.WorkItemActivities.Where(a => a.WorkItemId == investigation &&
                a.EventType == "work.investigation.superseded").ToListAsync());
            Assert.Single(await db.AgentPlatformEventOutbox.Where(e => e.IdempotencyKey.StartsWith($"personal-todo-available:{review:N}:")).ToListAsync());
        }
    }
}
