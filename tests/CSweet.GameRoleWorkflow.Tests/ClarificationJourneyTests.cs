using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    internal sealed partial class PlanningTeam
    {
        // The owner supplies a missing fact after receiving the first disposition. Both
        // planning replies come from the public coordination callback of the real participant.
        private async Task ClarifyReferenceAsync(WorkRefinementRequest input, WorkRefinementDraft prior,
            RefinementFinding[] findings, string feedback, Func<int> calls)
        {
            var owner = platform.Gabriel;
            var planner = platform.Victor;
            var manager = platforms[owner.OrganizationUserId].CreateContext(
                installationId:owner.AgentInstallationId.ToString(),
                identity:new(owner.OrganizationUserId.ToString(),owner.DisplayName,null,owner.Role,null,[],null,null,null));
            var board = await manager.Platform.Work.ReadBoardAsync(platform.Board);
            var before = board.Items.OrderBy(i => i.Id).Select(i => (i.Id,i.Revision,i.PlanningRevision,i.Status)).ToArray();
            var target = board.Items.Single(i => i.Identifier == "G-2");
            var alternative = board.Items.Single(i => i.Identifier == "G-3");
            Assert.Equal(target.Title,alternative.Title);

            async Task<RefinementPublication> Review(RefinementReview review, string key, Guid? confirmed=null)
            {
                var basis=confirmed is Guid work ? input with {
                    ConfirmedReferences=new Dictionary<Guid,Guid> { [Assert.Single(review.Findings).Id]=work }
                } : input;
                var (request,artifact) = await ScopedWorkRefinement.CreateRevisionAsync(basis,review,owner.OrganizationUserId,
                    platform.Team,key,manager,default);
                var session = await manager.Platform.Communication.StartBoardCoordinationAsync(new(planner.OrganizationUserId,
                    platform.Board,"Reconcile references",request.Reason,["Preserve current investigations."],
                    request.Reason,key,artifact),default);
                var turn = new AgentCoordinationTurnRequest(session.Id,session.Revision,session.NextTurnOrdinal,
                    session.Subject,session.Objective,session.SuccessCriteria,session.Target,session.Initiator,false,session.Turns)
                    { SourceKind="Board",BoardSource=session.BoardSource,WorkContext=session.WorkContext };
                var delivery = Guid.NewGuid();
                var answer = await hosts[planner.OrganizationUserId].DeliverCoordinationTurnAsync(turn,delivery);
                Assert.True(answer.Succeeded,answer.Error);
                var response = sessions[key].Turns.Last().Artifact!;
                var draft = await ScopedWorkRefinement.ReadDraftAsync(response,request,manager.Platform.Artifacts,default);
                Assert.Empty(draft.Items);
                Assert.Empty(draft.Register!.PlannedEdits);
                if (confirmed!=null)
                {
                    var wrong=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(
                        AppContext.BaseDirectory,"Fixtures","qwen-wrong-reference.json"))).GetProperty("coverage")[0];
                    var item=RefinementRecovery.OpenWork(board.Items)[wrong.GetProperty("index").GetInt32()];
                    Assert.Equal(target.Id,item.Id);
                    var forged=Assert.Single(draft.Register.Findings) with { ExistingId=item.Id,Reason=wrong.GetProperty("reason").GetString()! };
                    var switched=draft with { Register=draft.Register with { Findings=[forged],
                        LinkedRevisions=new Dictionary<Guid,long> { [item.Id]=item.PlanningRevision } } };
                    Assert.Throws<AgentModelJsonException>(()=>RefinementRecovery.Validate(request,switched,board.Items));
                }
                var publication = key + ":" + response.Digest;
                var provenance = new WorkItemProposalProvenance(session.Id,response.Digest,key);
                var accepted = calls();
                Assert.Empty(await ScopedWorkRefinement.PublishAsync(request,draft,publication,manager,default,provenance));
                await StartHostsAsync();
                var duplicate = await hosts[planner.OrganizationUserId].DeliverCoordinationTurnAsync(turn,delivery);
                Assert.True(duplicate.Succeeded,duplicate.Error);
                Assert.Equal(accepted,calls());
                Assert.Equal(2,sessions[key].Turns.Count);
                Assert.Empty(await ScopedWorkRefinement.PublishAsync(request,draft,publication,manager,default,provenance));
                var receipt = await manager.Platform.ReadOperatingStateAsync<RefinementPublication>(
                    RefinementPublication.Key(publication),default);
                Assert.NotNull(receipt);
                Assert.Empty(receipt.Payload.ItemKeys);
                Assert.Equal(owner.OrganizationUserId,receipt.Payload.OwnerId);
                return receipt.Payload;
            }

            var first = await Review(new(prior,feedback,findings),"legacy-unresolved");
            var known = Assert.Single(first.Links,l => l.FindingId == findings[0].Id);
            Assert.Equal(target.Id,known.ExistingId);
            var unresolved = Assert.Single(first.Links,l => l.FindingId == findings[1].Id);
            Assert.Equal("clarify",unresolved.Kind);
            Assert.Equal(owner.OrganizationUserId,unresolved.OwnerId);
            Assert.Null(unresolved.ExistingId);
            Assert.Null(unresolved.DecisionId);

            var correction = await Review(new(prior,
                "The accountable owner confirms the missing second reference is G-3. Preserve the existing investigation.",
                [findings[1]]),"legacy-confirmed",alternative.Id);
            var repaired = Assert.Single(correction.Links);
            Assert.Equal(unresolved.FindingId,repaired.FindingId);
            Assert.Equal(alternative.Id,repaired.ExistingId);
            Assert.Equal("existing",repaired.Kind);
            var retained = await manager.Platform.ReadOperatingStateAsync<RefinementPublication>(
                RefinementPublication.Key("legacy-unresolved:" + first.ArtifactDigest),default);
            Assert.Equal(JsonSerializer.Serialize(first),JsonSerializer.Serialize(retained!.Payload));
            var after = await manager.Platform.Work.ReadBoardAsync(platform.Board);
            Assert.Equal(before,after.Items.OrderBy(i => i.Id).Select(i => (i.Id,i.Revision,i.PlanningRevision,i.Status)));
            Assert.False(await platform.Db.CoreWorkTasks.AnyAsync(t => t.ProposalItemKey != null));
        }
    }
}
