using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Infrastructure.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.Core;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using CSweet.Application.Setup;
using CSweet.Infrastructure.Security;

namespace CSweet.UnitTests;

public sealed class PlanningLifecycleJourneyTests
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshArtifactPlanAndRetainedOwnerAmendmentUseTheSameAuthorizedReconciliationAcrossReplay(bool legacySnapshot)
    {
        await using var f=await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        await f.Activate(await f.Configure());
        var retained=await f.Read();
        var originalInputs=retained.Scopes.SelectMany(s=>s.ChildInputs??[]).DistinctBy(i=>i.ItemId).ToArray();
        var originalAssignments=retained.Scopes.SelectMany(s=>s.ChildAssignments??[]).DistinctBy(a=>a.ItemId).ToArray();
        if(legacySnapshot) {
            var stored=await f.Db.WorkDeliveryPlans.SingleAsync(p=>p.Id==retained.Id);
            stored.ScopesJson=JsonSerializer.Serialize(retained.Scopes.Select(s=>s with {ChildAssignments=null,ChildInputs=null}),Json);
            await f.Db.SaveChangesAsync();
        }
        _=await WorkDeliveryTaskAuthorization.RequireAsync(f.Db,f.Task,default);
        var planning=JsonSerializer.Deserialize<WorkItemPlanningSpecification>(f.Task.PlanningSpecificationJson!,Json)!;
        var delivery=JsonSerializer.Deserialize<WorkItemDeliverySpecification>(f.Task.DeliverySpecificationJson!,Json)!;
        f.Task.PlanningRevision++;
        f.Task.PlanningSpecificationJson=JsonSerializer.Serialize(planning with {Constraints=["Versioned approved document is the delivery evidence"]},Json);
        f.Task.DeliverySpecificationJson=JsonSerializer.Serialize(delivery with {Constraints=["Versioned approved document is the delivery evidence"]},Json);
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>WorkDeliveryTaskAuthorization.RequireAsync(f.Db,f.Task,default));
        var before=await f.Read();
        var runtime=new AgentTestRuntime().RegisterCapability<ControlWorkDeliveryPlanRequest,WorkDeliveryPlanResponse>(WorkDeliveryCapabilities.Control,
            (r,ct)=>f.Service.ControlAsync(f.Org,f.Manager.Id,r,ct));
        var accepted=new Dictionary<Guid,long> {[f.Task.Id]=f.Task.PlanningRevision};
        var recovered=await DeliveryInputReconciliation.ApplyAsync(before,accepted,runtime.CreateContext(),default,originalAssignments,originalInputs);
        var replay=await DeliveryInputReconciliation.ApplyAsync(before,accepted,runtime.CreateContext(),default,originalAssignments,originalInputs);
        Assert.Equal(recovered.ScopeRevision,replay.ScopeRevision);
        Assert.Equal(before.ScopeRevision+1,recovered.ScopeRevision);
        var freshIds=await f.Db.WorkDeliveryExecutions.Where(e=>e.PlanId==before.Id&&e.ScopeRevision==recovered.ScopeRevision).Select(e=>e.Id).ToListAsync();
        Assert.All(recovered.Executions.Where(e=>freshIds.Contains(e.Id)),e=>Assert.NotEqual("Completed",e.Status));
        Assert.Contains(recovered.Executions,e=>e.Status=="Superseded");
        _=await WorkDeliveryTaskAuthorization.RequireAsync(f.Db,f.Task,default);
        Assert.Equal(planning.AcceptanceCriteria,JsonSerializer.Deserialize<WorkItemPlanningSpecification>(f.Task.PlanningSpecificationJson!,Json)!.AcceptanceCriteria);
        Assert.Single(await f.Db.WorkDeliveryMutationReceipts.Where(r=>r.Operation=="control"&&r.IdempotencyKey.StartsWith("delivery-input-reconciliation")).ToListAsync());
    }

    [Fact]
    public async Task AnApprovedTaskAmendmentCannotAdoptUnrelatedWorkflowChangesOrResumeAnOwnerPause()
    {
        await using var f=await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        await f.Activate(await f.Configure());var before=await f.Read();
        var workflow=await f.Db.CoreWorkTasks.SingleAsync(t=>t.Id==before.Scopes[0].TicketWorkflow!.TicketId);
        workflow.PlanningRevision++;await f.Db.SaveChangesAsync();
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Service.ControlAsync(f.Org,f.Manager.Id,
            new(before.Id,before.Revision,"reconcile-inputs","reject-unapproved") {PlanningChanges=[]}));
        Assert.Contains("Unapproved",error.Message);
        Assert.Equal(before.ScopeRevision,(await f.Read()).ScopeRevision);
        var paused=await f.Service.ControlAsync(f.Org,f.Manager.Id,new(before.Id,before.Revision,"pause","owner-pause"));
        var unchanged=await DeliveryInputReconciliation.ApplyAsync(paused,new Dictionary<Guid,long> {[workflow.Id]=workflow.PlanningRevision},
            new AgentTestRuntime().CreateContext(),default);
        Assert.Equal("Paused",unchanged.Status);Assert.Equal(paused.Revision,unchanged.Revision);
    }

    private static async Task<(WorkDeliveryPlanResponse Increment, FinalProductSpecification Specification, AgentTestRuntime Runtime)>
        PrepareFinalAsync(HierarchicalDeliveryServiceTests.Fixture f, string requirement, string reference, Guid reviewer)
    {
        f.AcceptDocument = true;
        await HierarchicalTaskRuntimeTests.RunJourney(f,true);
        Assert.Contains(await f.Db.AgentPlatformEventOutbox.ToListAsync(),e=>e.EventType==WorkstreamEventNames.SprintChangedV1);
        for(var i=0;i<12;i++) {
            await f.Service.PulseAsync();var current=await f.Read();if(current.Status=="Completed")break;
            var review=current.Executions.FirstOrDefault(e=>e.Status=="WaitingForHuman");
            if(review is not null){await f.Approve(review);continue;}
            var acceptance=current.Executions.FirstOrDefault(e=>e.Status=="WaitingForApproval");
            if(acceptance is not null)await f.Accept(acceptance);
        }
        var increment=await f.Read();Assert.Equal("Completed",increment.Status);
        var sourceId=Guid.NewGuid();var revisionId=Guid.NewGuid();
        var digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(reference)));
        f.Db.CoreArtifacts.Add(new(){Id=sourceId,OrganizationId=f.Org,WorkstreamId=f.Project,Title="Approved outcome",AcceptedRevisionId=revisionId,LatestRevisionId=revisionId});
        f.Db.ArtifactRevisions.Add(new(){Id=revisionId,ArtifactId=sourceId,OrganizationId=f.Org,Content=reference,ContentSha256=digest,Status=ArtifactRevisionStatus.Accepted});
        var manager = await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == f.Manager.Id);
        var user = manager.ApplicationUserId ??= Guid.NewGuid();
        if (!await f.Db.Users.AnyAsync(x => x.Id == user))
            f.Db.Users.Add(new CSweet.Infrastructure.Auth.ApplicationUser {Id=user,UserName=user.ToString()});
        foreach(var action in new[]{CSweet.Contracts.WorkManagement.WorkItemActions.Create,CSweet.Contracts.WorkManagement.WorkBoardActions.Read})
            f.Db.ScopedActionGrants.Add(new(){Id=Guid.NewGuid(),OrganizationId=f.Org,SubjectKind=CSweet.Domain.Security.GrantSubjectKind.OrganizationUser,
                SubjectId=f.Manager.Id,ScopeKind=CSweet.Domain.Security.GrantScopeKind.Board,ScopeId=f.Board.Id,Action=action});
        if(!await f.Db.WorkBoardColumns.AnyAsync(c=>c.BoardId==f.Board.Id))
            f.Db.WorkBoardColumns.Add(new(){Id=Guid.NewGuid(),BoardId=f.Board.Id,Name="Ready",Category=CSweet.Domain.WorkManagement.WorkBoardColumnCategory.ToDo});
        await f.Db.SaveChangesAsync();
        var boards=new WorkBoardService(f.Db,new ScopedActionAuthorizationService(f.Db),new Audit());
        var states=new Dictionary<string,AgentOperatingStateResponse>();
        var runtime=new AgentTestRuntime()
            .RegisterCapability<AgentOperatingStateReadRequest,AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,(r,_)=>Task.FromResult(new AgentOperatingStateReadResponse(states.GetValueOrDefault(r.StateKey))))
            .RegisterCapability<AgentOperatingStateWriteRequest,AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,(r,_)=> {
                var now=DateTimeOffset.UtcNow;var value=new AgentOperatingStateResponse(Guid.NewGuid(),r.StateKey,r.SchemaId,r.SchemaVersion,r.Status,r.SourceRevisions,r.ConditionCodes,r.DecisionFingerprint,r.OpenCommitmentCorrelations,r.AttentionReviewId,r.Payload,1,now,now);
                states[r.StateKey]=value;return Task.FromResult(value);
            })
            .RegisterCapability<WorkBoardReference,WorkBoardDetail>(WorkItemCapabilities.Read,async(r,ct)=>
                JsonSerializer.SerializeToElement(await boards.GetAsync(f.Org,r.BoardId,user,ct),Json).Deserialize<WorkBoardDetail>(Json)!)
            .RegisterCapability<CreateWorkItemRequest,WorkItem>(WorkItemCapabilities.Create,async(r,ct)=> {
                var item=await boards.CreateItemAsync(f.Org,r.BoardId,user,new(r.Title,r.Description,r.Kind,r.Priority) {
                    TypeKey=r.TypeKey,Planning=r.Planning,AccountableOrganizationUserId=r.AccountableOrganizationUserId },ct);
                return JsonSerializer.SerializeToElement(item,Json).Deserialize<WorkItem>(Json)!;
            })
            .RegisterCapability<ConfigureWorkDeliveryPlanRequest,WorkDeliveryPlanResponse>(WorkDeliveryCapabilities.Configure,(r,ct)=>f.Service.ConfigureAsync(f.Org,f.Manager.Id,r,ct))
            .RegisterCapability<ControlWorkDeliveryPlanRequest,WorkDeliveryPlanResponse>(WorkDeliveryCapabilities.Control,(r,ct)=>f.Service.ControlAsync(f.Org,f.Manager.Id,r,ct))
            .RegisterCapability<ReadWorkDeliveryPlansRequest,IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read,(r,ct)=>f.Service.ReadAsync(f.Org,f.Manager.Id,r,ct));
        var approved=new WorkApprovedSource(sourceId,revisionId,digest);
        (await f.Db.Workstreams.SingleAsync(p=>p.Id==f.Project)).Outcome=requirement;
        await f.Db.SaveChangesAsync();
        var specification=new FinalProductSpecification(f.Project,f.Board.Id,f.Manager.Id,digest,new(["Deliver requirement"],[requirement]),
            [increment.Scopes.Single(s=>s.Scope=="Release").TicketWorkflow!.TicketId],[],
            [new("assess-product","review",new("assess-product","Human",reviewer))]) {CompletionSource=approved};
        return (increment,specification,runtime);
    }

    [Fact]
    public async Task SprintReworkAndAcceptanceLeadToOneExplicitFinalProductAndEvidenceBoundClosure()
    {
        await using var f=await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        var (increment,specification,runtime)=await PrepareFinalAsync(f,"Requirement works","Requirement works",f.Technical.Id);
        var approved=specification.CompletionSource!;
        var sourceId=approved.DocumentId;
        var final=await FinalProductDelivery.PrepareAsync(specification,runtime.CreateContext(),default);
        var proof=new WorkstreamDeliveryCompletion(final.Id,final.ScopeRevision,approved);
        var project=await f.Db.Workstreams.SingleAsync(p=>p.Id==f.Project);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default));

        var completionService=new WorkstreamDeliveryCompletionService(f.Db,TimeProvider.System,f.Service);
        var complete=new CompleteWorkstreamDeliveryRequest(f.Project,project.Revision,proof,"verified-project-close");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>completionService.CompleteAsync(f.Org,f.Author.Id,complete,default));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        f.PlanId=final.Id;await f.Service.PulseAsync();await f.Approve((await f.Read()).Executions.Single());await f.Service.PulseAsync();
        Assert.Equal("Completed",(await f.Read()).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default));
        Assert.True((await WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default,f.Service)).Satisfied);
        // A board full of completed tickets cannot cover a criterion added after this plan was frozen.
        var originalCriteria = project.SuccessCriteriaJson;
        project.SuccessCriteriaJson = """["The score is saved when a life is lost"]""";
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        project.SuccessCriteriaJson = originalCriteria;
        await f.Db.SaveChangesAsync();
        var service = new WorkOutcomeService(f.Db,TimeProvider.System,f.Service);
        Task<WorkOutcomePage> ReadOutcomes() => service.ReadAsync(project,new(f.Project),true,default);
        var before = await ReadOutcomes();
        var requirement = Assert.Single(before.Outcomes);
        var execution = await f.Db.WorkDeliveryExecutions.Include(e=>e.Stages).ThenInclude(s=>s.Attempts)
            .SingleAsync(e=>e.PlanId==final.Id);
        var stage = Assert.Single(execution.Stages,s=>s.StageKey=="assess-product");
        var attempt = stage.Attempts.MaxBy(a=>a.Attempt)!;
        var candidate = JsonSerializer.Deserialize<WorkDeliveryCandidate>(execution.CandidateJson!,Json)!;
        var evidence = new WorkOutcomeProof(execution.Id,stage.Id,attempt.Id,candidate.Digest);
        var link = new WorkOutcomeCoverage(requirement.Key,"Review of the accepted release",approved,Proofs:[evidence]);
        var accepted = await service.ReconcileAsync(f.Org,f.Manager.Id,new(f.Project,before.Basis,[link],"independent-review"),default);
        Assert.True(accepted.Applied);
        var verified = Assert.Single((await ReadOutcomes()).Outcomes);
        Assert.True(verified.Status=="Verified",string.Join(", ", verified.Reasons));
        Assert.Equal(f.Technical.Id,Assert.Single(verified.Evidence).ReviewerId);
        Assert.True((await WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default,f.Service)).Satisfied);
        var late = new CSweet.Domain.WorkManagement.WorkDeliveryFinding { Id=Guid.NewGuid(), OrganizationId=f.Org,
            PlanId=increment.Id, ExecutionId=increment.Executions.First().Id, Summary="New blocking evidence", FindingDigest="late" };
        var concurrent = new WorkstreamDeliveryCompletionService(f.Db, TimeProvider.System,
            new DuringInspection(f.Service, async () => { f.Db.Add(late); await f.Db.SaveChangesAsync(); }));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(()=>concurrent.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        Assert.Empty(await f.Db.WorkDeliveryMutationReceipts.Where(r=>r.Operation=="project-completion").ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        late.Status = "Resolved";
        late.ResolutionEvidence = "Verified for the current revision";
        await f.Db.SaveChangesAsync();
        var original = attempt.ResultJson;
        var outcome = JsonSerializer.Deserialize<WorkExecutionOutcomeV1>(original!,Json)!;
        var result = outcome.Output.Deserialize<WorkDeliveryReviewResult>(Json)!;
        attempt.ResultJson = JsonSerializer.Serialize(outcome with {Output = JsonSerializer.SerializeToElement(result with {Approved=false}, Json)},Json);
        await f.Db.SaveChangesAsync();
        Assert.Contains("review-unconfirmed",Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        attempt.ResultJson = original;
        stage.OrganizationUserId = f.Manager.Id;
        await f.Db.SaveChangesAsync();
        Assert.Contains("independent-review-required",Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        stage.OrganizationUserId = f.Technical.Id;
        execution.CandidateJson = JsonSerializer.Serialize(candidate with {Digest="different-candidate"},Json);
        await f.Db.SaveChangesAsync();
        Assert.Contains("candidate-changed",Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        execution.CandidateJson = JsonSerializer.Serialize(candidate,Json);
        await f.Db.SaveChangesAsync();
        var policy = new WorkOutcomePolicy(requirement.Key,before.Basis.Digest,"quorum",WorkOutcomePolicy.AtLeast,
            2,24,RequiredStageIds:[stage.Id,Guid.NewGuid()]);
        var decision = new WorkstreamDecisionRecord { Id=Guid.NewGuid(), OrganizationId=f.Org,WorkstreamId=f.Project,
            TypeKey=WorkOutcomePolicy.DecisionType,AuthorityRuleKey=WorkOutcomePolicy.Authority,Status=DecisionStatuses.Decided,
            SelectedOptionId="quorum",DecidedByOrganizationUserId=f.Technical.Id,TypeDataJson=JsonSerializer.Serialize(policy,Json),Revision=2 };
        f.Db.WorkstreamDecisions.Add(decision);
        await f.Db.SaveChangesAsync();
        var governed = link with { Decision=new(decision.Id,2) };
        await service.ReconcileAsync(f.Org,f.Manager.Id,new(f.Project,accepted.Basis,[governed],"quorum"),default);
        Assert.Contains("missing-review",Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        var completed = attempt.CompletedAt;
        attempt.CompletedAt = DateTimeOffset.UtcNow.AddDays(-2);
        await f.Db.SaveChangesAsync();
        Assert.Contains("review-expired",Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        attempt.CompletedAt = completed;
        await f.Db.SaveChangesAsync();
        var replay=await FinalProductDelivery.PrepareAsync(specification,runtime.CreateContext(),default);
        Assert.Equal(final.Id,replay.Id);Assert.Equal(2,await f.Db.WorkDeliveryPlans.CountAsync());
        Assert.Single(await f.Db.WorkSprints.ToListAsync()); // Final asynchronous acceptance creates no empty successor sprint.
        var lifecycleStage=project.LifecycleStage;
        var participation=await f.Db.ProjectParticipants.SingleAsync(p=>p.WorkstreamId==f.Project&&p.OrganizationUserId==f.Manager.Id);
        participation.RemovedAt=DateTimeOffset.UtcNow;await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        participation.RemovedAt=null;await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default));
        Assert.Empty(await f.Db.WorkOutcomeRecords.Where(x=>x.Key==WorkOutcomeService.AcceptanceKey).ToListAsync());
        var revisedPolicy = policy with { Rule = WorkOutcomePolicy.All, Quorum = null, RequiredStageIds = [stage.Id] };
        var superseding = new WorkstreamDecisionRecord { Id=Guid.NewGuid(), OrganizationId=f.Org,WorkstreamId=f.Project,
            TypeKey=WorkOutcomePolicy.DecisionType,AuthorityRuleKey=WorkOutcomePolicy.Authority,Status=DecisionStatuses.Decided,
            SelectedOptionId="quorum",DecidedByOrganizationUserId=f.Technical.Id,TypeDataJson=JsonSerializer.Serialize(revisedPolicy,Json),
            Revision=1, SupersedesDecisionId=decision.Id };
        decision.SupersededByDecisionId=superseding.Id;
        f.Db.WorkstreamDecisions.Add(superseding);
        await f.Db.SaveChangesAsync();
        var updated=await service.ReconcileAsync(f.Org,f.Manager.Id,new(f.Project,(await ReadOutcomes()).Basis,
            [link with {Decision=new(superseding.Id,1)}],"authorized-revision"),default);
        Assert.True(updated.Applied);
        var closed=await completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default);
        var closedEvent = await f.Db.AgentPlatformEventOutbox.SingleAsync(x=>x.IdempotencyKey.StartsWith("delivery-completed:"));
        Assert.DoesNotContain("missing-review",closedEvent.DataJson);
        var proofRow = Assert.Single(await f.Db.WorkOutcomeRecords.Where(x=>x.Key==WorkOutcomeService.AcceptanceKey).ToListAsync());
        var receipt=JsonSerializer.Deserialize<DeliveryAcceptance>(proofRow.DataJson,Json)!;
        Assert.Equal(candidate.Digest,receipt.Candidate.Digest);
        Assert.Equal(attempt.Id,Assert.Single(Assert.Single(receipt.Outcomes).Evidence).AttemptId);
        Assert.True(closed.Applied);Assert.Equal(WorkstreamStatus.Completed,project.Status);Assert.Equal(lifecycleStage,project.LifecycleStage);
        Assert.Equal(closed.Revision,(await completionService.CompleteAsync(f.Org,f.Manager.Id,complete,default)).Revision);
        Assert.Single(await f.Db.WorkDeliveryMutationReceipts.Where(r=>r.Operation=="project-completion").ToListAsync());
        var unavailable = new DeliveryAcceptanceReview(f.Db, TimeProvider.System,
            new DuringInspection(f.Service, () => throw new TimeoutException("Repository unavailable")));
        await Assert.ThrowsAsync<TimeoutException>(() => unavailable.CheckAsync(f.Org,f.Project,project.Revision,default));
        Assert.False(await f.Db.WorkOutcomeRecords.AnyAsync(x => x.Key == WorkOutcomeService.ReviewKey));
        Assert.False(await f.Db.AgentPlatformEventOutbox.AnyAsync(x => x.IdempotencyKey.StartsWith("acceptance-review:")));
        var monitor = new DeliveryAcceptanceReview(f.Db,TimeProvider.System,f.Service);
        Assert.False(await monitor.CheckAsync(f.Org,f.Project,project.Revision,default));
        (await f.Db.CoreArtifacts.SingleAsync(a=>a.Id==sourceId)).AcceptedRevisionId=Guid.NewGuid();await f.Db.SaveChangesAsync();
        Assert.True(await monitor.CheckAsync(f.Org,f.Project,project.Revision,default));
        Assert.False(await monitor.CheckAsync(f.Org,f.Project,project.Revision,default));
        Assert.Single(await f.Db.AgentPlatformEventOutbox.Where(x=>x.IdempotencyKey.StartsWith("acceptance-review:")).ToListAsync());
        Assert.Equal(proofRow.DataJson, (await f.Db.WorkOutcomeRecords.AsNoTracking().SingleAsync(x=>x.Key==WorkOutcomeService.AcceptanceKey)).DataJson);
        Assert.Contains("source-changed-or-revoked", Assert.Single((await ReadOutcomes()).Outcomes).Reasons);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default));
    }

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task A2_an_independent_final_review_cannot_replace_a_required_owner_choice(bool required,bool alternate)
    {
        await using var f=await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        var reviewer=alternate?f.Qa.Id:f.Technical.Id;
        const string criterion="Report the two available offers and the missing response.";
        var (_,spec,runtime)=await PrepareFinalAsync(f,criterion,"A 41, B 52, C declined.",reviewer);
        var project=await f.Db.Workstreams.SingleAsync(p=>p.Id==f.Project);
        var pending=new WorkstreamDecisionRecord {Id=Guid.NewGuid(),OrganizationId=f.Org,WorkstreamId=f.Project,
            RequestedByOrganizationUserId=f.Manager.Id,Summary="Choose an alternative supplier.",TypeKey="sourcing",
            IdempotencyKey="alternative",Status=DecisionStatuses.Pending,Revision=1};
        f.Db.WorkstreamDecisions.Add(pending);
        await f.Db.SaveChangesAsync();
        var service=new WorkOutcomeService(f.Db,TimeProvider.System,f.Service);
        var page=await service.ReadAsync(project,new(f.Project),true,default);
        var key=Assert.Single(page.Outcomes).Key;
        WorkProposedResult comparison=new("comparison",criterion,[key],["report"],false);
        WorkProposedResult hold=new("alternative","Obtain an owner choice before final acceptance.",[key],[],false)
            {AwaitingDecision=new(pending.Id,pending.Revision)};
        var proposal=new WorkProposalReview(f.Board.Id,Guid.NewGuid(),"quotes",[new("report","report-content",true)],
            required?[comparison,hold]:[comparison]);
        var command=new ReconcileWorkOutcomesRequest(f.Project,page.Basis,[],"comparison-review"){Proposal=proposal};
        runtime.RegisterCapability<ReconcileWorkOutcomesRequest,WorkOutcomeReceipt>(PlatformCapabilities.WorkstreamOutcomesReconcile,
            (r,ct)=>service.ReconcileAsync(f.Org,f.Manager.Id,r,ct));
        runtime.RegisterCapability<ReadWorkOutcomesRequest,WorkOutcomePage>(PlatformCapabilities.WorkstreamOutcomesRead,
            (r,ct)=>service.ReadAsync(project,r,true,ct));
        async Task Submit()
        {
            var response=await new AgentTestHost(new ProofReader(),runtime).ExecuteCapabilityAsync("link-proof",command);
            Assert.True(response.Succeeded,response.Error);
            Assert.Equal(WorkProposalAdmission.Digest(proposal),response.Value!.Value.Deserialize<WorkOutcomeReceipt>(Json)!.ReviewedProposalDigest);
        }
        await Submit();
        var final=await FinalProductDelivery.PrepareAsync(spec,runtime.CreateContext(),default);
        f.PlanId=final.Id;
        await f.Service.PulseAsync();
        var review=f.Review(Assert.Single((await f.Read()).Executions));
        await f.Service.CompleteReviewAsync(f.Org,reviewer,review with {
            Result=review.Result with {Summary="Two offers and a refusal disclosed.",
                Criteria=[new(criterion,true,"A 41, B 52, C declined.")]} });
        await f.Service.PulseAsync();
        Assert.Equal("Completed",(await f.Read()).Status);
        var proof=new WorkstreamDeliveryCompletion(final.Id,final.ScopeRevision,spec.CompletionSource!);
        await Submit();
        Assert.Single(f.Db.WorkOutcomeRecords.Where(r=>r.Key.StartsWith("$proposal:")));
        var observed=await service.ObserveAsync(project,proof,default);
        Assert.Equal(!required,observed.Satisfied);
        if (required)
        {
            Assert.Contains("pending-result-decision",observed.Reasons);
            Assert.Null(observed.Acceptance);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>WorkstreamDeliveryCompletionValidator.ValidateAsync(
                f.Db,project,proof,default,f.Service));
        }
        else Assert.True((await WorkstreamDeliveryCompletionValidator.ValidateAsync(f.Db,project,proof,default,f.Service)).Satisfied);
        Assert.Equal(DecisionStatuses.Pending,pending.Status);
    }

    private sealed class ProofReader : CSweetAgentBase
    {
        public override string AgentId => "reference.review";
        public override string Version => "1.0.0";
        public WorkOutcomePage? Page;
        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
            AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken ct)
        {
            var command = request.Arguments.Deserialize<ReconcileWorkOutcomesRequest>(Json)!;
            var receipt = await context.Platform.ReconcileWorkOutcomesAsync(command,ct);
            Page = await context.Platform.ReadAllWorkOutcomesAsync(command.WorkstreamId,token:ct);
            return AgentWorkResult.Success(receipt);
        }
    }

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R1_two_claims_reuse_one_verified_observation_until_the_period_changes(bool alternate)
    {
        const string may = "May circulation was 82 loans";
        const string june = "June circulation was 97 loans";
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        var reviewer = alternate ? f.Qa.Id : f.Technical.Id;
        var project = await f.Db.Workstreams.SingleAsync(x => x.Id==f.Project);
        project.ProfileKey="research";
        project.Outcome=may;
        project.ProfileVersion=1;
        project.ProfileDefinitionDigest="approved";
        project.SuccessCriteriaJson=JsonSerializer.Serialize(new[]{may});
        f.Db.WorkstreamProfileDefinitions.Add(new() { Id=Guid.NewGuid(), Key="research", Version=1,
            MetadataSchemaJson="{}", DefinitionDigest="approved", DefinitionJson="{}" });
        await f.Db.SaveChangesAsync();
        var (_,spec,runtime) = await PrepareFinalAsync(f,may,"May,82\nJune,97",reviewer);
        var final = await FinalProductDelivery.PrepareAsync(spec,runtime.CreateContext(),default);
        f.PlanId=final.Id;
        await f.Service.PulseAsync();
        var execution = Assert.Single((await f.Read()).Executions);
        var source = spec.CompletionSource!;
        var log = await f.Db.ArtifactRevisions.AsNoTracking().SingleAsync(x => x.Id==source.RevisionId);
        var observation = log.Content.Split('\n').Single(row => row.StartsWith("May,",StringComparison.Ordinal));
        Assert.Equal(82,int.Parse(observation.Split(',')[1]));
        var review = f.Review(execution);
        await f.Service.CompleteReviewAsync(f.Org,reviewer,review with {
            Result = review.Result with { Summary="Checked the May entry against the accepted desk log.",
                Criteria=[new(may,true,observation)] }
        });
        await f.Service.PulseAsync();
        var saved = await f.Db.WorkDeliveryExecutions.Include(e=>e.Stages).ThenInclude(s=>s.Attempts)
            .SingleAsync(e=>e.PlanId==final.Id);
        var stage = Assert.Single(saved.Stages,s=>s.StageKey=="assess-product");
        var attempt = Assert.Single(stage.Attempts);
        var proof = new WorkOutcomeProof(saved.Id,stage.Id,attempt.Id,review.Result.CandidateDigest);
        var service = new WorkOutcomeService(f.Db,TimeProvider.System,f.Service);
        Task<Workstream> Current() => f.Db.Workstreams.AsNoTracking().SingleAsync(x=>x.Id==f.Project);
        var platform = new AgentTestRuntime()
            .RegisterCapability<ReconcileWorkOutcomesRequest,WorkOutcomeReceipt>(PlatformCapabilities.WorkstreamOutcomesReconcile,
                (r,ct) => service.ReconcileAsync(f.Org,f.Manager.Id,r,ct))
            .RegisterCapability<ReadWorkOutcomesRequest,WorkOutcomePage>(PlatformCapabilities.WorkstreamOutcomesRead,
                async (r,ct) => await service.ReadAsync(await Current(),r,true,ct));
        async Task<WorkOutcomePage> Submit(ReconcileWorkOutcomesRequest command)
        {
            var reader = new ProofReader();
            var result = await new AgentTestHost(reader,platform).ExecuteCapabilityAsync("link-proof",command);
            Assert.True(result.Succeeded,result.Error);
            Assert.True(result.Value!.Value.Deserialize<WorkOutcomeReceipt>(Json)!.Applied);
            return reader.Page!;
        }
        var initial = await service.ReadAsync(await Current(),new(f.Project),true,default);
        var claims = initial.Outcomes.Where(x=>x.Statement==may).ToArray();
        Assert.Equal(2,claims.Length);
        var command = new ReconcileWorkOutcomesRequest(f.Project,initial.Basis,
            claims.Select(c=>new WorkOutcomeCoverage(c.Key,"May log observation",source,Proofs:[proof])).ToArray(),"may-observation");
        var verified = await Submit(command);
        Assert.Equal(verified.Basis,(await Submit(command)).Basis);
        Assert.All(verified.Outcomes,r => {
            Assert.True(r.Status=="Verified",string.Join(", ",r.Reasons));
            var evidence = Assert.Single(r.Evidence);
            Assert.Equal((attempt.Id,reviewer),(evidence.AttemptId,evidence.ReviewerId));
        });
        var change = new WorkstreamChangeProposalRequest(f.Project,project.Revision,"Update archive period",
            JsonSerializer.SerializeToElement(new {successCriteria=new[]{june}}),"Retain the original newsletter claim","change-period");
        var approval = new ActionProposal {Id=Guid.NewGuid(),OrganizationId=f.Org,ActionType="workstream.change.v1",
            Status=ProposalStatus.Approved,PayloadJson=JsonSerializer.Serialize(new {profileDefinitionDigest="approved",payload=change},Json)};
        await new WorkstreamManagedActionExecutor(f.Db,TimeProvider.System).ExecuteAsync(approval,f.Manager);
        await f.Db.SaveChangesAsync();
        var changed = await service.ReadAsync(await Current(),new(f.Project),true,default);
        var pending = Assert.Single(changed.Outcomes,r=>r.Statement==june);
        var challenge = await Submit(new(f.Project,changed.Basis,
            [new(pending.Key,"Challenge reuse of the May receipt",source,Proofs:[proof])],"different-period"));
        var rejected = Assert.Single(challenge.Outcomes,r=>r.Key==pending.Key);
        Assert.Contains("criterion-or-source-not-in-scope",rejected.Reasons);
        Assert.Empty(rejected.Evidence);
        Assert.Equal("Unverified",rejected.Status);
        var preserved = Assert.Single(challenge.Outcomes,r=>r.Origin=="outcome");
        Assert.Equal("Verified",preserved.Status);
        Assert.Equal(attempt.Id,Assert.Single(preserved.Evidence).AttemptId);
        Assert.Single(await f.Db.DurableMutationReceipts.Where(r=>r.MutationKey=="may-observation").ToListAsync());
    }

    private sealed class DuringInspection(IOutcomeCandidateCheck inner, Func<Task> onRead) : IOutcomeCandidateCheck
    {
        public async Task CheckAsync(CSweet.Domain.WorkManagement.WorkDeliveryPlan plan,
            CSweet.Domain.WorkManagement.WorkDeliveryExecution execution, CancellationToken ct)
        {
            await inner.CheckAsync(plan,execution,ct);
            await onRead();
        }
    }

    private sealed class Audit:IAuditEventWriter
    {
        public Task<Guid> AppendAsync(AuditEventWriteRequest request,CancellationToken cancellationToken=default)=>Task.FromResult(Guid.NewGuid());
        public Task WriteAsync(string eventType,string entityType,Guid? entityId,string? summary,string? metadataJson=null,CancellationToken cancellationToken=default)=>Task.CompletedTask;
    }
}
