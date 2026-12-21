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
