using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    internal WorkDeliveryService RecoveryService => new(Db, new ScopedActionAuthorizationService(Db), studio.Client,
        clock, new AgentWorkInbox(Db, protection, clock));

    internal async Task PrepareCorrectionAsync(JsonElement input, WorkTask ticket, WorkSprintExecution run, bool revoke, string? inventory)
    {
        var json = JsonSerializerOptions.Web;
        var source = input.GetProperty("candidate").Deserialize<WorkDeliveryCandidate>(json)!;
        var repo = Assert.Single(source.Repositories);
        Assert.Equal(Repository, repo.RepositoryId);
        Git.SetHead(Repository, repo.SourceBranch, repo.SourceCommitSha);
        Git.SetHead(Repository, repo.TargetBranch, repo.TargetCommitSha);
        var package = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(ticket.PlanningSpecificationJson!, json)!.ArtifactPackageDigest;
        var planned = input.GetProperty("planning").Deserialize<WorkItemPlanningSpecification>(json)! with
        {
            DependencyItemIds = [], ArtifactPackageDigest = package
        };
        var delivery = input.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(json)! with { DependencyItemIds = [] };
        ticket.Title = input.GetProperty("title").GetString()!;
        ticket.Description = input.GetProperty("description").GetString()!;
        ticket.PlanningSpecificationJson = JsonSerializer.Serialize(planned, json);
        ticket.DeliverySpecificationJson = JsonSerializer.Serialize(delivery, json);
        var assignments = await Db.WorkItemStageAssignments.Where(a => a.WorkItemId == ticket.Id).ToListAsync();
        var snapshot = JsonSerializer.Deserialize<List<WorkOrchestrationService.AssignmentSnapshot>>(run.AssignmentSnapshotJson, json)!;
        foreach (var (code, who) in new[] { ("quality", Quality), ("technical-review", Victor) })
        {
            if (assignments.Any(a => a.StageKey == code)) continue;
            var owner = new WorkItemStageAssignment { Id = Guid.NewGuid(), BoardId = Board, WorkItemId = ticket.Id,
                StageKey = code, OrganizationId = Organization, PrincipalKind = WorkOrchestrationPrincipalKind.AgentInstallation,
                AgentInstallationId = who.AgentInstallationId, OrganizationUserId = who.OrganizationUserId };
            assignments.Add(owner);
            Db.Add(owner);
            snapshot.Add(new(ticket.Id, code, owner.PrincipalKind, owner.OrganizationUserId, owner.AgentInstallationId, null, null, null));
        }
        run.AssignmentSnapshotJson = JsonSerializer.Serialize(snapshot, json);
        var now = DateTimeOffset.UtcNow;
        var preparation = new WorkTask { Id = Guid.NewGuid(), Title = "Prepare corrective inputs", BoardId = Board, PlanningRevision = 1,
            OrganizationId = Organization, CreatedAt = now, UpdatedAt = now, Status = WorkTaskStatus.Backlog };
        var workflow = new WorkDeliveryTicketWorkflow(preparation.Id, []) { Scope = "Story" };
        preparation.PlanningSpecificationJson = JsonSerializer.Serialize(planned with { Workflow = workflow.Definition() }, json);
        Db.Add(preparation);
        var scope = new WorkDeliveryScopeSnapshot("Story", ticket.Id, Board, ticket.PlanningRevision, [ticket.Id], planned, []) {
            TicketWorkflow = workflow, TicketPlanningRevision = 1, ChildPlanningRevisions = new Dictionary<Guid,long> { [ticket.Id] = ticket.PlanningRevision },
            ChildDeliveryDigests = new Dictionary<Guid,string> { [ticket.Id] = WorkDeliveryService.TaskDeliveryDigest(ticket, assignments) }
        };
        var next = new WorkDeliveryPlan { Id = delivery.DeliveryPlanId!.Value, OrganizationId = Organization, WorkstreamId = Project,
            ManagerOrganizationUserId = Gabriel.OrganizationUserId, Status = "Active", Name = "Verify retained source",
            ScopesJson = JsonSerializer.Serialize(new[] { scope }, json), BranchesJson = JsonSerializer.Serialize(new[] {
                new WorkDeliveryBranchBinding(Repository, "Story", ticket.Id, delivery.BaseBranch, delivery.BaseBranch) }, json) };
        Db.Add(next);
        var ops = input.GetProperty("ops").EnumerateArray().ToArray();
        var rejectedId = Guid.ParseExact(ops[2].GetProperty("key").GetString()!.Split(':')[1], "N");
        var parent = new WorkDeliveryPlan { Id = Guid.NewGuid(), Name = "Rejected release", Status = "Paused", OrganizationId = Organization,
            ManagerOrganizationUserId = Gabriel.OrganizationUserId, WorkstreamId = Project, ScopeRevision = source.ScopeRevision };
        var rejected = new WorkDeliveryExecution { Id = rejectedId, PlanId = parent.Id, BoardId = Board, Status = "Blocked",
            CurrentStageKey = "technical-review", Scope = "Release", ScopeRevision = source.ScopeRevision,
            CandidateJson = JsonSerializer.Serialize(source, json), BlockedReason = "One ordered independent check is missing." };
        parent.Executions.Add(rejected);
        var rejectedTicket = Guid.NewGuid();
        parent.ScopesJson = JsonSerializer.Serialize(new[] { scope with { Scope = "Release", ItemId = null, ChildIds = [],
            TicketWorkflow = new WorkDeliveryTicketWorkflow(rejectedTicket, []) } }, json);
        for (var i = 0; i < 3; i++)
            parent.Findings.Add(new() { Id = Guid.NewGuid(), ExecutionId = rejectedId, PlanId = parent.Id,
                OrganizationId = Organization, CandidateDigest = source.Digest, FindingDigest = Digest("finding-" + i),
                Summary = "Independent checkout of this exact release required." });
        parent.CorrectionsJson = JsonSerializer.Serialize(new[] { new WorkDeliveryCorrection(Guid.NewGuid(), rejectedId,
            source.Digest, Board, Gabriel.OrganizationUserId, "Assigned", 3, parent.Findings.Select(f => f.Id).ToArray(),
            FollowUpPlanId: next.Id, RemediationTaskIds: [ticket.Id]) }, json);
        Db.Add(parent);

        var environment = new ComputeEnvironment { Id = Guid.NewGuid(), OrganizationId = Organization, WorkstreamId = Project,
            InstallationId = Victor.AgentInstallationId, ProviderNodeId = Guid.NewGuid(), ProviderId = "test" };
        Db.Add(environment);
        foreach (var row in ops)
        {
            Db.ComputeOperations.Add(new() { Id = row.GetProperty("id").GetGuid(), OrganizationId = Organization,
                EnvironmentId = environment.Id, InstallationId = environment.InstallationId, Generation = row.GetProperty("generation").GetInt32(),
                IdempotencyKey = row.GetProperty("key").GetString()!, WorkloadJson = row.GetProperty("work").GetRawText(),
                ResultJson = row.GetProperty("result").GetRawText(), Action = InfrastructureActions.Execute, Status = "Completed",
                Attempts = 1, CreatedAt = now, CompletedAt = now });
        }
        var archive = ops[0].GetProperty("work").Deserialize<ComputeWorkload>(ComputeProtocol.Json)!.BuildArchive!;
        var sourceBytes = input.GetProperty("archive").GetBytesFromBase64();
        Db.PluginOperationalStates.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization,
            AgentInstallationId = environment.InstallationId, Kind = "agent-operating-state", ExternalKey = archive.PartKey(0),
            PayloadJson = JsonSerializer.Serialize(new { schemaId = ComputeBuildArchive.SchemaId,
                payload = new ComputeBuildInputPart(repo.CandidateCommitSha, archive.BuildSha256, archive.Length, 0, sourceBytes) }, json) });
        var pins = ops[2].GetProperty("work").Deserialize<ComputeWorkload>(ComputeProtocol.Json)!.NodeDependencies!.Packages;
        Db.ComputeProjectPackages.Add(new() { OrganizationId = Organization, WorkstreamId = Project, Revision = 1,
            ApprovedBy = Gabriel.OrganizationUserId, PinsJson = JsonSerializer.Serialize(pins, ComputeProtocol.Json) });
        foreach (var pin in pins.Skip(revoke ? 1 : 0))
        {
            var row = inventory?.Split('\n').Single(line => line.StartsWith($"{pin.Url} | {pin.Integrity} | dev=true | ", StringComparison.Ordinal))
                .Split(" | ")[^1].Split(" r");
            Db.Set<ProjectSoftware>().Add(new() { Id = row == null ? Guid.NewGuid() : Guid.Parse(row[0]),
                Revision = row == null ? 1 : long.Parse(row[1]), OrganizationId = Organization, WorkstreamId = Project,
                Identity = SoftwareReviews.Identity(ComputeSoftware.Package(pin)), State = "Approved" });
        }
        await Db.SaveChangesAsync();
        await Dispatcher(new AgentWorkInbox(Db, protection, clock)).RestoreCorrectionDiscussionAsync(run, DateTimeOffset.UtcNow, default);
        await Db.SaveChangesAsync();
    }
}
