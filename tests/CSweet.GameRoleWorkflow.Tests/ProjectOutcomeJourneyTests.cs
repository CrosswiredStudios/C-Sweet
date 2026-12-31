using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.Setup;
using CSweet.UnitTests;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    // Only a simulated owner choice in the isolated test business.
    // No review handler can grant itself document-decision authority.
    internal async Task DecideSubmittedAsync(WorkDeliveryDocumentCandidate member)
    {
        var owner=await Db.CoreOrganizationUsers.AsNoTracking().SingleAsync(u=>u.OrganizationId==Organization &&
            u.EmployeeType==EmployeeType.Human && u.PermissionLevel==OrganizationPermissionLevel.Owner &&
            u.IsActive && u.ApplicationUserId!=null);
        var service=new CSweet.Infrastructure.Core.ArtifactDocumentService(Db,new TestAuditEventWriter(),clock);
        var decision=new CSweet.Contracts.Core.DecideArtifactRevisionRequest(member.RevisionId,"accept",
            "Accept the independently checked revision.",$"document:{member.RevisionId:N}");
        for (int replay=0;replay<2;replay++)
        {
            Db.ChangeTracker.Clear();
            await service.DecideAsync(Organization,new(owner.ApplicationUserId!.Value),member.ArtifactId,decision);
        }
        var approval=Assert.Single(await Db.CoreApprovals.AsNoTracking().Where(a=>a.ArtifactRevisionId==member.RevisionId).ToListAsync());
        Assert.Equal(owner.Id,approval.DecidedByOrganizationUserId);
    }

    internal WorkOutcomeService OutcomeChecks() => new(Db,clock,RecoveryService);
}

