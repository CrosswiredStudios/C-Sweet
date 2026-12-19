using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Application.WorkManagement;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.TrustedServices;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Independent Technical Review authorizes task integration; QA subsequently tests its exact story commit.</summary>
public sealed class TaskIntegrationWorkActionExecutor(CSweetDbContext db, ITrustedSourceControlHostClient host,
    TimeProvider clock) : ITrustedWorkActionExecutor
{
    public const string ActionName = "source-control.task.integrate.v1";
    public string Action => ActionName;
    private const string MissingBinding = "Technical Review must bind the exact published source and current story target commits.";

    private static WorkStageExecution? ApprovedReview(WorkItemExecution item) =>
        item.Stages.SingleOrDefault(s => s.Traversal == item.Traversal && s.StageKey == "technical-review" &&
            s.Status == WorkStageExecutionStatus.Completed && s.LastOutcomeCode == "approved");

    private static bool LegacyBranchConflict(string? message) => message?.StartsWith(
        "workspace.http_failure: GitHost rejected internal/v3/delivery/branches with HTTP 409 (Conflict); no structured diagnostic was returned.",
        StringComparison.Ordinal) == true;

    // Allow one re-evaluation through the normal executor, including its branch and authority checks.
    internal static bool CanRecheckBinding(WorkStageExecution stage)
    {
        if (stage is not { StageKey: "task-integration", PlatformAction: ActionName, Status: WorkStageExecutionStatus.Blocked,
            LastError: { } reason, Attempts.Count: 1, ItemExecution: { Status: WorkItemExecutionStatus.Blocked,
                WorkItem.Status: CSweet.Domain.Core.WorkTaskStatus.Blocked } item } ||
            WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                { Disposition: "Blocked", OutcomeCode: "blocked", Diagnostics: [var diagnostic] } stop ||
            stop.Summary != reason || diagnostic != reason || item.BlockedReason != reason || item.WorkItem.BlockReason != reason ||
            ApprovedReview(item) is not { } review ||
            WorkOrchestrationService.ReadCompletedOutcome(review) is not
                { Disposition: "Completed", OutcomeCode: "approved", Evidence: { } evidence }) return false;
        var staleBinding = reason == MissingBinding && review.Attempts.Count > 1;
        var busy = stop.Output.ValueKind == JsonValueKind.Object &&
            stop.Output.TryGetProperty("failureCode", out var code) && code.ValueKind == JsonValueKind.String &&
            code.GetString() == "workspace.repository_busy";
        if (!staleBinding && !busy && !LegacyBranchConflict(reason)) return false;
        return evidence.Count(e => e.Kind == "commit" && !string.IsNullOrWhiteSpace(e.Value)) == 1 &&
               evidence.Count(e => e.Kind == "target-commit" && !string.IsNullOrWhiteSpace(e.Value)) == 1;
    }

    public async Task<TrustedWorkActionResult> ExecuteAsync(TrustedWorkActionContext context, CancellationToken ct = default)
    {
        try
        {
            var execution = await db.WorkItemExecutions.Include(x => x.WorkItem).Include(x => x.Stages).ThenInclude(x => x.Attempts)
                .Include(x => x.SprintExecution).SingleAsync(x => x.Id == context.ItemExecutionId, ct);
            var item = execution.WorkItem!;
            if (execution.SprintExecution?.Status != WorkSprintExecutionStatus.Active || context.OrganizationId != item.OrganizationId ||
                context.WorkItemId != item.Id || context.BoardId != item.BoardId || execution.CurrentStageKey != "task-integration")
                throw new UnauthorizedAccessException("Task integration requires the current authorized sprint stage.");
            var (plan, story) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
            if (story is null) throw new InvalidOperationException("Artifact tasks do not require Git integration.");
            var publication = await (from candidate in db.SourceControlPublications join workspace in db.SourceControlWorkspaces
                on candidate.WorkspaceId equals workspace.Id where candidate.OrganizationId == item.OrganizationId && workspace.WorkItemId == item.Id &&
                workspace.AssignmentRevision == item.AssignmentRevision && candidate.Status != SourceControlPublicationStatus.Superseded
                orderby candidate.CreatedAt descending select candidate).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Publish the exact task candidate before Technical Review.");
            if (publication.RepositoryId != story.RepositoryId || publication.TargetBranch != story.SourceBranch)
                throw new UnauthorizedAccessException("The publication targets a branch outside its story binding.");
            var review = ApprovedReview(execution)
                ?? throw new InvalidOperationException("Independent Technical Review must approve this task candidate.");
            var authors = execution.Stages.Where(x => x.StageKey is "development" or "specialist-execution").ToList();
            if (authors.Any(x => x.OrganizationUserId.HasValue && x.OrganizationUserId == review.OrganizationUserId ||
                x.AgentInstallationId.HasValue && x.AgentInstallationId == review.AgentInstallationId))
                throw new InvalidOperationException("An author cannot approve their own integration.");
            if (WorkOrchestrationService.ReadCompletedOutcome(review) is not
                { Disposition: "Completed", OutcomeCode: "approved", Evidence: not null } outcome)
                throw new InvalidOperationException("The latest technical review attempt must supply a matching approval.");
            var sourceSha = outcome.Evidence.SingleOrDefault(x => x.Kind == "commit")?.Value;
            var targetSha = outcome.Evidence.SingleOrDefault(x => x.Kind == "target-commit")?.Value;
            if (sourceSha != publication.CommitSha || string.IsNullOrWhiteSpace(targetSha))
                throw new InvalidOperationException(MissingBinding);
            var receipt = await db.WorkTaskIntegrationReceipts.SingleOrDefaultAsync(x => x.PublicationId == publication.Id, ct);
            if (receipt?.Status == "Completed") return Completed(receipt.CandidateCommitSha);
            var repository = await db.SourceControlRepositories.AsNoTracking().Include(x => x.Connection).SingleAsync(x => x.Id == publication.RepositoryId && x.OrganizationId == item.OrganizationId, ct);
            if (repository.ArchivedAt.HasValue || repository.Status != SourceControlRepositoryStatus.Ready || repository.Connection?.Status != SourceControlConnectionStatus.Connected)
                throw new InvalidOperationException("The assigned repository is unavailable.");
            if (!await db.TeamRepositoryPolicies.AnyAsync(x => x.OrganizationId == item.OrganizationId && x.RepositoryId == repository.Id && x.DisabledAt == null &&
                db.WorkBoards.Any(b => b.Id == item.BoardId && b.TeamId == x.TeamId), ct)) throw new UnauthorizedAccessException("The task team repository grant was revoked.");
            var binding = new WorkDeliveryBranchBinding(repository.Id, WorkExecutionScopes.Task, item.Id, publication.TicketBranch, publication.TargetBranch);
            var current = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "inspect",
                $"integration-inspect:{publication.Id:N}", sourceSha, targetSha), ct);
            if (current.SourceCommitSha != sourceSha)
                throw new InvalidOperationException("The published task branch changed; publish and independently review its current candidate.");
            var approvedTarget = targetSha;
            targetSha = current.TargetCommitSha;
            var targetChanged = approvedTarget != targetSha;
            // A legacy HTTP 409 did not identify the failed operation. Reconcile by reading
            // refs only. Never replay candidate creation or promotion on that evidence.
            var integration = execution.Stages.Single(s => s.Id == context.StageExecutionId);
            if (integration.Attempts.Count == 1 &&
                LegacyBranchConflict(WorkOrchestrationService.ReadCompletedOutcome(integration)?.Summary))
            {
                if (receipt != null || item.MergeCommitSha != null || !targetChanged)
                    throw new InvalidOperationException("The previous GitHost conflict needs reconciliation before integration. No branch was changed.");
                var original = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding,
                    "receipt", $"task-integration:{publication.Id:N}:{sourceSha}:{approvedTarget}", sourceSha, approvedTarget), ct);
                if (original.Promoted)
                    throw new InvalidOperationException("A native promotion receipt already exists. Reconcile it before continuing.");
                return ChangedTarget();
            }
            TrustedWorkActionResult ChangedTarget() => new(WorkExecutionDispositions.Completed, "target_changed",
                "The Story advanced after approval. Independently review the same published source against the current Story before integration.",
                JsonSerializer.SerializeToElement(new { sourceCommitSha = sourceSha, targetCommitSha = targetSha,
                    approvedTargetCommitSha = approvedTarget, publicationId = publication.Id }), []);
            if (targetChanged && receipt is not null)
                throw new InvalidOperationException("The Story changed after an integration receipt was prepared; reconcile its native promotion receipt before retrying.");
            var key = $"task-integration:{publication.Id:N}:{sourceSha}:{targetSha}";
            if (receipt is null)
            {
                var candidate = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "receipt", key, sourceSha, targetSha), ct);
                if (!candidate.Promoted) candidate = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "candidate", key, sourceSha, targetSha), ct);
                if (candidate.ErrorCode == "integration_conflicts")
                {
                    var rework = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding,
                        "rework", key + ":rework", sourceSha, targetSha), ct);
                    if (rework.ReworkCommitSha is not { Length: 40 } reworkSha)
                        throw new InvalidOperationException(rework.Error ?? "The integration conflict workspace could not be prepared.");
                    var summary = "Integration conflicts require author rework. The new workspace contains the latest Story code and " +
                        "the previous task changes with conflict markers. Resolve every conflict while preserving both features, " +
                        "rerun validation, and publish a replacement candidate for fresh technical review, integration and exact-commit QA. " +
                        "Conflicting files: " + string.Join(", ", rework.ConflictPaths);
                    return new(WorkExecutionDispositions.Completed, "integration_conflicts", summary.Length <= 4096 ? summary : summary[..4093] + "...",
                        JsonSerializer.SerializeToElement(new { publicationId = publication.Id, repositoryId = repository.Id,
                            sourceCommitSha = sourceSha, targetCommitSha = targetSha, reworkCommitSha = reworkSha,
                            targetBranch = publication.TargetBranch, conflictPaths = rework.ConflictPaths,
                            assignmentRevision = item.AssignmentRevision }), []);
                }
                if (candidate.CandidateCommitSha is null) throw new InvalidOperationException(candidate.Error ?? "The task integration candidate could not be prepared.");
                if (targetChanged) return ChangedTarget();
                receipt = new() { Id = Guid.NewGuid(), OrganizationId = item.OrganizationId, PlanId = plan.Id, ScopeRevision = plan.ScopeRevision,
                    ItemExecutionId = execution.Id, WorkItemId = item.Id, RepositoryId = repository.Id, PublicationId = publication.Id,
                    SourceCommitSha = sourceSha, TargetCommitSha = targetSha, CandidateCommitSha = candidate.CandidateCommitSha, CreatedAt = clock.GetUtcNow() };
                db.WorkTaskIntegrationReceipts.Add(receipt); await db.SaveChangesAsync(ct);
            }
            if (receipt.SourceCommitSha != sourceSha || receipt.TargetCommitSha != targetSha || receipt.ScopeRevision != plan.ScopeRevision)
                throw new InvalidOperationException("The prepared task integration no longer matches the approved review and scope.");
            var result = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding, "promote", key,
                sourceSha, targetSha, receipt.CandidateCommitSha), ct);
            receipt.Status = result.Promoted ? "Completed" : "Failed"; receipt.Error = result.Error;
            if (!result.Promoted) { await db.SaveChangesAsync(ct); throw new InvalidOperationException(result.Error ?? "The provider did not confirm task integration."); }
            receipt.CompletedAt = clock.GetUtcNow(); publication.Status = SourceControlPublicationStatus.Merged; publication.UpdatedAt = clock.GetUtcNow(); publication.Revision++;
            item.MergeCommitSha = receipt.CandidateCommitSha; item.MergeStatus = "Merged"; item.MergedAt = clock.GetUtcNow();
            var planning = string.IsNullOrWhiteSpace(item.PlanningSpecificationJson) ? null :
                JsonSerializer.Deserialize<WorkItemPlanningSpecification>(item.PlanningSpecificationJson, JsonSerializerOptions.Web);
            if (!ProjectPipelines.IndependentTask(planning))
                await ProjectPipelines.QueueMergeAsync(db, plan, receipt.RepositoryId, receipt.CandidateCommitSha,
                    receipt.Id, "Task", WorkDeliveryService.Branches(plan).Any(b => b.RepositoryId == receipt.RepositoryId &&
                        b.Scope == WorkExecutionScopes.Release && (b.SourceBranch == binding.TargetBranch || b.TargetBranch == binding.TargetBranch)),
                    clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct); return Completed(receipt.CandidateCommitSha);
        }
        catch (WorkspaceOperationException error) when (error is { StatusCode: 409, Failure.Code: "workspace.repository_busy" })
        { return new(WorkExecutionDispositions.Blocked, "blocked", error.Message,
            JsonSerializer.SerializeToElement(new { failureCode = error.Failure.Code }), [error.Message]); }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ArgumentException or HttpRequestException)
        { return new(WorkExecutionDispositions.Blocked, "blocked", error.Message, JsonSerializer.SerializeToElement(new { }), [error.Message]); }
    }
    private static TrustedWorkActionResult Completed(string sha) => new(WorkExecutionDispositions.Completed, "merged",
        "The independently reviewed task was integrated into its story; QA must test this exact commit.",
        JsonSerializer.SerializeToElement(new { mergeCommitSha = sha }), []);
}
