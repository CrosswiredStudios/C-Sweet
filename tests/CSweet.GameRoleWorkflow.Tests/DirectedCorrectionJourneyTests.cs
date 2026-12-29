using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("original", "decision-relay")]
    [InlineData("original", "management-direction")]
    [InlineData("substitute", "management-direction")]
    [InlineData("original", "sequencing")]
    public Task Directed_mixed_review_reaches_done_once_after_restart(string author, string kind) =>
        RunPublicationsAsync(author, direction: kind);

    private static async Task VerifyDirectedCorrectionAsync(FreshTeamSprintPlatform platform, PlanningTeam team,
        WorkExecutionAssignment first, string target, string kind, Func<Task<WorkExecutionAssignment>> publish)
    {
        var db = platform.Db;
        var json = JsonSerializerOptions.Web;
        var director = await platform.AddProjectDirectorAsync();
        var manager = platform.Gabriel;
        var task = await db.CoreWorkTasks.SingleAsync(t => t.Id == first.TaskItemId);
        var delivery = JsonSerializer.Deserialize<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!, json)!;
        var review = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var reviewed = review.Payload.Deserialize<WorkExecutionAssignment>(json)!;
        var reviewer = new CorrectionReviewer(target, delivery);
        var stopped = await new AgentTestHost(reviewer, new AgentTestRuntime()).ExecuteCapabilityAsync(review.Name, review.Payload);
        await platform.ReportExecutionAsync(review, stopped);
        var original = stopped.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
        var stage = await db.WorkStageExecutions.SingleAsync(s => s.Id == reviewed.StageExecutionId);
        Assert.Equal(WorkStageExecutionStatus.Blocked, stage.Status);
        var now = stage.UpdatedAt.AddSeconds(1);
        var decision = new WorkstreamDecisionRecord { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
            WorkstreamId = platform.Project, Status = DecisionStatuses.Decided, Revision = 2,
            RequestedByOrganizationUserId = manager.OrganizationUserId, RequestedByInstallationId = manager.AgentInstallationId,
            DecidedByOrganizationUserId = director.OrganizationUserId, CreatedAt = now, UpdatedAt = now,
            OptionsJson = JsonSerializer.Serialize(new[] { new DecisionOption("choice-0", "Fix both in one pass", "Keep independent verification") }),
            SelectedOptionId = "choice-0", Rationale = "Correct the test and fixture together. Hold acceptance until verified.",
            TypeDataJson = JsonSerializer.Serialize(new { contract = RequirementDecisions.Contract, facts = new {
                boardId = platform.Board, workItemId = task.Id, stageId = stage.Id, latestOutcome = original } }, json) };
        var note = new Domain.WorkManagement.WorkItemComment { Id = Guid.NewGuid(), WorkItemId = task.Id, OrganizationId = platform.Organization,
            AuthorKind = GrantSubjectKind.AgentInstallation, AuthorSubjectId = manager.AgentInstallationId, Kind = kind,
            Body = $"Await the queued restore and rewrap the counter fixture. Retest the corrected commit. Decision {decision.Id:D}",
            IdempotencyKey = $"requirement-action:v1:{Guid.NewGuid():N}", CreatedAt = now.AddSeconds(1) };
        db.AddRange(decision, note);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await team.StartHostsAsync();
        var replay = await new AgentTestHost(new CorrectionReviewer(target, delivery), new AgentTestRuntime())
            .ExecuteCapabilityAsync(review.Name, review.Payload);
        await platform.ReportExecutionAsync(review, replay);
        Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
        Assert.Single(await db.WorkItemComments.Where(c => c.Kind == "review.follow-up").ToListAsync());
        if (kind == "sequencing")
        {
            Assert.Null(await platform.ClaimAsync(platform.Engineer));
            Assert.Equal(WorkItemExecutionStatus.Blocked, (await db.WorkItemExecutions.SingleAsync()).Status);
            return;
        }

        var repaired = await publish();
        Assert.Equal(first.AgentInstallationId, repaired.AgentInstallationId);
        Assert.Equal(first.AssignmentRevision + 1, repaired.AssignmentRevision);
        Assert.Equal(note.Body, Assert.Single(repaired.Evidence, e => e.Kind == "manager-direction").Value);
        Assert.Single(await db.WorkOrchestrationEvents.Where(e => e.EventType == "stage.review.correction-directed").ToListAsync());
        Assert.Empty(await db.WorkTaskIntegrationReceipts.ToListAsync());
        var second = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
        var approved = await new AgentTestHost(new BranchWorker(null, target), new AgentTestRuntime())
            .ExecuteCapabilityAsync(second.Name, second.Payload);
        Assert.Equal(new string('d', 40), approved.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!.Evidence.Single(e => e.Kind == "commit").Value);
        await platform.ReportExecutionAsync(second, approved);
        var receipt = await db.WorkTaskIntegrationReceipts.SingleAsync();
        Assert.Equal(new string('d', 40), receipt.SourceCommitSha);
        var qa = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Quality));
        var verdict = await new AgentTestHost(new CorrectionReviewer(receipt.CandidateCommitSha, delivery), new AgentTestRuntime())
            .ExecuteCapabilityAsync(qa.Name, qa.Payload);
        await platform.ReportExecutionAsync(qa, verdict);
        db.ChangeTracker.Clear();
        await team.StartHostsAsync();
        await platform.ReportExecutionAsync(qa, verdict);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Null(await platform.ClaimAsync(platform.Victor));
        Assert.Null(await platform.ClaimAsync(platform.Quality));
        var item = await db.WorkItemExecutions.SingleAsync();
        Assert.Equal("done", item.CurrentStageKey);
        Assert.Equal(WorkItemExecutionStatus.Completed, item.Status);
        Assert.Equal(2, await db.SourceControlPublications.CountAsync());
        Assert.Single(await db.WorkTaskIntegrationReceipts.ToListAsync());
        Assert.Single(await db.WorkStageExecutions.Where(s => s.StageKey == "quality").ToListAsync());
        Assert.Equal(original.AttemptId, (await db.WorkExecutionAttempts.SingleAsync(a => a.StageExecutionId == stage.Id)).Id);
    }

    private sealed class CorrectionReviewer(string target, WorkItemDeliverySpecification delivery) : CSweetAgentBase
    {
        public override string AgentId => "com.example.correction-reviewer";
        public override string Version => "1.0.0";
        protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
            AgentRuntimeContext context, CancellationToken ct)
        {
            var a = DeserializePayload<WorkExecutionAssignment>(request.Arguments)!;
            var criteria = delivery.AcceptanceCriteria;
            if (a.StageKey == "quality")
            {
                var check = new WorkDeliveryReviewResult(target, true, "Tested the integrated correction",
                    criteria.Select(c => new WorkDeliveryCriterionResult(c, true, "Observed on the merged build")).ToArray(), [])
                    { Validations = [new(delivery.RepositoryId, target, "test", 0, true, "Passed on the assigned build")] };
                return Task.FromResult(AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
                    "Completed", "passed", check.Summary, JsonSerializer.SerializeToElement(check, JsonSerializerOptions.Web),
                    [new("commit", "Tested commit", target)], [])));
            }
            var sha = a.PriorOutcomes!.Last(o => o.OutcomeCode == "code-published").Evidence.Single(e => e.Kind == "commit").Value;
            const string separate = "The stale counter-note fixture does not exercise the third counter-note assertion.";
            const string repair = "The ignored-inputs test asserts before the queued restore microtask can execute.";
            var report = JsonSerializer.SerializeToElement(new { approved = false, sourceCommitSha = sha, targetCommitSha = target,
                criteria = criteria.Select(criterionText => new { criterionText, satisfied = true, evidence = "Observed" }),
                findings = new[] { repair, separate }, ownerFindings = new[] { separate } });
            return Task.FromResult(AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
                "Blocked", "blocked", separate, report, [new("commit", "Candidate", sha), new("target-commit", "Target", target)],
                [WorkExecutionDiagnostics.DecisionRequired, separate])));
        }
    }
}