public sealed partial class FreshTeamSprintJourneyTests
{
    private async Task VerifyProjectResultAsync(FreshTeamSprintPlatform platform,PlanningTeam team,
        string scenario,Dictionary<Guid,WorkArtifactDelivery> accepted,HashSet<Guid> active)
    {
        var db=platform.Db;
        var project=await db.Workstreams.AsNoTracking().SingleAsync(p=>p.Id==platform.Project);
        var goal=AnalysisCase.For(scenario)!.Brief;
        var source=new WorkApprovedSource(platform.PitchId,platform.RevisionId,FreshTeamSprintPlatform.Digest(goal));
        var worker=platform.Quality;
        var manager=platform.Gabriel.OrganizationUserId;
        var board=await team.ManagerContext().Platform.Work.ReadBoardAsync(platform.Board,default);
        foreach(var id in accepted.Keys)
            Assert.Equal("Completed",board.Items.Single(t=>t.Id==id).Status);
        var plans=accepted.Keys.Select(id=>board.Items.Single(t=>t.Id==id).Delivery!.DeliveryPlanId).Distinct().ToArray();
        var roots=new List<Guid>();
        foreach(var id in plans)
        {
            Assert.True(id.HasValue);
            var increment=await ReviewIncrementAsync(platform,team,id.Value,active,accepted);
            roots.Add(Assert.Single(increment.Scopes,s=>s.Scope==WorkExecutionScopes.Release).TicketWorkflow!.TicketId);
        }
        var spec=new FinalProductSpecification(project.Id,platform.Board,manager,source.Digest,
            new([goal],[goal]) {DeliveryKind="Artifact"},roots,[],
            [new("quality","quality",new("quality","AgentInstallation",worker.OrganizationUserId,worker.AgentInstallationId))])
            {CompletionSource=source};
        var final=await FinalProductDelivery.PrepareAsync(spec,team.ManagerContext(),default);
        var criteria=Assert.Single(final.Scopes).Planning.AcceptanceCriteria;
        Assert.Contains(ResearchQuestion,criteria);
        await platform.RecoveryService.PulseAsync();
        var lease=await platform.ClaimAsync(worker,reuseProcess:active.Contains(worker.AgentInstallationId));
        Assert.NotNull(lease);
        var assignment=lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(final.Id,assignment.DeliveryPlanId);
        var candidate=assignment.Candidate!;
        Assert.Equal(accepted.Count,candidate.Documents.Count);
        foreach(var member in candidate.Documents)
            CheckMember(accepted[member.ItemId],member);
        output.WriteLine($"Final review lease {lease.WorkId} on {candidate.Digest}");
        var result=await team.CheckScopeAsync(worker,lease,assignment);
        Assert.True(result.Succeeded,result.Error);
        var decision=result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
        Assert.True(decision.OutcomeCode=="approved",decision.Summary);
        await platform.ReportExecutionAsync(lease,result);
        await team.StartHostsAsync();
        await platform.ReportExecutionAsync(lease,result);
        await platform.AdvanceDeliveryAsync();
        Assert.Equal("Completed",(await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p=>p.Id==final.Id)).Status);
        var proof=new WorkstreamDeliveryCompletion(final.Id,final.ScopeRevision,source);
        var pending=await platform.OutcomeChecks().ObserveAsync(project,proof,default);
        Assert.False(pending.Satisfied);
        Assert.Equal(pending.Requirements,pending.Unverified);
        foreach(var doc in candidate.Documents)
            await platform.DecideSubmittedAsync(doc);
        var observation=await platform.OutcomeChecks().ObserveAsync(project,proof,default);
        output.WriteLine($"Independent review {observation.Requirements} requirements, {observation.Unverified} unverified, {observation.OpenFindings} unresolved, {string.Join(",",observation.Reasons)}.");
        Assert.Equal(0,observation.Unverified);
        Assert.Equal(1,observation.OpenFindings);
        Assert.False(observation.Satisfied);
        Assert.Contains("unresolved-finding",observation.Reasons);
        Assert.Contains("document-approval-required",pending.Reasons);
        Assert.DoesNotContain("document-changed",pending.Reasons);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>platform.Completion().CompleteAsync(platform.Organization,
            manager,new(project.Id,project.Revision,proof,$"finish:{final.Id:N}"),default));
        Assert.False(await db.WorkOutcomeRecords.AnyAsync(r=>r.Key==WorkOutcomeService.AcceptanceKey));
    }

    private static void CheckMember(WorkArtifactDelivery delivery,WorkDeliveryDocumentCandidate member) =>
        Assert.Equal((delivery.ArtifactId,delivery.RevisionId,delivery.Sha256),(member.ArtifactId,member.RevisionId,member.Sha256));

    private async Task<WorkDeliveryPlanResponse> ReviewIncrementAsync(FreshTeamSprintPlatform platform,PlanningTeam team,
        Guid planId,HashSet<Guid> active,Dictionary<Guid,WorkArtifactDelivery> accepted)
    {
        var work=team.ManagerContext().Platform.Work;
        for(var turn=0;turn<20;turn++)
        {
            await platform.AdvanceDeliveryAsync();
            var plan=Assert.Single(await work.ReadDeliveryPlansAsync(new(platform.Project,planId)));
            var state=string.Join(", ",plan.Executions.Select(e=>$"{e.Scope} {e.Status} {e.CurrentStageKey} {e.BlockedReason}"));
            output.WriteLine($"Increment {plan.Status} {state}");
            if(plan.Status=="Completed") return plan;
            Assert.Equal("Active",plan.Status);
            foreach(var actor in new[]{platform.Victor,platform.Quality,platform.Gabriel})
            {
                var lease=await platform.ClaimAsync(actor,reuseProcess:!active.Add(actor.AgentInstallationId));
                if(lease==null) continue;
                var assignment=lease.Payload.Deserialize<WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
                Assert.Equal(planId,assignment.DeliveryPlanId);
                Assert.NotEmpty(assignment.Candidate!.Documents);
                foreach(var doc in assignment.Candidate.Documents)
                    CheckMember(accepted[doc.ItemId],doc);
                var result=await team.CheckScopeAsync(actor,lease,assignment);
                Assert.True(result.Succeeded,result.Error);
                var outcome=result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(JsonSerializerOptions.Web)!;
                Assert.True(outcome.OutcomeCode=="approved",outcome.Summary);
                output.WriteLine($"Review {actor.Role} lease {lease.WorkId} {assignment.StageKey} {outcome.OutcomeCode}");
                await platform.ReportExecutionAsync(lease,result);
                break;
            }
        }
        throw new InvalidOperationException("Increment did not reach independent acceptance.");
    }

    internal sealed partial class PlanningTeam
    {
        internal async Task<AgentWorkResult> CheckScopeAsync(AgentCoordinationParticipant actor,ClaimedAgentWork lease,
            WorkExecutionAssignment assignment,Action<WorkDeliveryDocumentContent[]>? inspect = null)
        {
            var id=actor.OrganizationUserId;
            platforms[id].RegisterCapability<ReadWorkDeliveryEvidenceRequest,WorkDeliveryEvidenceResponse>(
                WorkDeliveryCapabilities.Evidence,(r,ct)=>platform.RecoveryService.ReadEvidenceAsync(platform.Organization,id,r,ct));
            SetModel(actor,"fixture",(input,ct)=>{
                var request=JsonSerializer.Deserialize<JsonElement>(input.GetProperty("messages")[1].GetProperty("text").GetString()!);
                var batched=request.TryGetProperty("reference",out var reference);
                var criteria=(batched?request:request.GetProperty("planning")).GetProperty("acceptanceCriteria").Deserialize<string[]>()!;
                var documents=(batched?reference:request).GetProperty("evidence").GetProperty("documents");
                Assert.NotEmpty(documents.EnumerateArray());
                var evidence=string.Join("\n",documents.EnumerateArray().Select(d=>d.GetProperty("content").GetString()));
                var contents=documents.Deserialize<WorkDeliveryDocumentContent[]>(JsonSerializerOptions.Web)!;
                Assert.All(contents,d=>Assert.Equal(d.Sha256,FreshTeamSprintPlatform.Digest(d.Content)));
                if (inspect!=null) inspect(contents);
                else CheckDocument("records/loans.md",evidence);
                if(request.TryGetProperty("assessments",out var assessments))
                {
                    var checkedRows=assessments.Deserialize<WorkDeliveryReviewResult[]>(JsonSerializerOptions.Web)!;
                    Assert.All(checkedRows,row=>Assert.True(row.Approved));
                    Assert.Equal(criteria,checkedRows.SelectMany(row=>row.Criteria).Select(c=>c.Criterion));
                    return Task.FromResult<object>(new {text="""{"summary":"The individual checks agree with the integrated candidate.","findings":[]}"""});
                }
                var report=new WorkDeliveryReviewResult(assignment.Candidate!.Digest,true,"Verified the delivered content against the brief.",
                    criteria.Select(c=>new WorkDeliveryCriterionResult(c,true,evidence)).ToArray(),[]);
                return Task.FromResult<object>(new { text=JsonSerializer.Serialize(report,JsonSerializerOptions.Web) });
            });
            await StartHostsAsync();
            using var scope=CSweet.UnitTests.LeasedInferenceScope.Enter(lease);
            return await hosts[id].ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun,assignment);
        }
    }
}
