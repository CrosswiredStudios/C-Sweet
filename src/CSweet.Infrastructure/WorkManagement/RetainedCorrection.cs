using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.WorkManagement;

// A successful install on the rejected release is a source of evidence. It is
// never an execution grant, and never establishes a QA result for another SHA.
internal sealed record RetainedCorrection(WorkDeliveryCandidate Candidate, Guid Parent, Guid Execution,
    Guid Operation, byte[] Archive, string Lock, int Count, long ApprovalRevision, Guid Reviewer, Guid Quality, string Inventory)
{
    internal EarlierCheckout? Earlier { get; init; }
    internal const string Kind = "correction.inventory.v1";
    internal const string Event = "correction.verification.requested";
    internal string Commit => Candidate.Repositories.Single().CandidateCommitSha;
    internal string Key(Guid attempt) => $"{attempt:N}:{Candidate.Digest}:{Operation:N}:{ApprovalRevision}";
    internal string Record => Report + "\nVerified inventory (resolved URL | integrity | dev | ProjectSoftware approval ID and revision)\n" + Inventory;
    internal string Report => $"Exact-commit software inventory and approval verification. Repository {Candidate.Repositories.Single().RepositoryId:D}, candidate {Candidate.Digest}, commit {Commit}. " +
        $"The retained restore {Operation:D} exited 0 for this commit. Its authenticated source archive contains package-lock.json SHA-256 {Lock}. " +
        $"The complete inventory is the packages map of that exact file, excluding the root. All {Count} entries have dev=true, " +
        $"resolved URLs and integrity hashes matching the managed restore. Current ProjectSoftware approvals and project download " +
        $"approval revision {ApprovalRevision} cover every pin on this exact commit. This is a fresh verification of existing permissions against this release. Independent testing remains open.";

    internal static async Task<RetainedCorrection?> ReadAsync(CSweetDbContext db, WorkTask task, CancellationToken ct)
    {
        if (task.DeliverySpecificationJson == null || task.BoardId == null || task.ArchivedAt != null ||
            task.MergeCommitSha != null || WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson)
                is not { DeliveryKind: "Code", DeliveryPlanId: not null }) return null;
        var (next, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
        return await FromSuccessorAsync(db, task, next, ct);
    }

    internal static async Task<RetainedCorrection?> FromSuccessorAsync(CSweetDbContext db, WorkTask task,
        WorkDeliveryPlan next, CancellationToken ct)
    {
        if (task.DeliverySpecificationJson == null || task.BoardId is not Guid board || task.ArchivedAt != null ||
            task.MergeCommitSha != null || WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson)
                is not { DeliveryKind: "Code", DeliveryPlanId: Guid nextId } delivery ||
            nextId != next.Id || next.OrganizationId != task.OrganizationId) return null;
        var org = task.OrganizationId;
        var project = next.WorkstreamId;
        var plans = await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.OrganizationId == org &&
            p.WorkstreamId == project && p.Status == "Paused" && p.ManagerOrganizationUserId == next.ManagerOrganizationUserId &&
            p.Executions.Any(e => e.Status == "Blocked" && e.BoardId == board && e.CurrentStageKey == "technical-review")).ToListAsync(ct);
        var links = (from p in plans from link in WorkDeliveryService.Corrections(p)
                     where link.Status == "Assigned" && link.FollowUpPlanId == nextId && link.BoardId == board &&
                        link.OwnerOrganizationUserId == next.ManagerOrganizationUserId &&
                        link.RemediationTaskIds is [var id] && id == task.Id
                     select (p.Id, link)).ToArray();
        if (links is not [var pair]) return null;
        var execution = await db.WorkDeliveryExecutions.AsNoTracking().SingleOrDefaultAsync(e =>
            e.Id == pair.link.ExecutionId && e.BoardId == board && e.PlanId == pair.Id && e.Status == "Blocked" &&
            e.Plan!.ScopeRevision == e.ScopeRevision && e.CurrentStageKey == "technical-review", ct);
        if (execution == null || WorkDeliveryService.Candidate(execution) is not { Repositories: [var repo] } candidate ||
            candidate.Digest != pair.link.CandidateDigest || repo.RepositoryId != delivery.RepositoryId ||
            !ComputeSoftware.ValidDigest("sha256:" + candidate.Digest) || candidate.Digest !=
            WorkDeliveryService.Digest(candidate with { Digest = "" })) return null;
        var roles = await db.WorkItemStageAssignments.AsNoTracking().Where(a => a.OrganizationId == org &&
            a.BoardId == board && a.WorkItemId == task.Id).ToListAsync(ct);
        if (roles.SingleOrDefault(a => a.StageKey == "technical-review")?.AgentInstallationId is not Guid reviewer ||
            roles.SingleOrDefault(a => a.StageKey == "quality")?.AgentInstallationId is not Guid qa ||
            roles.SingleOrDefault(a => a.StageKey == "specialist-execution")?.AgentInstallationId is not Guid author ||
            reviewer == qa || author == reviewer || author == qa) return null;
        var downloads = await db.ComputeProjectPackages.AsNoTracking().SingleOrDefaultAsync(p =>
            p.WorkstreamId == project && p.OrganizationId == org, ct);
        if (downloads == null || JsonSerializer.Deserialize<ComputeNodePackage[]>(downloads.PinsJson, ComputeProtocol.Json)
            is not { } approved) return null;
        var prefix = $"compute-node2:{execution.Id:N}:";
        var restores = await (from op in db.ComputeOperations.AsNoTracking()
            join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
            where env.OrganizationId == org && env.WorkstreamId == project && op.OrganizationId == org &&
                op.InstallationId == env.InstallationId && op.Action == InfrastructureActions.Execute &&
                op.Status == "Completed" && op.CompletedAt != null && op.FailureCode == null && op.ResultJson != null &&
                op.IdempotencyKey != null && op.IdempotencyKey.StartsWith(prefix) && op.WorkloadJson != null && op.WorkloadJson.Contains("nodeDependencies")
            orderby op.Generation descending select new { op, env }).Take(8).ToListAsync(ct);
        foreach (var row in restores)
        {
            var op = row.op;
            if (JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson!, ComputeProtocol.Json)?.Validate("linux") is not
                    { NodeDependencies: { Packages.Count: > 0 } pins, Command: { } command } work ||
                JsonSerializer.Deserialize<ComputeWorkloadResult>(op.ResultJson!, ComputeProtocol.Json) is not
                    { ErrorCode: null, Command: { TimedOut: false, ExitCode: 0 } result } ||
                result.RequestId != command.RequestId || pins.Packages.Except(approved).Any() ||
                OfficeTestSoftware.ParseCommand(op, work) is not { } test || test.ExecutionId != execution.Id) continue;
            var root = $"{OfficeTestSoftware.Work}/review-{repo.RepositoryId:N}-{candidate.Digest[..16]}";
            var archive = await OfficeTestArchive.ReadAsync(db, row.env, op, test, repo.CandidateCommitSha, root, ct);
            if (archive is not { Assembled: true, Restore: null } ||
                !OfficeTestSoftware.MatchesRestore(work, archive.Source, Convert.ToHexStringLower(SHA256.HashData(archive.Source)), root) ||
                DeliveryNodeDependencies.LockfileHash(archive.Source) != pins.LockfileSha256 ||
                !IsDevelopmentInventory(archive.Source, pins.Packages.Count)) continue;
            var keys = pins.Packages.Select(p => SoftwareReviews.Identity(ComputeSoftware.Package(p))).Distinct().ToArray();
            var records = await db.Set<ProjectSoftware>().AsNoTracking().Where(s => s.OrganizationId == org &&
                s.WorkstreamId == project && keys.Contains(s.Identity) && s.State == "Approved")
                .Select(s => new { s.Identity, s.Id, s.Revision }).ToArrayAsync(ct);
            if (records.Length != keys.Length || records.Select(s => s.Identity).Distinct().Count() != keys.Length) continue;
            var approvals = records.ToDictionary(r => r.Identity);
            var inventory = string.Join("\n", pins.Packages.Select(pin =>
            {
                var approval = approvals[SoftwareReviews.Identity(ComputeSoftware.Package(pin))];
                return $"{pin.Url} | {pin.Integrity} | dev=true | {approval.Id:D} r{approval.Revision}";
            }));
            if (inventory.Length > 32_000) continue;
            return new(candidate, pair.Id, execution.Id, op.Id, archive.Source, pins.LockfileSha256, pins.Packages.Count,
                downloads.Revision, reviewer, qa, inventory);
        }
        return null;
    }

    private static bool IsDevelopmentInventory(byte[] archive, int count)
    {
        using var zip = new ZipArchive(new MemoryStream(archive, false));
        using var file = zip.Entries.Single(e => e.FullName == "package-lock.json").Open();
        using var document = JsonDocument.Parse(file);
        var entries = document.RootElement.GetProperty("packages").EnumerateObject().Where(p => p.Name != "").ToArray();
        return entries.Length == count && entries.All(p => p.Value.TryGetProperty("dev", out var dev) && dev.ValueKind == JsonValueKind.True);
    }
}

