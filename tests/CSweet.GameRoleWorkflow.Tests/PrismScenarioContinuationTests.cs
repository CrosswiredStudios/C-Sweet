using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    private sealed class RetainedScenarioFactAttribute : FactAttribute
    {
        public RetainedScenarioFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CSWEET_PRISM_REPLAY_SUBMISSION") is null)
                Skip = "Requires an independently reviewed, integrated and QA-tested submission and its original board.";
        }
    }

    [RetainedScenarioFact, Trait("Category", "AgentHarness")]
    public async Task Accepted_replay_QA_releases_the_dependent_ticket_worker_lease()
    {
        var json = JsonSerializerOptions.Web;
        var submission = Environment.GetEnvironmentVariable("CSWEET_PRISM_REPLAY_SUBMISSION")!;
        var board = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("CSWEET_PRISM_REPLAY_BOARD")!));
        var items = board.GetProperty("items").EnumerateArray().ToDictionary(t => t.GetProperty("id").GetGuid());
        var input = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(submission, "review-input.json")));
        var nextId = Environment.GetEnvironmentVariable("CSWEET_PRISM_REPLAY_NEXT")!;
        var next = items.Values.Single(t => t.GetProperty("identifier").GetString() == nextId);
        var current = next.GetProperty("dependencyItemIds").EnumerateArray().Select(id => items[id.GetGuid()])
            .Single(t => t.GetProperty("title").GetString() == input.GetProperty("title").GetString());
        var receipt = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(submission, "integration", "integration.json")));
        var agentResult = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(submission, "quality", "qa.json")));
        var qa = agentResult.GetProperty("value").Deserialize<WorkExecutionOutcomeV1>(json)!;
        var review = receipt.GetProperty("review").Deserialize<WorkExecutionOutcomeV1>(json)!;
        var source = receipt.GetProperty("source").GetString()!;
        var integrated = receipt.GetProperty("integrated").GetString()!;
        Assert.Equal("approved", review.OutcomeCode);
        Assert.Equal(input.GetProperty("source").GetString(), source);
        Assert.Contains(review.Evidence, e => e.Kind == "commit" && e.Value == source);
        Assert.True(agentResult.GetProperty("succeeded").GetBoolean());
        Assert.Equal("passed", qa.OutcomeCode);
        Assert.Contains(qa.Evidence, e => e.Kind == "commit" && e.Value == integrated);

        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch, receipt.GetProperty("repositoryId").GetGuid());
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var db = platform.Db;
        var sprint = await db.WorkSprintExecutions.SingleAsync(s => s.Status == WorkSprintExecutionStatus.Active);
        var queued = await db.CoreWorkTasks.SingleAsync(t => t.SprintId == sprint.SprintId && t.IsExecutable);
        var nextRun = await db.WorkItemExecutions.SingleAsync(r => r.WorkItemId == queued.Id);
        var package = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(queued.PlanningSpecificationJson!, json)!.ArtifactPackageDigest;
        Assert.NotNull(package);
        var template = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(queued.DeliverySpecificationJson!, json)!;
        var planId = template.DeliveryPlanId!.Value;
        void RestorePlan(CSweet.Domain.Core.WorkTask ticket, JsonElement saved)
        {
            ticket.Identifier = saved.GetProperty("identifier").GetString()!;
            ticket.Title = saved.GetProperty("title").GetString()!;
            ticket.Description = saved.GetProperty("description").GetString()!;
            // The isolated staffed sprint owns the accepted package, repository, and delivery plan IDs.
            var planning = saved.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(json)!;
            ticket.PlanningSpecificationJson = JsonSerializer.Serialize(planning with { ArtifactPackageDigest = package }, json);
            var delivery = saved.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(json)!;
            ticket.DeliverySpecificationJson = JsonSerializer.Serialize(delivery with { RepositoryId = platform.Repository,
                BaseBranch = template.BaseBranch, DeliveryPlanId = planId }, json);
        }
        RestorePlan(queued, next);
        nextRun.ItemIdentifier = queued.Identifier!;
        var predecessor = new CSweet.Domain.Core.WorkTask { Id = current.GetProperty("id").GetGuid(), OrganizationId = platform.Organization,
            BoardId = platform.Board, BoardColumnId = queued.BoardColumnId, SprintId = sprint.SprintId, Kind = WorkItemKind.Task,
            IsExecutable = true, Status = WorkTaskStatus.Running, AssignmentRevision = 1, PlanningRevision = 1 };
        RestorePlan(predecessor, current);
        foreach (var dependency in next.GetProperty("dependencyItemIds").EnumerateArray())
        {
            var id = dependency.GetGuid();
            if (id != predecessor.Id)
            {
                var saved = items[id];
                Assert.Equal("Completed", saved.GetProperty("status").GetString());
                db.CoreWorkTasks.Add(new() { Id = id, OrganizationId = platform.Organization, BoardId = platform.Board,
                    BoardColumnId = queued.BoardColumnId, Identifier = saved.GetProperty("identifier").GetString()!,
                    Title = saved.GetProperty("title").GetString()!, Kind = WorkItemKind.Task, Status = WorkTaskStatus.Completed });
            }
            queued.Dependencies.Add(new() { WorkItemId = queued.Id, DependsOnWorkItemId = id });
        }
        Assert.Contains(queued.Dependencies, d => d.DependsOnWorkItemId == predecessor.Id);
        var run = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = predecessor.Id, SprintExecutionId = sprint.Id,
            CurrentStageKey = "quality", ItemIdentifier = predecessor.Identifier!, Status = WorkItemExecutionStatus.Pending };
        var stage = new WorkStageExecution { Id = qa.StageExecutionId, ItemExecutionId = run.Id, StageKey = "quality",
            StageType = WorkOrchestrationStageType.AgentExecution, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
            OrganizationUserId = platform.Quality.OrganizationUserId, AgentInstallationId = platform.Quality.AgentInstallationId };
        run.Stages.Add(stage);
        var assignments = JsonSerializer.Deserialize<List<WorkOrchestrationService.AssignmentSnapshot>>(sprint.AssignmentSnapshotJson, json)!;
        assignments.Add(new(predecessor.Id, stage.StageKey, stage.PrincipalKind, stage.OrganizationUserId, stage.AgentInstallationId, null, null, null));
        sprint.AssignmentSnapshotJson = JsonSerializer.Serialize(assignments, json);
        var workspace = new SourceControlWorkspace { Id = Guid.NewGuid(), OrganizationId = platform.Organization, TeamId = platform.Team,
            RepositoryId = platform.Repository, AgentInstallationId = platform.Engineer.AgentInstallationId, WorkItemId = predecessor.Id,
            AssignmentRevision = predecessor.AssignmentRevision };
        var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = platform.Organization, WorkspaceId = workspace.Id,
            RepositoryId = platform.Repository, CommitSha = source, TicketBranch = "work/replay", TargetBranch = "story", Status = SourceControlPublicationStatus.Merged };
        db.AddRange(predecessor, run, workspace, publication, new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            WorkItemId = predecessor.Id, ItemExecutionId = run.Id, PlanId = planId, PublicationId = publication.Id, RepositoryId = platform.Repository,
            SourceCommitSha = source, TargetCommitSha = receipt.GetProperty("target").GetString()!, CandidateCommitSha = integrated, Status = "Completed" });
        var plan = await db.WorkDeliveryPlans.SingleAsync(p => p.Id == planId);
        var scopes = JsonSerializer.Deserialize<WorkDeliveryScopeSnapshot[]>(plan.ScopesJson, json)!;
        var staffed = await db.WorkItemStageAssignments.Where(a => a.WorkItemId == queued.Id).ToListAsync();
        plan.ScopesJson = JsonSerializer.Serialize(scopes.Select(scope =>
        {
            if (!scope.ChildIds.Contains(queued.Id)) return scope;
            var revisions = scope.ChildPlanningRevisions.ToDictionary();
            revisions[predecessor.Id] = predecessor.PlanningRevision;
            var digests = scope.ChildDeliveryDigests.ToDictionary();
            digests[queued.Id] = WorkDeliveryService.TaskDeliveryDigest(queued, staffed);
            digests[predecessor.Id] = WorkDeliveryService.TaskDeliveryDigest(predecessor, []);
            return scope with { ChildIds = [.. scope.ChildIds, predecessor.Id], ChildPlanningRevisions = revisions, ChildDeliveryDigests = digests };
        }), json);
        await db.SaveChangesAsync();

        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        var qaLease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Quality));
        var qaAssignment = qaLease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.Equal(stage.Id, qaAssignment.StageExecutionId);
        // The separate worker host had its own attempt ID. Preserve its verdict, criteria and commit evidence.
        await platform.ReportExecutionAsync(qaLease, AgentWorkResult.Success(qa with { AttemptId = qaAssignment.AttemptId }));
        Assert.True(predecessor.Status == WorkTaskStatus.Completed, stage.LastError ?? run.BlockedReason);
        var lease = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        Assert.Equal(queued.Id, assignment.ItemId);
        Assert.Equal(queued.Identifier, assignment.Identifier);
        Assert.Equal("specialist-execution", assignment.StageKey);
        Assert.Equal(platform.Engineer.AgentInstallationId, assignment.AgentInstallationId);
        Assert.False(string.IsNullOrEmpty(lease.LeaseToken));
        output.WriteLine($"{predecessor.Identifier} {predecessor.Status} on {integrated}; {assignment.Identifier} leased to Adrian, attempt {lease.Attempt}.");
    }
}
