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

    internal async Task PrepareCorrectionAsync(JsonElement input, WorkTask ticket, WorkSprintExecution run, bool revoke, string? inventory, Guid? dependency = null,
        JsonElement? earlier = null, JsonElement? held = null)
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
            DependencyItemIds = dependency is Guid ? [dependency.Value] : [], ArtifactPackageDigest = package
        };
        var delivery = input.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(json)! with { DependencyItemIds = dependency is Guid ? [dependency.Value] : [] };
        if (dependency.HasValue && !input.TryGetProperty("story", out _))
        {
            const string check = "After the build run node scripts/verify-setup.mjs.";
            var previous = $"{new string('b', 40)} / {earlier?.GetProperty("candidate").GetProperty("digest").GetString() ?? new string('c', 64)}";
            string[] criteria = [.. planned.AcceptanceCriteria,
                $"One ordered checkout bound to {previous}.",
                $"One ordered checkout bound to {repo.CandidateCommitSha} / {source.Digest}. Do not substitute {previous}."];
            planned = planned with { Requirements = [.. planned.Requirements, check], AcceptanceCriteria = criteria };
            delivery = delivery with { Requirements = [.. delivery.Requirements, check], AcceptanceCriteria = criteria };
        }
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
        preparation.PlanningSpecificationJson = JsonSerializer.Serialize(planned with { DependencyItemIds = [], Workflow = workflow.Definition() }, json);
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
        var parent = new WorkDeliveryPlan { Id = earlier?.GetProperty("delivery").GetProperty("deliveryPlanId").GetGuid() ?? Guid.NewGuid(), Name = "Rejected release", Status = "Paused", OrganizationId = Organization,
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
        AddRestore(input, repo.CandidateCommitSha);
        void AddRestore(JsonElement material, string commit)
        {
            var rows = material.GetProperty("ops").EnumerateArray().ToArray();
            foreach (var row in rows)
            {
                Db.ComputeOperations.Add(new() { Id = row.GetProperty("id").GetGuid(), OrganizationId = Organization,
                    EnvironmentId = environment.Id, InstallationId = environment.InstallationId, Generation = row.GetProperty("generation").GetInt32(),
                    IdempotencyKey = row.GetProperty("key").GetString()!, WorkloadJson = row.GetProperty("work").GetRawText(),
                    ResultJson = row.GetProperty("result").GetRawText(), Action = InfrastructureActions.Execute, Status = "Completed",
                    Attempts = 1, CreatedAt = now, CompletedAt = now });
            }
            var archive = rows[0].GetProperty("work").Deserialize<ComputeWorkload>(ComputeProtocol.Json)!.BuildArchive!;
            var sourceBytes = material.GetProperty("archive").GetBytesFromBase64();
            Db.PluginOperationalStates.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization,
                AgentInstallationId = environment.InstallationId, Kind = "agent-operating-state", ExternalKey = archive.PartKey(0),
                PayloadJson = JsonSerializer.Serialize(new { schemaId = ComputeBuildArchive.SchemaId,
                    payload = new ComputeBuildInputPart(commit, archive.BuildSha256, archive.Length, 0, sourceBytes) }, json) });
        }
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
        if (dependency.HasValue) await SeedReleaseAsync(input, ticket, preparation, scope, next, parent, rejected, environment);
        if (earlier is { } first)
        {
            var original = first.GetProperty("candidate").Deserialize<WorkDeliveryCandidate>(json)!;
            var id = Guid.ParseExact(first.GetProperty("ops")[2].GetProperty("key").GetString()!.Split(':')[1], "N");
            var old = new WorkDeliveryPlan { Id = held?.GetProperty("previous").GetProperty("PlanId").GetGuid() ?? Guid.NewGuid(),
                Name = "Earlier retained release", Status = "Paused", OrganizationId = Organization, WorkstreamId = Project,
                ManagerOrganizationUserId = Gabriel.OrganizationUserId, ScopeRevision = original.ScopeRevision };
            old.Executions.Add(new() { Id = id, PlanId = old.Id, BoardId = Board, Status = "Blocked", CurrentStageKey = "technical-review",
                Scope = "Release", ScopeRevision = original.ScopeRevision, CandidateJson = JsonSerializer.Serialize(original, json) });
            var past = WorkDeliveryService.Scopes(parent).Single(s => s.Scope == "Story");
            var priorSpec = first.GetProperty("delivery").Deserialize<WorkItemDeliverySpecification>(json)!;
            var sourceTask = new WorkTask { Id = priorSpec.DependencyItemIds.Single(), BoardId = Board,
                OrganizationId = Organization, ParentWorkTaskId = ticket.ParentWorkTaskId, Status = WorkTaskStatus.Completed,
                PlanningRevision = 1, AssignmentRevision = 1, CreatedAt = now, UpdatedAt = now, Title = "Original checkout scope",
                DeliverySpecificationJson = JsonSerializer.Serialize(priorSpec with { DependencyItemIds = [], DeliveryPlanId = old.Id }, json) };
            Db.Add(sourceTask);
            var owners = await Db.WorkItemStageAssignments.AsNoTracking().Where(a => a.WorkItemId == ticket.Id).ToListAsync();
            foreach (var owner in owners)
            {
                owner.Id = Guid.NewGuid();
                owner.WorkItemId = sourceTask.Id;
                Db.Add(owner);
            }
            old.BranchesJson = parent.BranchesJson;
            old.ScopesJson = JsonSerializer.Serialize(new[] {
                past with { ChildIds = [sourceTask.Id], PredecessorItemIds = [sourceTask.Id],
                    ChildPlanningRevisions = new Dictionary<Guid,long> { [sourceTask.Id] = 1 },
                    ChildDeliveryDigests = new Dictionary<Guid,string> { [sourceTask.Id] = WorkDeliveryService.TaskDeliveryDigest(sourceTask, owners) } },
                WorkDeliveryService.Scopes(parent).Single(s => s.Scope == "Release")
            }, json);
            for (var i = 0; i < 3; i++)
                old.Findings.Add(new() { Id = Guid.NewGuid(), ExecutionId = id, PlanId = old.Id, OrganizationId = Organization,
                    CandidateDigest = original.Digest, FindingDigest = Digest("previous-" + i), Summary = "Original checkout evidence." });
            old.CorrectionsJson = JsonSerializer.Serialize(new[] { new WorkDeliveryCorrection(Guid.NewGuid(), id, original.Digest,
                Board, Gabriel.OrganizationUserId, "Assigned", 3, old.Findings.Select(f => f.Id).ToArray(), SourceItemId: sourceTask.Id, FollowUpPlanId: parent.Id,
                RemediationTaskIds: [dependency!.Value]) }, json);
            Db.Add(old);
            AddRestore(first, original.Repositories.Single().CandidateCommitSha);
            await Db.SaveChangesAsync();
            var priorTask = await Db.CoreWorkTasks.SingleAsync(t => t.Id == dependency.Value);
            var evidence = await RetainedCorrection.FromSuccessorAsync(Db, priorTask, parent, default);
            Assert.NotNull(evidence);
            var binding = JsonSerializer.Deserialize<RetainedVerification>(await Db.WorkOrchestrationEvents
                .Where(e => e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleAsync(), json)!;
            void Inventory(WorkTask owner, Guid recordId, Guid attempt, RetainedCorrection verified, int index)
            {
                var row = held?.GetProperty("records")[index];
                if (row != null)
                {
                    Assert.Equal(row.Value.GetProperty("Body").GetString(), verified.Record);
                    Assert.Equal(row.Value.GetProperty("CausationId").GetString(), verified.Key(attempt));
                }
                Db.WorkItemComments.Add(new() { Id = recordId, OrganizationId = Organization, WorkItemId = owner.Id,
                    AuthorKind = CSweet.Domain.Security.GrantSubjectKind.AutomationIdentity,
                    AuthorSubjectId = row?.GetProperty("AuthorSubjectId").GetGuid() ?? Guid.NewGuid(),
                    AuthorDisplayName = "C-Sweet build service", Kind = RetainedCorrection.Kind,
                    ArtifactDigest = verified.Lock, Body = verified.Record, CausationId = verified.Key(attempt),
                    IdempotencyKey = $"correction-inventory:{attempt:N}", CreatedAt = now });
            }
            Inventory(priorTask, binding.Inventory, binding.Attempt, evidence, 0);
            if (held.HasValue)
                Inventory(ticket, held.Value.GetProperty("records")[1].GetProperty("Id").GetGuid(),
                    input.GetProperty("stop").GetProperty("attemptId").GetGuid(), (await RetainedCorrection.ReadAsync(Db,ticket,default))!, 1);
        }
        await Db.SaveChangesAsync();
        await Dispatcher(new AgentWorkInbox(Db, protection, clock)).RestoreCorrectionDiscussionAsync(run, DateTimeOffset.UtcNow, default);
        await Db.SaveChangesAsync();
    }
}
