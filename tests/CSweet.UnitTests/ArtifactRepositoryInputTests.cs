using System.Reflection;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using AgentWorkKind = CSweet.Domain.Setup.AgentWorkKind;
using ArtifactRevision = CSweet.Domain.Core.ArtifactRevision;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ArtifactRepositoryInputTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("fresh")]
    [InlineData("retained-hold")]
    [InlineData("document-only")]
    [InlineData("nested-correction")]
    [InlineData("nested-stale")]
    [InlineData("active-source")]
    [InlineData("external-code")]
    [InlineData("foreign-project")]
    [InlineData("stale-plan")]
    [InlineData("changed-staffing")]
    [InlineData("unreviewed")]
    [InlineData("undeclared")]
    [InlineData("paused")]
    [InlineData("no-grant")]
    [InlineData("retained-cancelled")]
    [InlineData("retained-paused")]
    [InlineData("retained-replaced")]
    [InlineData("retained-wrong-revision")]
    [InlineData("retained-wrong-digest")]
    [InlineData("retained-wrong-project")]
    [InlineData("retained-rejected")]
    [InlineData("retained-stale-link")]
    [InlineData("retained-cycle")]
    [InlineData("retained-chain")]
    [InlineData("retained-wrong-manager")]
    [InlineData("retained-open-finding")]
    [InlineData("retained-no-document")]
    [InlineData("retained-duplicate")]
    [InlineData("retained-pending")]
    [InlineData("retained-wrong-board")]
    [InlineData("retained-source-in-set")]
    [InlineData("retained-stale-scope")]
    [InlineData("retained-mismatched-review")]
    [InlineData("missing-receipt")]
    public async Task Playthrough_report_keeps_prior_Story_evidence_and_leases_once_after_restart(string scenario)
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, options);
        await f.Seed();
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var (specification, revision) = AddPriorSpecification(f, scenario);
        f.Task.Status = WorkTaskStatus.Completed;
        f.Task.MergeStatus = "Merged";
        f.Task.MergeCommitSha = new string('a', 40);
        if (scenario != "missing-receipt")
            f.Db.Add(new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = f.Org, PlanId = plan.Id,
                WorkItemId = f.Task.Id, RepositoryId = f.Repositories.Single(), Status = "Completed", CandidateCommitSha = f.Task.MergeCommitSha });
        var nested = scenario is "nested-correction" or "nested-stale";
        var corrected = scenario.StartsWith("retained-") && scenario != "retained-hold";
        var retained = scenario is "retained-cancelled" or "retained-paused" or "retained-chain";
        Guid[] dependencies = nested || corrected || scenario == "document-only" ? [specification.Id] : [f.Task.Id, specification.Id];
        var report = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            ParentWorkTaskId = f.Story.Id, Identifier = "GAME-27", Kind = WorkItemKind.Task, IsExecutable = true,
            PlanningRevision = 2, AssignmentRevision = 1, Status = WorkTaskStatus.Ready,
            PlanningSpecificationJson = WorkDeliveryService.Encode(new WorkItemPlanningSpecification(["Playthrough"], ["Observed"])
                { DeliveryKind = "Artifact", DependencyItemIds = dependencies }),
            DeliverySpecificationJson = WorkDeliveryService.Encode(new WorkItemDeliverySpecification(Guid.Empty, ["Playthrough"], ["Observed"])
                { DeliveryPlanId = plan.Id, DeliveryKind = "Artifact", DependencyItemIds = dependencies }) };
        foreach (var id in dependencies)
            if (scenario != "undeclared" || id != specification.Id)
                report.Dependencies.Add(new() { WorkItemId = report.Id, DependsOnWorkItemId = id });
        if (nested) report.ParentWorkTaskId = specification.ParentWorkTaskId;
        var (install, staffing, stage) = AddReportStage(f, report);
        if (scenario == "no-grant") install.Grant!.ProvidedCapabilitiesJson = "[]";
        f.Db.Add(report);
        var scopes = WorkDeliveryService.Scopes(plan).ToArray();
        var story = scopes.Single(s => s.Scope == "Story");
        scopes[Array.IndexOf(scopes, story)] = story with
        {
            ChildIds = [.. story.ChildIds, report.Id],
            ChildPlanningRevisions = new Dictionary<Guid, long>(story.ChildPlanningRevisions) { [report.Id] = report.PlanningRevision },
            ChildDeliveryDigests = new Dictionary<Guid, string>(story.ChildDeliveryDigests)
                { [report.Id] = WorkDeliveryService.TaskDeliveryDigest(report, [staffing]) }
        };
        plan.ScopesJson = WorkDeliveryService.Encode(scopes);
        if (nested)
        {
            var parent = f.Db.WorkDeliveryPlans.Local.Single(p => p.Id != plan.Id);
            parent.Status = "Paused";
            var previous = WorkDeliveryService.Scopes(parent).Single();
            var storyId = Guid.NewGuid();
            var epicId = Guid.NewGuid();
            var epic = scopes.Single(s => s.Scope == "Epic") with {
                TicketWorkflow = new(epicId, []) { Scope = "Epic" },
                PredecessorItemIds = [storyId], ChildIds = [storyId] };
            var release = scopes.Single(s => s.Scope == "Release") with {
                TicketWorkflow = new(Guid.NewGuid(), []) { Scope = "Release" },
                PredecessorItemIds = [epicId], ChildIds = [epicId] };
            parent.ScopesJson = WorkDeliveryService.Encode(new[] {
                previous with { TicketWorkflow = new(storyId, []) { Scope = "Story" }, PredecessorItemIds = [specification.Id] },
                epic, release });
            var rejected = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = parent.Id, ScopeRevision = parent.ScopeRevision,
                BoardId = f.Board.Id, Scope = "Release", Status = "Blocked",
                CandidateJson = WorkDeliveryService.Encode(new WorkDeliveryCandidate("rejected", parent.ScopeRevision, [],
                    [new(specification.Id, revision.ArtifactId, scenario == "nested-stale" ? Guid.NewGuid() : revision.Id, revision.ContentSha256!)])) };
            f.Db.Add(rejected);
            parent.CorrectionsJson = WorkDeliveryService.Encode(new[] { new WorkDeliveryCorrection(Guid.NewGuid(), rejected.Id,
                "rejected", f.Board.Id, plan.ManagerOrganizationUserId, "Assigned", 1, [Guid.NewGuid()], specification.Id, plan.Id, [report.Id]) });
            plan.BranchesJson = "[]";
            plan.ScopesJson = WorkDeliveryService.Encode(new[] { release with {
                TicketWorkflow = new(Guid.NewGuid(), []) { Scope = "Release" },
                PredecessorItemIds = [epicId, report.Id], ChildIds = [epicId, report.Id],
                ChildPlanningRevisions = new Dictionary<Guid, long> { [report.Id] = report.PlanningRevision },
                ChildDeliveryDigests = new Dictionary<Guid, string> { [report.Id] = WorkDeliveryService.TaskDeliveryDigest(report, [staffing]) }
            } });
        }
        if (scenario is "retained-hold" or "nested-correction")
        {
            stage.LastOutcomeCode = "prerequisite-unavailable";
            stage.LastSummary = report.WaitingReason = "Repository inputs must belong to declared dependencies in the same approved Story.";
        }
        var original = f.Db.WorkDeliveryPlans.Local.Single(p => p.Id != plan.Id);
        if (corrected) original.Status = "Paused";
        await f.Db.SaveChangesAsync();

        var protection = new EphemeralDataProtectionProvider();
        var client = DispatchProxy.Create<ITrustedSourceControlHostClient, InputHost>();
        var host = (InputHost)client;
        async Task Pulse()
        {
            await using var context = new CSweetDbContext(options);
            await new WorkOrchestrator(context, new AgentWorkInbox(context, protection, TimeProvider.System), null!,
                new WorkDispatchRecoveryTests.Runtime(context), [], TimeProvider.System,
                NullLogger<WorkOrchestrator>.Instance, client).PulseAsync();
        }
        await Pulse();
        if (corrected)
        {
            await using (var held = new CSweetDbContext(options))
            {
                Assert.Equal("prerequisite-unavailable", (await held.WorkStageExecutions.SingleAsync(s => s.Id == stage.Id)).LastOutcomeCode);
                Assert.Empty(held.AgentWorkItems);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(Preflight);
            // A different result is corrected. Only the evidence changes, never the waiting assignment.
            LinkCorrection(original, "prior", scenario == "retained-chain");
            await f.Db.SaveChangesAsync();
            if (retained) await Preflight();
            else await Assert.ThrowsAsync<InvalidOperationException>(Preflight);
            await Pulse();
        }
        await Pulse();
        await using var db = new CSweetDbContext(options);
        var current = await db.WorkStageExecutions.SingleAsync(s => s.Id == stage.Id);
        if (corrected)
            Assert.Equal(original.Status, (await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == original.Id)).Status);
        if (!retained && scenario is not ("fresh" or "retained-hold" or "document-only" or "active-source" or "nested-correction"))
        {
            Assert.Equal("prerequisite-unavailable", current.LastOutcomeCode);
            var holds = await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.missing").ToArrayAsync();
            // Explicit replacement without an accepted mapped repair changes the diagnostic once;
            // replay of either unchanged hold must still produce no duplicate event.
            Assert.Equal(scenario is "retained-replaced" or "retained-source-in-set" ? 2 : 1, holds.Length);
            Assert.Equal(holds.Length, holds.Select(e => e.DataJson).Distinct().Count());
            Assert.False(await db.WorkExecutionAttempts.AnyAsync(a => a.StageExecutionId == stage.Id));
            Assert.Empty(db.AgentWorkItems);
            Assert.Equal(0, host.Inspections);
            return;
        }
        Assert.True(current.LastOutcomeCode is null, current.LastSummary);
        Assert.Null(current.LastSummary);
        Assert.Null((await db.CoreWorkTasks.SingleAsync(t => t.Id == report.Id)).WaitingReason);
        Assert.Equal(retained || scenario is "retained-hold" or "nested-correction" ? 1 : 0,
            await db.WorkOrchestrationEvents.CountAsync(e => e.StageExecutionId == stage.Id && e.EventType == "stage.prerequisite.restored"));
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = install.Id, TickId = Guid.NewGuid(),
            QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        db.Add(runtime);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, protection, TimeProvider.System);
        var session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(),
            AgentInstallationId = install.Id, RuntimeInstanceId = runtime.Id, TickId = runtime.TickId };
        var lease = Assert.IsType<ClaimedAgentWork>(await inbox.ClaimAsync(session, default));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(report.Id, assignment.TaskItemId);
        Assert.Equal(install.Id, assignment.AgentInstallationId);
        Assert.Equal(stage.Id, assignment.StageExecutionId);
        Assert.Equal(1, assignment.Attempt);
        Assert.Equal(report.AssignmentRevision, assignment.AssignmentRevision);
        Assert.Equal(f.Author.Id, assignment.OrganizationUserId);
        var evidence = Assert.Single(assignment.Evidence, e => e.Kind == "dependency-document.v1");
        Assert.Equal(revision.Id, JsonSerializer.Deserialize<JsonElement>(evidence.Value).GetProperty("revisionId").GetGuid());
        Assert.DoesNotContain(assignment.Evidence, e => e.Kind == "corrective-release-input.v1");
        if (retained || scenario is "document-only" or "nested-correction")
        {
            Assert.Null(assignment.Candidate);
            Assert.Equal(0, host.Inspections);
            for (var replay = 0; replay < 2; replay++)
            {
                var reader = new AgentTestHost(new ReportReader(), new AgentTestRuntime());
                var received = await reader.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
                Assert.True(received.Succeeded, received.Error);
                var outcome = received.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
                Assert.Equal(assignment.AttemptId, outcome.AttemptId);
                Assert.Equal(revision.Id, outcome.Output.GetProperty("revisionId").GetGuid());
                await Pulse();
            }
            Assert.Null(await inbox.ClaimAsync(session, default));
            Assert.Single(await db.WorkExecutionAttempts.Where(a => a.StageExecutionId == stage.Id).ToArrayAsync());
            Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "attempt.dispatched" && e.StageExecutionId == stage.Id).ToArrayAsync());
            return;
        }
        Assert.Equal(f.Repositories.Single(), Assert.Single(assignment.Candidate!.Repositories).RepositoryId);
        Assert.Empty(assignment.Candidate.Documents);
        Assert.False(await db.ScopedActionGrants.AnyAsync(g => g.SubjectId == install.Id &&
            (g.Action == GitWorkspaceCapabilities.Prepare || g.Action == GitWorkspaceCapabilities.Publish)));
        Assert.Empty(host.CandidateKeys);
        var service = new WorkDeliveryService(db, new ScopedActionAuthorizationService(db), client, TimeProvider.System, inbox);
        var platform = new AgentTestRuntime().RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
            WorkDeliveryCapabilities.Evidence, (request, ct) => service.ReadEvidenceAsync(f.Org, install.Id, request, ct));
        for (var replay = 0; replay < 2; replay++)
        {
            var reader = new AgentTestHost(new ReportReader(), platform);
            var result = await reader.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(result.Succeeded, result.Error);
            await Pulse();
        }
        Assert.Equal(1, host.Inspections);
        Assert.Null(await inbox.ClaimAsync(session, default));
        var attempt = await db.WorkExecutionAttempts.SingleAsync(a => a.StageExecutionId == stage.Id);
        Assert.Equal(assignment.AttemptId, attempt.Id);
        Assert.Equal(attempt.AgentWorkItemId, (await db.AgentWorkAttempts.SingleAsync()).AgentWorkItemId);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "attempt.dispatched" && e.StageExecutionId == stage.Id).ToArrayAsync());
        (await db.ArtifactRevisions.SingleAsync(r => r.Id == revision.Id)).Content = "Changed after dispatch";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReadEvidenceAsync(f.Org, install.Id, new(plan.Id, assignment.ExecutionId)));

        async Task Preflight()
        {
            await using var context = new CSweetDbContext(options);
            var task = await context.CoreWorkTasks.SingleAsync(t => t.Id == report.Id);
            var delivery = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!);
            var inputs = await WorkOrchestrator.ReadPrerequisitesAsync(context, f.Board,
                WorkDeliveryService.Decode<WorkItemPlanningSpecification>(task.PlanningSpecificationJson!), dependencies, true, default);
            await WorkArtifactRepositoryInput.PreflightDocumentsAsync(context, task, delivery, dependencies, inputs, default);
        }

        void LinkCorrection(WorkDeliveryPlan previous, string digest, bool chain)
        {
            previous.Status = scenario == "retained-paused" ? "Paused" : "Cancelled";
            var next = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = f.Org,
                WorkstreamId = scenario == "retained-wrong-project" ? Guid.NewGuid() : f.Project,
                ManagerOrganizationUserId = scenario == "retained-wrong-manager" ? Guid.NewGuid() : f.Manager.Id, Status = "Completed" };
            var doc = new WorkDeliveryDocumentCandidate(specification.Id, revision.ArtifactId, revision.Id, revision.ContentSha256!);
            var rejected = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = previous.Id, BoardId = f.Board.Id,
                ScopeRevision = previous.ScopeRevision, Scope = "Release", Status = "Superseded",
                CandidateJson = WorkDeliveryService.Encode(new WorkDeliveryCandidate(digest, previous.ScopeRevision, [], [doc])) };
            var finding = new WorkDeliveryFinding { Id = Guid.NewGuid(), PlanId = previous.Id, OrganizationId = f.Org,
                ExecutionId = rejected.Id, Status = scenario == "retained-open-finding" ? "Open" : "Resolved", CandidateDigest = digest };
            var changed = scenario == "retained-replaced" ? specification.Id : Guid.NewGuid();
            var link = new WorkDeliveryCorrection(Guid.NewGuid(), rejected.Id,
                scenario == "retained-stale-link" ? "different" : digest, f.Board.Id, f.Manager.Id, "Completed",
                3, [finding.Id], changed, scenario == "retained-cycle" ? previous.Id : next.Id, [Guid.NewGuid()]);
            if (scenario == "retained-pending") link = link with { Status = "Assigned" };
            if (scenario == "retained-source-in-set") link = link with { SourceItemIds = [changed, specification.Id] };
            previous.CorrectionsJson = WorkDeliveryService.Encode(new[] { link });
            f.Db.AddRange(rejected, finding, next);
            if (chain) { LinkCorrection(next, "second", false); return; }
            if (scenario == "retained-wrong-revision") doc = doc with { RevisionId = Guid.NewGuid() };
            if (scenario == "retained-wrong-digest") doc = doc with { Sha256 = new string('0', 64) };
            WorkDeliveryDocumentCandidate[] accepted = scenario switch
            {
                "retained-no-document" => [],
                "retained-duplicate" => [doc, doc],
                _ => [doc]
            };
            f.Db.Add(new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = next.Id,
                BoardId = scenario == "retained-wrong-board" ? Guid.NewGuid() : f.Board.Id,
                ScopeRevision = next.ScopeRevision, Scope = "Release", Status = scenario == "retained-rejected" ? "Blocked" : "Completed",
                CandidateJson = WorkDeliveryService.Encode(new WorkDeliveryCandidate("accepted", next.ScopeRevision, [], accepted)) });
            if (scenario == "retained-stale-scope") next.ScopeRevision++;
        }
    }

    private static (WorkTask, ArtifactRevision) AddPriorSpecification(HierarchicalDeliveryServiceTests.Fixture f, string scenario)
    {
        var plan = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = f.Org,
            WorkstreamId = scenario == "foreign-project" ? Guid.NewGuid() : f.Project, ManagerOrganizationUserId = f.Manager.Id,
            Status = scenario switch { "paused" => "Paused", "active-source" => "Active", _ => "Completed" } };
        var source = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            ParentWorkTaskId = Guid.NewGuid(), Identifier = "GAME-9", Kind = WorkItemKind.Task, IsExecutable = true,
            Status = WorkTaskStatus.Completed, PlanningRevision = 2, AssignmentRevision = 1,
            DeliverySpecificationJson = WorkDeliveryService.Encode(new WorkItemDeliverySpecification(
                scenario == "external-code" ? f.Repositories.Single() : Guid.Empty, ["Specify"], ["Scoring"])
                { DeliveryKind = scenario == "external-code" ? "Code" : "Artifact", DeliveryPlanId = plan.Id,
                  BaseBranch = scenario == "external-code" ? "csweet/story/earlier" : "" }) };
        var staffing = new WorkItemStageAssignment { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            WorkItemId = source.Id, StageKey = "specialist-execution", PrincipalKind = WorkOrchestrationPrincipalKind.Human,
            OrganizationUserId = f.Technical.Id };
        plan.ScopesJson = WorkDeliveryService.Encode(new[] { new WorkDeliveryScopeSnapshot("Story", source.ParentWorkTaskId,
            f.Board.Id, 1, [source.Id], new(["Specify"], ["Scoring"]), [])
        {
            ChildPlanningRevisions = new Dictionary<Guid, long> { [source.Id] = source.PlanningRevision },
            ChildDeliveryDigests = new Dictionary<Guid, string> { [source.Id] = WorkDeliveryService.TaskDeliveryDigest(source, [staffing]) }
        } });
        if (scenario == "stale-plan") source.PlanningRevision++;
        if (scenario == "changed-staffing") staffing.OrganizationUserId = f.Manager.Id;
        var sprint = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            Status = WorkSprintExecutionStatus.Completed };
        var execution = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = sprint.Id,
            WorkItemId = source.Id, Status = WorkItemExecutionStatus.Completed };
        var worker = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = execution.Id, StageKey = "specialist-execution",
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "completed",
            PrincipalKind = WorkOrchestrationPrincipalKind.Human, OrganizationUserId = f.Technical.Id };
        var review = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = execution.Id, StageKey = "quality",
            Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = scenario == "unreviewed" ? "rejected" : "passed",
            OrganizationUserId = f.Manager.Id };
        var document = new Artifact { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project, TeamId = f.Board.TeamId,
            OriginWorkItemId = source.Id, CreatedByOrganizationUserId = f.Technical.Id, Title = "Scoring specification" };
        const string content = "Ten points per brick.";
        var revision = new ArtifactRevision { Id = Guid.NewGuid(), OrganizationId = f.Org, ArtifactId = document.Id,
            CreatedByOrganizationUserId = f.Technical.Id, Content = content,
            ContentSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))) };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = worker.Id,
            Status = WorkExecutionAttemptStatus.Completed, Attempt = 1 };
        attempt.ResultJson = WorkDeliveryService.Encode(new WorkExecutionOutcomeV1(worker.Id, attempt.Id, WorkExecutionDispositions.Completed,
            "completed", "Delivered", new WorkArtifactDelivery(document.Id, revision.Id, revision.ContentSha256).ToOutput(), [], []));
        f.Db.AddRange(plan, source, staffing, sprint, execution, worker, review, document, revision, attempt);
        if (scenario.StartsWith("retained-") && scenario != "retained-hold")
        {
            var quality = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = review.Id,
                Status = WorkExecutionAttemptStatus.Completed, Attempt = 1 };
            var result = new WorkArtifactQualityResult(document.Id,
                scenario == "retained-mismatched-review" ? Guid.NewGuid() : revision.Id, revision.ContentSha256, true, "Passed", [], []);
            quality.ResultJson = WorkDeliveryService.Encode(new WorkExecutionOutcomeV1(review.Id, quality.Id,
                WorkExecutionDispositions.Completed, "passed", "Reviewed", JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web), [], []));
            f.Db.Add(quality);
        }
        return (source, revision);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Corrective_report_reads_the_next_review_merge_and_reauthorizes_its_inputs(bool reportOnly)
    {
        await using var f = new HierarchicalDeliveryServiceTests.Fixture(false, new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        await f.Seed();
        await f.Activate(await f.Configure());
        var db = f.Db;
        var plan = await db.WorkDeliveryPlans.SingleAsync();
        var parent = new WorkDeliveryPlan { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project,
            ManagerOrganizationUserId = plan.ManagerOrganizationUserId, Status = "Paused" };
        var rejection = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = parent.Id, ScopeRevision = parent.ScopeRevision,
            Scope = "Release", BoardId = f.Board.Id, Status = "Blocked" };
        WorkTask Report(Guid planId, params Guid[] sources) => new() { Id = Guid.NewGuid(), OrganizationId = f.Org,
            BoardId = f.Board.Id, ParentWorkTaskId = f.Story.Id, Kind = WorkItemKind.Task, IsExecutable = true,
            PlanningRevision = 1, AssignmentRevision = 1, Status = WorkTaskStatus.Completed,
            DeliverySpecificationJson = WorkDeliveryService.Encode(new WorkItemDeliverySpecification(Guid.Empty, ["Report"], ["Measured"])
                { DeliveryPlanId = planId, DeliveryKind = "Artifact", DependencyItemIds = sources }) };
        var prior = Report(parent.Id);
        var report = Report(plan.Id, prior.Id);
        report.Status = WorkTaskStatus.Ready;
        report.Identifier = "REPORT-2";
        var (install, staffing, _) = AddReportStage(f, report);
        var correction = new WorkDeliveryCorrection(Guid.NewGuid(), rejection.Id, "digest", f.Board.Id, parent.ManagerOrganizationUserId,
            "Assigned", 3, [Guid.NewGuid()], prior.Id, plan.Id, [report.Id, f.Task.Id]);
        var client = DispatchProxy.Create<ITrustedSourceControlHostClient, InputHost>();
        var host = (InputHost)client;
        host.ExpectedCommit = new string('e', 40);
        var rejected = new WorkDeliveryCandidate("digest", parent.ScopeRevision,
            [new(f.Repositories[0], "csweet/release/initial", "main", host.Head, host.Target, new string('f',40))],
            [new(prior.Id, Guid.NewGuid(), Guid.NewGuid(), new string('b',64))]);
        rejection.CandidateJson = WorkDeliveryService.Encode(rejected);
        if (reportOnly) correction = correction with { RemediationTaskIds = [report.Id] };
        parent.CorrectionsJson = WorkDeliveryService.Encode(new[] { correction });
        var scopes = WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson);
        var story = scopes.Single(s => s.Scope == "Story");
        var prep = story.TicketWorkflow!.TicketId;
        var release = scopes.Single(s => s.Scope == "Release") with {
            ChildIds = [prep, report.Id], PredecessorItemIds = [prep, report.Id],
            ChildPlanningRevisions = new Dictionary<Guid, long> { [report.Id] = 1 },
            ChildDeliveryDigests = new Dictionary<Guid, string> { [report.Id] = WorkDeliveryService.TaskDeliveryDigest(report, [staffing]) }
        };
        if (reportOnly)
        {
            release = release with { ChildIds = [report.Id], PredecessorItemIds = [prior.Id, report.Id] };
            plan.BranchesJson = WorkDeliveryService.Encode(WorkDeliveryService.Decode<WorkDeliveryBranchBinding[]>(plan.BranchesJson)
                .Where(b => b.Scope == "Release").ToArray());
        }
        plan.ScopesJson = WorkDeliveryService.Encode(reportOnly ? new[] { release } : new[] { story, release });
        var releaseId = (await db.WorkDeliveryExecutions.SingleAsync(e => e.PlanId == plan.Id && e.Scope == "Release")).Id;
        var execution = await db.WorkDeliveryExecutions.SingleAsync(e => e.PlanId == plan.Id && e.Scope == "Story");
        db.AddRange(prior, report, parent, rejection);
        await db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        Task Pulse() => new WorkOrchestrator(db, inbox, null!, new WorkDispatchRecoveryTests.Runtime(db), [],
            TimeProvider.System, NullLogger<WorkOrchestrator>.Instance, client).PulseAsync();
        if (reportOnly) host.Target = new string('1',40);
        await Pulse();
        await Pulse();
        Assert.Contains(reportOnly ? "branch has moved" : "source preparation",
            (await db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == report.Id)).WaitingReason);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.missing").ToArrayAsync());
        Assert.Empty(await db.WorkExecutionAttempts.ToArrayAsync());
        Assert.Empty(host.CandidateKeys);
        if (reportOnly) host.Target = rejected.Repositories.Single().TargetCommitSha;
        else
        {
            Assert.Equal(0, host.Inspections);
            // Each visit clears tracked entities. Advance the persisted preparation fixture.
            execution = await db.WorkDeliveryExecutions.SingleAsync(e => e.Id == execution.Id);
            execution.Status = "Completed";
            var prepared = await db.CoreWorkTasks.SingleAsync(t => t.Id == f.Task.Id);
            prepared.Status = WorkTaskStatus.Completed;
            prepared.MergeStatus = "Merged";
            prepared.MergeCommitSha = new string('d', 40);
            db.Add(new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = f.Org, PlanId = plan.Id, WorkItemId = f.Task.Id,
                RepositoryId = f.Repositories[0], Status = "Completed", CandidateCommitSha = prepared.MergeCommitSha });
            await db.SaveChangesAsync();
            await Pulse();
            Assert.Empty(await db.WorkExecutionAttempts.ToArrayAsync());
            db.Add(new WorkDeliveryPromotion { Id = Guid.NewGuid(), ExecutionId = execution.Id, RepositoryId = f.Repositories[0],
                Status = "Completed", SourceCommitSha = prepared.MergeCommitSha, MergeCommitSha = host.Head });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Pulse();
        await Pulse();
        var runtime = new AgentRuntimeInstance { Id = Guid.NewGuid(), AgentInstallationId = install.Id, TickId = Guid.NewGuid(),
            QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        db.Add(runtime);
        await db.SaveChangesAsync();
        var lease = await inbox.ClaimAsync(new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = f.Org.ToString(),
            AgentInstallationId = install.Id, RuntimeInstanceId = runtime.Id, TickId = runtime.TickId }, default);
        Assert.NotNull(lease);
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(report.Id, assignment.TaskItemId);
        Assert.Equal(assignment.AttemptId, (await db.WorkExecutionAttempts.SingleAsync()).Id);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.prerequisite.restored").ToArrayAsync());
        var candidate = Assert.IsType<WorkDeliveryCandidate>(assignment.Candidate);
        var repository = Assert.Single(candidate.Repositories);
        Assert.Equal("csweet/release/initial", repository.SourceBranch);
        Assert.Equal("main", repository.TargetBranch);
        Assert.Equal(host.Head, repository.SourceCommitSha);
        Assert.Equal(host.Target, repository.TargetCommitSha);
        Assert.Equal(host.ExpectedCommit, repository.CandidateCommitSha);
        Assert.NotEqual(rejected.Repositories[0].CandidateCommitSha, repository.CandidateCommitSha);
        var key = $"candidate:{releaseId:N}:{host.Head}:{host.Target}";
        Assert.Equal(key, Assert.Single(host.CandidateKeys));
        var evidence = Assert.Single(assignment.Evidence, x => x.Kind == "corrective-release-input.v1");
        var context = JsonSerializer.Deserialize<JsonElement>(evidence.Value);
        Assert.Equal(releaseId, context.GetProperty("releaseExecutionId").GetGuid());
        Assert.Equal(host.ExpectedCommit, context.GetProperty("inputs")[0].GetProperty("reviewCommit").GetString());
        host.ExpectedBranch = "csweet/candidate/" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        var service = new WorkDeliveryService(db, new ScopedActionAuthorizationService(db), client, TimeProvider.System, inbox);
        var platform = new AgentTestRuntime().RegisterCapability<ReadWorkDeliveryEvidenceRequest, WorkDeliveryEvidenceResponse>(
            WorkDeliveryCapabilities.Evidence, (request, ct) => service.ReadEvidenceAsync(f.Org, install.Id, request, ct));
        for (var replay = 0; replay < 2; replay++)
        {
            var worker = new AgentTestHost(new ReportReader(), platform);
            var result = await worker.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
            Assert.True(result.Succeeded, result.Error);
        }
        Assert.Single(await db.AgentWorkAttempts.ToArrayAsync());
        var review = await service.PrepareCandidateAsync(plan,
            await db.WorkDeliveryExecutions.SingleAsync(e => e.Id == releaseId), default);
        Assert.Equal(repository, Assert.Single(review.Repositories));
        Assert.NotEqual(candidate.Digest, review.Digest);
        Assert.Equal([key, key], host.CandidateKeys);
        Task<WorkExecutionAssignment> Pin() => WorkArtifactRepositoryInput.PinAsync(db, client, report, assignment, default);
        db.ChangeTracker.Clear();
        host.Head = new string('b', 40);
        await Assert.ThrowsAsync<InvalidOperationException>(Pin);
        Assert.Equal(candidate.Digest, (await WorkArtifactRepositoryInput.AuthorizeAssignmentAsync(db, report, assignment, default)).Digest);
        if (reportOnly)
            (await db.WorkDeliveryExecutions.SingleAsync(e => e.Id == rejection.Id)).CandidateJson =
                WorkDeliveryService.Encode(rejected with { Documents = [] });
        else (await db.WorkDeliveryPromotions.SingleAsync()).MergeCommitSha = host.Head;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WorkArtifactRepositoryInput.AuthorizeAssignmentAsync(db, report, assignment, default));
        (await db.WorkDeliveryPlans.SingleAsync(p => p.Id == parent.Id)).CorrectionsJson = "[]";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(Pin);
    }

    private static (AgentInstallation, WorkItemStageAssignment, WorkStageExecution) AddReportStage(
        HierarchicalDeliveryServiceTests.Fixture f, WorkTask report)
    {
        var db = f.Db;
        var install = new AgentInstallation { Id = Guid.NewGuid(), BusinessId = f.Org.ToString(), IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active, SetupState = PluginSetupState.Ready,
            Grant = new AgentInstallationGrant { Id = Guid.NewGuid(), ProvidedCapabilitiesJson = """["work.execution.run"]""" },
            PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"provides":[{"name":"work.execution.run"}]}""" } };
        f.Author.AgentInstallationId = install.Id;
        f.Author.EmployeeType = EmployeeType.Agent;
        var staffing = new WorkItemStageAssignment { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            WorkItemId = report.Id, StageKey = "specialist-execution", PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
            OrganizationUserId = f.Author.Id, AgentInstallationId = install.Id };
        var policy = new CSweet.Domain.WorkManagement.WorkOrchestrationPolicyRevision { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id };
        policy.Stages.Add(new() { Id = Guid.NewGuid(), PolicyRevisionId = policy.Id, Key = staffing.StageKey,
            Type = WorkOrchestrationStageType.AgentExecution, TimeoutSeconds = 300 });
        var sprint = new CSweet.Domain.WorkManagement.WorkSprint { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id,
            Status = WorkSprintStatus.Active, StartedAt = DateTimeOffset.UtcNow };
        report.SprintId = sprint.Id;
        var run = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, SprintId = sprint.Id,
            PolicyRevisionId = policy.Id, Status = WorkSprintExecutionStatus.Active,
            AssignmentSnapshotJson = JsonSerializer.Serialize(new[] { new { workItemId = report.Id, stageKey = staffing.StageKey,
                principalKind = 1, agentInstallationId = install.Id } }) };
        var item = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = run.Id, WorkItemId = report.Id,
            CurrentStageKey = staffing.StageKey, Status = WorkItemExecutionStatus.Pending };
        item.Stages.Add(new() { Id = Guid.NewGuid(), ItemExecutionId = item.Id, StageKey = staffing.StageKey,
            StageType = WorkOrchestrationStageType.AgentExecution, Status = WorkStageExecutionStatus.Pending,
            PrincipalKind = staffing.PrincipalKind, OrganizationUserId = f.Author.Id, AgentInstallationId = install.Id });
        db.AddRange(install, staffing, policy, sprint, run, item);
        return (install, staffing, item.Stages.Single());
    }

    private sealed class ReportReader : CSweetAgentBase
    {
        public override string AgentId => "com.example.report-reader";
        public override string Version => "1.0.0";
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken ct)
        {
            var assignment = DeserializePayload<WorkExecutionAssignment>(request.Arguments)!;
            if (assignment.Candidate is null)
            {
                var evidence = Assert.Single(assignment.Evidence, e => e.Kind == "dependency-document.v1");
                return Observed(new { revisionId = JsonSerializer.Deserialize<JsonElement>(evidence.Value)
                    .GetProperty("revisionId").GetGuid() });
            }
            var repository = Assert.Single(assignment.Candidate.Repositories);
            var input = await context.Platform.Work.ReadDeliveryEvidenceAsync(
                new(assignment.DeliveryPlanId!.Value, assignment.ExecutionId, repository.RepositoryId), ct);
            Assert.Equal(assignment.Candidate!.Digest, input.Candidate.Digest);
            Assert.Equal(repository.CandidateCommitSha, input.CommitSha);
            Assert.Equal(new byte[] { 1, 2 }, input.Archive);
            return Observed(new { input.Candidate.Digest });

            // This probe observes pickup and reads evidence. It cannot publish a deliverable.
            AgentWorkResult Observed(object output) => AgentWorkResult.Success(new WorkExecutionOutcomeV1(
                assignment.StageExecutionId, assignment.AttemptId, WorkExecutionDispositions.Blocked, "blocked",
                "Input read. No report was authored by this probe.", JsonSerializer.SerializeToElement(output, JsonSerializerOptions.Web),
                [], ["Report authoring is outside the pickup fixture."]));
        }
    }

    [Theory]
    [InlineData("current", true)]
    [InlineData("paused", false)]
    [InlineData("lease", false)]
    [InlineData("finished", false)]
    [InlineData("reassigned", false)]
    [InlineData("planning", false)]
    [InlineData("grant", false)]
    [InlineData("member", false)]
    [InlineData("connection", false)]
    [InlineData("dependency", false)]
    [InlineData("dependency-reworked", false)]
    [InlineData("scope", false)]
    [InlineData("wait-source", true)]
    [InlineData("wait-attempt", true)]
    [InlineData("wait-owner", true)]
    [InlineData("wait-traversal", true)]
    public async Task SavedArtifactInputIsNarrowAndReauthorizedOnEveryRead(string change, bool allowed)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(false);
        await f.Activate(await f.Configure());
        var plan = await f.Db.WorkDeliveryPlans.SingleAsync();
        var input = new WorkTask { Id=Guid.NewGuid(), OrganizationId=f.Org,BoardId=f.Board.Id,ParentWorkTaskId=f.Story.Id,
            Kind=WorkItemKind.Task,IsExecutable=true,PlanningRevision=1,AssignmentRevision=1,
            PlanningSpecificationJson=WorkDeliveryService.Encode(new WorkItemPlanningSpecification(["Inspect"],["Observed"]) {DeliveryKind="Artifact",DependencyItemIds=[f.Task.Id]}),
            DeliverySpecificationJson=WorkDeliveryService.Encode(new WorkItemDeliverySpecification(Guid.Empty,["Inspect"],["Observed"])
                {DeliveryKind="Artifact",DeliveryPlanId=plan.Id,DependencyItemIds=[f.Task.Id]}) };
        f.Db.Add(input);
        var installation=Guid.NewGuid(); f.Author.AgentInstallationId=installation;
        f.Db.AgentInstallations.Add(new() {Id=installation,BusinessId=f.Org.ToString(),IsEnabled=true,RevisionStatus=PluginRevisionStatus.Active,SetupState=PluginSetupState.Ready});
        var staffing=new WorkItemStageAssignment {Id=Guid.NewGuid(),OrganizationId=f.Org,BoardId=f.Board.Id,WorkItemId=input.Id,
            StageKey="specialist-execution",PrincipalKind=WorkOrchestrationPrincipalKind.AgentInstallation,OrganizationUserId=f.Author.Id,AgentInstallationId=installation};
        f.Db.Add(staffing);
        var scopes=WorkDeliveryService.Decode<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson).Select(s=>s.ItemId==f.Story.Id?s with {
            ChildIds=s.ChildIds.Append(input.Id).ToArray(),
            ChildPlanningRevisions=s.ChildPlanningRevisions.Append(new KeyValuePair<Guid,long>(input.Id,1)).ToDictionary(x=>x.Key,x=>x.Value),
            ChildDeliveryDigests=s.ChildDeliveryDigests.Append(new KeyValuePair<Guid,string>(input.Id,WorkDeliveryService.TaskDeliveryDigest(input,[staffing]))).ToDictionary(x=>x.Key,x=>x.Value)
        }:s).ToArray();
        plan.ScopesJson=WorkDeliveryService.Encode(scopes);
        f.Task.Status=WorkTaskStatus.Completed;f.Task.MergeStatus="Merged";f.Task.MergeCommitSha=new string('d',40);
        f.Db.Add(new WorkTaskIntegrationReceipt {Id=Guid.NewGuid(),OrganizationId=f.Org,PlanId=plan.Id,WorkItemId=f.Task.Id,
            RepositoryId=f.Repositories[0],Status="Completed",CandidateCommitSha=f.Task.MergeCommitSha});
        var sprint=new WorkSprintExecution {Id=Guid.NewGuid(),OrganizationId=f.Org,BoardId=f.Board.Id,Status=WorkSprintExecutionStatus.Active};
        var execution=new WorkItemExecution {Id=Guid.NewGuid(),WorkItemId=input.Id,SprintExecutionId=sprint.Id,CurrentStageKey="specialist-execution"};
        var stage=new WorkStageExecution {Id=Guid.NewGuid(),ItemExecutionId=execution.Id,StageKey="specialist-execution",Status=WorkStageExecutionStatus.Running,
            OrganizationUserId=f.Author.Id,AgentInstallationId=installation};
        var attempt=new WorkExecutionAttempt {Id=Guid.NewGuid(),StageExecutionId=stage.Id,Attempt=1,Status=WorkExecutionAttemptStatus.Running};
        f.Db.AddRange(sprint,execution,stage,attempt);
        f.Db.ScopedActionGrants.Add(new() {Id=Guid.NewGuid(),OrganizationId=f.Org,SubjectKind=GrantSubjectKind.AgentInstallation,SubjectId=installation,
            ScopeKind=GrantScopeKind.WorkItem,ScopeId=input.Id,Action=CSweet.Contracts.WorkManagement.WorkItemActions.Read});
        await f.Db.SaveChangesAsync();
        var client=DispatchProxy.Create<ITrustedSourceControlHostClient, InputHost>(); var host=(InputHost)client;
        var assignment=JsonSerializer.Deserialize<WorkExecutionAssignment>("{}")! with {OrganizationId=f.Org,OrganizationUserId=f.Author.Id,AgentInstallationId=installation,
            ExecutionId=execution.Id,StageExecutionId=stage.Id,AttemptId=attempt.Id,ItemId=input.Id,BoardId=f.Board.Id,PlanningRevision=1,AssignmentRevision=1,
            DeliveryPlanId=plan.Id,ScopeRevision=plan.ScopeRevision,WorkstreamId=f.Project,StageKey=stage.StageKey,Scope="Task",SprintExecutionId=sprint.Id,SprintId=Guid.NewGuid(),PolicyRevisionId=Guid.NewGuid(),
            Item=JsonSerializer.SerializeToElement(new {}),Input=JsonSerializer.SerializeToElement(new {}),PriorOutcomes=[],Evidence=[]};
        assignment=await WorkArtifactRepositoryInput.PinAsync(f.Db,client,input,assignment,default);
        Assert.DoesNotContain(assignment.Evidence, e => e.Kind == "corrective-release-input.v1");
        Assert.NotNull(assignment.Candidate); Assert.Equal(host.Head,assignment.Candidate.Repositories.Single().CandidateCommitSha);
        var inbox=new AgentWorkInbox(f.Db,new EphemeralDataProtectionProvider(),TimeProvider.System);
        var work=await inbox.EnqueueAsync(f.Org.ToString(),installation,AgentWorkKind.Capability,"work.execution.run.v1",
            JsonSerializer.SerializeToElement(assignment,WorkDeliveryService.Json),"input-test",DateTimeOffset.UtcNow.AddHours(1),"","","WorkStageExecution",stage.Id.ToString("D"));
        work.Status=AgentWorkStatus.Leased;
        var lease=new AgentWorkAttempt {Id=Guid.NewGuid(),AgentWorkItemId=work.Id,LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(10)};
        f.Db.AgentWorkAttempts.Add(lease);
        attempt.AgentWorkItemId=work.Id;await f.Db.SaveChangesAsync();
        var service=new WorkDeliveryService(f.Db,new ScopedActionAuthorizationService(f.Db),client,TimeProvider.System,inbox);
        var request=new ReadWorkDeliveryEvidenceRequest(plan.Id,execution.Id);
        Assert.Equal(assignment.Candidate.Digest,(await service.ReadEvidenceAsync(f.Org,installation,request)).Candidate.Digest);
        // A moving Story never silently repins a durable attempt.
        host.Head=new string('b',40);
        Assert.Equal(new string('a',40),(await service.ReadEvidenceAsync(f.Org,installation,request)).Candidate.Repositories.Single().CandidateCommitSha);
        var snapshot = await service.ReadEvidenceAsync(f.Org,installation,request with { RepositoryId=f.Repositories[0] });
        Assert.Equal(new string('a',40),snapshot.CommitSha); Assert.Equal(new byte[]{1,2},snapshot.Archive);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(snapshot.Archive!)),snapshot.ArchiveSha256);
        Assert.NotEqual("file-manifest-digest",snapshot.ArchiveSha256);
        host.WrongCommit=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ReadEvidenceAsync(f.Org,installation,request with {RepositoryId=f.Repositories[0]}));
        host.WrongCommit=false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.ReadEvidenceAsync(f.Org,f.Qa.Id,request));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.ReadEvidenceAsync(f.Org,installation,request with {RepositoryId=Guid.NewGuid()}));
        switch(change)
        {
            case "paused": plan.Status="Paused";break;
            case "scope": plan.ScopeRevision++;break;
            case "lease": work.Attempts.Single().LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(-1);break;
            case "finished": stage.Status=WorkStageExecutionStatus.Completed;break;
            case "reassigned": stage.AgentInstallationId=Guid.NewGuid();break;
            case "planning": input.PlanningRevision++;break;
            case "grant": (await f.Db.TeamRepositoryPolicies.SingleAsync()).DisabledAt=DateTimeOffset.UtcNow;break;
            case "member": (await f.Db.TeamMemberships.SingleAsync(m=>m.OrganizationUserId==f.Author.Id)).EndedAt=DateTimeOffset.UtcNow;break;
            case "connection": (await f.Db.SourceControlConnections.SingleAsync()).Status=SourceControlConnectionStatus.Disconnected;break;
            case "dependency": f.Task.Status=WorkTaskStatus.Running;break;
            case "dependency-reworked":
                f.Task.MergeCommitSha=new string('e',40);
                f.Db.WorkTaskIntegrationReceipts.Add(new() {Id=Guid.NewGuid(),OrganizationId=f.Org,PlanId=plan.Id,WorkItemId=f.Task.Id,
                    RepositoryId=f.Repositories[0],Status="Completed",CandidateCommitSha=f.Task.MergeCommitSha});
                break;
        }
        await f.Db.SaveChangesAsync();
        if(allowed) Assert.Equal(assignment.Candidate.Digest,(await service.ReadEvidenceAsync(f.Org,installation,request)).Candidate.Digest);
        else Assert.NotNull(await Record.ExceptionAsync(()=>service.ReadEvidenceAsync(f.Org,installation,request)));
        // Artifact browser waits must use the same pinned authority without inventing a
        // writable Git workspace. This is a completed inbox handoff, so no live lease remains.
        work.Status=AgentWorkStatus.Completed;
        var environment = new CSweet.Domain.Compute.ComputeEnvironment { Id=Guid.NewGuid(), OrganizationId=f.Org,
            InstallationId=installation, WorkstreamId=f.Project, State=CSweet.Domain.Compute.ComputeLifecycleState.Busy,
            Generation=1, ProviderId="test", ProviderNodeId=Guid.NewGuid() };
        var operation = new CSweet.Domain.Compute.ComputeOperation { Id=Guid.NewGuid(), OrganizationId=f.Org,
            InstallationId=installation, EnvironmentId=environment.Id, Generation=1, Status="Dispatching" };
        f.Db.AddRange(environment,operation);await f.Db.SaveChangesAsync();
        if(change == "wait-attempt")
        {
            var otherAssignment = assignment with { AttemptId=Guid.NewGuid() };
            var other = await inbox.EnqueueAsync(f.Org.ToString(),installation,AgentWorkKind.Capability,"work.execution.run.v1",
                JsonSerializer.SerializeToElement(otherAssignment,WorkDeliveryService.Json),"other-input",DateTimeOffset.UtcNow.AddHours(1),"","","WorkStageExecution",stage.Id.ToString("D"));
            other.Status=AgentWorkStatus.Completed; attempt.AgentWorkItemId=other.Id;
        }
        if(change == "wait-owner") work.AgentInstallationId=Guid.NewGuid();
        if(change == "wait-traversal") execution.Traversal++;
        await f.Db.SaveChangesAsync();
        var now=DateTimeOffset.UtcNow;
        var wait = new WorkOrchestrator.QaComputeWait(new string(change == "wait-source" ? 'b' : 'a',40),new string('c',64),environment.Id,[operation.Id],now.AddMinutes(5));
        var outcome = new WorkExecutionOutcomeV1(stage.Id,attempt.Id,WorkExecutionDispositions.Completed,"awaiting-compute",
            "Browser testing continues",JsonSerializer.SerializeToElement(wait,WorkDeliveryService.Json),[],[]);
        var orchestrator = new WorkOrchestrator(f.Db,inbox,null!,null!,[],TimeProvider.System,null!);
        var error = await orchestrator.AcceptComputeWaitAsync(sprint,stage,attempt,outcome,now,default);
        Assert.Equal(change is "current" or "lease",error is null);
        Assert.Empty(f.Db.SourceControlWorkspaces);
        Assert.Empty(f.Db.SourceControlValidations);
        if(error is null)
        {
            Assert.Equal(WorkStageExecutionStatus.Backoff,stage.Status);
            Assert.Equal(WorkExecutionAttemptStatus.Completed,attempt.Status);
            Assert.Equal(now.AddMinutes(5),stage.RetryAt);
        }
        Assert.Equal(1,host.Inspections);
    }
    public class InputHost : DispatchProxy
    {
        public string ExpectedBranch = "csweet/story/one";
        public string ExpectedCommit = new('a',40);
        public string Target = new('c',40);
        public List<string> CandidateKeys = [];
        public string Head=new('a',40); public int Inspections; public bool WrongCommit;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if(method!.Name==nameof(ITrustedSourceControlHostClient.PrepareInternalWorkspaceAsync))
            {
                var request=(InternalGitWorkspaceRequest)args![0]!;
                Assert.Equal(ExpectedBranch,request.Branch); Assert.Equal(ExpectedCommit,request.ExpectedSha);
                return Task.FromResult(new TrustedWorkspaceSnapshot("input",WrongCommit?Head:request.ExpectedSha!,false,[1,2],"file-manifest-digest",1,2));
            }
            if(method!.Name!=nameof(ITrustedSourceControlHostClient.DeliveryBranchAsync)) throw new NotSupportedException(method.Name);
            var op = (DeliveryBranchOperation)args![0]!;
            if (op.Operation == "candidate")
            {
                Assert.Equal(Head, op.ExpectedSourceSha);
                Assert.Equal(Target, op.ExpectedTargetSha);
                CandidateKeys.Add(op.IdempotencyKey);
                return Task.FromResult(new DeliveryBranchResult(Head, Target, ExpectedCommit));
            }
            Assert.Equal("inspect", op.Operation);
            Inspections++; return Task.FromResult(new DeliveryBranchResult(Head,Target,null));
        }
    }
}
