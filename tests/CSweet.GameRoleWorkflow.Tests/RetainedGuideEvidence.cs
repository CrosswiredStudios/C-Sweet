using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    internal const string GuideCriterion = "The controls guide documents arrow keys and space to launch.";
    internal const string PriorPeriod = "The October 2026 change count is independently verified.";

    // A synthetic earlier delivery, created before the company receives the correction.
    // The current governance handler must inspect the source, candidate, author and
    // independent review and reconcile the supplied references itself.
    internal async Task<WorkOutcomeProof?> ImportReviewHistoryAsync(Guid completedItem,string pitch,
        string criterion,string content,string title,bool mismatched=false)
    {
        var now = clock.GetUtcNow().AddDays(-2);
        string Wire<T>(T value) => JsonSerializer.Serialize(value,JsonSerializerOptions.Web);
        var delivery = new WorkArtifactDelivery(Guid.NewGuid(),Guid.NewGuid(),Digest(content));
        var source = new WorkApprovedSource(PitchId,RevisionId,Digest(pitch));
        var writer = Engineer;
        Db.CoreArtifacts.Add(new() {
            Id=delivery.ArtifactId,OrganizationId=Organization,WorkstreamId=Project,TeamId=Team,OriginWorkItemId=completedItem,
            CreatedByOrganizationUserId=writer.OrganizationUserId,StewardOrganizationUserId=writer.OrganizationUserId,
            Title=title,DocumentStatus=ArtifactDocumentStatus.Approved,LatestRevisionId=delivery.RevisionId,
            AcceptedRevisionId=delivery.RevisionId,Revisions=[new() {
                Id=delivery.RevisionId,OrganizationId=Organization,Number=1,Content=content,ContentSha256=delivery.Sha256,
                Status=ArtifactRevisionStatus.Accepted,CreatedByOrganizationUserId=writer.OrganizationUserId,
                CreatedByAgentInstallationId=writer.AgentInstallationId }] });
        WorkStageExecution Finished(AgentCoordinationParticipant actor,string key,string code,JsonElement output)
        {
            var stage = new WorkStageExecution {
                Id=Guid.NewGuid(),StageKey=key,StageType=WorkOrchestrationStageType.AgentExecution,Traversal=1,
                Status=WorkStageExecutionStatus.Completed,PrincipalKind=WorkOrchestrationPrincipalKind.AgentInstallation,
                OrganizationUserId=actor.OrganizationUserId,AgentInstallationId=actor.AgentInstallationId,
                CreatedAt=now,UpdatedAt=now,CompletedAt=now,LastOutcomeCode=code };
            var result = new WorkExecutionOutcomeV1(stage.Id,Guid.NewGuid(),"Completed",code,"Checked "+title,output,[],[]);
            stage.Attempts.Add(new() { Id=result.AttemptId,StageExecutionId=stage.Id,Attempt=1,IdempotencyKey=result.AttemptId.ToString(),
                Status=WorkExecutionAttemptStatus.Completed,CreatedAt=now,CompletedAt=now,ResultJson=Wire(result) });
            return stage;
        }
        var author = Finished(writer,"specialist-execution","completed",delivery.ToOutput());
        Db.WorkItemExecutions.Add(new() { Id=Guid.NewGuid(),WorkItemId=completedItem,Traversal=1,
            CurrentStageKey=author.StageKey,CreatedAt=now,CompletedAt=now,UpdatedAt=now,
            Status=WorkItemExecutionStatus.Completed,Stages=[author] });
        WorkDeliveryDocumentCandidate document = new(completedItem,delivery.ArtifactId,delivery.RevisionId,delivery.Sha256);
        var unsigned = new WorkDeliveryCandidate("",1,[],[document]);
        var candidate = unsigned with { Digest = Digest(Wire(mismatched
            ? unsigned with { ScopeRevision=2 } : unsigned)) };
        var result = new WorkDeliveryReviewResult(candidate.Digest,true,"Checked "+title,
            [new(criterion,true,content)],[]);
        var review = Finished(Quality,"document-review","approved",JsonSerializer.SerializeToElement(result,JsonSerializerOptions.Web));
        var assignment = new WorkStageAssignment(review.StageKey,"AgentInstallation",review.OrganizationUserId,review.AgentInstallationId);
        var scope = new WorkDeliveryScopeSnapshot("Release",null,Board,1,[completedItem],
            new([title],[criterion]),[assignment]) {
            TicketWorkflow=new(completedItem,[new(review.StageKey,"review",assignment)]) { ProjectCompletionSource=source },
            ChildAssignments=[new(completedItem,[new(author.StageKey,"AgentInstallation",author.OrganizationUserId,author.AgentInstallationId)])] };
        var execution = new WorkDeliveryExecution { Id=Guid.NewGuid(),Scope="Release",BoardId=Board,
            ScopeRevision=1,Status="Completed",CurrentStageKey=review.StageKey,CandidateJson=Wire(candidate),
            Stages=[review],CreatedAt=now,UpdatedAt=now };
        Db.WorkDeliveryPlans.Add(new() { Id=Guid.NewGuid(),OrganizationId=Organization,WorkstreamId=Project,Name="Earlier "+title,
            Status="Completed",ManagerOrganizationUserId=Gabriel.OrganizationUserId,ScopeRevision=1,Revision=1,
            CreatedAt=now,UpdatedAt=now,ScopesJson=Wire(new[]{scope}),Executions=[execution] });
        await Db.SaveChangesAsync();
        var proof = new WorkOutcomeProof(execution.Id,review.Id,review.Attempts.Single().Id,candidate.Digest);
        var api = new AgentTestRuntime();
        Connect(api,Gabriel);
        var client = api.CreateContext().Platform;
        var page = await client.ReadAllWorkOutcomesAsync(Project);
        var requirement = Assert.Single(page.Outcomes,o => o.Statement==criterion);
        var receipt = await client.ReconcileWorkOutcomesAsync(new(Project,page.Basis,
            [new(requirement.Key,"Retain the earlier independent review.",source,[completedItem],Proofs:[proof])],"earlier-review"));
        Assert.True(receipt.Applied);
        var retained = Assert.Single((await client.ReadAllWorkOutcomesAsync(Project)).Outcomes,o => o.Key==requirement.Key);
        if (mismatched)
        {
            Assert.Equal("Unverified",retained.Status);
            Assert.Contains("candidate-changed",retained.Reasons);
            Assert.Empty(retained.Evidence);
            return null;
        }
        Assert.True(retained.Status=="Verified",string.Join(", ",retained.Reasons));
        Assert.Equal(proof.AttemptId,Assert.Single(retained.Evidence).AttemptId);
        return proof;
    }
}
