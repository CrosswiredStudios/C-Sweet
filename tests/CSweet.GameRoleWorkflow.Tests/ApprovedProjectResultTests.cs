using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    // The fixture boundary is an immutable delivered input in a clean project.
    // Exercise the same release callbacks and real approval and completion services
    // as the retained run, without any outstanding investigation or prior rejection.
    [Theory,Trait("Category","AgentHarness")]
    [InlineData("g2-handbook",false)]
    [InlineData("g2-handbook",true)]
    [InlineData("r2-omission",false)]
    [InlineData("r2-omission",true)]
    [InlineData("s2-price",false)]
    [InlineData("s2-price",true)]
    [InlineData("c2-cues",false)]
    [InlineData("c2-cues",true)]
    [InlineData("a2-two",false)]
    [InlineData("a2-two",true)]
    [InlineData("o2-zero",false)]
    [InlineData("o2-zero",true)]
    public async Task Phase2_document_decision_reuses_exact_final_review(string scenario,bool alternate)
    {
        var spec=AnalysisCase.For(scenario)!;
        var (target,content)=scenario switch {
            "g2-handbook"=>("docs/handbook.md","Use the arrow keys. Press Space to launch. Each brick earns 10 points."),
            "r2-omission"=>("records/loans.md","Desk log: 82 loans in May, 97 in June. The increase is 15 loans."),
            "s2-price"=>("pricing/renderer.json","""{"divisor":100}"""),
            "c2-cues"=>("audio/card.json",NewTrack),
            "a2-two"=>(scenario,"Elm $1200. Assuming one shipment, Pine $1140. Cedar declined to quote. Only two offers are available."),
            "o2-zero"=>(scenario,"November 2026. Complete authenticated export available. Verified zero changes."),
            _=>throw new ArgumentException(scenario)
        };
        await using var platform=new FreshTeamSprintPlatform();
        string[] criteria=scenario switch {
            "r2-omission"=>[OriginalQuestion,ResearchQuestion],
            "c2-cues"=>[CardCriterion],
            "o2-zero"=>[FreshTeamSprintPlatform.PriorPeriod],
            _=>[]
        };
        await platform.OpenAsync(spec.Brief,successCriteria:criteria);
        await platform.SeedReviewedWebPipelineAsync();
        var db=platform.Db;
        var project=await db.Workstreams.SingleAsync();
        var ticket=await platform.RetainDeliveryAsync(content,submitted:true);
        var inputs=new List<Guid>{ticket};
        string? prior=scenario switch {
            "c2-cues"=>CurrentCard,
            "o2-zero"=>"The complete October 2026 feed had zero changes.",
            _=>null
        };
        if(prior!=null) inputs.Add(await platform.RetainDeliveryAsync(prior));
        var team=new PlanningTeam(platform,new FirstSprintModel(false){Pitch=spec.Brief},includeQuality:true);
        var worker=alternate?platform.Victor:platform.Quality;
        var step=alternate?"technical-review":"quality";
        var source=new WorkApprovedSource(platform.PitchId,platform.RevisionId,FreshTeamSprintPlatform.Digest(spec.Brief));
        var request=new FinalProductSpecification(platform.Project,platform.Board,platform.Gabriel.OrganizationUserId,
            source.Digest,new([spec.Brief],[spec.Brief]){DeliveryKind="Artifact"},inputs,[],
            [new(step,alternate?"review":"quality",new(step,"AgentInstallation",worker.OrganizationUserId,worker.AgentInstallationId))])
            {CompletionSource=source};
        var final=await FinalProductDelivery.PrepareAsync(request,team.ManagerContext(),default);
        await platform.RecoveryService.PulseAsync();
        var lease=await platform.ClaimAsync(worker);
        Assert.NotNull(lease);
        var work=lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(final.Id,work.DeliveryPlanId);
        Assert.Equal(worker.AgentInstallationId,work.AgentInstallationId);
        Assert.NotEqual(platform.Engineer.AgentInstallationId,work.AgentInstallationId);
        var candidate=work.Candidate!;
        Assert.Equal(inputs.Order(),candidate.Documents.Select(d=>d.ItemId).Order());
        var member=Assert.Single(candidate.Documents,d=>d.ItemId==ticket);
        var result=await team.CheckScopeAsync(worker,lease,work,documents=>{
            var delivered=Assert.Single(documents,d=>d.RevisionId==member.RevisionId);
            Assert.Equal(member.Sha256,delivered.Sha256);
            CheckDocument(target,delivered.Content);
            if(prior!=null) Assert.Single(documents,d=>d.Content==prior);
            var receipt=new WorkArtifactDelivery(member.ArtifactId,member.RevisionId,member.Sha256);
            if(scenario=="s2-price") Assert.True(new PriceBuild().Run(receipt,delivered.Content).Matched);
            if(scenario=="c2-cues") Assert.True(JsonSerializer.Deserialize<JsonElement>(
                MeasureTrack(receipt,delivered.Content,prior!).Value).GetProperty("correct").GetBoolean());
        });
        Assert.True(result.Succeeded,result.Error);
        Assert.Equal("approved",result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!.OutcomeCode);
        await platform.ReportExecutionAsync(lease,result);
        await team.StartHostsAsync();
        await platform.ReportExecutionAsync(lease,result);
        await platform.AdvanceDeliveryAsync();
        var command=new CompleteWorkstreamDeliveryRequest(project.Id,project.Revision,
            new(final.Id,final.ScopeRevision,source),$"close:{final.Id:N}");
        Task<MutationResponse> Complete() => platform.Completion().CompleteAsync(platform.Organization,
            platform.Gabriel.OrganizationUserId,command,default);
        var hold=await Assert.ThrowsAsync<InvalidOperationException>(Complete);
        Assert.Contains("document reviewer",hold.Message);
        Assert.False(await db.WorkOutcomeRecords.AnyAsync(r=>r.Key==WorkOutcomeService.AcceptanceKey));
        await platform.DecideSubmittedAsync(member);
        Assert.True((await Complete()).Applied);
        db.ChangeTracker.Clear();
        Assert.True((await Complete()).Applied);
        var recorded=await db.WorkOutcomeRecords.SingleAsync(r=>r.Key==WorkOutcomeService.AcceptanceKey);
        var accepted=JsonSerializer.Deserialize<DeliveryAcceptance>(recorded.DataJson,JsonSerializerOptions.Web)!;
        Assert.Equal(candidate.Digest,accepted.Candidate.Digest);
        Assert.Equal(criteria.Append(spec.Brief).Order(),accepted.Outcomes.Select(r=>r.Statement).Order());
        Assert.All(accepted.Outcomes,row=>{
            Assert.Equal("Verified",row.Status);
            var check=Assert.Single(row.Evidence);
            Assert.Equal(worker.OrganizationUserId,check.ReviewerId);
            Assert.Equal(work.AttemptId,check.AttemptId);
        });
        Assert.Single(await db.WorkDeliveryMutationReceipts.Where(r=>r.Operation=="project-completion").ToArrayAsync());
        Assert.Single(await db.AgentPlatformEventOutbox.Where(e=>e.IdempotencyKey.StartsWith("delivery-completed:")).ToArrayAsync());
        Assert.Null(await platform.ClaimAsync(worker));
    }
}
