using System.Reflection;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.SourceControl;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public class QaDefectRecoveryTests
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private sealed class Inspector(string scenario) : CSweetAgentBase
    {
        public override string AgentId => "test.assigned-inspector";
        public override string Version => "1.0.0";
        protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
            AgentRuntimeContext context, CancellationToken ct)
        {
            var a = DeserializePayload<Shared.WorkExecutionAssignment>(request.Arguments)!;
            var sha = scenario == "other-build" ? new string('d', 40) : Assert.Single(a.Candidate!.Repositories).CandidateCommitSha;
            var output = new
            {
                SourceCommitSha = sha, Passed = scenario == "passed",
                Findings = new[] { "Empty field on fresh launch" },
                Criteria = new[] {
                    new { Criterion = "Moves", Satisfied = true, Evidence = "Paddle moved", Unverifiable = false },
                    new { Criterion = "Can clear the field", Satisfied = false, Evidence = "Clean launch: bricks=0", Unverifiable = scenario == "unverifiable" } }
            };
            return Task.FromResult(AgentWorkResult.Success(new Shared.WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
                Shared.WorkExecutionDispositions.Blocked, "blocked", "Playthrough failed", JsonSerializer.SerializeToElement(output),
                [new("commit", "Tested source", sha)], scenario == "decision" ? [Shared.WorkExecutionDiagnostics.DecisionRequired] : output.Findings)));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("retained")]
    [InlineData("passed")]
    [InlineData("other-build")]
    [InlineData("unverifiable")]
    [InlineData("decision")]
    [InlineData("no-create")]
    [InlineData("non-qa")]
    [InlineData("stale-assignment")]
    [InlineData("missing-receipt")]
    [InlineData("stale-head")]
    [InlineData("no-review")]
    [InlineData("repeated-failure")]
    [InlineData("large-retest")]
    public async Task Failed_playthrough_files_one_sprint_bug_and_releases_only_the_integrated_retest(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        var qa = await LinkedDeliveryDefectTests.SeedAsync(f, "valid");
        var (tester, engineer, grant) = await StaffAsync(f, qa, scenario);
        var keys = new EphemeralDataProtectionProvider();
        var client = DispatchProxy.Create<ITrustedSourceControlHostClient, ArtifactRepositoryInputTests.InputHost>();
        var host = (ArtifactRepositoryInputTests.InputHost)client;
        async Task Pulse()
        {
            await using var db = new CSweetDbContext(options);
            await new WorkOrchestrator(db, new AgentWorkInbox(db, keys, TimeProvider.System), null!,
                new WorkDispatchRecoveryTests.Runtime(db), [], TimeProvider.System,
                NullLogger<WorkOrchestrator>.Instance, client).PulseAsync();
        }
        await Pulse();
        await using var db = new CSweetDbContext(options);
        var inbox = new AgentWorkInbox(db, keys, TimeProvider.System);
        var claim = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(tester, default));
        var assignment = claim.Payload.Deserialize<Shared.WorkExecutionAssignment>(Json)!;
        Assert.Equal(qa.Id, assignment.TaskItemId);
        async Task Submit(ClaimedAgentWork lease)
        {
            var agent = new AgentTestHost(new Inspector(scenario), new AgentTestRuntime());
            var result = await agent.ExecuteCapabilityAsync(Shared.WorkManagementCapabilityNames.ExecutionRun,
                lease.Payload.Deserialize<Shared.WorkExecutionAssignment>(Json)!);
            Assert.True(result.Succeeded, result.Error);
            await inbox.CompleteAsync(tester, lease.WorkId, lease.Attempt, lease.LeaseToken, new(true, result.Value, null), default);
        }
        await Submit(claim);
        if (scenario == "stale-assignment") (await db.CoreWorkTasks.SingleAsync(t => t.Id == qa.Id)).AssignmentRevision++;
        if (scenario is "no-create" or "retained") (await db.ScopedActionGrants.SingleAsync(g => g.Id == grant)).RevokedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await Pulse();
        db.ChangeTracker.Clear();
        Assert.Equal(WorkExecutionAttemptStatus.Completed, (await db.WorkExecutionAttempts.SingleAsync(a => a.Id == assignment.AttemptId)).Status);
        if (scenario == "retained")
        {
            Assert.False(await db.CoreWorkTasks.AnyAsync(t => t.Kind == WorkItemKind.Bug));
            (await db.ScopedActionGrants.SingleAsync(g => g.Id == grant)).RevokedAt = null;
            await db.SaveChangesAsync();
        }
        await Pulse();
        if (scenario is not ("fresh" or "retained" or "missing-receipt" or "stale-head" or "no-review" or "repeated-failure" or "large-retest"))
        {
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync(s => s.Id == assignment.StageExecutionId)).Status);
            Assert.False(await db.CoreWorkTasks.AnyAsync(t => t.Kind == WorkItemKind.Bug));
            Assert.Null(await inbox.ClaimAsync(tester, default));
            return;
        }

        // Re-deliver the very same terminal result with a fresh host over retained state.
        await Submit(claim);
        await Pulse();
        db.ChangeTracker.Clear();
        var bug = await db.CoreWorkTasks.SingleAsync(t => t.Kind == WorkItemKind.Bug);
        Assert.Equal(assignment.OrganizationUserId, bug.CreatedByOrganizationUserId);
        Assert.Equal(qa.SprintId, bug.SprintId);
        Assert.Equal(qa.ParentWorkTaskId, bug.ParentWorkTaskId);
        Assert.Equal(WorkStageExecutionStatus.Cancelled, (await db.WorkStageExecutions.SingleAsync(s => s.Id == assignment.StageExecutionId)).Status);
        Assert.Contains("bricks=0", bug.Description);
        var repair = WorkDeliveryService.Decode<Shared.WorkItemPlanningSpecification>(bug.PlanningSpecificationJson!);
        Assert.Equal("Can clear the field", Assert.Single(repair.AcceptanceCriteria));
        Assert.Equal(0, Assert.Single(Shared.WorkItemVerifications.BrowserInteraction(repair)!.CriterionIndexes!));
        Assert.Single(await db.WorkItemDependencies.Where(d => d.WorkItemId == qa.Id && d.DependsOnWorkItemId == bug.Id).ToArrayAsync());
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "item.defect.created").ToArrayAsync());
        var waiting = await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == qa.Id);
        Assert.Equal(WorkTaskStatus.Ready, waiting.Status);
        Assert.Null(waiting.BlockReason);
        Assert.Contains(bug.Identifier!, waiting.WaitingReason);
        Assert.Equal(WorkTaskStatus.Completed, (await db.CoreWorkTasks.SingleAsync(t => t.Id == f.Task.Id)).Status);
        Assert.Null(await inbox.ClaimAsync(tester, default));
        var fix = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(engineer, default));
        Assert.Equal(bug.Id, fix.Payload.Deserialize<Shared.WorkExecutionAssignment>(Json)!.TaskItemId);
        await Pulse();
        Assert.Null(await inbox.ClaimAsync(tester, default));

        // Simulate the trusted integration and independent approval boundary.
        db.ChangeTracker.Clear();
        var execution = await db.WorkItemExecutions.Include(i => i.WorkItem).Include(i => i.Stages).ThenInclude(s => s.Attempts)
            .SingleAsync(i => i.WorkItemId == bug.Id);
        var stage = WorkOrchestrationBoardState.CurrentStage(execution);
        stage.Attempts.Single().Status = WorkExecutionAttemptStatus.Completed;
        stage.Status = WorkStageExecutionStatus.Completed;
        execution.Status = WorkItemExecutionStatus.Completed;
        execution.WorkItem!.Status = WorkTaskStatus.Completed;
        execution.WorkItem.MergeStatus = "Merged";
        execution.WorkItem.MergeCommitSha = host.Head = new string('b', 40);
        var quality = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = execution.Id, StageKey = "quality",
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "passed", AgentInstallationId = tester.AgentInstallationId };
        var receipt = new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = f.Org, PlanId = f.PlanId,
            WorkItemId = bug.Id, ItemExecutionId = execution.Id, Status = "Completed",
            RepositoryId = f.Repositories.Single(), CandidateCommitSha = host.Head };
        if (scenario != "no-review") db.WorkStageExecutions.Add(quality);
        if (scenario != "missing-receipt") db.WorkTaskIntegrationReceipts.Add(receipt);
        if (scenario == "large-retest") AddValidation(db, quality, receipt);
        await db.SaveChangesAsync();
        if (scenario == "stale-head") host.Head = new string('a', 40);
        await Pulse();
        await Pulse();
        db.ChangeTracker.Clear();
        if (scenario is "missing-receipt" or "no-review" or "stale-head")
        {
            Assert.Null(await inbox.ClaimAsync(tester, default));
            if (scenario != "stale-head") return;
            host.Head = new string('b', 40);
            await Pulse();
            db.ChangeTracker.Clear();
        }
        var retest = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(tester, default));
        Assert.Null((await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == qa.Id)).WaitingReason);
        var next = retest.Payload.Deserialize<Shared.WorkExecutionAssignment>(Json)!;
        Assert.Equal(qa.Id, next.TaskItemId);
        Assert.Equal(assignment.Traversal + 1, next.Traversal);
        Assert.Equal(assignment.AgentInstallationId, next.AgentInstallationId);
        Assert.Equal(host.Head, Assert.Single(next.Candidate!.Repositories).CandidateCommitSha);
        if (scenario == "large-retest")
        {
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(retest.Payload).Length > 256 * 1024);
            var report = JsonSerializer.Deserialize<JsonElement>(Assert.Single(next.Evidence, e => e.Kind == "dependency-code.v1").Value);
            Assert.Equal(receipt.PublicationId, report.GetProperty("publicationId").GetGuid());
            Assert.Equal(LargeEvidence, report.GetProperty("qa").GetProperty("output").GetProperty("observations").GetString());
            // Matching the source and capability in a caller-supplied JSON request does not confer scheduler authority.
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.EnqueueAsync(f.Org.ToString(),
                tester.AgentInstallationId, CSweet.Domain.Setup.AgentWorkKind.Capability, retest.Name, retest.Payload,
                "raw-json", next.Deadline, sourceType: "WorkStageExecution", sourceId: next.StageExecutionId.ToString()));
            Assert.Contains("payloads", refused.Message);
        }
        Assert.Null(await inbox.ClaimAsync(tester, default));
        Assert.Equal(2, await db.WorkExecutionAttempts.CountAsync(a => a.StageExecution!.ItemExecution!.WorkItemId == qa.Id));
        if (scenario == "repeated-failure")
        {
            await Submit(retest);
            await Pulse();
            await Pulse();
            db.ChangeTracker.Clear();
            Assert.Equal(WorkTaskStatus.Blocked, (await db.CoreWorkTasks.SingleAsync(t => t.Id == qa.Id)).Status);
            Assert.Single(await db.CoreWorkTasks.Where(t => t.Kind == WorkItemKind.Bug).ToArrayAsync());
        }
    }

    private static readonly string LargeEvidence = new string('x', 300_000) + " end of recorded observations";

    private static void AddValidation(CSweetDbContext db, WorkStageExecution stage, WorkTaskIntegrationReceipt receipt)
    {
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = 1,
            Status = WorkExecutionAttemptStatus.Completed };
        var output = JsonSerializer.SerializeToElement(new { observations = LargeEvidence });
        attempt.ResultJson = WorkDeliveryService.Encode(new Shared.WorkExecutionOutcomeV1(stage.Id, attempt.Id,
            Shared.WorkExecutionDispositions.Completed, "passed", "Verified repair", output, [], []));
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = receipt.OrganizationId,
            RepositoryId = receipt.RepositoryId, CommitSha = new string('c', 40), Status = SourceControlPublicationStatus.Merged };
        receipt.PublicationId = publication.Id;
        receipt.SourceCommitSha = publication.CommitSha;
        db.AddRange(attempt, publication, new SourceControlValidation { Id = Guid.NewGuid(), OrganizationId = receipt.OrganizationId,
            PublicationId = publication.Id, ValidatorAgentInstallationId = stage.AgentInstallationId!.Value,
            CommitSha = receipt.CandidateCommitSha!, Status = SourceControlValidationStatus.Passed, ResultsJson = output.GetRawText() });
    }

    private static async Task<(McpAgentSession Tester, McpAgentSession Engineer, Guid Grant)> StaffAsync(
        HierarchicalDeliveryServiceTests.Fixture f, WorkTask qa, string scenario)
    {
        var db = f.Db;
        var tester = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Org, IsActive = true, DisplayName = "QA author" };
        db.Add(tester);
        db.ProjectParticipants.Add(new() { OrganizationId = f.Org, WorkstreamId = f.Project, OrganizationUserId = tester.Id,
            AddedByOrganizationUserId = f.Manager.Id });
        db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, TeamId = f.Board.TeamId!.Value, OrganizationUserId = tester.Id });
        Guid Grant(OrganizationUser employee, string action)
        {
            var id = Guid.NewGuid();
            db.ScopedActionGrants.Add(new() { Id = id, OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
                SubjectId = employee.AgentInstallationId!.Value, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id, Action = action });
            return id;
        }
        McpAgentSession Install(OrganizationUser employee)
        {
            var install = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = f.Org.ToString(), IsEnabled = true,
                RevisionStatus = PluginRevisionStatus.Active, SetupState = PluginSetupState.Ready,
                Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), ProvidedCapabilitiesJson = """["work.execution.run"]""" },
                PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
            employee.AgentInstallationId = install.Id;
            employee.EmployeeType = EmployeeType.Agent;
            Grant(employee, WorkItemActions.Read);
            var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = install.Id, TickId = Guid.NewGuid(),
                QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
            db.AddRange(install, runtime);
            return new() { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(), AgentInstallationId = install.Id,
                RuntimeInstanceId = runtime.Id, TickId = runtime.TickId };
        }
        var qaSession = Install(tester);
        var devSession = Install(f.Author);
        var grant = Grant(tester, WorkItemActions.Create);
        var run = await db.WorkSprintExecutions.SingleAsync();
        db.WorkSprints.Add(new() { Id = run.SprintId, OrganizationId = f.Org, BoardId = f.Board.Id, Status = WorkSprintStatus.Active });
        var policy = await db.WorkOrchestrationPolicyRevisions.Include(p => p.Stages).SingleAsync();
        var author = policy.Stages.Single();
        author.Key = "specialist-execution";
        author.Type = WorkOrchestrationStageType.AgentExecution;
        author.TimeoutSeconds = 300;
        db.Add(new WorkOrchestrationStage { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, Key = "quality",
            Type = WorkOrchestrationStageType.MemberExecution });
        var source = await db.WorkItemExecutions.SingleAsync(i => i.WorkItemId == f.Task.Id);
        source.CurrentStageKey = "quality";
        (await db.WorkTaskIntegrationReceipts.SingleAsync()).RepositoryId = f.Repositories.Single();
        qa.Status = WorkTaskStatus.Ready;
        qa.Identifier = "TEST-27";
        qa.AssignmentRevision = 1;
        qa.IsExecutable = true;
        var planning = WorkDeliveryService.Decode<Shared.WorkItemPlanningSpecification>(qa.PlanningSpecificationJson!) with
        {
            AcceptanceCriteria = ["Moves", "Can clear the field"],
            Verifications = [new("browser-smoke"), new("browser-interaction") { CriterionIndexes = [1] }]
        };
        qa.PlanningSpecificationJson = WorkDeliveryService.Encode(planning);
        qa.DeliverySpecificationJson = WorkDeliveryService.Encode(WorkDeliveryService.Decode<Shared.WorkItemDeliverySpecification>(
            qa.DeliverySpecificationJson!) with { AcceptanceCriteria = planning.AcceptanceCriteria });
        var exec = await db.WorkItemExecutions.Include(i => i.Stages).SingleAsync(i => i.WorkItemId == qa.Id);
        exec.Status = WorkItemExecutionStatus.Pending;
        var stage = exec.Stages.Single();
        stage.StageKey = exec.CurrentStageKey = author.Key;
        stage.StageType = author.Type;
        stage.Status = WorkStageExecutionStatus.Pending;
        stage.PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation;
        stage.AgentInstallationId = tester.AgentInstallationId;
        stage.OrganizationUserId = tester.Id;
        var assignments = await db.WorkItemStageAssignments.ToListAsync();
        foreach (var a in assignments.Where(x => x.StageKey == "development"))
        {
            var worker = a.WorkItemId == qa.Id ? tester : f.Author;
            a.StageKey = author.Key;
            a.PrincipalKind = stage.PrincipalKind;
            a.AgentInstallationId = worker.AgentInstallationId;
            a.OrganizationUserId = worker.Id;
            if (worker == tester)
                a.RequirementsJson = WorkDeliveryService.Encode(new Shared.WorkAssignmentRequirements(
                    scenario == "non-qa" ? "writer" : "software-qa", [], [], ["work.execution.run"]));
        }
        assignments.Single(a => a.WorkItemId == qa.Id && a.StageKey == "quality").OrganizationUserId = f.Manager.Id;
        run.AssignmentSnapshotJson = WorkDeliveryService.Encode(assignments.Select(a => new WorkOrchestrationService.AssignmentSnapshot(
            a.WorkItemId, a.StageKey, a.PrincipalKind, a.OrganizationUserId, a.AgentInstallationId, a.PlatformAction, a.RequirementsJson, a.SelectionEvidenceJson)));
        var plan = await db.WorkDeliveryPlans.SingleAsync();
        plan.ScopesJson = WorkDeliveryService.Encode(WorkDeliveryService.Scopes(plan).Select(s => s with
        {
            ChildDeliveryDigests = s.ChildDeliveryDigests.ToDictionary(p => p.Key, p => WorkDeliveryService.TaskDeliveryDigest(
                p.Key == qa.Id ? qa : f.Task, assignments.Where(a => a.WorkItemId == p.Key).ToArray()))
        }));
        await db.SaveChangesAsync();
        return (qaSession, devSession, grant);
    }
}
