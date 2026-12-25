using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    internal WorkDeliveryReviewResult? Readiness { get; private set; }
    internal Guid AcceptanceTicket { get; private set; }

    internal async Task SeedReleaseAsync(JsonElement input, WorkTask task, WorkTask prep, WorkDeliveryScopeSnapshot basis,
        WorkDeliveryPlan next, WorkDeliveryPlan parent, WorkDeliveryExecution blocked, ComputeEnvironment environment)
    {
        var json = JsonSerializerOptions.Web;
        var candidate = WorkDeliveryService.Candidate(blocked)!;
        var repo = candidate.Repositories.Single();
        var captured = input.TryGetProperty("scopes", out var raw);
        var scopes = captured ? raw.Deserialize<WorkDeliveryScopeSnapshot[]>(json)! : [];
        var storyId = captured ? scopes[0].ItemId!.Value : Guid.NewGuid();
        var delivery = input.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(json)!;
        var branch = new WorkDeliveryBranchBinding(Repository, "Story", storyId, delivery.BaseBranch, repo.SourceBranch);
        var releaseBranch = new WorkDeliveryBranchBinding(Repository, "Release", null, repo.SourceBranch, repo.TargetBranch)
            { ReadinessMode = "compute-test", TargetBaseBranch = "main" };
        var branches = new[] { branch, releaseBranch };
        if (captured) Assert.Equal(input.GetProperty("branches").Deserialize<WorkDeliveryBranchBinding[]>(json), branches);
        next.BranchesJson = parent.BranchesJson = JsonSerializer.Serialize(branches, json);
        var now = DateTimeOffset.UtcNow;
        var release = new WorkTask { Id = captured ? scopes[1].TicketWorkflow!.TicketId : Guid.NewGuid(),
            BoardId = Board, Title = "Increment acceptance", OrganizationId = Organization,
            PlanningRevision = captured ? scopes[1].TicketPlanningRevision!.Value : 1, Status = WorkTaskStatus.Backlog, CreatedAt = now, UpdatedAt = now };
        AcceptanceTicket = release.Id;
        Db.Add(release);
        WorkDeliveryTicketStep Step(string name, string handler, AgentCoordinationParticipant actor) =>
            new(name, handler, new(name, "AgentInstallation", actor.OrganizationUserId, actor.AgentInstallationId),
                "Review the exact candidate against all declared requirements and retain findings.");
        var mechanical = Step("source-preparation", "completion", Gabriel);
        var steps = new[] { Step("build-readiness","build-readiness",Victor), Step("technical-review","source-review",Victor),
            Step("quality","quality",Quality), Step("manager-review","acceptance",Gabriel) };
        if (captured)
        {
            var original = scopes[1].TicketWorkflow!.Steps;
            Assert.Equal(original.Select(s => (s.Key,s.Handler)), steps.Select(s => (s.Key,s.Handler)));
            steps = steps.Select((s,i) => s with { Instructions = original[i].Instructions }).ToArray();
        }
        var workflow = new WorkDeliveryTicketWorkflow(prep.Id, [mechanical]) { Scope = "Story", ScopeItemId = storyId,
            EvidenceItemIds = [task.Id], PromoteOnCompletion = true };
        var sourcePlanning = (captured ? scopes[0].Planning : basis.Planning) with { DependencyItemIds = [task.Id], Workflow = workflow.Definition() };
        prep.PlanningSpecificationJson = JsonSerializer.Serialize(sourcePlanning, json);
        var story = basis with { ItemId = storyId, Planning = sourcePlanning, Stages = [mechanical.Assignment],
            TicketWorkflow = workflow, PredecessorItemIds = [task.Id] };
        var history = Db.CoreWorkTasks.Local.Single(t => t.Id != task.Id && t.Title == "Earlier checkout");
        history.ParentWorkTaskId = task.ParentWorkTaskId;
        var historicalAssignments = await Db.WorkItemStageAssignments.AsNoTracking()
            .Where(a => a.WorkItemId == task.Id).ToListAsync();
        foreach (var assignment in historicalAssignments)
        {
            assignment.Id = Guid.NewGuid();
            assignment.WorkItemId = history.Id;
            Db.Add(assignment);
        }
        var complete = captured ? scopes[1].TicketWorkflow!.CompleteContainerItemIds : new[] { storyId, Guid.NewGuid() };
        foreach (var id in complete)
            Db.Add(new WorkTask { Id = id, OrganizationId = Organization, BoardId = Board, Title = "Release container",
                IsExecutable = false, Status = WorkTaskStatus.Backlog, CreatedAt = now, UpdatedAt = now });
        var established = captured ? scopes[1].ChildIds.Where(id => id != scopes[0].TicketWorkflow!.TicketId).ToArray() : [];
        foreach (var id in established)
            Db.Add(new WorkTask { Id = id, OrganizationId = Organization, BoardId = Board, Title = "Earlier evidence preparation",
                Status = WorkTaskStatus.Completed, PlanningRevision = 1, CreatedAt = now, UpdatedAt = now });
        var gate = new WorkDeliveryTicketWorkflow(release.Id, steps) { Scope = "Release", EvidenceItemIds = [.. established, prep.Id],
            PromoteOnCompletion = true, CompleteContainerItemIds = complete };
        var releaseScope = captured ? scopes[1].Planning : basis.Planning with {
            // Only the six original acceptance checks belong to the release.
            AcceptanceCriteria = basis.Planning.AcceptanceCriteria.Take(6).ToArray()
        };
        var planning = releaseScope with { DependencyItemIds = [.. established, history.Id, prep.Id, task.Id],
            Workflow = gate.Definition(), Verifications = null };
        release.PlanningSpecificationJson = JsonSerializer.Serialize(planning, json);
        var acceptance = new WorkDeliveryScopeSnapshot("Release", null, Board, release.PlanningRevision, gate.EvidenceItemIds, planning,
            steps.Select(s => s.Assignment).ToArray()) { TicketWorkflow = gate, TicketPlanningRevision = release.PlanningRevision,
            PredecessorItemIds = planning.DependencyItemIds, ChildPlanningRevisions = gate.EvidenceItemIds.ToDictionary(id => id, _ => 1L) };
        next.ScopesJson = JsonSerializer.Serialize(new[] { story, acceptance }, json);
        var past = story with { TicketWorkflow = workflow with { TicketId = Guid.NewGuid(), EvidenceItemIds = [history.Id] },
            ChildIds = [history.Id], PredecessorItemIds = [history.Id],
            ChildPlanningRevisions = new Dictionary<Guid,long> { [history.Id] = history.PlanningRevision },
            ChildDeliveryDigests = new Dictionary<Guid,string> { [history.Id] = WorkDeliveryService.TaskDeliveryDigest(history,historicalAssignments) } };
        parent.ScopesJson = JsonSerializer.Serialize(new[] { past, acceptance }, json);
        var correction = WorkDeliveryService.Corrections(parent).Single();
        parent.CorrectionsJson = JsonSerializer.Serialize(new[] { correction with { SourceItemId = history.Id, SourceItemIds = [history.Id] } }, json);
        WorkDeliveryExecution Execution(WorkDeliveryScopeSnapshot scope, Guid owner) => new() { Id = Guid.NewGuid(), PlanId = owner,
            BoardId = Board, Scope = scope.Scope, WorkItemId = scope.ItemId, ScopeRevision = candidate.ScopeRevision,
            Status = "WaitingForChildren", CreatedAt = now, UpdatedAt = now };
        next.Executions.Add(Execution(story,next.Id));
        next.Executions.Add(Execution(acceptance,next.Id));
        var old = Execution(story,parent.Id);
        old.Status = "Completed";
        var integrated = captured ? input.GetProperty("story").Deserialize<WorkDeliveryCandidate>(json)! :
            new WorkDeliveryCandidate("", candidate.ScopeRevision,
                [new(Repository, branch.SourceBranch, branch.TargetBranch, new string('1',40),new string('2',40),repo.SourceCommitSha)],[]);
        if (!captured) integrated = integrated with { Digest = WorkDeliveryService.Digest(integrated) };
        old.CandidateJson = JsonSerializer.Serialize(integrated,json);
        var head = integrated.Repositories.Single();
        var repository = await Db.SourceControlRepositories.Include(r => r.Connection).SingleAsync(r => r.Id == Repository);
        Git.SetHead(Repository, branch.SourceBranch, head.SourceCommitSha);
        Git.SetHead(Repository, branch.TargetBranch, head.TargetCommitSha);
        var result = await studio.Client.DeliveryBranchAsync(WorkDeliveryService.Operation(parent, repository, branch, "promote",
            $"promote:{old.Id:N}:{Repository:N}:{integrated.Digest}",head.SourceCommitSha, head.TargetCommitSha, head.CandidateCommitSha),default);
        Assert.True(result.Promoted);
        old.Promotions.Add(new() { Id = Guid.NewGuid(), ExecutionId = old.Id, RepositoryId = Repository, Status = "Completed",
            SourceCommitSha = head.SourceCommitSha, TargetCommitSha = head.TargetCommitSha, MergeCommitSha = result.CandidateCommitSha });
        parent.Executions.Add(old);
        Git.SnapshotArchive = input.GetProperty("archive").GetBytesFromBase64();
        // This source-only compute check coexists with a project pipeline.
        // Do not let an empty fixture hide an unintended deployment reservation.
        if (!await Db.Set<ProjectPipeline>().AnyAsync(p => p.WorkstreamId == Project && p.RepositoryId == Repository && p.Status == "Active"))
            Db.Add(new ProjectPipeline { Id = Guid.NewGuid(), OrganizationId = Organization, WorkstreamId = Project,
                RepositoryId = Repository, Status = "Active", Engine = ProjectPipelines.RepositoryEngine, WebRoot = ".",
                ApprovedBy = Gabriel.OrganizationUserId, CreatedAt = now, Revision = 1 });
        SeedBuildReceipts(input, environment, next, candidate, planning, now);
    }

    // Replay provider receipts, never author an approval for a live reviewer.
    private void SeedBuildReceipts(JsonElement input, ComputeEnvironment environment, WorkDeliveryPlan next,
        WorkDeliveryCandidate candidate, WorkItemPlanningSpecification planning, DateTimeOffset now)
    {
        var json = JsonSerializerOptions.Web;
        var repo = candidate.Repositories.Single();
        var restore = input.GetProperty("ops")[2];
        var generation = restore.GetProperty("generation").GetInt32() + 2;
        environment.Generation = generation;
        environment.LeaseExpiresAt = now.AddDays(1);
        environment.State = ComputeLifecycleState.Ready;
        environment.SpecificationJson = """{"templateId":"test","network":{"allowOutbound":false}}""";
        var captured = input.TryGetProperty("readyResult",out var raw);
        string[] features = captured ? input.GetProperty("features").Deserialize<string[]>()! : ["docker-apps-v1"];
        Db.ComputeOperations.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, InstallationId = Victor.AgentInstallationId,
            EnvironmentId = environment.Id, Generation = 1, Status = "Completed", Action = InfrastructureActions.Provision,
            IdempotencyKey = "fixture-provision", TemplateJson = JsonSerializer.Serialize(new { id = "test", features },json),
            CreatedAt = now.AddMinutes(-2), CompletedAt = now.AddMinutes(-2) });
        var hash = Convert.ToHexStringLower(SHA256.HashData(Git.SnapshotArchive));
        var proof = captured ? raw.GetProperty("output").Deserialize<WorkDeliveryReviewResult>(json)!.ComputeTests.Single() :
            new WorkDeliveryComputeEvidence(Repository, repo.CandidateCommitSha, hash, environment.Id, generation, Guid.NewGuid(),
                Guid.NewGuid(),"http://127.0.0.1:59437/",now.AddHours(2));
        Assert.Equal((repo.CandidateCommitSha,hash),(proof.CommitSha,proof.ArchiveSha256));
        var request = Guid.NewGuid();
        var root = $"/var/lib/csweet-compute/work/review-{Repository:N}-{candidate.Digest[..16]}";
        var script = DeliveryComputeTest.ValidationScript(root, repo, hash, "node", next.Id);
        var marker = DeliveryComputeTest.Marker(proof.CommitSha, hash);
        for (var index = 0; index < 2; index++)
        {
            var publish = index == 1;
            var row = captured ? input.GetProperty("commands")[index] : default;
            var workload = captured ? row.GetProperty("workloadJson").GetString() : publish ? """{"publishPort":8080}""" :
                JsonSerializer.Serialize(new { command = new { requestId = request, executable = "/bin/sh",
                    workingDirectory = "/var/lib/csweet-compute/work", arguments = new[] { "-c", script } } },json);
            var response = captured ? row.GetProperty("resultJson").GetString() : publish ?
                JsonSerializer.Serialize(new { proof.Url, proof.UrlExpiresAt }, json) :
                JsonSerializer.Serialize(new { command = new { requestId = request, exitCode = 0, timedOut = false,
                    standardOutput = Encoding.UTF8.GetBytes(marker) } },json);
            Db.ComputeOperations.Add(new() { Id = publish ? proof.PublicationOperationId : proof.ValidationOperationId,
                OrganizationId = Organization, EnvironmentId = environment.Id, InstallationId = Victor.AgentInstallationId,
                Generation = generation - 1 + index, IdempotencyKey = $"fixture-{index}", WorkloadJson = workload,
                ResultJson = response, Action = publish ? InfrastructureActions.PublishPort : InfrastructureActions.Execute,
                Status = "Completed", Attempts = 1, CreatedAt = now.AddSeconds(index+1), CompletedAt = now.AddSeconds(index+1) });
        }
        Readiness = captured ? raw.GetProperty("output").Deserialize<WorkDeliveryReviewResult>(json)! :
            new(candidate.Digest,true,"Build and HTTP health passed.",planning.AcceptanceCriteria.Select(c =>
                new WorkDeliveryCriterionResult(c,true,"Readiness only.")).ToArray(),[]);
        Readiness = Readiness with { ComputeTests = [proof with { EnvironmentId = environment.Id }] };
    }
}
