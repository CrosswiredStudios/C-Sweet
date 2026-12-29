using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = CSweet.Agent.SDK;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed partial class WorkDispatchRecoveryTests
{
    private static W.WorkItemPlanningSpecification MixedChecks(string? surface = null) =>
        new(["Check the integrated candidate"], ["Launch", "Replay", "Compare", "Run committed tests"], [])
        {
            Verifications = [new(W.WorkItemVerificationKinds.BrowserSmoke) { RequireCanvas = true },
                new(W.WorkItemVerificationKinds.BrowserInteraction) { CriterionIndexes = [0, 1, 2],
                    RequiredSurfaces = surface == null ? null : [surface] }]
        };

    [Fact]
    public void Interaction_indexes_do_not_restrict_QA_to_a_site_unless_declared()
    {
        Assert.True(ProjectPipelines.IndependentTask(MixedChecks()));
        Assert.True(ProjectPipelines.BrowserReview(MixedChecks()));
        Assert.False(ProjectPipelines.SourceReview(MixedChecks())); // Aggregate gates retain their own contract.
        Assert.True(ProjectPipelines.IndependentTask(MixedChecks("source")));
        Assert.False(ProjectPipelines.IndependentTask(MixedChecks("packaged-site")));
        Assert.True(ProjectPipelines.IndependentTask(MixedChecks() with { AcceptanceCriteria = ["Launch", "Replay", "Compare"] }));
        Assert.False(ProjectPipelines.IndependentTask(MixedChecks() with { Verifications = [new(W.WorkItemVerificationKinds.BrowserSmoke)] }));
        Assert.False(ProjectPipelines.IndependentTask(null));
    }

    private sealed class SiteReviewer(string scenario) : Sdk.CSweetAgentBase
    {
        public override string AgentId => "com.example.independent-review";
        public override string Version => "1.0.0";

        protected override Task<Sdk.AgentWorkResult> ExecuteCapabilityCoreAsync(Sdk.AgentCapabilityRequest request,
            Sdk.AgentRuntimeContext context, CancellationToken token)
        {
            var work = request.Arguments.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
            var commit = work.QualityDeployment!.Deployment.CommitSha;
            var planning = work.Input.Deserialize<W.WorkExecutionInputV1>(JsonOptions)!.Planning!;
            bool Missing(int i) => scenario == "overlap" ? i == 1 : i == 2 || (i == 3 && scenario != "browser-gap");
            var report = new { SourceCommitSha = commit, Passed = false, Findings = scenario == "defect" ? new[] { "Regression" } : Array.Empty<string>(),
                Criteria = planning.AcceptanceCriteria.Select((criterion, i) => new
                    { Criterion = criterion, Satisfied = !Missing(i), Unverifiable = Missing(i), Evidence = "Observed site only",
                        MissingEvidence = scenario == "overlap" && Missing(i) ? "Cannot run the committed tests from the deployed output." : null }) };
            return Task.FromResult(Sdk.AgentWorkResult.Success(new W.WorkExecutionOutcomeV1(work.StageExecutionId, work.AttemptId,
                "Blocked", "blocked", "Missing independent observations", JsonSerializer.SerializeToElement(report),
                [new("commit", "Candidate", commit)], [W.WorkExecutionDiagnostics.DecisionRequired])));
        }
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("recover")]
    [InlineData("fresh")]
    [InlineData("overlap")]
    [InlineData("fresh-single")]
    [InlineData("fresh-overlap")]
    [InlineData("defect")]
    [InlineData("browser-gap")]
    [InlineData("revoked")]
    [InlineData("removed")]
    [InlineData("paused")]
    [InlineData("changed-candidate")]
    [InlineData("exhausted")]
    [InlineData("packaged-site")]
    [InlineData("operator-hold")]
    public async Task Mixed_QA_leases_the_integrated_source_once_after_restart(string scenario)
    {
        await using var db = CreateDb();
        var state = await Seed(db, 1, "quality");
        var stage = state.Stage;
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        var run = state.Execution;
        var org = run.OrganizationId;
        var project = Guid.NewGuid();
        var repo = Guid.NewGuid();
        var team = Guid.NewGuid();
        var board = await db.WorkBoards.AsTracking().SingleAsync();
        board.WorkstreamId = project;
        board.TeamId = team;
        state.Installation.PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(),
            ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" };
        db.Add(state.Installation.PackageVersion);
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, IsActive = true,
            EmployeeType = EmployeeType.Agent, AgentInstallationId = state.Installation.Id };
        stage.OrganizationUserId = reviewer.Id;
        run.AssignmentSnapshotJson = JsonSerializer.Serialize(new[] { new { workItemId = ticket.Id, stageKey = stage.StageKey,
            principalKind = stage.PrincipalKind, agentInstallationId = state.Installation.Id, organizationUserId = reviewer.Id } });
        state.Policy.Stages.Single().MaximumAttempts = scenario == "exhausted" ? 1 : 3;
        var now = DateTimeOffset.UtcNow;
        var process = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = state.Installation.Id,
            TickId = Guid.NewGuid(), QueuedAt = now, RuntimeDeadlineAt = now.AddMinutes(10) };
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = org.ToString(), AgentInstallationId = state.Installation.Id,
            RuntimeInstanceId = process.Id, TickId = process.TickId };
        var capabilities = new[] { Sdk.GitWorkspaceCapabilities.Prepare, Sdk.GitWorkspaceCapabilities.Inspect, Sdk.GitWorkspaceCapabilities.Cleanup };
        state.Installation.Grant!.RequiredCapabilitiesJson = scenario == "revoked" ? "[]" : JsonSerializer.Serialize(capabilities);
        db.AddRange(process, reviewer,
            new TeamRepositoryPolicy { Id = Guid.NewGuid(), OrganizationId = org, TeamId = team, RepositoryId = repo },
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = reviewer.Id, TeamId = team,
                EndedAt = scenario == "removed" ? now : null },
            new WorkSprint { Id = run.SprintId, OrganizationId = org, BoardId = board.Id,
                Status = scenario == "paused" ? WorkSprintStatus.Paused : WorkSprintStatus.Active });
        var sha = ticket.MergeCommitSha = new string('b', 40);
        ticket.SprintId = run.SprintId;
        item.ItemIdentifier = ticket.Identifier!;
        var planning = MixedChecks(scenario == "packaged-site" ? "packaged-site" : null);
        if (scenario is "overlap" or "fresh-overlap" or "fresh-single")
        {
            string[] criteria = scenario == "fresh-single" ? ["Test and observe rendering"] : ["Launch", "Test and observe input"];
            planning = planning with { AcceptanceCriteria = criteria, Verifications =
                [new(W.WorkItemVerificationKinds.BrowserSmoke) { RequireCanvas = true },
                 new(W.WorkItemVerificationKinds.BrowserInteraction) { CriterionIndexes = Enumerable.Range(0, criteria.Length).ToArray() }] };
        }
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = org, WorkstreamId = project,
            Status = "Active", ScopeRevision = 1, BranchesJson = JsonSerializer.Serialize(new[]
                { new W.WorkDeliveryBranchBinding(repo, "Story", null, "story", "main") }) };
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(planning, JsonOptions);
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(new W.WorkItemDeliverySpecification(repo, [], planning.AcceptanceCriteria)
            { DeliveryPlanId = plan.Id, BaseBranch = "story" }, JsonOptions);
        plan.ScopesJson = JsonSerializer.Serialize(new[] { new W.WorkDeliveryScopeSnapshot("Story", null, board.Id,
            1, [ticket.Id], null!, []) { ChildPlanningRevisions = new Dictionary<Guid,long> { [ticket.Id] = ticket.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid,string> { [ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, []) } } });
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = org, WorkItemId = ticket.Id,
            RepositoryId = repo, AssignmentRevision = ticket.AssignmentRevision };
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org, WorkspaceId = workspace.Id,
            RepositoryId = repo, CommitSha = new string('a', 40), Status = SourceControlPublicationStatus.Merged };
        db.AddRange(plan, workspace, publication, new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = org,
            WorkItemId = ticket.Id, ItemExecutionId = item.Id, PlanId = plan.Id, ScopeRevision = plan.ScopeRevision,
            PublicationId = publication.Id, RepositoryId = repo, SourceCommitSha = publication.CommitSha, Status = "Completed",
            CandidateCommitSha = scenario == "changed-candidate" ? new string('c', 40) : sha });
        await db.SaveChangesAsync();

        var protection = new EphemeralDataProtectionProvider();
        AgentWorkInbox Inbox() => new(db, protection, TimeProvider.System);
        WorkOrchestrator Restart() => new(db, Inbox(), new AgentAttentionInvalidationService(db, TimeProvider.System),
            new Runtime(db), [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance);
        var retained = scenario is not ("fresh" or "fresh-overlap" or "fresh-single");
        if (retained)
        {
            // Recreate the retained deployment lease from before source-aware dispatch.
            var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = 1,
                IdempotencyKey = "old-site", Status = WorkExecutionAttemptStatus.Pending, CreatedAt = now };
            var q = new QualityReservation { Id = Guid.NewGuid(), StageId = stage.Id, WorkstreamId = project, Generation = 1,
                InstallationId = state.Installation.Id, Digest = sha, Status = "Released", DownloadedByAttempt = attempt.Id };
            var old = new W.WorkExecutionAssignment(item.Id, stage.Id, attempt.Id, org, project, board.Id, ticket.Id, W.WorkExecutionScopes.Task,
                plan.Id, plan.ScopeRevision, run.Id, run.SprintId, ticket.AssignmentRevision, ticket.Identifier!, run.PolicyRevisionId,
                stage.StageKey, stage.Traversal, 1, now.AddMinutes(5), "", JsonSerializer.SerializeToElement(new { }),
                JsonSerializer.SerializeToElement(new W.WorkExecutionInputV1(project, null, ticket.PlanningRevision, planning), JsonOptions), [], [])
            {
                AgentInstallationId = state.Installation.Id, OrganizationUserId = reviewer.Id, PlanningRevision = ticket.PlanningRevision,
                QualityDeployment = new(q.Id, stage.Id, sha, new(repo, Guid.NewGuid(), sha, new string('d', 64), 1, "site"), 100)
            };
            stage.Status = WorkStageExecutionStatus.Dispatching;
            db.AddRange(q, attempt);
            attempt.AgentWorkItemId = (await Inbox().EnqueueAssignmentAsync(old, attempt.IdempotencyKey, default)).Id;
            await db.SaveChangesAsync();
            var claim = await Inbox().ClaimAsync(session, default);
            Assert.NotNull(claim);
            var host = new AgentTestHost(new SiteReviewer(scenario), new Sdk.AgentTestRuntime(),
                businessId: org.ToString(), installationId: state.Installation.Id.ToString());
            var blocked = await host.ExecuteCapabilityAsync(claim.Name, claim.Payload);
            Assert.True(blocked.Succeeded, blocked.Error);
            await Inbox().CompleteAsync(session, claim.WorkId, claim.Attempt, claim.LeaseToken, new(true, blocked.Value, null), default);
            await Restart().PulseAsync();
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync(s => s.Id == stage.Id)).Status);
            ticket = await db.CoreWorkTasks.SingleAsync(t => t.Id == ticket.Id);
            if (scenario == "operator-hold") { ticket.BlockReason = "Paused by manager"; await db.SaveChangesAsync(); }
            db.ChangeTracker.Clear();
            var replay = await Inbox().EnqueueAssignmentAsync(old, attempt.IdempotencyKey, default);
            Assert.Equal(claim.WorkId, replay.Id);
            Assert.Equal(AgentWorkStatus.Completed, replay.Status);
        }

        db.ChangeTracker.Clear();
        await Restart().PulseAsync();
        db.ChangeTracker.Clear();
        await Restart().PulseAsync();
        var next = await Inbox().ClaimAsync(session, default);
        if (retained && scenario is not ("recover" or "overlap"))
        {
            Assert.Null(next);
            Assert.Single(await db.WorkExecutionAttempts.ToListAsync());
            Assert.Equal(WorkStageExecutionStatus.Blocked, (await db.WorkStageExecutions.SingleAsync()).Status);
            return;
        }
        Assert.NotNull(next);
        var assignment = next.Payload.Deserialize<W.WorkExecutionAssignment>(JsonOptions)!;
        Assert.Null(assignment.QualityDeployment);
        Assert.Equal(stage.Id, assignment.StageExecutionId);
        Assert.Equal(retained ? 2 : 1, assignment.Attempt);
        Assert.Equal(planning.AcceptanceCriteria, assignment.Input.Deserialize<W.WorkExecutionInputV1>(JsonOptions)!.Planning!.AcceptanceCriteria);
        var fresh = new AgentTestHost(new AssignedWorker(reviewer.Id), new Sdk.AgentTestRuntime(),
            businessId: org.ToString(), installationId: state.Installation.Id.ToString());
        var accepted = await fresh.ExecuteCapabilityAsync(next.Name, next.Payload);
        Assert.True(accepted.Succeeded, accepted.Error);
        Assert.Equal(assignment.AttemptId, accepted.Value!.Value.GetProperty("attemptId").GetGuid());
        db.ChangeTracker.Clear();
        await Restart().PulseAsync();
        Assert.Equal(WorkStageExecutionStatus.Running, (await db.WorkStageExecutions.SingleAsync()).Status);
        Assert.True(await db.ScopedActionGrants.AnyAsync(g => g.SubjectId == state.Installation.Id && g.ScopeId == ticket.Id &&
            g.Action == Sdk.GitWorkspaceCapabilities.Prepare));
        Assert.Equal(retained ? 1 : 0, await db.WorkOrchestrationEvents.CountAsync(e => e.EventType == "stage.qa-source.recovered"));
        Assert.Equal(assignment.Attempt, await db.WorkExecutionAttempts.CountAsync());
        Assert.Null(await Inbox().ClaimAsync(session, default));
        Assert.Empty(await db.Set<PipelineRun>().ToListAsync());
    }
}
