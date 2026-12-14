using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using Sdk = CSweet.Agent.SDK;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Fixture = CSweet.UnitTests.HierarchicalDeliveryServiceTests.Fixture;
using Stage = CSweet.Domain.WorkManagement.WorkStageExecution;

namespace CSweet.UnitTests;

public sealed class ArtifactReviewReworkTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("development", false)]
    [InlineData("development", true)]
    [InlineData("specialist-execution", false)]
    [InlineData("specialist-execution", true)]
    public void DispatchBindsOnlyCurrentAuthorDespiteShuffledCyclesAndAttempts(string authorKey, bool reverse)
    {
        var item = Item();
        var old = Author(authorKey, 0); var current = Author(authorKey, 1);
        current.Attempts.Add(new() { Id = Guid.NewGuid(), Attempt = 1, Status = WorkExecutionAttemptStatus.Failed });
        item.Stages = reverse ? [current, old] : [old, current];
        var qa = new Stage { StageKey = "quality", Traversal = 1, ItemExecution = item };
        var expected = current.Attempts.Single(x => x.Attempt == 2);
        Assert.Equal(expected.Id, Assert.Single(WorkOrchestrator.AssignmentOutcomes(qa)).AttemptId);
        current.Attempts = current.Attempts.Reverse().ToList();
        Assert.Equal(expected.Id, Assert.Single(WorkOrchestrator.AssignmentOutcomes(qa)).AttemptId);
    }

    [Theory]
    [InlineData(WorkExecutionAttemptStatus.Pending)]
    [InlineData(WorkExecutionAttemptStatus.Running)]
    [InlineData(WorkExecutionAttemptStatus.Failed)]
    [InlineData(WorkExecutionAttemptStatus.Cancelled)]
    [InlineData(WorkExecutionAttemptStatus.Completed)]
    public void DispatchNeverFallsBackFromAnUndeliveredLatestAttempt(WorkExecutionAttemptStatus status)
    {
        var item = Item(); var author = Author("specialist-execution", 1); item.Stages.Add(author);
        author.Attempts.Add(new() { Id = Guid.NewGuid(), Attempt = 3, Status = status });
        Assert.Throws<InvalidOperationException>(() => WorkOrchestrator.AssignmentOutcomes(
            new() { StageKey = "quality", Traversal = 1, ItemExecution = item }));
    }

    [Theory]
    [InlineData("development")]
    [InlineData("specialist-execution")]
    public async Task FreshClaimPreservesCurrentGrantAndRevokesOldCycleGrant(string authorKey)
    {
        await using var f = await Fixture.Create(true);
        var plan = await f.Configure(); await f.Activate(plan);
        var now = DateTimeOffset.UtcNow;
        var policy = new CSweet.Domain.WorkManagement.WorkOrchestrationPolicyRevision
        { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
          Stages = [new() { Id = Guid.NewGuid(), Key = "quality", Type = WorkOrchestrationStageType.AgentExecution }] };
        var execution = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = f.Org,
            BoardId = f.Board.Id, PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active };
        var item = Item(); item.Id = Guid.NewGuid(); item.WorkItem = f.Task; item.WorkItemId = f.Task.Id;
        item.SprintExecution = execution; item.SprintExecutionId = execution.Id;
        var installation = Guid.NewGuid();
        var old = Author(authorKey, 0); var author = Author(authorKey, 1);
        author.OrganizationUserId = f.Author.Id;
        var qa = new Stage { Id = Guid.NewGuid(), StageKey = "quality", Traversal = 1, OrganizationUserId = f.Qa.Id,
            AgentInstallationId = installation, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
            StageType = WorkOrchestrationStageType.AgentExecution, Status = WorkStageExecutionStatus.Dispatching };
        item.Stages = [qa, old, author]; execution.Items.Add(item);
        var output = JsonSerializer.Deserialize<WorkExecutionOutcomeV1>(author.Attempts.Single().ResultJson!, Json)!;
        Assert.True(WorkArtifactDelivery.TryRead(output.Output, out var reference));
        f.Db.CoreArtifacts.Add(new() { Id = reference.ArtifactId, OrganizationId = f.Org, OriginWorkItemId = f.Task.Id,
            CreatedByOrganizationUserId = f.Author.Id, Title = "Current replacement" });
        f.Db.ArtifactRevisions.Add(new() { Id = reference.RevisionId, ArtifactId = reference.ArtifactId,
            OrganizationId = f.Org, CreatedByOrganizationUserId = f.Author.Id, ContentSha256 = reference.Sha256 });
        var work = new AgentWorkItem { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(), AgentInstallationId = installation,
            SourceType = "WorkStageExecution", SourceId = qa.Id.ToString() };
        qa.Attempts.Add(new() { Id = Guid.NewGuid(), AgentWorkItemId = work.Id, Status = WorkExecutionAttemptStatus.Pending, Attempt = 1 });
        var oldQa = new Stage { Id = Guid.NewGuid(), StageKey = "quality", Traversal = 0, Status = WorkStageExecutionStatus.Completed };
        item.Stages.Add(oldQa);
        var currentGrant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation, Action = "artifact.read", ScopeKind = GrantScopeKind.Artifact, ScopeId = reference.ArtifactId,
            GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity, GrantedBySubjectId = qa.Id, GrantedAt = now, ExpiresAt = now.AddHours(1) };
        var oldGrant = new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation, Action = "artifact.read", ScopeKind = GrantScopeKind.Artifact, ScopeId = Guid.NewGuid(),
            GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity, GrantedBySubjectId = oldQa.Id, GrantedAt = now, ExpiresAt = now.AddHours(1) };
        f.Db.AddRange(policy, execution, work, currentGrant, oldGrant); await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear(); // Actual inbox claim starts without the producer navigation graph.
        await WorkOrchestrationBoardState.RecordClaimAsync(f.Db, work, now.AddSeconds(1), default);
        Assert.Null((await f.Db.ScopedActionGrants.SingleAsync(x => x.Id == currentGrant.Id)).RevokedAt);
        Assert.NotNull((await f.Db.ScopedActionGrants.SingleAsync(x => x.Id == oldGrant.Id)).RevokedAt);
        Assert.Equal(WorkStageExecutionStatus.Running, (await f.Db.WorkStageExecutions.FindAsync(qa.Id))!.Status);
        f.Db.ChangeTracker.Clear();
        await WorkOrchestrationBoardState.RecordClaimAsync(f.Db, work, now.AddSeconds(2), default);
        Assert.Single(await f.Db.ScopedActionGrants.Where(x => x.GrantedBySubjectId == qa.Id && x.RevokedAt == null).ToListAsync());
        var loaded = await f.Db.WorkSprintExecutions.FindAsync(execution.Id);
        loaded!.Status = WorkSprintExecutionStatus.Paused;
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(f.Db, loaded, now.AddSeconds(3), default);
        Assert.NotNull((await f.Db.ScopedActionGrants.FindAsync(currentGrant.Id))!.RevokedAt);
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task DeniedReviewResumesOnceAndReadsOnlyLeasedPinnedRevision()
    {
        await using var f = new Fixture(true, new DbContextOptionsBuilder<CSweet.Infrastructure.Persistence.CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        await f.Seed();
        var plan = await f.Configure();
        await f.Activate(plan);
        var db = f.Db;
        var now = DateTimeOffset.UtcNow;
        var installation = Guid.NewGuid();
        f.Qa.EmployeeType = EmployeeType.Agent;
        f.Qa.AgentInstallationId = installation;
        var document = Guid.NewGuid();
        var pin = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var package = Guid.NewGuid();
        const string content = "Approved plan";
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
        db.CoreArtifacts.Add(new() { Id = document, OrganizationId = f.Org, DocumentType = "plan", LatestRevisionId = draft,
            AcceptedRevisionId = pin, Revisions = [
                new() { Id = pin, OrganizationId = f.Org, Content = content, ContentSha256 = hash, Status = ArtifactRevisionStatus.Accepted },
                new() { Id = draft, OrganizationId = f.Org, Content = "Private draft" }] });
        db.ArtifactPackages.Add(new() { Id = package, OrganizationId = f.Org, AcceptedAt = now, Status = ArtifactDocumentStatus.Approved,
            Members = [new() { Id = Guid.NewGuid(), ArtifactId = document, AcceptedRevisionId = pin, RequiredDocumentType = "plan" }] });
        ArtifactPackageMemberDigest[] members = [new(document, pin, "plan", hash)];
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(f.Task.PlanningSpecificationJson!, Json)! with
        { ArtifactPackageDigest = new(package, 1, ArtifactPackageDigestCalculator.Calculate(package, 1, members), now, members) };
        f.Task.PlanningSpecificationJson = JsonSerializer.Serialize(planning, Json);
        var policy = new CSweet.Domain.WorkManagement.WorkOrchestrationPolicyRevision
        { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
          Stages = [new() { Id = Guid.NewGuid(), Key = "quality", Type = WorkOrchestrationStageType.AgentExecution }] };
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active };
        var item = Item();
        item.Id = Guid.NewGuid();
        item.WorkItem = f.Task;
        run.Items.Add(item);
        var qa = new Stage { Id = Guid.NewGuid(), StageKey = "quality", Traversal = 1, OrganizationUserId = f.Qa.Id,
            AgentInstallationId = installation, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
            StageType = WorkOrchestrationStageType.AgentExecution };
        item.Stages.Add(qa);
        const string error = "QA could not invoke platform.artifact.read.v1 (Denied): " +
            """{"code":"Denied","message":"The agent has no grant for this action on this exact document."}""";
        var failed = new WorkExecutionAttempt { Id = Guid.NewGuid(), Attempt = 1, StartedAt = now.AddSeconds(-5),
            CompletedAt = now, Status = WorkExecutionAttemptStatus.Completed };
        failed.ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(qa.Id, failed.Id, WorkExecutionDispositions.Blocked,
            "blocked", error, JsonSerializer.SerializeToElement(new { qaProcessingError = error }), [], [error]), Json);
        qa.Attempts.Add(failed);
        qa.Status = WorkStageExecutionStatus.Blocked;
        qa.LastOutcomeCode = "blocked";
        item.Status = WorkItemExecutionStatus.Blocked;
        f.Task.Status = WorkTaskStatus.Blocked;
        qa.LastError = item.BlockedReason = f.Task.BlockReason = error;
        var denial = new AuditEvent { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = "artifact.access.denied",
            EntityType = "Artifact", EntityId = Guid.NewGuid(), Outcome = "Denied", ActorInstallationId = installation,
            ActorOrganizationUserId = f.Qa.Id, OccurredAt = now.AddSeconds(-2), MetadataJson = """{"action":"artifact.read"}""" };
        db.AddRange(policy, run, denial);
        await db.SaveChangesAsync();
        WorkOrchestrator Scheduler() => new(db, null!, null!, null!, [], TimeProvider.System, null!);
        await Scheduler().RecoverReviewReadsAsync(run, policy, now, default);
        Assert.Equal(WorkStageExecutionStatus.Blocked, qa.Status);
        db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = denial.EventType,
            EntityType = denial.EntityType, EntityId = document, Outcome = denial.Outcome, ActorInstallationId = installation,
            ActorOrganizationUserId = f.Qa.Id, OccurredAt = now.AddSeconds(-1), MetadataJson = denial.MetadataJson });
        await db.SaveChangesAsync();
        await Scheduler().RecoverReviewReadsAsync(run, policy, now, default);
        await WorkOrchestrationBoardState.SaveBoardChangesAsync(db, run, now, default);
        Assert.Equal(WorkStageExecutionStatus.Pending, qa.Status);
        Assert.Equal(failed.Id, (await db.WorkOrchestrationEvents.SingleAsync(e => e.EventType == "stage.review-source.recovery")).AttemptId);
        var retry = new WorkExecutionAttempt { Id = Guid.NewGuid(), Attempt = 2, Status = WorkExecutionAttemptStatus.Pending };
        retry.StageExecutionId = qa.Id;
        db.WorkExecutionAttempts.Add(retry);
        qa.Status = WorkStageExecutionStatus.Dispatching;
        var instance = new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = installation,
            QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(30) };
        db.AddRange(instance, new AgentInstallation { Id = installation, BusinessId = f.Org.ToString(), InstallationKey = Guid.NewGuid(),
            PackageVersionId = Guid.NewGuid(), IsEnabled = true, RevisionStatus = PluginRevisionStatus.Active });
        await db.SaveChangesAsync();
        var assignment = new WorkExecutionAssignment(item.Id, qa.Id, retry.Id, f.Org, Guid.NewGuid(), f.Board.Id, f.Task.Id,
            WorkExecutionScopes.Task, null, 0, run.Id, run.SprintId, 1, "review", policy.Id, "quality", 1, 2, now.AddMinutes(1),
            "Verify", JsonSerializer.SerializeToElement(new { }), JsonSerializer.SerializeToElement(planning, Json), [],
            await WorkOrchestrator.ReadPrerequisitesAsync(db, f.Board, planning, [], false, default));
        var inbox = new CSweet.Infrastructure.Setup.AgentWorkInbox(db,
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System);
        var work = await inbox.EnqueueAsync(f.Org.ToString(), installation, AgentWorkKind.Capability, WorkManagementCapabilityNames.ExecutionRun,
            JsonSerializer.SerializeToElement(assignment, Json), "recovered", now.AddMinutes(5),
            sourceType: "WorkStageExecution", sourceId: qa.Id.ToString());
        retry.AgentWorkItemId = work.Id;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var claim = await inbox.ClaimAsync(new McpAgentSession { Id = Guid.NewGuid(), RuntimeInstanceId = instance.Id,
            TickId = instance.TickId, OrganizationId = f.Org.ToString(), AgentInstallationId = installation }, default);
        Assert.NotNull(claim);
        Assert.Equal(work.Id, claim.WorkId);
        Assert.Equal(WorkExecutionAttemptStatus.Running, (await db.WorkExecutionAttempts.FindAsync(retry.Id))!.Status);
        var session = new AgentSession("session", "reviewer", installation.ToString(), f.Org.ToString(), "runtime", "tick",
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { Sdk.PlatformCapabilities.ArtifactRead }, 1));
        for (var replay = 0; replay < 2; replay++)
        {
            db.ChangeTracker.Clear();
            var runtime = new Sdk.AgentTestRuntime();
            var handler = new ArtifactCapabilityHandler(db, null!, new TestAuditEventWriter(), TimeProvider.System);
            runtime.RegisterCapability<JsonElement, JsonElement>(Sdk.PlatformCapabilities.ArtifactRead, async (input, token) =>
            {
                await foreach (var response in handler.HandleAsync(session, new() { RequestId = "read", Capability = Sdk.PlatformCapabilities.ArtifactRead,
                    Payload = JsonPayload.FromUtf8(input.GetRawText()) }, token))
                {
                    Assert.True(response.Succeeded, response.Error);
                    return response.Payload.ToElement();
                }
                throw new InvalidOperationException();
            });
            var host = new AgentTestHost(new Reviewer(), runtime, businessId: f.Org.ToString(), installationId: installation.ToString());
            var result = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(pin, result.Value!.Value.GetGuid());
        }
        Assert.Null(await WorkOrchestrator.AssignedPrerequisiteAsync(db, f.Org, f.Qa.Id, Guid.NewGuid(), document, now, default));
        Assert.Null(await WorkOrchestrator.AssignedPrerequisiteAsync(db, f.Org, f.Qa.Id, installation, document, claim.LeaseExpiresAt, default));
        var retained = await db.WorkSprintExecutions.Include(x => x.Items).ThenInclude(x => x.WorkItem)
            .Include(x => x.Items).ThenInclude(x => x.Stages).ThenInclude(x => x.Attempts).SingleAsync(x => x.Id == run.Id);
        var blocked = retained.Items.Single();
        var repeated = blocked.Stages.Single();
        var second = repeated.Attempts.Single(a => a.Id == retry.Id);
        second.Status = WorkExecutionAttemptStatus.Completed;
        second.CompletedAt = now.AddSeconds(2);
        second.ResultJson = failed.ResultJson!.Replace(failed.Id.ToString(), second.Id.ToString());
        repeated.Status = WorkStageExecutionStatus.Blocked;
        blocked.Status = WorkItemExecutionStatus.Blocked;
        blocked.WorkItem!.Status = WorkTaskStatus.Blocked;
        repeated.LastError = blocked.BlockedReason = blocked.WorkItem.BlockReason = error;
        db.AuditEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, EventType = denial.EventType,
            EntityType = denial.EntityType, EntityId = document, Outcome = denial.Outcome, ActorInstallationId = installation,
            ActorOrganizationUserId = f.Qa.Id, OccurredAt = now.AddSeconds(1), MetadataJson = denial.MetadataJson });
        await db.SaveChangesAsync();
        await Scheduler().RecoverReviewReadsAsync(retained, policy, now.AddSeconds(3), default);
        Assert.Equal(WorkStageExecutionStatus.Blocked, repeated.Status);
        retained.Status = WorkSprintExecutionStatus.Paused;
        await db.SaveChangesAsync();
        Assert.Null(await WorkOrchestrator.AssignedPrerequisiteAsync(db, f.Org, f.Qa.Id, installation, document, now, default));
        Assert.False(await db.ScopedActionGrants.AnyAsync(g => g.ScopeId == document));
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.review-source.recovery").ToListAsync());
    }

    private sealed class Reviewer : Sdk.CSweetAgentBase
    {
        public override string AgentId => "reviewer";
        public override string Version => "1.0.0";
        protected override async Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken ct)
        {
            var assignment = request.Payload.Deserialize<WorkExecutionAssignment>(Json)!;
            var evidence = Assert.Single(assignment.Evidence);
            Assert.True(WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(evidence.Value), out var source));
            var document = await context.Platform.Artifacts.GetAsync(source.ArtifactId, ct);
            var revision = Assert.Single(document.Revisions);
            Assert.Equal(source.Sha256, revision.ContentSha256);
            return Sdk.AgentWorkResult.Success(revision.Id);
        }
    }

    private static WorkItemExecution Item() => new() { Traversal = 1, CurrentStageKey = "quality",
        WorkItem = new WorkTask { DeliverySpecificationJson = JsonSerializer.Serialize(new WorkItemDeliverySpecification(Guid.Empty, [], []) { DeliveryKind = "Artifact" }, Json) } };

    private static Stage Author(string key, int traversal)
    {
        var stage = new Stage { Id = Guid.NewGuid(), StageKey = key, Traversal = traversal, Status = WorkStageExecutionStatus.Completed };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), Attempt = 2, Status = WorkExecutionAttemptStatus.Completed };
        attempt.ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(stage.Id, attempt.Id, WorkExecutionDispositions.Completed,
            "completed", "Delivered", new WorkArtifactDelivery(Guid.NewGuid(), Guid.NewGuid(), new string('a', 64)).ToOutput(), [], []), Json);
        stage.Attempts.Add(attempt); return stage;
    }
}
