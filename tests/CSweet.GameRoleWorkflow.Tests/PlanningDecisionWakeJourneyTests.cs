using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Director_decision_wakes_the_original_planning_task_without_waiting_for_its_timer(bool answerBeforeDefer)
    {
        var model = new FirstSprintModel(true);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var director = await platform.AddProjectDirectorAsync();
        var actor = new PersonalTodoActor(platform.Gabriel.OrganizationUserId, platform.Gabriel.AgentInstallationId);
        var todos = new PersonalTodoService(platform.Db, TimeProvider.System);
        await todos.EnsureBoardAsync(platform.Organization, actor.OrganizationUserId);
        var fingerprint = FreshTeamSprintPlatform.Digest(platform.Project + FreshTeamSprintPlatform.Digest(model.Pitch));
        var card = await todos.AddAsync(platform.Organization, actor, new("Plan the accepted increment", "Review the proposed work", "High", null, "kickoff",
            CorrelationId: $"producer-planning:{platform.Project:N}:{fingerprint}") { WorkContext = new(platform.Project, platform.Team, platform.Board, SourceFingerprint: fingerprint) });
        var team = new PlanningTeam(platform, model, manager: director.OrganizationUserId, planningCard: card);
        await team.StartHostsAsync();
        await team.WaitForDirectionAsync(model, director, todos, actor, card, answerBeforeDefer);
    }

    internal sealed partial class PlanningTeam
    {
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
                Assert.True(request.Dependency != null, $"Deferred without a decision reference ({decision.Status}): {request.Reason}");
                Assert.Equal(new PersonalTodoDependency(WorkstreamEventNames.DecisionDecidedV1, decision.Id, "Pending"), request.Dependency);
                var row = await db.CoreWorkTasks.SingleAsync(t => t.Id == card.Id);
                row.Status = WorkTaskStatus.Running;
                row.ClaimEventId = request.EventId;
                row.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
                row.Revision = request.ExpectedRevision;
                await db.SaveChangesAsync();
                Task Decide() => directorRuntime.CreateContext().Platform.DecideDecisionAsync(new(decision.Id, decision.Revision,
                    decision.RecommendedOptionId, "Check readiness using the retained draft.", "director-direction"));
                if (answerBeforeDefer) await Decide();
                await todos.DeferAsync(platform.Organization, actor, request);
                if (!answerBeforeDefer) await Decide();
                var ready = (await todos.ListAsync(platform.Organization, actor)).Boards.SelectMany(b => b.Items).Single(i => i.Id == card.Id);
                Assert.Equal(PersonalTodoStatuses.Ready, ready.Status);
                Assert.Equal(decision.Id, ready.WorkContext?.DecisionId);
                Assert.True(DateTimeOffset.UtcNow < request.NextReviewAt);
                Assert.Single(await db.AgentPlatformEventOutbox.Where(e => e.EventType == PersonalTodoEvents.Available &&
                    e.IdempotencyKey.StartsWith("personal-todo-available:" + card.Id.ToString("N") + ":dependency-")).ToListAsync());
                resumed = true;
                return ready;
            };
            await PlanAsync(reachedWait: () => resumed);
            Assert.True(resumed);
        }
    }
}
