using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task Committed_sprint_start_requests_one_successor_estimate_without_admitting_it_on_replay()
    {
        var model = new FirstSprintModel(false);
        await using var platform = new FreshTeamSprintPlatform();
        await platform.OpenAsync(model.Pitch);
        var team = new PlanningTeam(platform, model);
        await team.StartHostsAsync();
        await team.PlanAsync();
        var sprint = Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        var ticket = Assert.Single(await platform.Db.CoreWorkTasks.Where(t => t.SprintId == sprint.Id && t.IsExecutable).ToListAsync());
        var hint = Assert.Single(await platform.Db.AgentPlatformEventOutbox.Where(e =>
            e.EventType == WorkstreamEventNames.SprintChangedV1 && e.TargetInstallationId == platform.Gabriel.AgentInstallationId)
            .ToListAsync());
        var started = JsonSerializer.Deserialize<GenericResourceEvent>(hint.DataJson, JsonSerializerOptions.Web)!;
        Assert.Equal("started", started.Action);
        Assert.Equal(sprint.Id, started.AggregateId);
        await team.PreviewAndReplayAsync(started, ticket.Id);
        Assert.Single(await platform.Db.WorkSprints.ToListAsync());
        var lease = Assert.IsType<CSweet.Infrastructure.Setup.ClaimedAgentWork>(await platform.ClaimAsync(platform.Engineer));
        Assert.Equal(ticket.Id, lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!.ItemId);
        Assert.Null(await platform.ClaimAsync(platform.Engineer));
    }

    internal sealed partial class PlanningTeam
    {
        public async Task PreviewAndReplayAsync(GenericResourceEvent started, Guid assigned)
        {
            var runtime = platforms[platform.Gabriel.OrganizationUserId];
            var board = await runtime.CreateContext().Platform.Work.ReadBoardAsync(platform.Board);
            var active = board.Items.Single(t => t.Id == assigned);
            // Script a second published ticket depending on this sprint's active item.
            var candidate = active with { Id = Guid.NewGuid(), Title = "Follow-up clean checkout", SprintId = null,
                Status = "Ready", EstimatePoints = null, EstimateProvenance = null, Delivery = null,
                Planning = active.Planning! with { DependencyItemIds = [active.Id] } };
            runtime.RegisterCapability<WorkBoardReference, WorkBoardDetail>(WorkItemCapabilities.Read,
                (_, _) => Task.FromResult(board with { Items = [.. board.Items, candidate] }));
            async Task Deliver()
            {
                var result = await hosts[platform.Gabriel.OrganizationUserId].DeliverEventAsync(
                    WorkstreamEventNames.SprintChangedV1, started, started.EventId);
                Assert.True(result.Succeeded, result.Error);
            }
            var original = sessions.Keys.ToHashSet();
            await Deliver();
            var session = Assert.Single(sessions, x => !original.Contains(x.Key)).Value;
            Assert.Equal(platform.Engineer, session.Target);
            var work = session.Turns[0].Artifact!.Payload.GetProperty("WorkItems");
            Assert.Equal(candidate.Id, Assert.Single(work.EnumerateArray()).GetProperty("WorkItemId").GetGuid());
            var turn = new AgentCoordinationTurnRequest(session.Id, session.Revision, session.NextTurnOrdinal, session.Subject,
                session.Objective, session.SuccessCriteria, session.Target, session.Initiator, false, session.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var answer = await hosts[session.Target.OrganizationUserId].DeliverCoordinationTurnAsync(turn, Guid.NewGuid());
            Assert.True(answer.Succeeded, answer.Error);
            await StartHostsAsync();
            await Deliver();
            var retained = Assert.Single(sessions, x => !original.Contains(x.Key)).Value;
            Assert.Equal(session.Id, retained.Id);
            Assert.Equal("Completed", retained.Status);
            Assert.Equal("video-game.production.role-estimate-capacity-proposal.v1", retained.Turns.Last().Artifact!.Type);
        }
    }
}
