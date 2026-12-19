using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class DeferredEvidenceTests
{
    [Theory]
    [InlineData("manager")]
    [InlineData("upgrade")]
    [InlineData("different-proof")]
    [InlineData("wrong-owner")]
    [InlineData("no-dependency")]
    [InlineData("changed-proposal")]
    [InlineData("stale")]
    public async Task Only_a_pinned_document_rejection_with_a_successor_can_receive_a_fresh_review(string scenario)
    {
        await using var f = await HierarchicalDeliveryServiceTests.Fixture.Create(true);
        var db = f.Db;
        var json = JsonSerializerOptions.Web;
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), ManifestJson = """{"manifestVersion":"2.0","protocol":{"minVersion":"2.0","maxVersion":"2.x"},"rolePolicy":{"requiresProject":true},"provides":[{"name":"work.execution.run"}]}""" };
        var installation = new AgentInstallation { Id = Guid.NewGuid(), PackageVersion = package, BusinessId = f.Org.ToString(), SetupState = PluginSetupState.Ready };
        var reviewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = f.Org, DisplayName = "Independent reviewer",
            AgentInstallationId = installation.Id, EmployeeType = EmployeeType.Agent, IsActive = true };
        db.AddRange(installation, reviewer,
            new ProjectParticipant { OrganizationId = f.Org, WorkstreamId = f.Project, OrganizationUserId = reviewer.Id, AddedByOrganizationUserId = f.Manager.Id },
            new WorkstreamTeamAssignmentRecord { Id = Guid.NewGuid(), OrganizationId = f.Org, WorkstreamId = f.Project, TeamId = f.Board.TeamId!.Value },
            new TeamMembership { Id = Guid.NewGuid(), OrganizationId = f.Org, TeamId = f.Board.TeamId!.Value, OrganizationUserId = reviewer.Id });
        db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation.Id, ScopeKind = GrantScopeKind.Board, ScopeId = f.Board.Id, Action = CSweet.Contracts.WorkManagement.WorkItemActions.Read });
        const string now = "Document the architecture";
        const string later = "Run the program from a clean checkout";
        var spec = new WorkItemPlanningSpecification(["Produce research"], [now, later]) { DeliveryKind = "Artifact",
            ArtifactPackageDigest = new(Guid.NewGuid(), 1, new string('a',64), DateTimeOffset.UtcNow, []) };
        f.Story.PlanningSpecificationJson = JsonSerializer.Serialize(spec, json);
        f.Story.ProposalCoordinationSessionId = Guid.NewGuid();
        f.Story.ProposalArtifactDigest = new string('b', 64);
        f.Task.PlanningSpecificationJson = JsonSerializer.Serialize(spec with { ArtifactPackageDigest = null }, json);
        var next = new WorkTask { Id = Guid.NewGuid(), OrganizationId = f.Org, BoardId = f.Board.Id, Kind = WorkItemKind.Story,
            ParentWorkTaskId = f.Epic.Id, IsExecutable = false, Status = WorkTaskStatus.Ready, Title = "Implementation",
            ProposalCoordinationSessionId = f.Story.ProposalCoordinationSessionId,
            ProposalArtifactDigest = scenario == "changed-proposal" ? "other" : f.Story.ProposalArtifactDigest,
            PlanningSpecificationJson = JsonSerializer.Serialize(spec with {
                AcceptanceCriteria = [scenario == "different-proof" ? "Different" : later],
                DependencyItemIds = scenario == "no-dependency" ? [] : [f.Story.Id] },json) };
        db.Add(next);
        await db.SaveChangesAsync();
        var request = f.Request();
        request = request with { TicketWorkflows = request.TicketWorkflows.Select(w => w.Scope switch {
            "Release" => w with { CompleteContainerItemIds = [f.Story.Id], Steps = [
                new("technical-review","source-review",new("technical-review","AgentInstallation",reviewer.Id,installation.Id)),
                new("manager-review","acceptance",new("manager-review","Human",f.Manager.Id))] },
            _ => w with { CompleteContainerItemIds = [], Steps = [new("collect","completion",new("collect","Human",f.Manager.Id))] }
        }).ToArray() };
        var ticketId = request.TicketWorkflows.Single(w => w.Scope == "Release").TicketId;
        var ticket = await db.CoreWorkTasks.SingleAsync(t => t.Id == ticketId);
        var ticketPlanning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!,json)!;
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(ticketPlanning with { AcceptanceCriteria = [now,later] },json);
        await db.SaveChangesAsync();
        await f.Activate(await f.Configure(request));
        await f.CompleteTasks();
        await f.Service.PulseAsync();
        var run = await db.WorkDeliveryExecutions.Include(x=>x.Stages).SingleAsync(e=>e.Scope=="Release");
        var stage = Assert.Single(run.Stages);
        var candidate = JsonSerializer.Deserialize<WorkDeliveryCandidate>(run.CandidateJson!,json)!;
        var attempt = new WorkExecutionAttempt { Id=Guid.NewGuid(), StageExecutionId=stage.Id, Attempt=1,
            Status=WorkExecutionAttemptStatus.Completed, CompletedAt=DateTimeOffset.UtcNow };
        var verdict = new WorkDeliveryReviewResult(candidate.Digest,false,"Proof missing",
            [new(now,true,"Read the document"), new(later,false,"No executable")], ["Missing runnable proof"]);
        attempt.ResultJson=JsonSerializer.Serialize(new WorkExecutionOutcomeV1(stage.Id,attempt.Id,"Completed","changes_requested",
            verdict.Summary,JsonSerializer.SerializeToElement(verdict,json),[],[]),json);
        var finding = new WorkDeliveryFinding { Id=Guid.NewGuid(), PlanId=f.PlanId, ExecutionId=run.Id, OrganizationId=f.Org,
            CandidateDigest=candidate.Digest, Summary=verdict.Findings[0], Status="Open" };
        stage.LastOutcomeCode="changes_requested"; stage.Status=WorkStageExecutionStatus.Completed;
        run.Status="Blocked";
        db.AddRange(attempt,finding);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await f.Service.PulseAsync();
        var correction = Assert.Single((await f.Read()).Corrections);
        var rejected = await f.Service.CoordinateCorrectionAsync(f.Org,f.Manager.Id,
            new(f.PlanId,correction.Id,correction.Revision,"wait",WaitingReason:"Requires additional work"));
        db.ChangeTracker.Clear();
        var control = new ControlWorkDeliveryPlanRequest(f.PlanId,rejected.Revision,"defer-evidence","review-again","Implementation belongs to successor");
        Task<bool> Upgrade(bool preview) => f.Service.ReconcileDeferredEvidenceAsync(f.Org,f.Project,f.PlanId,rejected.Revision,correction.Id,next.Id,preview,default);
        if (scenario == "upgrade")
        {
            Assert.True(await Upgrade(true));
            db.ChangeTracker.Clear();
            Assert.True(await Upgrade(false));
            db.ChangeTracker.Clear();
            Assert.False(await Upgrade(false));
        }
        else if (scenario == "manager")
        {
            await f.Service.ControlAsync(f.Org, f.Manager.Id, control);
            db.ChangeTracker.Clear();
            await f.Service.ControlAsync(f.Org, f.Manager.Id, control);
        }
        else
        {
            if (scenario == "wrong-owner") await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ControlAsync(f.Org,f.Author.Id,control));
            else if (scenario == "stale") await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => f.Service.ControlAsync(f.Org,f.Manager.Id,control with { ExpectedRevision = 0 }));
            else await Assert.ThrowsAsync<InvalidOperationException>(() => Upgrade(false));
            Assert.Equal("Open",Assert.Single((await f.Read()).Findings).Status);
            Assert.False(await db.WorkItemActivities.AnyAsync(a => a.EventType == "delivery.evidence.deferred"));
            return;
        }
        db.ChangeTracker.Clear();
        await f.Service.PulseAsync();
        var revised = await f.Read();
        Assert.Equal("Active",revised.Status);
        Assert.Equal("Deferred",Assert.Single(revised.Findings).Status);
        Assert.Equal("Superseded",(await db.WorkDeliveryExecutions.SingleAsync(e=>e.Id==run.Id)).Status);
        Assert.Single(await db.WorkItemActivities.Where(a => a.EventType == "delivery.evidence.deferred" && a.WorkItemId == next.Id).ToListAsync());
        var second = (await db.WorkDeliveryExecutions.Include(e=>e.Stages).SingleAsync(e=>e.Scope=="Release"&&e.Id!=run.Id));
        Assert.Equal(installation.Id,Assert.Single(second.Stages).AgentInstallationId);
        Assert.Null(second.AcceptanceJson);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkDeliveryService.RequireDeferredEvidenceAsync(db, f.Org, f.Project, default));
        Assert.NotEqual(candidate.Digest,JsonSerializer.Deserialize<WorkDeliveryCandidate>(second.CandidateJson!,json)!.Digest);
        Assert.Equal(next.PlanningSpecificationJson,(await db.CoreWorkTasks.SingleAsync(t=>t.Id==next.Id)).PlanningSpecificationJson);
        Assert.Equal(WorkTaskStatus.Completed,(await db.CoreWorkTasks.SingleAsync(t=>t.Id==f.Task.Id)).Status);

        // A closed story or a review of an older candidate cannot discharge the obligation.
        var successor = await db.CoreWorkTasks.SingleAsync(t => t.Id == next.Id);
        successor.Status = WorkTaskStatus.Completed;
        var nextSpec = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(successor.PlanningSpecificationJson!, json)!;
        var nextPlan = new WorkDeliveryPlan { Id = Guid.NewGuid(), WorkstreamId = f.Project, OrganizationId = f.Org,
            Status = "Completed", ManagerOrganizationUserId = f.Manager.Id, ScopesJson = JsonSerializer.Serialize(new WorkDeliveryScopeSnapshot[] {
                new("Story", next.Id, f.Board.Id, successor.PlanningRevision, [], nextSpec, []),
                new("Release", null, f.Board.Id, 1, [], nextSpec, []) {
                    TicketWorkflow = request.TicketWorkflows.Single(w => w.Scope == "Release") with { CompleteContainerItemIds = [next.Id] } }
            }, json) };
        var accepted = new WorkDeliveryExecution { Id = Guid.NewGuid(), PlanId = nextPlan.Id, BoardId = f.Board.Id,
            Scope = "Release", ScopeRevision = 1, Status = "Completed",
            CandidateJson = JsonSerializer.Serialize(candidate with { Digest = "new", ScopeRevision = 1 }, json) };
        var checkedStage = new WorkStageExecution { Id = Guid.NewGuid(), StageKey = "technical-review",
            DeliveryExecutionId = accepted.Id, Status = WorkStageExecutionStatus.Completed, OrganizationUserId = reviewer.Id };
        var proof = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = checkedStage.Id,
            Status = WorkExecutionAttemptStatus.Completed, Attempt = 1 };
        string AcceptedResult(string digest) => JsonSerializer.Serialize(new WorkExecutionOutcomeV1(checkedStage.Id, proof.Id,
            "Completed","approved","Verified",JsonSerializer.SerializeToElement(new WorkDeliveryReviewResult(digest,true,
                "Verified",[new(later,true,"Observed the clean build")],[]),json),[],[]),json);
        proof.ResultJson = AcceptedResult("obsolete");
        db.AddRange(nextPlan, accepted, checkedStage, proof);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkDeliveryService.RequireDeferredEvidenceAsync(db, f.Org, f.Project, default));
        proof.ResultJson = AcceptedResult("new");
        await db.SaveChangesAsync();
        await WorkDeliveryService.RequireDeferredEvidenceAsync(db, f.Org, f.Project, default);
        successor.Status = WorkTaskStatus.Cancelled;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => WorkDeliveryService.RequireDeferredEvidenceAsync(db, f.Org, f.Project, default));
    }
}
