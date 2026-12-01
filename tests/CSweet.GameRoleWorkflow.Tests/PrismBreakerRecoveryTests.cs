extern alias Producer;

using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public Task Prism_Breaker_exhausted_refinement_recovers_on_startup_requests_engineer_and_leases_first_task() =>
        RunPrismKickoffAsync(reviewIsPrerequisite: false, recover: true);

    internal sealed partial class PlanningTeam
    {
        public async Task RestoreExhaustedKickoffAsync()
        {
            bool Story(AgentCoordinationSession s) => s.Turns[0].Artifact!.Payload
                .GetProperty("progressivePlanning").GetProperty("phase").GetString() == "Story";
            await PlanAsync(reachedWait: () => sessions.Values.Any(Story), deliverSession: s => !Story(s));
            var entry = sessions.Single(pair => Story(pair.Value));
            var failed = entry.Value;
            var turn = failed.Turns.Single();
            var payload = JsonNode.Parse(turn.Artifact!.Payload.GetRawText())!.AsObject();
            payload.Remove("refinementContract");
            var scope = payload["progressivePlanning"]!;
            var storyKey = scope["storyKey"]!.ToString();
            var oldBasis = FreshTeamSprintPlatform.Digest("saved prior refinement contract");
            scope["draftBasis"] = oldBasis;
            const string reason = "Leaf 2 cannot verify interactive evidence with browserVerification none; reassign the check.";
            sessions.Remove(entry.Key);
            sessions.Add("legacy-story-request", failed with { Status = "Blocked", FinalSummary = reason,
                Turns = [turn with { Artifact = turn.Artifact with { Payload = JsonSerializer.SerializeToElement(payload) } }] });
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            runtime.RegisterCapability<ListAgentCoordinationRequest, AgentCoordinationSessions>(CommunicationCapabilities.CoordinationList,
                (_, _) => Task.FromResult(new AgentCoordinationSessions([]) { Contributions = new([failed.Id], null) }));
            var api = runtime.CreateContext().Platform;
            var state = (await api.ReadOperatingStateAsync<GameProducer.ProducerOperatingState>("video-game/producer/portfolio"))!;
            var cycle = state.Payload.PlanningCycles[platform.Project];
            var saved = cycle.Progressive! with { StoryRetries = 6, StoryRetryReason = reason, FailedStorySessionId = failed.Id,
                RefinementSessionId = null, PendingStoryKey = null, AcceptedBases = new Dictionary<string,string> { [storyKey] = oldBasis } };
            var portfolio = state.Payload with { PlanningCycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState>(
                state.Payload.PlanningCycles) { [platform.Project] = cycle with { Progressive = saved } } };
            await api.WriteOperatingStateAsync(new(state.StateKey, state.SchemaId, state.SchemaVersion, state.Status, state.SourceRevisions,
                state.ConditionCodes, state.DecisionFingerprint, state.OpenCommitmentCorrelations, state.AttentionReviewId,
                JsonSerializer.SerializeToElement(portfolio, JsonSerializerOptions.Web), state.Revision, "legacy-exhaustion-fixture"));
            var card = (await api.PersonalTodo.ListAsync()).Boards.SelectMany(b => b.Items)
                .Single(i => i.CorrelationId?.StartsWith("producer-planning:") == true);
            var blocked = card with { Status = PersonalTodoStatuses.Blocked, Wait = null, Revision = card.Revision + 1,
                BlockReason = "The Technical Director and board manager must resolve the repeated refinement failure: " + reason };
            queue.Track(blocked);
            runtime.RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Requeue, (r, _) => {
                Assert.Equal(blocked.Id, r.ItemId);
                Assert.Equal(blocked.Revision, r.ExpectedRevision);
                Assert.True(r.ReconcileOnly);
                var ready = blocked with { Status = PersonalTodoStatuses.Ready, BlockReason = null, Revision = blocked.Revision + 1 };
                queue.Track(ready);
                return Task.FromResult(ready);
            });
            runtime.RegisterCapability<ReadPortfolioRequest, PortfolioResponse>(PlatformCapabilities.PortfolioRead,
                (_, _) => Task.FromResult(new PortfolioResponse([])));
        }

        public async Task DeliverRecoveryStartupAsync()
        {
            var now = DateTimeOffset.UtcNow;
            var wake = new AgentAttentionReviewDueEvent(Guid.NewGuid(), now, now.AddMinutes(5), AgentAttentionReasons.Startup);
            for (int i = 0; i < 2; i++)
            {
                await StartHostsAsync();
                await DeliverStoppedAsync(wake);
            }
            Assert.Null(queue.BlockReason);
        }
    }
}
