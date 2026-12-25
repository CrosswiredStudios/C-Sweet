extern alias Producer;

using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Production = Producer::CSweet.Agent.Producer.VideoGame;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    internal sealed partial class PlanningTeam
    {
        public async Task AnswerReviewAsync(AgentCoordinationParticipant actor, bool finalize = false)
        {
            var session = Assert.Single(sessions.Values, s => s.Target == actor && s.Status == "Active");
            var turn = new AgentCoordinationTurnRequest(session.Id, session.Revision, session.NextTurnOrdinal, session.Subject,
                session.Objective, session.SuccessCriteria, session.Target, session.Initiator, false, session.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var result = await hosts[actor.OrganizationUserId].DeliverCoordinationTurnAsync(turn, Guid.NewGuid());
            Assert.True(result.Succeeded, result.Error);
            if (!finalize) return;
            // The real platform sends the target's completed artifact back on a finalization
            // turn while the session is still Summarizing. Recreate the receiving host first.
            var (key, completed) = sessions.Single(s => s.Value.Id == session.Id);
            var summarizing = sessions[key] = completed with { Status = "Summarizing", NextTurnOrdinal = 2, IsFinalization = true };
            var recipient = platform.Gabriel.OrganizationUserId;
            platforms[recipient].RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(
                CommunicationCapabilities.CoordinationRespond, (r, _) =>
                {
                    Assert.Equal(session.Id, r.SessionId);
                    Assert.Equal("Completed", r.Disposition);
                    return Task.FromResult(sessions[key] = completed);
                });
            await StartHostsAsync();
            var reply = new AgentCoordinationTurnRequest(session.Id, summarizing.Revision, 2, session.Subject,
                session.Objective, session.SuccessCriteria, session.Initiator, session.Target, true, summarizing.Turns)
                { SourceKind = "Board", BoardSource = session.BoardSource, WorkContext = session.WorkContext };
            var received = await hosts[recipient].DeliverCoordinationTurnAsync(reply, Guid.NewGuid());
            Assert.True(received.Succeeded, received.Error);
        }
    }
}
