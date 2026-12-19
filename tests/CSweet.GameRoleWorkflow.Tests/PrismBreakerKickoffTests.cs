using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Prism_Breaker_kickoff_keeps_setup_on_the_runnable_spike(bool reviewIsPrerequisite) =>
        RunPrismKickoffAsync(reviewIsPrerequisite, recover: false);

    private static async Task RunPrismKickoffAsync(bool reviewIsPrerequisite, bool recover, bool reopened = false, bool supersededAttempt = false)
    {
        const string review = "Publish the revised brief for Naomi's independent creative review.";
        const string runtimeProof = "The Technical Director records the engine, language and library selection, and the desktop Chromium build uses that selected stack in a browser-playable fixed 2D arcade view.";
        var model = new FirstSprintModel(true) {
            Pitch = "Build Prism Breaker in Chromium. Validate the WebGL2 pipeline and publish a revised creative brief.",
            Outcome = "Launch the technical proof from a clean checkout in desktop Chromium.",
            SetupTitle = "Launch the WebGL2 technical proof",
            Stack = new("WebGL2", "TypeScript", [], "Use the approved Chromium stack.", "Restore and launch.", "package-lock.json")
        };
        await using var platform = new FreshTeamSprintPlatform(withCreative: true);
        await platform.OpenAsync(model.Pitch);
        var director = Guid.NewGuid();
        var team = new PlanningTeam(platform, model, manager: director);
        var staffed = platform.Roster;
        var members = staffed.Members.Where(m => m.AgentInstallationId != platform.Engineer.AgentInstallationId).ToArray();
        var initial = staffed with { Members = members, TotalMemberCount = members.Length };
        var resource = new ResourceRequestState(Guid.NewGuid(), platform.Project, platform.Victor.OrganizationUserId, director,
            Guid.NewGuid(), ResourceCapabilities.BuildToolchain, "node-typescript.v1", "Chromium spike", "Certifying", 1,
            "fixture", null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var hiring = new List<ResourceChangeRequestResponse>();
        var ready = recover;
        var runtime = team.ProducerRuntime;
        runtime.RegisterCapability<ReadWorkFlowMetricsRequest, WorkFlowMetricsReport>(WorkFlowMetricCapabilities.Read,
            (_, _) => Task.FromResult(JsonSerializer.Deserialize<WorkFlowMetricsReport>("{}")! with { SourceRevision = FreshTeamSprintPlatform.Digest(model.Pitch) }));
        runtime.RegisterCapability<TeamRosterV2Request, TeamRosterV2Response>(PlatformCapabilities.TeamRosterReadV2,
            (_, _) => Task.FromResult(new TeamRosterV2Response(ready ? staffed : initial, platform.Project)));
        runtime.RegisterCapability<ResourceRead, IReadOnlyList<ResourceRequestState>>(ResourceCapabilities.Read,
            (_, _) => Task.FromResult<IReadOnlyList<ResourceRequestState>>([ready ? resource with { Status = "Ready", Revision = 2 } : resource]));
        runtime.RegisterCapability<CreateCommunicationChat, object>(CommunicationCapabilities.ChatCreate,
            (_, _) => Task.FromResult<object>(new { chat = new { id = Guid.NewGuid() } }));
        runtime.RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead,
            (_, _) => Task.FromResult(new ResourceChangeReadResponse(hiring.ToArray())));
        runtime.RegisterCapability<ResourceChangeProposalRequest, ResourceChangeRequestResponse>(PlatformCapabilities.ResourceChangePropose,
            (r, _) => {
                Assert.Contains(r.Roles, role => role.RoleKey == "game-engineer");
                var request = new ResourceChangeRequestResponse(Guid.NewGuid(), platform.Organization, platform.Gabriel.OrganizationUserId,
                    platform.Gabriel.AgentInstallationId, director, r.ConversationId, Guid.Empty, r.ProductGoal, r.Rationale,
                    1, r.Roles, [], [], [], null, "Pending", "Delivered", null, DateTimeOffset.UtcNow, null)
                    { WorkstreamId = platform.Project, TeamId = platform.Team, Evidence = r.Evidence };
                hiring.Add(request);
                return Task.FromResult(request);
            });
        var choiceAttempts = 0;
        var documentReturned = false;
        team.SetModel(platform.Gabriel, "kickoff", (request, _) => {
            var answer = JsonSerializer.SerializeToNode(model.Answer(platform.Gabriel, request))!;
            if (!ready && !reviewIsPrerequisite && answer["disposition"]?.ToString() == "select")
            {
                choiceAttempts++;
                if (choiceAttempts == 1)
                {
                    // The original choice displaced the spike with an independent brief review.
                    answer["nextCandidate"] = 1;
                    answer["nextGoal"] = "Obtain Naomi Chen's independent creative review of the revised Prism Breaker brief and Marcus Vale's acceptance or required edits.";
                }
                else
                {
                    Assert.Contains("explicitly resequence with evidence", request.GetProperty("messages").GetRawText());
                    answer["actions"] = JsonSerializer.SerializeToNode(new[] { new { kind = "hire", capability = "Engineer",
                        rationale = "Implement the approved runnable Chromium proof.", evidenceIndexes = new[] { 0 } } });
                }
            }
            return Task.FromResult<object>(new { text = answer.ToJsonString() });
        });
        team.SetModel(platform.Victor, "kickoff", (request, _) => {
            var answer = JsonSerializer.SerializeToNode(model.Answer(platform.Victor, request))!;
            if (answer["epics"] is JsonArray epics)
            {
                var document = epics[0]!.DeepClone();
                document["title"] = "Creative Direction and Brief Review Alignment";
                document["outcome"] = review;
                document["acceptanceCriteria"] = reviewIsPrerequisite ? new JsonArray(review, runtimeProof) : new JsonArray(review);
                epics.Add(document);
                if (reviewIsPrerequisite) epics[0]!["prerequisiteIndexes"] = new JsonArray(1);
            }
            if (answer["stories"] is JsonArray slices) slices[0]!["deliversRunnableBuild"] = !reviewIsPrerequisite;
            if (reviewIsPrerequisite)
            {
                if (answer["stories"] is JsonArray stories)
                {
                    stories[0]!["title"] = "Creative review";
                    stories[0]!["outcome"] = review;
                    answer["runnableCriterionIndexes"] = new JsonArray(1);
                    stories[0]!["epicCriterionIndexes"] = new JsonArray(0, 1);
                    var implementation = stories[0]!.DeepClone();
                    implementation["title"] = "Demonstrate the playable loop";
                    implementation["outcome"] = "Implement and run the approved stack";
                    implementation["deliversRunnableBuild"] = true;
                    implementation["epicCriterionIndexes"] = new JsonArray(1);
                    implementation["prerequisiteIndexes"] = new JsonArray(0);
                    implementation["acceptanceCriteria"] = new JsonArray();
                    stories.Add(implementation);
                }
                if (answer["tasks"] is JsonArray tasks)
                {
                    answer["setupTaskIndex"] = null;
                    tasks[0]!["title"] = "Publish revised brief";
                    tasks[0]!["description"] = review;
                    tasks[0]!["accountableRoleKey"] = "game-producer";
                }
                if (answer["items"] is JsonArray briefs)
                {
                    briefs[0]!["proposalKey"] = "roadmap-epic-2.story-1.task-1";
                    briefs[0]!["description"] = "Outcome: Publish the revised brief. Context: use the accepted pitch. " +
                        "Pseudocode: compare the recorded decisions, revise the brief and submit the document revision. " +
                        "Assumptions: Naomi independently reviews it. Verification: confirm the submitted revision records each agreed decision.";
                    documentReturned = true;
                }
            }
            return Task.FromResult<object>(new { text = answer.ToJsonString() });
        });
        await team.StartHostsAsync();
        if (recover)
        {
            await team.RestoreExhaustedKickoffAsync(reopened, supersededAttempt);
            Assert.Empty(hiring);
            Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.IsExecutable));
            ready = false;
            await team.DeliverRecoveryStartupAsync();
        }
        await team.PlanAsync(reachedWait: () => {
            if (reviewIsPrerequisite) return documentReturned;
            if (!ready && hiring.Count > 0 && team.HasStoryAnswer)
            {
                hiring[0] = hiring[0] with { Status = "Approved" };
                ready = true;
            }
            return false;
        }, deliverSession: s => s.Id != team.ReopenedSession);
        var proposal = team.StoryAnswer.Artifact!.Payload.GetRawText();
        if (reviewIsPrerequisite)
        {
            var delivery = team.StoryAnswer.Artifact!.Payload.GetProperty("DeliveryItems").EnumerateArray().ToArray();
            string[] Checks(string key) => delivery.Single(i => i.GetProperty("ProposalKey").GetString() == key)
                .GetProperty("AcceptanceCriteria").EnumerateArray().Select(c => c.GetString()!).ToArray();
            Assert.DoesNotContain(runtimeProof, Checks("roadmap-epic-2.story-1"));
            Assert.DoesNotContain(runtimeProof, Checks("roadmap-epic-2.story-1.task-1"));
            Assert.Contains(runtimeProof, Checks("roadmap-epic-2.story-2"));
            Assert.Contains("roadmap-epic-2.story-1.task-1", proposal);
            Assert.DoesNotContain("From a clean checkout, launch the approved Story", proposal);
            Assert.Empty(hiring);
            return;
        }
        Assert.Single(hiring);
        Assert.Contains("roadmap-epic-1.story-1.task-1", proposal);
        Assert.DoesNotContain("roadmap-epic-2.story-1.task-", proposal);
        var ticket = await platform.Db.CoreWorkTasks.SingleAsync(t => t.IsExecutable && t.SprintId != null);
        Assert.Contains("package-lock.json", ticket.DeliverySpecificationJson);
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync());
        var assignment = lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(platform.Engineer.OrganizationUserId, assignment.OrganizationUserId);
        Assert.Equal(ticket.Id, assignment.ItemId);
        await team.RestartAndRedeliverAsync(blockedSessions: recover && !reopened ? 1 : 0);
        Assert.Null(await platform.ClaimAsync());
    }

    internal sealed partial class PlanningTeam
    {
        public AgentTestRuntime ProducerRuntime => platforms[platform.Gabriel.OrganizationUserId];
        public bool HasStoryAnswer => replies.Values.Any(r => r.Artifact?.Payload.TryGetProperty("progressivePlanning", out var p) == true &&
            p.GetProperty("phase").GetString() == "Story");
    }
}
