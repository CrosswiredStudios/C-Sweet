extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using GameProducer = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Director_decision_wakes_the_original_planning_task_without_waiting_for_its_timer(bool answerBeforeDefer) =>
        RunDecisionWakeAsync(answerBeforeDefer, recovered: false);

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Recovered_story_admission_wakes_the_same_task_and_leases_once_after_restart(bool answerBeforeDefer) =>
        RunDecisionWakeAsync(answerBeforeDefer, recovered: true);

    private static async Task RunDecisionWakeAsync(bool answerBeforeDefer, bool recovered)
    {
        var model = new FirstSprintModel(true);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var director = await platform.AddProjectDirectorAsync();
        var actor = new PersonalTodoActor(platform.Gabriel.OrganizationUserId, platform.Gabriel.AgentInstallationId);
        var todos = new PersonalTodoService(platform.Db, TimeProvider.System);
        await todos.EnsureBoardAsync(platform.Organization, actor.OrganizationUserId);
        var digest = FreshTeamSprintPlatform.Digest(model.Pitch);
        var fingerprint = FreshTeamSprintPlatform.Digest(platform.Project + digest);
        var brief = await platform.AddProductionBriefAsync(model.Pitch, director);
        var handoff = new GameProducer.ProducerAcceptedHandoff(platform.Project, brief.Document, brief.Revision, digest,
            digest, Guid.NewGuid(), platform.PackageId, 1, DateTimeOffset.UtcNow);
        var card = await todos.AddAsync(platform.Organization, actor, new("Plan the accepted increment", "Review the proposed work", "High", null, "kickoff",
            CorrelationId: $"producer-planning:{platform.Project:N}:{fingerprint}") { WorkContext = new(platform.Project, platform.Team, platform.Board, SourceFingerprint: fingerprint) });
        var team = new PlanningTeam(platform, model, handoff, manager: director.OrganizationUserId, planningCard: card);
        await team.StartHostsAsync();
        await team.WaitForDirectionAsync(model, director, todos, actor, card, answerBeforeDefer);
        if (!recovered) return;

        await team.ResumeRecoveredStoryAsync(model, director, todos, actor, card, answerBeforeDefer);
        var sprint = Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        var task = await platform.Db.CoreWorkTasks.SingleAsync(t => t.SprintId == sprint.Id && t.IsExecutable);
        Assert.Equal(team.StoryAnswer.SessionId, task.ProposalCoordinationSessionId);
        Assert.Equal(platform.Engineer.OrganizationUserId, task.AccountableOrganizationUserId);
        var lease = await platform.ClaimAsync(platform.Engineer);
        Assert.NotNull(lease);
        Assert.Equal(task.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(2, await platform.Db.WorkstreamDecisions.CountAsync());
        Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.SprintId == sprint.Id && t.IsExecutable).ToListAsync());
    }

    internal sealed partial class PlanningTeam
    {
        public async Task ResumeRecoveredStoryAsync(FirstSprintModel model, AgentCoordinationParticipant director, PersonalTodoService todos,
            PersonalTodoActor actor, PersonalTodoItem card, bool answerBeforeDefer)
        {
            // Keep Victor's actual return and the previous escalation. Reproduce the retry marker
            // left on the cycle when the corrected Story arrives after a failed refinement.
            var db = platform.Db;
            var original = await db.WorkstreamDecisions.SingleAsync();
            // The fixture normally keeps coordination in memory. Give the real decision
            // broker the sender's request and Victor's final artifact for admission checks.
            var session = sessions.Values.Single(s => s.Id == StoryAnswer.SessionId);
            db.AgentCoordinationSessions.Add(new() {
                Id = session.Id, OrganizationId = platform.Organization, WorkstreamId = platform.Project,
                SourceKind = "Board", SourceBoardId = platform.Board,
                InitiatorOrganizationUserId = session.Initiator.OrganizationUserId,
                TargetOrganizationUserId = session.Target.OrganizationUserId,
                Status = CSweet.Domain.Communications.AgentCoordinationStatus.Completed,
                Turns = session.Turns.Select(t => new CSweet.Domain.Communications.AgentCoordinationTurn {
                    Id = t.Id, Ordinal = t.Ordinal, SpeakerOrganizationUserId = t.SpeakerOrganizationUserId,
                    ArtifactType = t.Artifact?.Type, ArtifactDigest = t.Artifact?.Digest,
                    ArtifactIsFinalPage = t.Artifact?.IsFinalPage, ArtifactPayloadJson = t.Artifact?.Payload.GetRawText()
                }).ToList()
            });
            await db.SaveChangesAsync();
            var api = platforms[actor.OrganizationUserId].CreateContext().Platform;
            var state = (await api.ReadOperatingStateAsync<GameProducer.ProducerOperatingState>("video-game/producer/portfolio"))!;
            var cycle = state.Payload.PlanningCycles[platform.Project];
            var portfolio = state.Payload with { PlanningCycles = new Dictionary<Guid, GameProducer.ProducerPlanningCycleState>(
                state.Payload.PlanningCycles) { [platform.Project] = cycle with { Progressive = cycle.Progressive! with { StoryRetries = 1 } } } };
            await api.WriteOperatingStateAsync(new(state.StateKey, state.SchemaId, state.SchemaVersion, state.Status, state.SourceRevisions,
                state.ConditionCodes, state.DecisionFingerprint, state.OpenCommitmentCorrelations, state.AttentionReviewId,
                JsonSerializer.SerializeToElement(portfolio, JsonSerializerOptions.Web), state.Revision, "retained-recovered-story"));
            await StartHostsAsync();
            AgentPlatformEventOutboxItem? wake = null;
            queue.OnDefer = async (request, simulated) => {
                if (wake is not null || request.ItemId != card.Id) return simulated;
                var admission = Assert.Single(await api.ReadDecisionsAsync(new(WorkstreamId: platform.Project)),
                    d => ContributionAdmission.Read(d.TypeData) is not null);
                var basis = ContributionAdmission.Read(admission.TypeData)!;
                Assert.Equal(original.Id, basis.PriorDecisionId);
                Assert.Equal(StoryAnswer.SessionId, basis.SessionId);
                Task Decide() => AnswerPlanningDecisionAsync(platform, director, model, admission, ContributionAdmission.Admit,
                    "The returned setup satisfies the earlier direction. Proceed with the existing scope.");
                var result = await DeferAndDecideAsync(todos, actor, request, admission.Id, answerBeforeDefer, Decide);
                wake = result.Wake;
                return result.Ready;
            };
            await PlanAsync(reachedWait: () => wake is not null);
            Assert.NotNull(wake);
            var availability = JsonSerializer.Deserialize<PersonalTodoAvailableEvent>(wake.DataJson, JsonSerializerOptions.Web)!;
            Assert.Equal(card.Id, availability.TriggerItemId);
            await StartHostsAsync();
            var delivered = false;
            await PlanAsync(nextWake: () => {
                if (delivered) return Task.FromResult((queue.NextWake(), Guid.NewGuid()));
                delivered = true;
                return Task.FromResult((availability, wake.Id));
            });
            var count = sessions.Count;
            await StartHostsAsync();
            var replay = await hosts[actor.OrganizationUserId].DeliverEventAsync(PersonalTodoEvents.Available, availability, wake.Id);
            Assert.True(replay.Succeeded, replay.Error);
            Assert.Equal(count, sessions.Count);
        }

        private async Task<(PersonalTodoItem Ready, AgentPlatformEventOutboxItem Wake)> DeferAndDecideAsync(
            PersonalTodoService todos, PersonalTodoActor actor, DeferPersonalTodoItemRequest request, Guid decisionId,
            bool answerBeforeDefer, Func<Task> decide)
        {
            var db = platform.Db;
            Assert.Equal(new PersonalTodoDependency(WorkstreamEventNames.DecisionDecidedV1, decisionId, "Pending"), request.Dependency);
            var prefix = $"personal-todo-available:{request.ItemId:N}:dependency-";
            var wakes = db.AgentPlatformEventOutbox.Where(e => e.EventType == PersonalTodoEvents.Available &&
                e.TargetInstallationId == actor.AgentInstallationId && e.IdempotencyKey.StartsWith(prefix));
            var previous = await wakes.Select(e => e.Id).ToListAsync();
            var row = await db.CoreWorkTasks.SingleAsync(t => t.Id == request.ItemId);
            row.Status = WorkTaskStatus.Running;
            row.ClaimEventId = request.EventId;
            row.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
            row.Revision = request.ExpectedRevision;
            await db.SaveChangesAsync();
            if (answerBeforeDefer) await decide();
            var deferred = await todos.DeferAsync(platform.Organization, actor, request);
            if (!answerBeforeDefer)
            {
                Assert.Equal(request.Dependency, deferred.Wait?.Dependency);
                await decide();
            }
            var ready = (await todos.ListAsync(platform.Organization, actor)).Boards.SelectMany(b => b.Items).Single(i => i.Id == request.ItemId);
            Assert.Equal(PersonalTodoStatuses.Ready, ready.Status);
            Assert.Null(ready.Wait);
            Assert.Equal(decisionId, ready.WorkContext?.DecisionId);
            Assert.True(DateTimeOffset.UtcNow < request.NextReviewAt);
            return (ready, Assert.Single(await wakes.Where(e => !previous.Contains(e.Id)).ToListAsync()));
        }

        public async Task WaitForDirectionAsync(FirstSprintModel model, AgentCoordinationParticipant director, PersonalTodoService todos,
            PersonalTodoActor actor, PersonalTodoItem card, bool answerBeforeDefer)
        {
            var db = platform.Db;
            platform.ConnectDecisions(platforms[actor.OrganizationUserId], platform.Gabriel);
            var directorRuntime = new AgentTestRuntime();
            platform.ConnectDecisions(directorRuntime, director);
            var waiting = false;
            SetModel(platform.Gabriel, "scripted", (request, _) => {
                var messages = request.GetProperty("messages");
                var instructions = messages[0].GetProperty("text").GetString()!;
                object answer;
                if (instructions.Contains("blockingImpact,choices"))
                    answer = new RequirementDecisionDraft("Should we resume the saved increment?", "The draft awaits direction.",
                        [new("Review the draft", "Retain the current work.", "Verify readiness.") { Impact = "The team reviews the existing draft." },
                         new("Request a revision", "Delay commitment.", "Ask the specialist to revise.") { Impact = "A new draft is required." }], 0);
                else if (!waiting && instructions.Contains("nextCandidate") &&
                    JsonDocument.Parse(messages[1].GetProperty("text").GetString()!).RootElement.GetProperty("provisional").ValueKind == JsonValueKind.Array)
                {
                    waiting = true;
                    answer = new { disposition = "wait", nextCandidate = (int?)null, nextGoal = "Seek direction before commitment",
                        keepDraft = true, draftAhead = false, revisitWhen = "Manager decision", feelSummary = "Planning only",
                        actions = new[] { new { kind = "escalate", rationale = "Clarify whether the saved scope should proceed.", evidenceIndexes = new[] { 0 } } } };
                }
                else answer = model.Answer(platform.Gabriel, request);
                return Task.FromResult<object>(new { text = JsonSerializer.Serialize(answer, JsonSerializerOptions.Web) });
            });
            var resumed = false;
            queue.OnDefer = async (request, simulated) => {
                if (request.ItemId != card.Id || !request.Reason.Contains("Seek direction before commitment", StringComparison.Ordinal))
                    return simulated;
                var decision = await db.WorkstreamDecisions.SingleAsync(d => d.TypeKey == "video-game.management-direction.v1");
                Task Decide() => directorRuntime.CreateContext().Platform.DecideDecisionAsync(new(decision.Id, decision.Revision,
                    decision.RecommendedOptionId, "Check readiness using the retained draft.", "director-direction"));
                var result = await DeferAndDecideAsync(todos, actor, request, decision.Id, answerBeforeDefer, Decide);
                resumed = true;
                return result.Ready;
            };
            await PlanAsync(reachedWait: () => resumed);
            Assert.True(resumed);
        }
    }
}