public sealed partial class WorkOrchestrator
{
    internal async Task RestoreCorrectionDiscussionAsync(WorkSprintExecution run, DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked && i.CurrentStageKey == "specialist-execution"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage.Status != WorkStageExecutionStatus.Blocked || item.WorkItem is not { Status: WorkTaskStatus.Blocked } task ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not { Disposition: "Blocked" } stop ||
                !(item.Traversal == 0 && stop.Diagnostics?.Contains(WorkExecutionDiagnostics.DecisionRequired) == true ||
                  item.Traversal > 0 && stop.Diagnostics?.Contains(ClarifiedRepair.Waiting) == true &&
                  item.Stages.Any(s => s.Traversal == item.Traversal - 1 && s.StageKey == "technical-review" &&
                      s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "rejected"))) continue;
            var key = $"correction-inventory:{stop.AttemptId:N}";
            if (db.WorkItemComments.Local.Any(c => c.WorkItemId == task.Id && c.IdempotencyKey == key) ||
                await db.WorkItemComments.AnyAsync(c => c.WorkItemId == task.Id && c.IdempotencyKey == key, ct)) continue;
            try
            {
                if (await RetainedCorrection.ReadAsync(db, task, ct) is not { } receipt) continue;
                await PublishDiscussionAsync(run, new() {
                    Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, WorkItemId = task.Id,
                    AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = stage.Id,
                    AuthorDisplayName = "C-Sweet build service", Kind = RetainedCorrection.Kind,
                    ArtifactDigest = receipt.Lock, Body = receipt.Record, CausationId = receipt.Key(stop.AttemptId),
                    IdempotencyKey = key, CreatedAt = now
                }, stop.AttemptId, ct);
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or
                UnauthorizedAccessException or JsonException or ArgumentException or FormatException or KeyNotFoundException)
            {
                logger.LogDebug(error, "No verified correction inventory for {Stage}", stage.Id);
            }
        }
    }
}
