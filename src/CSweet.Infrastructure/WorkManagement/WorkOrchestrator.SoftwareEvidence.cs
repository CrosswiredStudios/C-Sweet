using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // Older reviews turned a pre-dispatch permission hold into a corrective QA criterion.
    // Return the missing platform observation to the existing discussion. The manager
    // and reviewer still own retry and verdict, including any outstanding directions.
    internal async Task RestoreSoftwareDiscussionAsync(WorkSprintExecution run, DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked && i.CurrentStageKey == "quality"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage.Status != WorkStageExecutionStatus.Blocked || item.WorkItem is not
                { Status: WorkTaskStatus.Blocked, MergeCommitSha: { Length: 40 } sha, DeliverySpecificationJson: { } json } task ||
                task.BoardId != run.BoardId || task.OrganizationId != run.OrganizationId || !sha.All(Uri.IsHexDigit) ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                    { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } outcome ||
                outcome.Diagnostics?.Contains(AgentTicketFeedback.DecisionRequiredDiagnostic) != true) continue;
            var key = $"software-evidence:{stage.Id:N}:{sha}";
            if (db.WorkItemComments.Local.Any(c => c.WorkItemId == task.Id && c.IdempotencyKey == key + ":verified") ||
                await db.WorkItemComments.AnyAsync(c => c.OrganizationId == run.OrganizationId &&
                    c.WorkItemId == task.Id && c.IdempotencyKey == key + ":verified", ct)) continue;
            var request = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(c =>
                c.OrganizationId == run.OrganizationId && c.WorkItemId == task.Id && c.IdempotencyKey == key, ct);
            if (request == null && db.WorkItemComments.Local.Any(c => c.WorkItemId == task.Id && c.IdempotencyKey == key)) continue;
            if (request != null && (repositoryInputs == null || request.DeletedAt != null ||
                request.AuthorKind != GrantSubjectKind.AutomationIdentity || request.AuthorSubjectId != stage.Id ||
                request.Kind != "build.recovery" || request.Revision != 1 || request.CreatedAt < stage.UpdatedAt)) continue;
            string? digest;
            SoftwareReceipt? match;
            try
            {
                if (JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(json, JsonOptions) is not
                    { DeliveryKind: "Code", DeliveryPlanId: not null } delivery) continue;
                digest = ObservedLock(outcome, sha);
                if (digest == null) continue;
                var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
                match = await SoftwareReceiptAsync(db, plan, task.Id, run.BoardId, delivery.RepositoryId, digest, ct);
                if (request != null)
                {
                    if (match != null && request.CausationId == match.Operation.ToString("D"))
                        await VerifyReportedSoftwareAsync(run, stage, task, request, match, outcome.AttemptId, sha, digest, now, ct);
                    continue;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or
                UnauthorizedAccessException or InvalidOperationException or FormatException or HttpRequestException or
                TimeoutException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                // An invalid or outdated assignment cannot supply evidence for this ticket.
                logger.LogDebug(ex, "Cannot verify software evidence for stage {Stage}", stage.Id);
                continue;
            }
            if (match is not { } receipt) continue;
            var question = receipt.Reviewer == null ? "" :
                $"\n\n@{receipt.Reviewer}, please report what the approval records establish for this exact commit and what remains unverified.";
            await PublishDiscussionAsync(run, new WorkItemComment
            {
                Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, WorkItemId = task.Id,
                AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = stage.Id,
                AuthorDisplayName = "C-Sweet build service", Kind = "build.recovery",
                Body = $"QA reported package-lock.json SHA-256 {digest} on integrated commit {sha} in repository {receipt.Repository:D}. " +
                    $"As of {now:O}, project software approvals cover all {receipt.Count} exact libraries " +
                    $"in the matching restore {receipt.Operation:D}. Project download approval revision {receipt.Revision} covers the same pins. " +
                    "This records package permissions only. Compute must recheck them before dispatch. Independent verification remains open." + question,
                CausationId = receipt.Operation.ToString("D"), IdempotencyKey = key, CreatedAt = now
            }, outcome.AttemptId, ct);
        }
    }

    // A report is a wake signal. Verify the integrated revision independently of the
    // earlier release archive. Do not run the old command or interpret the reply as approval.
    private async Task VerifyReportedSoftwareAsync(WorkSprintExecution run, WorkStageExecution stage, WorkTask task,
        WorkItemComment request, SoftwareReceipt receipt, Guid attempt, string sha, string digest, DateTimeOffset now, CancellationToken ct)
    {
        if (repositoryInputs == null || receipt.ReviewerInstallation is not Guid reviewer ||
            receipt.Reviewer == null || !WorkItemDiscussion.Mentions(request.Body, receipt.Reviewer) ||
            stage.OrganizationUserId is not Guid worker || stage.AgentInstallationId is not Guid installation ||
            installation == reviewer || task.ArchivedAt != null) return;
        var correlation = $"{request.Id:D}:{request.Revision}";
        var reports = await db.WorkItemComments.AsNoTracking().Where(c => c.OrganizationId == run.OrganizationId &&
            c.WorkItemId == task.Id && c.AuthorKind == GrantSubjectKind.AgentInstallation && c.AuthorSubjectId == reviewer &&
            c.Kind == "discussion.reply" && c.CausationId == correlation && c.DeletedAt == null &&
            c.Revision == 1 && c.CreatedAt >= request.CreatedAt).Take(2).ToListAsync(ct);
        if (reports is not [var report] || string.IsNullOrWhiteSpace(report.Body) ||
            !await db.WorkItemStageAssignments.AnyAsync(a => a.OrganizationId == run.OrganizationId &&
                a.WorkItemId == task.Id && a.BoardId == run.BoardId && a.StageKey == stage.StageKey &&
                a.OrganizationUserId == worker && a.AgentInstallationId == installation, ct)) return;
        var repository = await WorkArtifactRepositoryInput.RepositoryAsync(db, run.OrganizationId, run.BoardId,
            worker, receipt.Repository, ct);
        var snapshot = await ToolchainTrustedSource.PrepareAsync(repositoryInputs, repository, run.OrganizationId,
            receipt.Repository, attempt, sha, 512L * 1024 * 1024, ct);
        // The first check reconstructed and validated the complete manifest of the old
        // restore. Only identical lock bytes can use that set of URLs and integrities.
        if (DeliveryNodeDependencies.LockfileHash(snapshot.Archive) != digest) return;
        var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
        if (await SoftwareReceiptAsync(db, plan, task.Id, run.BoardId, receipt.Repository, digest, ct) != receipt) return;
        await PublishDiscussionAsync(run, VerifiedSoftwareRecord(request, report, receipt, attempt, sha, digest, now), attempt, ct);
    }

    internal static WorkItemComment VerifiedSoftwareRecord(WorkItemComment request, WorkItemComment report,
        SoftwareReceipt receipt, Guid attempt, string sha, string digest, DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(), OrganizationId = request.OrganizationId, WorkItemId = request.WorkItemId,
            AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = request.AuthorSubjectId,
            AuthorDisplayName = "C-Sweet build service", Kind = SoftwareApproval,
            CausationId = $"{attempt:N}:{sha}:{report.Id:N}:{report.Revision}", ArtifactDigest = digest,
            IdempotencyKey = request.IdempotencyKey + ":verified", CreatedAt = now,
            Body = $"Software approval verified for integrated commit {sha} in repository {receipt.Repository:D}. " +
                $"Headquarters read package-lock.json from that exact commit and verified SHA-256 {digest}. " +
                $"All {receipt.Count} exact library versions, sources and integrity values in restore {receipt.Operation:D} " +
                $"are covered by current project software approvals and project download approval revision {receipt.Revision}. " +
                "This verifies package permissions only. Dispatch checks and independent QA remain required."
        };

    private const string SoftwareApproval = "software.approval.v1";

    // Discussion records are historical. Recheck permissions before attaching a current
    // observation to an independent assignment, including a manager-requested retry.
    internal async Task<W.WorkExecutionEvidence?> CurrentSoftwareEvidenceAsync(WorkStageExecution stage,
        W.WorkExecutionAssignment assignment, string sha, Guid repository, CancellationToken ct)
    {
        if (assignment.Attempt <= 1 || assignment.ItemId is not Guid task || assignment.DeliveryPlanId is not Guid planId)
            return null;
        var key = $"software-evidence:{stage.Id:N}:{sha}:verified";
        var record = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(c => c.OrganizationId == assignment.OrganizationId &&
            c.WorkItemId == task && c.IdempotencyKey == key && c.AuthorKind == GrantSubjectKind.AutomationIdentity &&
            c.AuthorSubjectId == stage.Id && c.Kind == SoftwareApproval && c.DeletedAt == null && c.Revision == 1, ct);
        if (record?.ArtifactDigest is not { } digest || record.CausationId?.Split(':') is not [var previous, var source, _, _] ||
            source != sha || !Guid.TryParseExact(previous, "N", out var prior) ||
            stage.Attempts.Where(a => a.Status == WorkExecutionAttemptStatus.Completed).MaxBy(a => a.Attempt)?.Id != prior)
            return null;
        var plan = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == planId &&
            p.OrganizationId == assignment.OrganizationId && p.WorkstreamId == assignment.WorkstreamId, ct);
        var receipt = await SoftwareReceiptAsync(db, plan, task, assignment.BoardId, repository, digest, ct);
        return receipt == null
            ? new("software.unverified.v1", "Current package permission check",
                $"The historical permission record {record.Id:D} could not be verified again for {sha}. Do not rely on it.")
            : new(SoftwareApproval, "Current package permission check",
                $"Headquarters rechecked project software approval for commit {sha} in repository {repository:D}. " +
                $"All {receipt.Count} exact packages from package-lock.json SHA-256 {digest} are approved for use and " +
                $"download under project policy revision {receipt.Revision}. Verification record {record.Id:D}. " +
                "This is package permission evidence only. It does not establish test success.");
    }

    // QA's observation is a lookup key only. Never infer authority from the report text.
    private sealed record LockObservation(string? SourceCommitSha, string? LockSha256);
    private static string? ObservedLock(W.WorkExecutionOutcomeV1 outcome, string commit)
    {
        if (outcome.Evidence == null || !outcome.Evidence.Any(e => e.Kind == "commit" && e.Value == commit)) return null;
        string? found = null;
        foreach (var input in outcome.Evidence.Where(e => e.Kind == "qa-development-launch" && e.Value is { Length: <= 32000 }))
        {
            if (JsonSerializer.Deserialize<LockObservation>(input.Value, JsonOptions) is not { LockSha256: { } digest } observation) continue;
            if (observation.SourceCommitSha != commit || !ComputeSoftware.ValidDigest("sha256:" + digest) ||
                found != null && digest != found) return null;
            found = digest;
        }
        return found;
    }

    internal sealed record SoftwareReceipt(Guid Operation, Guid Repository, int Count, long Revision, string? Reviewer,
        Guid? ReviewerInstallation);

    private static async Task<SoftwareReceipt?> SoftwareReceiptAsync(CSweetDbContext db,
        WorkDeliveryPlan plan, Guid task, Guid board, Guid repository, string digest, CancellationToken ct)
    {
        var project = plan.WorkstreamId;
        var org = plan.OrganizationId;
        var downloads = await db.ComputeProjectPackages.AsNoTracking().SingleOrDefaultAsync(p =>
            p.WorkstreamId == project && p.OrganizationId == org, ct);
        if (downloads == null || plan.Status != "Active") return null;
        var approved = JsonSerializer.Deserialize<ComputeNodePackage[]>(downloads.PinsJson, ComputeProtocol.Json);
        if (approved == null) return null;
        var restores = await (from op in db.ComputeOperations.AsNoTracking()
            join env in db.ComputeEnvironments on op.EnvironmentId equals env.Id
            where env.OrganizationId == org && env.WorkstreamId == project && op.OrganizationId == org &&
                op.InstallationId == env.InstallationId && op.Action == InfrastructureActions.Execute &&
                op.Attempts == 0 && op.DispatchLeaseId == null && op.ResultJson == null &&
                ((op.Status == "Blocked" || op.Status == "Superseded") &&
                    (op.FailureCode == ComputeSoftware.Pending || op.FailureCode == ComputeSoftware.Missing) ||
                    op.Status == "Pending" && op.FailureCode == null) &&
                op.WorkloadJson != null && op.WorkloadJson.Contains(digest)
            orderby op.CreatedAt descending, op.Id
            select new { op, env }).Take(8).ToListAsync(ct);
        foreach (var row in restores)
        {
            var op = row.op;
            if (JsonSerializer.Deserialize<ComputeWorkload>(op.WorkloadJson!, ComputeProtocol.Json)?.Validate("linux") is not
                { NodeDependencies: { Packages.Count: > 0 } pins } work || pins.LockfileSha256 != digest ||
                pins.Packages.Except(approved).Any() || OfficeTestSoftware.ParseCommand(op, work) is not { } test) continue;
            var prior = await db.WorkDeliveryExecutions.AsNoTracking().Include(e => e.Plan).SingleOrDefaultAsync(e =>
                e.Id == test.ExecutionId && e.BoardId == board && e.Status == "Blocked" &&
                e.Plan!.OrganizationId == org && e.Plan.WorkstreamId == project && e.Plan.Status == "Paused" &&
                e.ScopeRevision == e.Plan.ScopeRevision, ct);
            if (prior == null || WorkDeliveryService.Candidate(prior) is not { Repositories: [var repo] } candidate ||
                repo.RepositoryId != repository || !ComputeSoftware.ValidDigest("sha256:" + candidate.Digest) ||
                !WorkDeliveryService.Corrections(prior.Plan!).Any(c =>
                    c.ExecutionId == prior.Id && c.CandidateDigest == candidate.Digest && c.BoardId == board &&
                    c.Status == "Assigned" && c.FollowUpPlanId == plan.Id && c.RemediationTaskIds?.Contains(task) == true)) continue;
            var keys = pins.Packages.Select(p => SoftwareReviews.Identity(ComputeSoftware.Package(p))).Distinct().ToArray();
            if (await db.Set<ProjectSoftware>().AsNoTracking().Where(s => s.OrganizationId == org && s.WorkstreamId == project &&
                keys.Contains(s.Identity) && s.State == "Approved").Select(s => s.Identity).Distinct().CountAsync(ct) != keys.Length) continue;
            var root = $"{OfficeTestSoftware.Work}/review-{repo.RepositoryId:N}-{candidate.Digest[..16]}";
            var archive = await OfficeTestArchive.ReadAsync(db, row.env, op, test, repo.CandidateCommitSha, root, ct);
            if (archive is not { Assembled: true, Restore: null } || !OfficeTestSoftware.MatchesRestore(work, archive.Source,
                Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archive.Source)), root)) continue;

            // Resolve the replacement plan's current reviewer. A name in a prior comment
            // grants nothing. Only an unambiguous mention requests a discussion reply.
            var assignment = WorkDeliveryService.Scopes(plan).SingleOrDefault(s => s.BoardId == board &&
                s.Scope == prior.Scope && s.ItemId == prior.WorkItemId)?.Stages.SingleOrDefault(a => a.StageKey == prior.CurrentStageKey);
            string? reviewer = null;
            if (assignment is { PrincipalKind: "AgentInstallation", OrganizationUserId: Guid user, AgentInstallationId: Guid installation })
            {
                var active = db.CoreOrganizationUsers.AsNoTracking().Where(u => u.OrganizationId == org && u.IsActive);
                var name = await active.Where(u => u.Id == user && u.AgentInstallationId == installation &&
                    u.ArchivedAt == null && u.EmployeeType == EmployeeType.Agent).Select(u => u.DisplayName).SingleOrDefaultAsync(ct);
                if (!string.IsNullOrWhiteSpace(name) && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '\'' or '.') &&
                    !await active.AnyAsync(u => u.Id != user && u.DisplayName == name, ct)) reviewer = name;
            }
            return new(op.Id, repository, keys.Length, downloads.Revision, reviewer, assignment?.AgentInstallationId);
        }
        return null;
    }
}
