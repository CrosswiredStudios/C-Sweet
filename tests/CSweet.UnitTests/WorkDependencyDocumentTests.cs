using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class WorkDependencyDocumentTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Incomplete_proposal_cannot_be_assigned_until_all_reviewed_members_exist()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid(); var board = Guid.NewGuid(); var session = Guid.NewGuid();
        var group = CSweet.Agent.SDK.RefinementPublication.Group(["first","second"]);
        WorkTask Member(string key) => new() { Id=Guid.NewGuid(), BoardId=board, OrganizationId=org,
            ProposalItemKey=key, ProposalArtifactDigest="digest", ProposalCoordinationSessionId=session,
            IsExecutable=true, Status=WorkTaskStatus.Ready, PlanningSpecificationJson=JsonSerializer.Serialize(
                new Shared.WorkItemPlanningSpecification(["Required"],["Verify"],[group]), Json) };
        await using var db = new CSweetDbContext(options);
        var first = Member("first");
        db.Add(first);
        await db.SaveChangesAsync();
        first.Status=WorkTaskStatus.Assigned;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await using var restart = new CSweetDbContext(options);
        var retained = await restart.CoreWorkTasks.SingleAsync();
        Assert.Equal(WorkTaskStatus.Ready, retained.Status);
        restart.Add(Member("second"));
        await restart.SaveChangesAsync();
        retained.Status=WorkTaskStatus.Assigned;
        await restart.SaveChangesAsync();
        Assert.Equal(2,await restart.CoreWorkTasks.CountAsync());
    }

    [Fact]
    public async Task Only_the_active_document_writer_can_revise_the_pinned_base()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org=Guid.NewGuid(); var project=Guid.NewGuid(); var installation=Guid.NewGuid(); var prior=Guid.NewGuid();
        var board=new WorkBoard { Id=Guid.NewGuid(), OrganizationId=org, WorkstreamId=project };
        var document=new Artifact { Id=Guid.NewGuid(), WorkstreamId=project, OrganizationId=org, LatestRevisionId=prior };
        var scope=new CSweet.Agent.SDK.EvidenceWriteScope([],[]) { Claims=[
            new("document",project,document.Id.ToString(),CSweet.Agent.SDK.ResourceAccess.Write,PriorRevisionId:prior)] };
        await using var db = new CSweetDbContext(options);
        db.AddRange(board,document);
        await db.SaveChangesAsync();
        var task = new WorkTask { Id=Guid.NewGuid(), BoardId=board.Id, OrganizationId=org,
            AssignedAgentInstallationId=installation, Status=WorkTaskStatus.Running, PlanningSpecificationJson=JsonSerializer.Serialize(
                new Shared.WorkItemPlanningSpecification(["Update"],["Verify"],[scope.Constraint()]),Json) };
        db.Add(task);
        await db.SaveChangesAsync();
        var revision=new ArtifactRevision { Id=Guid.NewGuid(), ArtifactId=document.Id, OrganizationId=org,
            CreatedByAgentInstallationId=Guid.NewGuid(), BaseRevisionId=prior };
        db.Add(revision);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>db.SaveChangesAsync());
        revision.CreatedByAgentInstallationId=installation;
        revision.BaseRevisionId=Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>db.SaveChangesAsync());
        revision.BaseRevisionId=prior;
        await db.SaveChangesAsync();
        Assert.Single(await db.ArtifactRevisions.ToListAsync());
    }

    [Fact]
    public void Complete_publication_diff_checks_deletions_and_other_writers()
    {
        var scope = new CSweet.Contracts.SourceControl.ReviewedFileBoundary(["new.ts"], []);
        scope.Verify(["new.ts"]);
        Assert.Throws<InvalidOperationException>(()=>scope.Verify(["removed.ts","new.ts"]));
        Assert.Throws<InvalidOperationException>(()=>new CSweet.Contracts.SourceControl.ReviewedFileBoundary(
            null, ["claimed.ts"]).Verify(["claimed.ts"]));
    }

    [Fact]
    public async Task Publication_rechecks_review_ownership_and_the_actual_edits_after_planning()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var board = Guid.NewGuid();
        var org = Guid.NewGuid();
        var scope = new CSweet.Agent.SDK.EvidenceWriteScope(["src/engine.ts"],[Guid.NewGuid()]);
        var task = new WorkTask { Id = Guid.NewGuid(), BoardId = board, OrganizationId = org,
            PlanningSpecificationJson = JsonSerializer.Serialize(new Shared.WorkItemPlanningSpecification(
                ["Repair"], ["Verify"], [scope.Constraint()]), Json) };
        var review = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board, IsExecutable = false,
            Status = WorkTaskStatus.Ready, Description = "Review disputed evidence in tests/results.json" };
        db.CoreWorkTasks.AddRange(task,review);
        await db.SaveChangesAsync();
        var issued = await WorkEvidenceOwnership.ReadAsync(db,org,task.Id,default);
        Assert.NotNull(issued);
        issued.VerifyChanges(["src/engine.ts"]);
        Assert.Throws<InvalidOperationException>(()=>issued.VerifyChanges(["src/engine.ts", "tests/results.json"]));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>WorkEvidenceOwnership.CheckAsync(db,org,board,
            Guid.Empty,scope with { Targets=["src/other.ts"] },default));
        review.Description = "Also review SRC/engine.ts";
        await db.SaveChangesAsync();
        Assert.NotNull(await WorkEvidenceOwnership.ReadAsync(db,org,task.Id,default));
        review.Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync();
        Assert.NotNull(await WorkEvidenceOwnership.ReadAsync(db,org,task.Id,default));
    }

    [Fact]
    public async Task Overlap_favors_ready_independent_edits_without_holding_work_or_delaying_prerequisites()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var run = new WorkSprintExecution();
        var repository = Guid.NewGuid();
        var worker = Guid.NewGuid();
        WorkStageExecution Add(string description, string branch = "team")
        {
            var ticket = new WorkTask { Id = Guid.NewGuid(), Description = description, DeliverySpecificationJson =
                JsonSerializer.Serialize(new Shared.WorkItemDeliverySpecification(repository, [], []) { BaseBranch = branch }, Json) };
            var item = new WorkItemExecution { WorkItem = ticket, WorkItemId = ticket.Id, Status = WorkItemExecutionStatus.Pending };
            var stage = new WorkStageExecution { ItemExecution = item, AgentInstallationId = worker, StageKey = "development" };
            item.Stages.Add(stage);
            run.Items.Add(item);
            return stage;
        }
        var first = Add("Adjust src/main.ts and docs/report.md.");
        first.AgentInstallationId = Guid.NewGuid();
        var shared = Add("Planned edits: src/main.ts, ../bad, /root");
        var separate = Add("Uses src/main.ts\nPlanned edits: src/module.ts");
        var otherBranch = Add("Planned edits: src/main.ts", "unrelated");
        var scopes = await WorkChangeScopes.ReadAsync(db, run, default);
        Assert.Equal(["src/main.ts"], WorkChangeScopes.PlannedPaths(shared.ItemExecution!.WorkItem!.Description!));
        Assert.Equal([first, shared, separate], scopes.PreferIndependent([first, shared, separate]));
        first.Status = WorkStageExecutionStatus.Dispatching;
        Assert.Equal([first, separate, shared], scopes.PreferIndependent([first, shared, separate]));
        Assert.Equal([first, otherBranch, shared], scopes.PreferIndependent([first, shared, otherBranch]));
        first.ItemExecution!.Status = WorkItemExecutionStatus.Running;
        Assert.Equal([shared], scopes.PreferIndependent([shared]));
        otherBranch.ItemExecution!.WorkItem!.Dependencies.Add(new() { DependsOnWorkItemId = shared.ItemExecution.WorkItemId });
        Assert.Equal(1, WorkOrchestrator.DownstreamCounts(run)[shared.ItemExecution.WorkItemId]);
        scopes = await WorkChangeScopes.ReadAsync(db, run, default);
        Assert.Equal([shared, separate], scopes.PreferIndependent([shared, separate]));
    }

    [Fact]
    public async Task Submitted_paths_are_advisory_only_for_the_current_unmerged_assignment()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid();
        var repo = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org };
        var run = new WorkSprintExecution { BoardId = board.Id, OrganizationId = org };
        var spec = JsonSerializer.Serialize(new Shared.WorkItemDeliverySpecification(repo, [], []) { BaseBranch = "shared" }, Json);
        var peer = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Identifier = "PEER-1", Description = "Planned edits: first.cs", DeliverySpecificationJson = spec, AssignmentRevision = 2 };
        var own = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Identifier = "OWN-1", Description = "Planned edits: unexpected.cs", DeliverySpecificationJson = spec };
        var item = new WorkItemExecution { WorkItem = own, WorkItemId = own.Id, Status = WorkItemExecutionStatus.Pending };
        var stage = new WorkStageExecution { StageKey = "development", ItemExecution = item };
        run.Items.Add(item);
        run.Items.Add(new() { WorkItem = peer, WorkItemId = peer.Id, Status = WorkItemExecutionStatus.Running });
        var workspace = new CSweet.Domain.Setup.SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = org,
            RepositoryId = repo, WorkItemId = peer.Id, AssignmentRevision = 1, IntegrationTargetBranch = "shared" };
        var published = new CSweet.Domain.Setup.SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = org,
            RepositoryId = repo, WorkspaceId = workspace.Id, TargetBranch = "shared", ChangedFilesJson = """["unexpected.cs"]""" };
        db.AddRange(board, peer, workspace, published);
        async Task<WorkChangeScopes> Read()
        {
            await db.SaveChangesAsync();
            return await WorkChangeScopes.ReadAsync(db, run, default);
        }
        var selected = new HashSet<Guid>();
        Assert.Equal(0, (await Read()).Overlap(stage, selected));
        workspace.AssignmentRevision = 2;
        var current = await Read();
        Assert.Equal(1, current.Overlap(stage, selected));
        Assert.Null(await current.DescribeAsync(db, run, stage, Guid.NewGuid(), default));
        published.Status = CSweet.Domain.Setup.SourceControlPublicationStatus.Superseded;
        Assert.Equal(0, (await Read()).Overlap(stage, selected));
    }

    [Fact]
    public void ReadyQueueUsesIndependentWorkersAndFavorsPrerequisitesWithinPriority()
    {
        var run = new WorkSprintExecution();
        WorkStageExecution Add(Guid worker, int rank)
        {
            var task = new WorkTask { Id = Guid.NewGuid(), BoardRank = rank };
            var item = new WorkItemExecution { WorkItem = task, WorkItemId = task.Id };
            var stage = new WorkStageExecution { ItemExecution = item, AgentInstallationId = worker };
            item.Stages.Add(stage);
            run.Items.Add(item);
            return stage;
        }
        var busy = Guid.NewGuid();
        var active = Add(busy, 0);
        active.Status = WorkStageExecutionStatus.Running;
        var idle = Guid.NewGuid();
        var extra = Add(idle, 1);
        var source = Add(idle, 2);
        var other = Add(Guid.NewGuid(), 3);
        var queued = Add(busy, 4);
        var dependent = Add(Guid.NewGuid(), 5);
        dependent.ItemExecution!.WorkItem!.Dependencies.Add(new() { DependsOnWorkItemId = source.ItemExecution!.WorkItemId });
        WorkStageExecution[] ready = [queued, other, extra, source];
        Assert.Equal([source, other, extra, queued], WorkOrchestrator.OrderReadyWork(run, ready));
        var repair = Add(idle, 6);
        repair.Traversal = 1;
        repair.StageKey = "technical-review";
        repair.ItemExecution!.Stages.Add(new() { StageKey = "task-integration", LastOutcomeCode = "integration_conflicts",
            PlatformAction = TaskIntegrationWorkActionExecutor.ActionName, Status = WorkStageExecutionStatus.Completed });
        Assert.Equal([repair, other, extra, queued], WorkOrchestrator.OrderReadyWork(run, [queued, other, extra, repair]));
        Assert.Same(source, WorkOrchestrator.OrderReadyWork(run, [repair, source]).First());
        queued.ItemExecution!.WorkItem!.Priority = Enum.GetValues<WorkTaskPriority>().Max();
        Assert.Same(queued, WorkOrchestrator.OrderReadyWork(run, [repair, queued]).First());
        Assert.Same(queued, WorkOrchestrator.OrderReadyWork(run, ready).First());
    }

    [Fact]
    public void Work_input_refuses_a_prerequisite_that_depends_on_the_requester()
    {
        var consumer = Guid.NewGuid();
        var source = new WorkTask { Id = Guid.NewGuid() };
        var middle = new WorkTask { Id = Guid.NewGuid() };
        source.Dependencies.Add(new() { DependsOnWorkItemId = middle.Id });
        middle.Dependencies.Add(new() { DependsOnWorkItemId = consumer });
        var execution = new WorkSprintExecution { Items = [
            new WorkItemExecution { WorkItemId = source.Id, WorkItem = source },
            new WorkItemExecution { WorkItemId = middle.Id, WorkItem = middle }
        ] };
        Assert.True(WorkOrchestrator.WouldCycle(execution, consumer, source.Id));
        Assert.False(WorkOrchestrator.WouldCycle(execution, Guid.NewGuid(), source.Id));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("large")]
    [InlineData("foreign-organization")]
    [InlineData("foreign-board")]
    [InlineData("unapproved")]
    [InlineData("wrong-reviewer")]
    [InlineData("old-review")]
    [InlineData("wrong-origin")]
    [InlineData("wrong-author")]
    [InlineData("wrong-hash")]
    [InlineData("changed-content")]
    [InlineData("wrong-attempt")]
    [InlineData("latest-failed")]
    [InlineData("reopened")]
    public async Task OnlyExactManagerAcceptedDependencyRevisionsReachTheAssignment(string condition)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var org = Guid.NewGuid(); var author = Guid.NewGuid(); var installation = Guid.NewGuid();
        var board = new WorkBoard { Id = Guid.NewGuid(), OrganizationId = org, ManagerOrganizationUserId = Guid.NewGuid(),
            WorkstreamId = Guid.NewGuid(), TeamId = Guid.NewGuid() };
        var dependency = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            Identifier = "GAME-PLAN", Status = WorkTaskStatus.Completed };
        const string measurement = "Record the date and Chromium major version used for the acceptance run.";
        var producerPlan = new Shared.WorkItemPlanningSpecification([], [measurement]) { DeliveryKind = "Artifact" };
        dependency.PlanningSpecificationJson = JsonSerializer.Serialize(producerPlan, Json);
        var consumer = new WorkTask { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id,
            PlanningSpecificationJson = JsonSerializer.Serialize(producerPlan with { Requirements = [measurement],
                AcceptanceCriteria = ["Document the Chromium version floor based on a dated observation."] }, Json) };
        consumer.Dependencies.Add(new WorkItemDependency { WorkItemId = consumer.Id, DependsOnWorkItemId = dependency.Id });
        var execution = new WorkSprintExecution { Id = Guid.NewGuid(), OrganizationId = org, BoardId = board.Id };
        var itemExecution = new WorkItemExecution { Id = Guid.NewGuid(), SprintExecutionId = execution.Id,
            WorkItemId = dependency.Id, Status = WorkItemExecutionStatus.Completed, Traversal = 0 };
        execution.Items.Add(itemExecution);
        var worker = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = itemExecution.Id,
            StageKey = "specialist-execution", Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "completed",
            AgentInstallationId = installation, OrganizationUserId = author };
        var review = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = itemExecution.Id,
            StageKey = "producer-review", Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "approved",
            OrganizationUserId = board.ManagerOrganizationUserId };
        itemExecution.Stages.Add(worker); itemExecution.Stages.Add(review);
        var content = (condition == "large" ? new string('x', 300_000) : "") + "Acceptance run on 2026-12-01, Chromium major version 142, stable channel.";
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        var document = new Artifact { Id = Guid.NewGuid(), OrganizationId = org, OriginWorkItemId = dependency.Id,
            CreatedByOrganizationUserId = author, WorkstreamId = board.WorkstreamId, TeamId = board.TeamId,
            Title = "Accepted foundation plan", Content = "Newer draft must not replace the delivered revision", LatestRevisionId = Guid.NewGuid() };
        var revision = new ArtifactRevision { Id = Guid.NewGuid(), OrganizationId = org, ArtifactId = document.Id,
            CreatedByAgentInstallationId = installation, Content = content, ContentSha256 = sha, Status = ArtifactRevisionStatus.Submitted };
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = worker.Id,
            Status = WorkExecutionAttemptStatus.Completed, Attempt = 1 };
        var outcome = new Shared.WorkExecutionOutcomeV1(worker.Id, attempt.Id, "Completed", "completed", "Plan delivered",
            JsonSerializer.SerializeToElement(new { artifactId = document.Id, revisionId = revision.Id, sha256 = sha }), [], []);
        switch (condition)
        {
            case "foreign-organization": dependency.OrganizationId = Guid.NewGuid(); break;
            case "foreign-board": dependency.BoardId = Guid.NewGuid(); break;
            case "unapproved": review.LastOutcomeCode = "rejected"; break;
            case "wrong-reviewer": review.OrganizationUserId = Guid.NewGuid(); break;
            case "old-review": review.Traversal = 1; break;
            case "wrong-origin": document.OriginWorkItemId = Guid.NewGuid(); break;
            case "wrong-author": revision.CreatedByAgentInstallationId = Guid.NewGuid(); break;
            case "wrong-hash": revision.ContentSha256 = new string('b', 64); break;
            case "changed-content": revision.Content = "Tampered plan"; break;
            case "wrong-attempt": outcome = outcome with { AttemptId = Guid.NewGuid() }; break;
            case "latest-failed": worker.Attempts.Add(new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = worker.Id, Attempt = 2, Status = WorkExecutionAttemptStatus.Failed }); break;
            case "reopened": itemExecution.Status = WorkItemExecutionStatus.Running; break;
        }
        attempt.ResultJson = JsonSerializer.Serialize(outcome, Json); worker.Attempts.Add(attempt);
        db.AddRange(board, dependency, execution, document, revision);
        await db.SaveChangesAsync();
        var orchestrator = new WorkOrchestrator(db, null!, null!, null!, [], TimeProvider.System, NullLogger<WorkOrchestrator>.Instance);
        var errors = await BrowserObservationPreflight.ValidateAsync(db, board, [consumer], consumer.Dependencies.ToArray(), default);
        if (condition is not ("valid" or "large"))
        {
            Assert.Contains(errors, e => e.ItemId == consumer.Id && e.Code == "item.browser_observation_source");
            await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.DependencyDocumentsAsync(org, board, consumer, CancellationToken.None));
            return;
        }
        Assert.Empty(errors);
        var evidence = Assert.Single(await orchestrator.DependencyDocumentsAsync(org, board, consumer, CancellationToken.None));
        Assert.Equal("dependency-document.v1", evidence.Kind);
        var payload = JsonSerializer.Deserialize<JsonElement>(evidence.Value);
        Assert.Equal(content, payload.GetProperty("content").GetString());
        Assert.Equal(revision.Id, payload.GetProperty("revisionId").GetGuid());
        Assert.Equal(attempt.Id, payload.GetProperty("attemptId").GetGuid());
        Assert.Empty(db.ScopedActionGrants); // Passing a work product adds no artifact browsing/editing authority.
    }
}
