extern alias Producer;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Production = Producer::CSweet.Agent.Producer.VideoGame;
using static CSweet.UnitTests.WorkDispatchRecoveryTests;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class ReviewVerificationJourneyTests
{
    [Fact]
    public async Task G4_interrupted_capture_returns_one_report_to_the_decision_owner()
    {
        directSite = interruptCapture = true;
        await ExerciseVerification("fresh", Respond, onProcessingHold: ReportHold);
        Assert.Equal(4, launches); // Smoke and interaction for the original source and integrated candidate.
    }

    private static async Task ReportHold(Guid organization, Guid project, WorkSprintExecutionResponse run)
    {
        var item = Assert.Single(run.Items);
        var stage = Assert.Single(item.Stages, s => s.StageKey == "quality" && s.Traversal == item.Traversal);
        var stop = stage.LatestOutcome!;
        Assert.Empty(stop.Evidence);
        Assert.Contains(WorkExecutionDiagnostics.DecisionRequired, stop.Diagnostics);
        Assert.Contains("Capture deadline expired", stop.Summary);
        var manager = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var installation = Guid.NewGuid();
        var artifact = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(VerificationCriterion)));
        var now = DateTimeOffset.UtcNow;
        var board = new WorkBoardSummary(run.BoardId, "Review", "", false, false, 1, [])
            { WorkstreamId = project, ManagerOrganizationUserId = manager };
        var decision = new DecisionRecord(Guid.NewGuid(), project, "video-game.management-direction.v1",
            "Who can reconcile the missing receipt?", "work-planning",
            [new("investigate", "Investigate", "Identify the evidence gap.")], "investigate", "investigate",
            DecisionStatuses.Decided, "Report the missing capture for investigation.",
            [new("artifact", artifact, revision, sha, "video-game.production-plan.v1", "Accepted")],
            null, null, null, 2, now, now, JsonSerializer.SerializeToElement(new { contract = RequirementDecisions.Contract,
                facts = new { boardId = board.Id, item.WorkItemId, stageId = stage.Id, latestOutcome = stop } }, Json))
            { RequestedByOrganizationUserId = manager, DecidedByOrganizationUserId = owner };
        var wake = new GenericResourceEvent(Guid.NewGuid(), now, new(organization, project, null, board.Id, item.WorkItemId,
            null, null, Guid.NewGuid(), null, null), "Decision", decision.Id, 2, decision.TypeKey, "decided", JsonSerializer.SerializeToElement(new { }));
        var chat = Guid.NewGuid();
        var reports = new List<string>();
        var judgments = 0;
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadDecisionRequest, DecisionRecord[]>(PlatformCapabilities.DecisionRead,
                (_, _) => Task.FromResult(new[] { decision }))
            .RegisterCapability<object, WorkBoardSummary[]>(WorkBoardCapabilities.Read, (_, _) => Task.FromResult(new[] { board }))
            .RegisterCapability<object, WorkItem>(WorkItemCapabilities.Read, (_, _) => Task.FromResult(
                new WorkItem(item.WorkItemId, Guid.NewGuid(), null, run.SprintId, "Task", "Observe one loss",
                    "", item.Status, "High", 3, 1, 7, null)))
            .RegisterCapability<object, ArtifactDocument>(PlatformCapabilities.ArtifactRead, (_, _) => Task.FromResult(
                new ArtifactDocument(artifact, "Approved review", "scope", "Accepted", revision, null, revision, null, null,
                    [new(revision, 1, null, VerificationCriterion, sha, "Accepted", now, null, null)]) { WorkstreamId = project }))
            .RegisterCapability<object, WorkSprintExecutionResponse>(WorkOrchestrationCapabilities.Read, (_, _) => Task.FromResult(run))
            .RegisterCapability<object, PersonalTodoDirectory>(PersonalTodoCapabilities.Read,
                (_, _) => Task.FromResult(new PersonalTodoDirectory([], manager)))
            .RegisterCapability<ReadWorkItemCommentsRequest, WorkItemCommentPage>(WorkItemCapabilities.ReadComments,
                (_, _) => Task.FromResult(new WorkItemCommentPage([], 1, 100, false, 0)))
            .RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (prompt, _) =>
            {
                Assert.Contains("Capture deadline expired", prompt.ToString());
                judgments++;
                return Task.FromResult(Answer(new { action = "report", reason = "Check the missing browser receipt." }));
            })
            .RegisterCapability<CreateCommunicationChat, CommunicationAction>(CommunicationCapabilities.ChatCreate, (request, _) =>
            {
                Assert.True(request.IsDirect);
                Assert.Equal(owner, Assert.Single(request.ParticipantOrganizationUserIds));
                return Task.FromResult(new CommunicationAction(true, null, "Ready", new CommunicationChat(chat, "Review", null, true,
                    true, false, false, now, [new(owner, "Manager", "Agent", "Owner")], null, null, 0)));
            })
            .RegisterCapability<JsonElement, CommunicationMessage>(CommunicationCapabilities.MessageSend, (r, _) =>
            {
                var body = r.GetProperty("content").GetString()!;
                reports.Add(body);
                return Task.FromResult(new CommunicationMessage(Guid.NewGuid(), 1, chat, null, "Producer", "Agent", body, now, manager));
            });
        _ = new OperatingStateFixture(runtime);
        var identity = new AgentIdentity(manager.ToString(), "Lead", null, "Producer", null, [], null, owner.ToString(), "Owner");
        for (var i = 0; i < 2; i++)
        {
            var host = new AgentTestHost(new Production.SpecialistAgent(), runtime, identity, organization.ToString(), installation.ToString());
            var settings = new Dictionary<string, JsonElement> { ["llmProviderId"] = JsonSerializer.SerializeToElement(installation),
                ["llmModel"] = JsonSerializer.SerializeToElement("fixture") };
            Assert.True((await host.ApplyConfigurationAsync(new(installation, "1", settings, [.. settings.Keys], 1, new string('a', 64)))).Succeeded);
            var result = await host.DeliverEventAsync(WorkstreamEventNames.DecisionDecidedV1, wake, wake.EventId);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(1, judgments);
            var report = Assert.Single(reports);
            Assert.Contains(stop.AttemptId.ToString(), report);
            Assert.Contains(stop.Summary, report);
        }
    }
}
