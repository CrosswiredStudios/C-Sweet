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
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("already-available")]
    [InlineData("producer-supplied")]
    [InlineData("investigation-only")]
    [InlineData("stale-qa")]
    public async Task Prism_Breaker_specialist_lease_includes_baseline_and_resumes_only_after_new_evidence(string scenario)
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var director = await platform.AddProjectDirectorAsync();
        var brief = await platform.AddProductionBriefAsync(model.Pitch, director);
        var team = new PlanningTeam(platform, model, manager: director.OrganizationUserId);
        await team.StartHostsAsync();
        await team.PlanAsync();
        await team.VerifyBaselineHandoffAsync(brief.Document, brief.Revision, scenario);
    }

    internal sealed partial class PlanningTeam
    {
        public async Task VerifyBaselineHandoffAsync(Guid brief, Guid revision, string scenario)
        {
            var db = platform.Db;
            var now = DateTimeOffset.UtcNow;
            var json = JsonSerializerOptions.Web;
            var sprint = await db.WorkSprintExecutions.SingleAsync(x => x.Status == WorkSprintExecutionStatus.Active);
            var prerequisite = await db.CoreWorkTasks.SingleAsync(x => x.IsExecutable && x.SprintId == sprint.SprintId);
            var prerequisiteRun = await db.WorkItemExecutions.Include(x => x.Stages).SingleAsync(x => x.WorkItemId == prerequisite.Id);
            var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(prerequisite.PlanningSpecificationJson!, json)!;
            var planId = Guid.NewGuid();
            const string candidate = "35ced49dc25fa0c47222af529931fe23ae558695";
            const string integrated = "053567b0e33383f7b4938c62ab4a725f806fd1a3";
            const string description = "Produce a technical feasibility report from task 1's published Chromium baseline.";
            const string criterion = "Reference the task 0 candidate, lockfile and Chromium primitive-state scenario.";
            const string blocker = "Which published Code-task artifacts are the canonical baseline references?";
            const string supplied = "Task 0 and task 1 identify the same baseline. The lockfile and Chromium 20/20 scenario are recorded at " + integrated + ".";
            prerequisite.Identifier = "VG6595B78E3B-8";
            prerequisite.ProposalItemKey = "roadmap-epic-1.story-1.task-1";
            prerequisite.Status = WorkTaskStatus.Completed;
            prerequisite.MergeCommitSha = integrated;
            prerequisite.DeliverySpecificationJson = JsonSerializer.Serialize(new WorkItemDeliverySpecification(platform.Repository, [], [])
                { DeliveryKind = "Code", DeliveryPlanId = planId }, json);
            prerequisiteRun.Status = WorkItemExecutionStatus.Completed;
            foreach (var previousStage in prerequisiteRun.Stages) previousStage.Status = WorkStageExecutionStatus.Completed;
            var report = new CSweet.Domain.Core.WorkTask { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                BoardId = platform.Board, BoardColumnId = prerequisite.BoardColumnId, SprintId = sprint.SprintId,
                Identifier = "VG6595B78E3B-10", Title = "Produce technical feasibility report", Description = description,
                Kind = WorkItemKind.Task, IsExecutable = true, Status = WorkTaskStatus.Ready, AssignmentRevision = 1, PlanningRevision = 1,
                AssignedEmployeeId = platform.Victor.OrganizationUserId, AssignedAgentInstallationId = platform.Victor.AgentInstallationId,
                PlanningSpecificationJson = JsonSerializer.Serialize(planning with { DeliveryKind = "Artifact", AcceptanceCriteria = [criterion],
                    DependencyItemIds = [prerequisite.Id] }, json) };
            report.Dependencies.Add(new() { WorkItemId = report.Id, DependsOnWorkItemId = prerequisite.Id });
            var run = new WorkItemExecution { Id = Guid.NewGuid(), WorkItemId = report.Id, SprintExecutionId = sprint.Id,
                CurrentStageKey = "specialist-execution", ItemIdentifier = report.Identifier, Status = WorkItemExecutionStatus.Pending };
            var stage = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = run.Id, StageKey = run.CurrentStageKey,
                StageType = WorkOrchestrationStageType.AgentExecution, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                OrganizationUserId = platform.Victor.OrganizationUserId, AgentInstallationId = platform.Victor.AgentInstallationId };
            run.Stages.Add(stage);
            var snapshot = JsonSerializer.Deserialize<List<WorkOrchestrationService.AssignmentSnapshot>>(sprint.AssignmentSnapshotJson, json)!;
            snapshot.Add(new(report.Id, stage.StageKey, stage.PrincipalKind, stage.OrganizationUserId, stage.AgentInstallationId, null, null, null));
            sprint.AssignmentSnapshotJson = JsonSerializer.Serialize(snapshot, json);
            db.AddRange(report, run);
            await db.SaveChangesAsync();

            async Task RecordBaselineAsync()
            {
                var qa = new WorkStageExecution { Id = Guid.NewGuid(), ItemExecutionId = prerequisiteRun.Id, StageKey = "quality",
                    Traversal = prerequisiteRun.Traversal, Status = WorkStageExecutionStatus.Completed, LastOutcomeCode = "passed",
                    AgentInstallationId = Guid.NewGuid() };
                var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = qa.Id, Attempt = 1,
                    Status = WorkExecutionAttemptStatus.Completed, IdempotencyKey = "prism-baseline-qa" };
                var output = JsonSerializer.SerializeToElement(new { candidateDigest = integrated, scenario = "chromium-canvas-startup-primitives", checks = "20/20" });
                attempt.ResultJson = JsonSerializer.Serialize(new WorkExecutionOutcomeV1(qa.Id, attempt.Id,
                    WorkExecutionDispositions.Completed, "passed", "Chromium primitive-state scenario passed", output, [], []), json);
                qa.Attempts.Add(attempt);
                var publication = new SourceControlPublication { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                    RepositoryId = platform.Repository, CommitSha = candidate, TargetBranch = "csweet/story/prism-baseline", TicketBranch = "csweet/task/prism-baseline",
                    Status = SourceControlPublicationStatus.Merged };
                db.AddRange(qa, publication, new WorkTaskIntegrationReceipt { Id = Guid.NewGuid(), OrganizationId = platform.Organization,
                    PlanId = planId, ItemExecutionId = prerequisiteRun.Id, WorkItemId = prerequisite.Id, PublicationId = publication.Id,
                    RepositoryId = platform.Repository, SourceCommitSha = candidate, CandidateCommitSha = integrated, Status = "Completed" },
                    new SourceControlValidation { Id = Guid.NewGuid(), OrganizationId = platform.Organization, PublicationId = publication.Id,
                        ValidatorAgentInstallationId = qa.AgentInstallationId!.Value, CommitSha = scenario == "stale-qa" ? candidate : integrated,
                        Status = SourceControlValidationStatus.Passed,
                        ResultsJson = output.GetRawText() });
                await db.SaveChangesAsync();
            }

            if (scenario is "already-available" or "stale-qa") await RecordBaselineAsync();
            var first = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var assignment = first.Payload.Deserialize<WorkExecutionAssignment>(json)!;
            Assert.Equal(report.Id, assignment.TaskItemId);
            Assert.Equal(platform.Victor.AgentInstallationId, assignment.AgentInstallationId);
            if (scenario == "already-available")
            {
                VerifyEvidence(assignment);
                return;
            }
            Assert.DoesNotContain(assignment.Evidence, e => e.Kind == "dependency-code.v1");
            if (scenario == "stale-qa") return;

            // Retain the stopped outcome and the already-executed decision, as in the incident.
            var failure = DocumentWork.Blocked(assignment, blocker + " The criterion says task 0, while the brief says task 1.");
            await platform.ReportExecutionAsync(first, failure);
            var producer = platforms[platform.Gabriel.OrganizationUserId];
            var api = producer.CreateContext().Platform;
            var doc = await api.Artifacts.GetAsync(brief);
            var sha = doc.Revisions.Single(r => r.Id == revision).ContentSha256;
            var decision = new DecisionRecord(Guid.NewGuid(), platform.Project, "video-game.management-direction.v1",
                "Check where the baseline can be read", "work-planning", [], "check", "check", DecisionStatuses.Decided,
                "Verify the already-published baseline before requesting a rebuild.", [new("artifact", brief, revision, sha,
                    "video-game.production-plan.v1", "Accepted")], null, null, null, 2, now, now,
                JsonSerializer.SerializeToElement(new { contract = RequirementDecisions.Contract,
                    facts = new { boardId = platform.Board, workItemId = report.Id, stageId = stage.Id, latestOutcome = failure.Value } }, json))
                { RequestedByOrganizationUserId = platform.Gabriel.OrganizationUserId };
            producer.RegisterCapability<ReadDecisionRequest, DecisionRecord[]>(PlatformCapabilities.DecisionRead,
                (_, _) => Task.FromResult(new[] { decision }));
            var answer = scenario == "producer-supplied" ? supplied : "I will look for the baseline artifacts.";
            var comment = await api.Work.CommentAsync(new(platform.Board, report.Id, answer, "producer-baseline-reply"));
            if (scenario == "producer-supplied") await RecordBaselineAsync();
            var followKey = AgentOperatingStateKey.Create("requirement-followthrough:v1", new { decision.Id, decision.Revision });
            await api.WriteOperatingStateAsync(new(followKey, "work.requirement-followthrough.v1", 1, "Active", new Dictionary<string, string>(), [],
                followKey, [], Guid.NewGuid(), JsonSerializer.SerializeToElement(new RequirementFollowThrough(answer, []), json), null, followKey));
            int assessments = 0;
            SetModel(platform.Gabriel, "prism-evidence", (input, _) =>
            {
                Assert.Contains(blocker, input.GetRawText());
                Assert.Contains(answer, input.GetRawText());
                assessments++;
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(new { ready = scenario == "producer-supplied", direction = answer }, json) });
            });
            var id = Guid.NewGuid();
            var wake = new GenericResourceEvent(id, now, new(platform.Organization, platform.Project, platform.Team, platform.Board,
                report.Id, null, null, id, null, null), "Decision", decision.Id, decision.Revision, decision.TypeKey, "decided",
                JsonSerializer.SerializeToElement(new { }));
            for (var delivery = 0; delivery < 2; delivery++)
            {
                await StartHostsAsync();
                var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(WorkstreamEventNames.DecisionDecidedV1, wake, id);
                Assert.True(result.Succeeded, result.Error);
            }
            Assert.Equal(1, assessments);
            var retries = await db.WorkOrchestrationEvents.Where(e => e.StageExecutionId == stage.Id && e.EventType == "stage.retry.requested").ToListAsync();
            if (scenario == "investigation-only")
            {
                Assert.Empty(retries);
                Assert.Null(await platform.ClaimAsync(platform.Victor));
                return;
            }
            Assert.Single(retries);
            var retry = Assert.IsType<ClaimedAgentWork>(await platform.ClaimAsync(platform.Victor));
            var resumed = retry.Payload.Deserialize<WorkExecutionAssignment>(json)!;
            Assert.Equal(assignment.StageExecutionId, resumed.StageExecutionId);
            Assert.Equal(assignment.AgentInstallationId, resumed.AgentInstallationId);
            Assert.Equal(2, resumed.Attempt);
            Assert.Contains(comment.Id.ToString("D"), Assert.Single(resumed.Evidence, e => e.Kind == "manager-direction").Value);
            VerifyEvidence(resumed);

            void VerifyEvidence(WorkExecutionAssignment work)
            {
                var recorded = JsonSerializer.Deserialize<JsonElement>(Assert.Single(work.Evidence, e => e.Kind == "dependency-code.v1").Value);
                Assert.Equal(prerequisite.Id, recorded.GetProperty("sourceWorkItemId").GetGuid());
                Assert.Equal(candidate, recorded.GetProperty("publishedCommit").GetString());
                Assert.Equal(integrated, recorded.GetProperty("integratedCommit").GetString());
                Assert.Equal("20/20", recorded.GetProperty("qa").GetProperty("output").GetProperty("checks").GetString());
            }
        }
    }
}
