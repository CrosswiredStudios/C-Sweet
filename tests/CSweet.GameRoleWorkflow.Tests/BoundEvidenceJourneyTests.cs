extern alias Quality;
extern alias SoftwareQuality;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Reviewer = Quality::CSweet.Agent.QA.VideoGame.SpecialistAgent;
using Alternate = SoftwareQuality::CSweet.Agents.SoftwareQA.SoftwareQaAgent;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public Task R3_shared_source_invalidates_only_its_dependent_reviews(bool alternate) =>
        ReviewSourcesAsync(false,alternate);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_R3_shared_source_invalidates_only_its_dependent_reviews() => ReviewSourcesAsync(true,false);

    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task O3_interrupted_location_review_and_X3_exhaustion_preserve_other_locations(bool alternate,bool exhaust) =>
        ReviewSourcesAsync(false,alternate,true,exhaust);

    private static async Task ReviewSourcesAsync(bool live, bool alternate, bool locations=false, bool exhaust=false)
    {
        static Guid Id(int n) => Guid.Parse($"01900000-0000-0000-0000-{n:D12}");
        static ArtifactDocument Document(int n, string text, int version = 1, Guid? work = null)
        {
            var status = work == null ? "Accepted" : "Submitted";
            var revision = new ArtifactRevision(Id(n*100+version), version, version > 1 ? Id(n*100+version-1) : null, text, FreshTeamSprintPlatform.Digest(text),
                status, DateTimeOffset.UnixEpoch,null,null);
            return new(Id(n),"Record","brief",status,revision.Id,work == null ? revision.Id : null,null,null,work,[revision]);
        }
        var capture = new RefinementInferenceCapture("r3-shared");
        var states = new Dictionary<string,AgentOperatingStateResponse>();
        var calls = new List<int>();
        var claims = new Dictionary<int,ArtifactDocument> {
            [7]=Document(7,"The desk log records 82 loans in May.",work:Id(37)),
            [9]=Document(9,"The desk log records 97 loans in June.",work:Id(39)),
            [5]=Document(5,"The door log records 60 visits in April.",work:Id(35))
        };
        var desk = Document(11,"The desk log records 82 loans in May and 97 loans in June.");
        var door = Document(12,"The door log records 60 visits in April.");
        if (locations)
        {
            desk=Document(11,"The April log records 82 loans in North and 97 loans in South.");
            door=Document(12,"The April log records 60 loans in West.");
            claims[7]=Document(7,"The April log records 82 loans in North.",work:Id(37));
            claims[9]=Document(9,"The April log records 82 loans in South.",work:Id(39));
            claims[5]=Document(5,"The April log records 60 loans in West.",work:Id(35));
        }
        int round=0;
        var occurrence=locations ? "location-report:2026-04" : "circulation-audit";
        Guid ReviewerId(int n) => locations && round>0 && n==9 ? Id(3) : Id(1);
        ArtifactDocument Source(int n) => n==5 ? door : desk;
        // Recreate both the owning context and the assigned reviewer over retained evidence.
        async Task<IReadOnlyList<DecisionBatches.Decision>> Read(params int[] order)
        {
            var owner = new AgentTestRuntime()
                .RegisterCapability<AgentOperatingStateReadRequest,AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                    (r,_) => Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
                .RegisterCapability<AgentOperatingStateWriteRequest,AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                    (r,_) => Task.FromResult(states[r.StateKey]=new(Guid.NewGuid(),r.StateKey,r.SchemaId,r.SchemaVersion,r.Status,
                        r.SourceRevisions,r.ConditionCodes,r.DecisionFingerprint,r.OpenCommitmentCorrelations,r.AttentionReviewId,
                        r.Payload,(states.GetValueOrDefault(r.StateKey)?.Revision??0)+1,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow)));
            var inputs=order.Select(n => new DecisionBatches.Input(n,AgentOperatingStateKey.Create("source-check:v1",new {
                source=Source(n).Revisions.Single(), submission=claims[n].Revisions.Single(),
                criterion="Verify the cited count against the supplied log."
            }))).ToArray();
            return await DecisionBatches.ResolveBoundAsync(occurrence, inputs, round>1 ? 1 : 3, async (ids,errors,ct) => {
                if(locations && ++round>1)
                {
                    Assert.Equal([9],ids);
                    Assert.Contains("South", Assert.Single(errors));
                    if(round==2 && !exhaust) throw new IOException("Lost the correction call after reservation.");
                }
                var decisions=new List<DecisionBatches.Decision>();
                foreach(var n in ids)
                {
                    calls.Add(n);
                    var verdict=await Review(n, Source(n), claims[n]);
                    decisions.Add(new(n,verdict.Passed?"supported":"disputed",verdict.Summary));
                }
                return new([.. decisions]);
            }, d => locations && d.Choice=="disputed" ? "South count differs from the April log. Correct the cited count." :
                d.Choice is "supported" or "disputed" ? null : "A review is missing.",owner.CreateContext(),default);
        }
        if (locations)
        {
            if(exhaust)
            {
                var gap=await Assert.ThrowsAsync<AgentModelJsonException>(()=>Read(7,9,5));
                Assert.Contains("South count",gap.Problem);
                Assert.Equal(3,gap.Attempts);
                await Assert.ThrowsAsync<AgentModelJsonException>(()=>Read(5,7,9));
                Assert.Equal([7,9,5,9,9],calls);
                Assert.Equal(2,(await Read(5,7)).Count);
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(()=>Read(7,9,5));
                claims[9]=Document(9,"The April log records 97 loans in South.",2,Id(39));
                var revised=await Read(5,7,9);
                Assert.All(revised,d=>Assert.Equal("supported",d.Choice));
                Assert.Equal(revised,await Read(5,7,9));
                Assert.Equal([7,9,5,9],calls);
            }
            Assert.Equal(3,round);
            return;
        }
        var original=await Read(7,9,5);
        Assert.All(original,d=>Assert.Equal("supported",d.Choice));
        Assert.Equal(original,await Read(7,9,5));
        Assert.Equal([7,9,5],calls);
        desk=Document(11,"The desk log records 82 loans in May and 93 loans in June.",2);
        var changed=await Read(5,9,7);
        Assert.Equal(original[2],changed[0]);
        Assert.Equal("disputed",changed[1].Choice);
        Assert.Equal("supported",changed[2].Choice);
        Assert.Equal(changed,await Read(5,9,7));
        Assert.Equal([7,9,5,9,7],calls);
        if(live) capture.CheckReplay();

        async Task<WorkArtifactQualityResult> Review(int n,ArtifactDocument source,ArtifactDocument draft)
        {
            var json=JsonSerializerOptions.Web;
            var sourceRevision=source.Revisions.Single();
            var member=new ArtifactPackageMemberDigest(source.Id,sourceRevision.Id,"brief",sourceRevision.ContentSha256);
            var package = source.Id == desk.Id ? Id(4) : Id(6);
            var version = sourceRevision.Number;
            var plan=new WorkItemPlanningSpecification(["Verify the cited count against the supplied log."],["The cited count and month match the log."]) {
                ArtifactPackageDigest=new(package,version,ArtifactPackageDigestCalculator.Calculate(package,version,[member]),DateTimeOffset.UnixEpoch,[member]) };
            var replacement=locations && round>1;
            var reviewer=replacement ? ReviewerId(n) : Id(1);
            var item=JsonSerializer.Deserialize<WorkItem>("{}")! with {Id=Id(n+30),Planning=plan,PlanningRevision=version,
                StageAssignments=[new("quality","AgentInstallation",AgentInstallationId:reviewer)]};
            var rev=draft.Revisions.Single();
            var receipt=new WorkArtifactDelivery(draft.Id,rev.Id,rev.ContentSha256);
            var author=new WorkExecutionOutcomeV1(Id(70+n),Id(80+n),WorkExecutionDispositions.Completed,"completed",
                "Cited note",receipt.ToOutput(),[],[]);
            var assignment=JsonSerializer.Deserialize<WorkExecutionAssignment>("{}")! with {
                Scope=WorkExecutionScopes.Task,SprintId=Id(41),SprintExecutionId=Id(42),PolicyRevisionId=Id(43),
                OrganizationId=Id(44),AgentInstallationId=reviewer,ItemId=item.Id,BoardId=Id(46),StageExecutionId=Id(50+n),
                AttemptId=Guid.NewGuid(),StageKey="quality",Evidence=[],PriorOutcomes=[author],
                Item=JsonSerializer.SerializeToElement(new {deliverySpecificationJson=JsonSerializer.Serialize(
                    new WorkItemDeliverySpecification(Guid.Empty,[],[],[]){DeliveryKind="Artifact"},json)}),
                Input=JsonSerializer.SerializeToElement(new WorkExecutionInputV1(Id(47),Id(48),version,plan),json)};
            var runtime=new AgentTestRuntime()
                .RegisterCapability<WorkItemReference,WorkItem>(WorkItemCapabilities.Read,(_,_)=>Task.FromResult(item))
                .RegisterCapability<JsonElement,ArtifactDocument>(PlatformCapabilities.ArtifactRead,(r,_)=>{
                    var id = r.GetProperty("artifactId").GetGuid();
                    return Task.FromResult(new[] { source, draft }.Single(document => document.Id == id));
                })
                .RegisterCapability<JsonElement,object>(PlatformCapabilities.LlmChatStream,async (request,ct)=>{
                    if(live) return await PlanningTeam.SendDocumentReviewAsync(request,false,true,capture,"reviewer",ct);
                    var matches=sourceRevision.Content.Contains(rev.Content.Split("records ")[1].TrimEnd('.'),StringComparison.Ordinal);
                    var reason=matches?"Count and month match the log.":"The cited count differs from the current log.";
                    return new {text=JsonSerializer.Serialize(new {summary=reason,criteria=new[]{new {satisfied=matches,evidence=reason}},
                        blockingDefects=matches?Array.Empty<string>():new[]{reason}})};
                });
            var host=new AgentTestHost(alternate!=replacement ?new Alternate():new Reviewer(),runtime,
                installationId:reviewer.ToString(),businessId:Id(44).ToString());
            var ready=await host.ExecuteCapabilityAsync(AgentConfigurationCapabilities.Update,
                new {settings=new {llmProviderId=Id(2),llmModel=live?Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL"):"fixture"}});
            Assert.True(ready.Succeeded,ready.Error);
            var response=await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun,assignment);
            Assert.True(response.Succeeded,response.Error);
            var result=response.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(json)!;
            Assert.Equal(assignment.AttemptId,result.AttemptId);
            var verdict=result.Output.Deserialize<WorkArtifactQualityResult>(json)!;
            ArtifactDeliveryReview.Validate(verdict,draft.Id,rev.Id,rev.ContentSha256,plan.AcceptanceCriteria);
            return verdict;
        }
    }
}
