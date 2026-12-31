using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkDeliveryService
{
    private const string ReviewDeadlineExpired = "The delivery review deadline expired; restore reviewer availability and request recovery.";

    public Task PulseAsync(CancellationToken ct = default) =>
        new WorkSchedule(db, clock, true).RunAsync(ExamineAsync, ct);

    internal async Task ExamineAsync(WorkSchedule.Visit visit, CancellationToken ct)
    {
        try
        {
            if (db.Database.IsNpgsql()) db.ChangeTracker.Clear();
            var id = visit.Id;
            var runtimeHints = new HashSet<Guid>();
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
            var plan = await Load().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (plan?.Status != "Active") return;
            EnsureCorrections(plan);
            try
            {
                await ValidatePlanAuthorityAsync(plan,ct);
                await ValidateBranchesAsync(plan.OrganizationId,Scopes(plan),Branches(plan),ct);
                foreach (var execution in OrderedTicketExecutions(plan).Where(x =>
                    x.Status is not ("Completed" or "Cancelled" or "Superseded" or "Blocked" or "PartiallyPromoted") ||
                    (x.Status == "Blocked" && (x.BlockedReason == ReviewDeadlineExpired || IsSourceProcessorFailure(x)))))
                {
                    try
                    {
                        if (execution.Status == "Blocked" && !(execution.BlockedReason == ReviewDeadlineExpired
                            ? await CanResumeUnclaimedOfficeReviewAsync(plan, execution, ct)
                            : await CanResumeSourceReviewAsync(plan, execution, ct))) continue;
                        await ValidateExecutionInputsAsync(plan, ScopeFor(plan, execution), ct);
                        await ReconcileDeliveryAsync(plan, execution, runtimeHints, ct);
                    }
                    catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or JsonException or HttpRequestException)
                    { Stop(execution, error.Message); }
                }
                var declared = Scopes(plan);
                if (declared.Count > 0 && declared.All(s => s.TicketWorkflow != null &&
                    plan.Executions.Any(e => e.ScopeRevision == plan.ScopeRevision && e.Scope == s.Scope && e.WorkItemId == s.ItemId && e.Status == "Completed")))
                    plan.Status = "Completed";
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                foreach (var execution in plan.Executions.Where(x => x.ScopeRevision == plan.ScopeRevision &&
                    x.Status is not ("Completed" or "Cancelled" or "Superseded"))) Stop(execution, error.Message);
            }
            foreach (var ticketExecution in plan.Executions.Where(e => e.ScopeRevision == plan.ScopeRevision))
                await SynchronizeTicketAsync(plan, ticketExecution, ct);
            foreach (var stopped in plan.Executions.Where(x => x.Status is "Blocked" or "PartiallyPromoted"))
                foreach (var stage in stopped.Stages)
                {
                    if (inbox is not null)
                        await inbox.CancelBySourceAsync("WorkDeliveryStage", stage.Id.ToString("D"),
                            "Delivery validation stopped; stale queued assignments cannot reserve reviewer capacity.", ct);
                    foreach (var attempt in stage.Attempts.Where(x => x.Status is WorkExecutionAttemptStatus.Pending or WorkExecutionAttemptStatus.Running))
                    {
                        if (attempt.AgentWorkItemId is { } workId && inbox is not null)
                            await inbox.CancelAsync(workId, "Delivery validation stopped; inspect current evidence before recovery", ct);
                        attempt.Status = WorkExecutionAttemptStatus.Failed; attempt.CompletedAt = clock.GetUtcNow();
                    }
                    if (stage.Status is WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running or WorkStageExecutionStatus.Pending)
                        stage.Status = WorkStageExecutionStatus.Blocked;
                    await RevokeDeliveryGrantsAsync(stopped, stage, ct);
                }
            db.ChangeTracker.DetectChanges();
            // A dispatch may already have flushed all tracked mutations so later
            // admissions can see its permit. It still needs one committed wake.
            if (runtimeHints.Count > 0 || db.ChangeTracker.Entries().Any(x => x.State is EntityState.Added or EntityState.Modified))
            { plan.Revision++; plan.UpdatedAt = clock.GetUtcNow(); Queue(plan, "execution.changed"); }
            if (runtimeHints.Count > 0)
                await new WorkSchedule(db, clock, true).RequireCurrentAsync(visit, ct);
            await SaveDeliveryAsync(ct);
            if (tx is not null) { await tx.CommitAsync(ct); await tx.DisposeAsync(); }
            // Activation is a wake hint after the assignment, inbox and outbox commit.
            // Runtime preparation may reset its tracking context after a transient failure.
            if (runtimes is not null)
                foreach (var installation in runtimeHints)
                    await runtimes.EnsureRuntimeQueuedAsync(installation, "Delivery review " + plan.Name, cancellationToken: ct);
        }
        catch (Exception error) when (WorkCapacity.ConcurrentWriter(error) || error is DbUpdateConcurrencyException)
        {
            // Lost the permit or the plan revision. No partial activation survives rollback.
            db.ChangeTracker.Clear();
        }
    }

    private async Task ReconcileDeliveryAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, ISet<Guid> runtimeHints, CancellationToken ct)
    {
        if (execution.Status == "WaitingForRepairs") return;
        var scope = Scopes(plan).Single(x => x.Scope == execution.Scope && x.ItemId == execution.WorkItemId);
        if (execution.CandidateJson is not null && execution.Status != "WaitingForChildren")
            await RequireCandidateCurrentAsync(plan, execution, ct);
        if (execution.Status == "Blocked")
        {
            await CreateReviewAsync(plan, execution, scope, execution.CurrentStageKey, ct);
            execution.BlockedReason = null;
        }
        if (execution.Status == "WaitingForEvidence")
        {
            await RequireCandidateCurrentAsync(plan, execution, ct);
            var retained = Decode<WorkExecutionOutcomeV1>(CurrentDeliveryStage(execution).Attempts.MaxBy(x => x.Attempt)!.ResultJson!);
            if (retained.OutcomeCode == WorkOrchestrator.ComputePreparationWait)
            {
                // QA reported missing browser compute: re-request the same review after its bounded recheck time.
                var wait = retained.Output.Deserialize<WorkOrchestrator.QaComputePreparationWait>(Json)!;
                if ((CurrentDeliveryStage(execution).RetryAt ?? wait.RetryAt) > clock.GetUtcNow()) return;
                await CreateReviewAsync(plan, execution, scope, execution.CurrentStageKey, ct);
            }
            else if (retained.OutcomeCode == "awaiting-compute")
            {
                var wait = retained.Output.Deserialize<WorkDeliveryComputePending>(Json)!;
                var operations = await db.Set<CSweet.Domain.Compute.ComputeOperation>().AsNoTracking()
                    .Where(x => x.OrganizationId == plan.OrganizationId && wait.OperationIds.Contains(x.Id)).ToListAsync(ct);
                if (operations.Count != wait.OperationIds.Count) throw new InvalidOperationException("A pending compute operation is unavailable.");
                var now = clock.GetUtcNow();
                if (operations.Count == 0)
                {
                    var stage = CurrentDeliveryStage(execution);
                    var released = Handler(scope, stage.StageKey) is "build-readiness" or "compute-test" &&
                        IsComputeTest(plan, execution) &&
                        await TryReleaseReplacedOfficeCommandAsync(db, plan, execution, stage, wait, now, ct);
                    var available = await RequestedOfficeAvailableAsync(plan, stage, ct);
                    if (available == false || (!released && available == null && wait.RetryAt > now &&
                        !await ComputeChangedSinceReviewAsync(db, plan, stage, now, ct))) return;
                }
                else if (operations.Any(ComputeSoftware.WaitingForSoftware))
                {
                    // A software decision or inventory update wakes the operation itself.
                    // Reassigning the reviewer cannot resolve it, even after RetryAt.
                    await ValidateComputeWaitAsync(plan, execution, CurrentDeliveryStage(execution), wait, ct);
                    return;
                }
                else
                {
                    await ValidateComputeWaitAsync(plan, execution, CurrentDeliveryStage(execution), wait, ct);
                    // A due time is permission to read, never proof of completion. A
                    // missing or unknown provider outcome cannot authorize a new send.
                    if (operations.Any(x => !OperationReconciliation.ReadyForReview(x))) return;
                }
                await CreateReviewAsync(plan, execution, scope, execution.CurrentStageKey, ct);
            }
            else
            {
                var pending = retained.Output.Deserialize<WorkDeliveryBuildPending>(Json)!;
                if (retained.OutcomeCode != "awaiting-build" || pending.CandidateDigest != Candidate(execution)!.Digest)
                    throw new InvalidOperationException("Reconcile the retained operation against the current candidate before continuing.");
                await ValidateBuildIdentitiesAsync(plan, execution, pending.BuildIds, false, ct);
                var builds = await db.DeliveryBuilds.AsNoTracking().Where(x => pending.BuildIds.Contains(x.Id) && x.OrganizationId == plan.OrganizationId).ToListAsync(ct);
                if (builds.Count != pending.BuildIds.Count) throw new InvalidOperationException("The pending candidate build is unavailable.");
                var observed = OperationReconciliation.ProviderState(builds.Select(x => x.Status), compute: false);
                if (observed == WorkOperationFacts.Failed)
                    throw new InvalidOperationException("A candidate build failed; inspect its certified-provider evidence and authorize remediation.");
                if (observed != WorkOperationFacts.Confirmed) return;
                await ValidateBuildIdentitiesAsync(plan, execution, pending.BuildIds, true, ct);
                await CreateReviewAsync(plan, execution, scope, execution.CurrentStageKey, ct);
            }
        }
        if (execution.Status is "WaitingForChildren" or "WaitingForDependencies")
        {
            if (!await TicketPredecessorsCompleteAsync(plan, scope, ct)) return;
            var verified = await PrepareVerifiedSourceAsync(plan, execution, ct);
            execution.CandidateJson = Encode(verified ?? await PrepareCandidateAsync(plan, execution, ct));
            if (verified != null) await RequireCandidateCurrentAsync(plan, execution, ct);
            var initial = scope.TicketWorkflow!.Steps[0].Key;
            await CreateReviewAsync(plan, execution, scope, initial, ct);
        }
        if (execution.Status == "Ready" && scope.TicketWorkflow is not null && Handler(scope,execution.CurrentStageKey) == "completion")
        {
            var mechanical = CurrentDeliveryStage(execution);
            mechanical.Status = WorkStageExecutionStatus.Completed; mechanical.LastOutcomeCode = "approved";
            var retained = execution.Promotions.Count > 0 ? await VerifiedSourceAsync(plan, execution, ct) : null;
            mechanical.LastSummary = Encode(new { kind = "source-preparation", predecessorItemIds = scope.PredecessorItemIds,
                priorPromotion = retained?.Story.Promotions.Single().Id,
                candidateDigest = Candidate(execution)!.Digest, summary = "Declared predecessors and source preparation completed; this is mechanical evidence." });
            mechanical.CompletedAt = clock.GetUtcNow();
            await AdvanceTicketAsync(plan, execution, scope, mechanical, ct);
        }
        if (execution.Status == "Ready")
        {
            var current = CurrentDeliveryStage(execution);
            if (current.Status == WorkStageExecutionStatus.Completed)
            {
                if (current.LastOutcomeCode != "approved") throw new InvalidOperationException("A failed review cannot authorize promotion; obtain fresh validation.");
                await AdvanceDeliveryAsync(plan, execution, scope, current, ct);
            }
            else
            {
                if (Handler(scope, current.StageKey) == "build-readiness" && Branches(plan).Any(b =>
                    b.Scope == execution.Scope && b.ItemId == execution.WorkItemId && b.ReadinessMode == "repository-build"))
                {
                    var repository = Candidate(execution)!.Repositories.Single();
                    var pipeline = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p =>
                        p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
                        p.RepositoryId == repository.RepositoryId && p.Status == "Active" && p.ApprovedBy != null &&
                        p.Engine == ProjectPipelines.RepositoryEngine, ct);
                    if (pipeline == null) return;
                    var existing = await db.Set<PipelineRun>().AsNoTracking().SingleOrDefaultAsync(r =>
                        r.PipelineId == pipeline.Id && r.TriggerId == execution.Id && r.Trigger == "Release" &&
                        r.CommitSha == repository.CandidateCommitSha, ct);
                    if (existing == null)
                    {
                        await ProjectPipelines.QueueMergeAsync(db, plan, repository.RepositoryId, repository.CandidateCommitSha,
                            execution.Id, "Release", false, clock.GetUtcNow(), ct);
                        return;
                    }
                    if (existing.Status is "Failed" or "Blocked")
                        throw new InvalidOperationException(existing.Diagnostic ?? "Review the candidate build.");
                    if (existing.Status != "Succeeded") return;
                }
                await DispatchDeliveryAsync(plan, execution, scope, current, runtimeHints, ct);
            }
        }
        if (execution.Status == "Running" && inbox is not null)
        {
            var stage = CurrentDeliveryStage(execution); var attempt = stage.Attempts.MaxBy(x => x.Attempt)!;
            if (attempt.AgentWorkItemId is not { } workId) throw new InvalidOperationException("The delivery attempt has no inbox work.");
            var state = await inbox.ReadStateAsync(workId, ct);
            if (state.Status == AgentWorkStatus.WaitingForBudget) return;
            if (state.Status is AgentWorkStatus.Pending or AgentWorkStatus.Leased &&
                (state.BudgetAdjustedDeadline ?? attempt.CreatedAt.AddHours(1)) <= clock.GetUtcNow())
            { Stop(execution, ReviewDeadlineExpired); return; }
            if (state.Status is AgentWorkStatus.Pending or AgentWorkStatus.Leased) return;
            if (state.Status != AgentWorkStatus.Completed || state.Completion?.Succeeded != true || state.Completion.Value is not { } value)
            { Stop(execution, state.Error ?? state.Completion?.Error ?? "The delivery reviewer did not complete."); attempt.Status = WorkExecutionAttemptStatus.Failed; return; }
            var outcome = value.Deserialize<WorkExecutionOutcomeV1>(Json) ?? throw new InvalidOperationException("The delivery result is missing.");
            if (outcome.StageExecutionId != stage.Id || outcome.AttemptId != attempt.Id || outcome.Disposition != WorkExecutionDispositions.Completed)
                throw new InvalidOperationException(outcome.Summary.Length > 0 ? outcome.Summary : "The result does not match its authoritative attempt.");
            if (Handler(scope, stage.StageKey) == "quality" && outcome.OutcomeCode == WorkOrchestrator.ComputePreparationWait)
            {
                // Missing browser compute is infrastructure, not a QA verdict; never route it back to the author.
                var now = clock.GetUtcNow();
                var wait = outcome.Output.Deserialize<WorkOrchestrator.QaComputePreparationWait>(Json);
                if (wait is null || string.IsNullOrWhiteSpace(wait.Reason) ||
                    wait.RetryAt <= now || wait.RetryAt > now.Add(WorkOrchestrator.MaximumComputePreparationWait))
                    throw new InvalidOperationException("A compute preparation wait needs a reason and a retry time within 15 minutes.");
                attempt.Status = WorkExecutionAttemptStatus.Completed; attempt.ResultJson = Encode(outcome); attempt.CompletedAt = now;
                stage.Status = WorkStageExecutionStatus.Completed; stage.LastOutcomeCode = outcome.OutcomeCode; stage.LastSummary = outcome.Summary;
                stage.RetryAt = wait.RetryAt; stage.UpdatedAt = now;
                execution.Status = "WaitingForEvidence"; execution.BlockedReason = outcome.Summary; execution.Revision++;
                return;
            }
            if (Handler(scope, stage.StageKey) is "build-readiness" or "compute-test" or "quality" && outcome.OutcomeCode == "awaiting-compute")
            {
                var pending = outcome.Output.Deserialize<WorkDeliveryComputePending>(Json)!;
                await ValidateComputeWaitAsync(plan, execution, stage, pending, ct);
                attempt.Status = WorkExecutionAttemptStatus.Completed; attempt.ResultJson = Encode(outcome); attempt.CompletedAt = clock.GetUtcNow();
                stage.Status = WorkStageExecutionStatus.Completed; stage.LastOutcomeCode = outcome.OutcomeCode; stage.LastSummary = outcome.Summary;
                execution.Status = "WaitingForEvidence"; execution.BlockedReason = outcome.Summary; execution.Revision++;
                return;
            }
            if (Handler(scope, stage.StageKey) is "build-readiness" or "compute-test" && outcome.OutcomeCode == "awaiting-build")
            {
                var pending = outcome.Output.Deserialize<WorkDeliveryBuildPending>(Json)!;
                if (pending.CandidateDigest != Candidate(execution)!.Digest || pending.BuildIds.Count == 0 ||
                    pending.BuildIds.Distinct().Count() != pending.BuildIds.Count) throw new InvalidOperationException("Pending builds must identify the complete current candidate.");
                await ValidateBuildIdentitiesAsync(plan, execution, pending.BuildIds, false, ct);
                attempt.Status = WorkExecutionAttemptStatus.Completed; attempt.ResultJson = Encode(outcome); attempt.CompletedAt = clock.GetUtcNow();
                stage.Status = WorkStageExecutionStatus.Completed; stage.LastOutcomeCode = "awaiting-build";
                execution.Status = "WaitingForEvidence"; execution.Revision++;
                return;
            }
            var review = outcome.Output.Deserialize<WorkDeliveryReviewResult>(Json) ?? throw new InvalidOperationException("The review needs criterion evidence.");
            if (review.CandidateDigest != Candidate(execution)!.Digest ||
                outcome.OutcomeCode != (review.Approved ? "approved" : "changes_requested"))
                throw new InvalidOperationException("The review result does not bind the current candidate and outcome.");
            ValidateCriteria(scope.Planning.AcceptanceCriteria, review.Approved, review.Summary, review.Criteria, review.Findings);
            if (Handler(scope, stage.StageKey) == "quality")
            {
                ValidateQualityEvidence(Candidate(execution)!, review);
                if (review.Approved && !await ProjectPipelines.ValidReceiptAsync(db, stage.Id, attempt.Id, review.CandidateDigest, ct))
                    throw new InvalidOperationException("QA did not retrieve the assigned deployment for this attempt.");
            }
            if (Handler(scope, stage.StageKey) is "build-readiness" or "compute-test") await ValidateReadinessAsync(plan, execution, stage, review, ct);
            await RequireCandidateCurrentAsync(plan, execution, ct);
            attempt.Status = WorkExecutionAttemptStatus.Completed; attempt.ResultJson = Encode(outcome); attempt.CompletedAt = clock.GetUtcNow();
            stage.Status = WorkStageExecutionStatus.Completed; stage.CompletedAt = clock.GetUtcNow();
            stage.LastOutcomeCode = outcome.OutcomeCode; stage.LastSummary = outcome.Summary;
            await RevokeDeliveryGrantsAsync(execution, stage, ct);
            if (!review.Approved)
            {
                Stop(execution, review.Summary);
                // A verified transfer failure before npm ran is a processing stop. A new
                // review gets its own SDK operation key and must obtain fresh authority.
                if (review.Summary == FailedManagedFetch && review.Findings is [FailedManagedFetch] &&
                    await IsInterruptedManagedRestoreAsync(plan, execution, ct))
                {
                    stage.LastSummary = review.Summary;
                    if (execution.Stages.Count(s => s.StageKey == stage.StageKey &&
                        s.LastOutcomeCode == "changes_requested" && s.LastSummary == FailedManagedFetch) == 1)
                        await CreateReviewAsync(plan, execution, scope, stage.StageKey, ct);
                    // On repetition retain the failed stage for explicit processing recovery.
                    return;
                }
                await RecordFindingsAsync(plan, execution, review.Findings, ct);
            }
            else await AdvanceDeliveryAsync(plan, execution, scope, stage, ct);
        }
        if (execution.Status == "Promoting") await PromoteDeliveryAsync(plan, execution, ct);
    }



    internal static string CandidateKey(Guid executionId, string source, string target) =>
        $"candidate:{executionId:N}:{source}:{target}";

    // A report may be needed before the final document set exists. Its repository
    // snapshot and the later review must use the very same trusted merge operation.
    internal static async Task<WorkDeliveryRepositoryCandidate> PrepareRepositoryAsync(ITrustedSourceControlHostClient host,
        WorkDeliveryPlan plan, Guid executionId, SourceControlRepository repository, WorkDeliveryBranchBinding binding,
        DeliveryBranchResult refs, CancellationToken ct)
    {
        var candidate = refs.SourceCommitSha;
        if (binding.SourceBranch != binding.TargetBranch)
        {
            var key = CandidateKey(executionId, refs.SourceCommitSha, refs.TargetCommitSha);
            var result = await host.DeliveryBranchAsync(Operation(plan, repository, binding, "candidate",
                key, refs.SourceCommitSha, refs.TargetCommitSha), ct);
            if (result.Error != null || result.SourceCommitSha != refs.SourceCommitSha ||
                result.TargetCommitSha != refs.TargetCommitSha || string.IsNullOrEmpty(result.CandidateCommitSha))
                throw new InvalidOperationException("The provider could not prepare an integrated validation candidate.");
            candidate = result.CandidateCommitSha;
        }
        return new(binding.RepositoryId, binding.SourceBranch, binding.TargetBranch, refs.SourceCommitSha, refs.TargetCommitSha, candidate);
    }

    internal async Task<WorkDeliveryCandidate> PrepareCandidateAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, CancellationToken ct)
    {
        var repositoryCandidates = new List<WorkDeliveryRepositoryCandidate>();
        var selected = Branches(plan).Where(x => x.Scope == execution.Scope && x.ItemId == execution.WorkItemId).ToList();
        foreach (var binding in selected.OrderBy(x => x.RepositoryId))
        {
            var completed = execution.Promotions.SingleOrDefault(x => x.RepositoryId == binding.RepositoryId && x.Status == "Completed");
            if (completed is not null)
            {
                var prior = Candidate(execution)?.Repositories.Single(x => x.RepositoryId == binding.RepositoryId)
                    ?? throw new InvalidOperationException("A completed promotion is missing its candidate evidence.");
                repositoryCandidates.Add(prior);
                continue;
            }
            var repository = await RepositoryAsync(plan.OrganizationId, binding.RepositoryId, ct);
            var refs = await sourceControl.DeliveryBranchAsync(Operation(plan, repository, binding, "inspect", "inspect:" + execution.Id.ToString("N")), ct);
            repositoryCandidates.Add(await PrepareRepositoryAsync(sourceControl, plan, execution.Id, repository, binding, refs, ct));
        }
        var descendants = new HashSet<Guid>();
        var collected = new HashSet<Guid>();
        void Collect(WorkDeliveryScopeSnapshot scope)
        {
            foreach (var id in scope.ChildIds)
            {
                if (!collected.Add(id)) continue;
                var child = Scopes(plan).SingleOrDefault(x => x.TicketWorkflow!.TicketId == id);
                if (child is null) descendants.Add(id); else Collect(child);
            }
        }
        Collect(Scopes(plan).Single(x => x.Scope == execution.Scope && x.ItemId == execution.WorkItemId));
        var documents = new List<WorkDeliveryDocumentCandidate>();
        foreach (var task in await db.CoreWorkTasks.AsNoTracking().Where(x => descendants.Contains(x.Id)).ToListAsync(ct))
        {
            var stages = await db.WorkItemExecutions.AsNoTracking().Include(x => x.Stages).ThenInclude(x => x.Attempts)
                .Where(x => x.WorkItemId == task.Id).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            var worker = stages?.Stages.Where(x => x.Traversal == stages.Traversal && x.StageKey is "specialist-execution" or "development")
                .OrderByDescending(x => x.CreatedAt).FirstOrDefault()?.Attempts.OrderByDescending(x => x.Attempt).FirstOrDefault();
            if (worker?.Status != WorkExecutionAttemptStatus.Completed || worker.ResultJson is null) continue;
            var outcome = Decode<WorkExecutionOutcomeV1>(worker.ResultJson);
            if (!TryDocument(outcome.Output, out var artifact, out var revision, out var digest)) continue;
            if (!await db.ArtifactRevisions.AnyAsync(x => x.Id == revision && x.ArtifactId == artifact && x.OrganizationId == plan.OrganizationId && x.ContentSha256 == digest, ct))
                throw new InvalidOperationException("A delivered document does not match its exact revision.");
            documents.Add(new(task.Id, artifact, revision, digest));
        }
        if (ScopeFor(plan, execution).TicketWorkflow?.ProjectCompletionSource != null)
            await IncludeFinalDocumentsAsync(plan, descendants, documents, ct);
        if (repositoryCandidates.Count == 0 && execution.Scope == WorkExecutionScopes.Release)
            await IncludeRetainedDocumentsAsync(plan, execution, documents, ct);
        var unsigned = new WorkDeliveryCandidate("", plan.ScopeRevision, repositoryCandidates, documents.OrderBy(x => x.ItemId).ToArray());
        return unsigned with { Digest = Digest(unsigned) };
    }

    internal static bool TryDocument(JsonElement output, out Guid artifact, out Guid revision, out string digest)
    {
        artifact = revision = Guid.Empty; digest = "";
        if (!WorkArtifactDelivery.TryRead(output, out var delivery)) return false;
        artifact = delivery.ArtifactId; revision = delivery.RevisionId; digest = delivery.Sha256;
        return true;
    }

    private async Task CreateReviewAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, WorkDeliveryScopeSnapshot scope, string key, CancellationToken ct)
    {
        var assignment = TicketStep(scope, key)!.Assignment;
        var stage = new WorkStageExecution { Id = Guid.NewGuid(), DeliveryExecutionId = execution.Id, StageKey = key,
            Traversal = execution.Stages.Count(x => x.StageKey == key), StageType = assignment.AgentInstallationId.HasValue ? WorkOrchestrationStageType.AgentExecution : WorkOrchestrationStageType.ManualWork,
            PrincipalKind = assignment.AgentInstallationId.HasValue ? WorkOrchestrationPrincipalKind.AgentInstallation : WorkOrchestrationPrincipalKind.Human,
            OrganizationUserId = assignment.OrganizationUserId, AgentInstallationId = assignment.AgentInstallationId,
            Status = assignment.AgentInstallationId.HasValue ? WorkStageExecutionStatus.Pending : WorkStageExecutionStatus.WaitingForHuman,
            CreatedAt = clock.GetUtcNow(), UpdatedAt = clock.GetUtcNow() };
        execution.Stages.Add(stage); db.WorkStageExecutions.Add(stage); execution.CurrentStageKey = key;
        execution.BlockedReason = null;
        foreach (var document in Candidate(execution)!.Documents.DistinctBy(x => x.ArtifactId))
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId,
                SubjectKind = assignment.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser,
                SubjectId = assignment.AgentInstallationId ?? assignment.OrganizationUserId!.Value, Action = "artifact.read",
                ScopeKind = GrantScopeKind.Artifact, ScopeId = document.ArtifactId,
                GrantedBySubjectKind = GrantSubjectKind.AutomationIdentity, GrantedBySubjectId = execution.Id,
                GrantedAt = clock.GetUtcNow(), ExpiresAt = assignment.AgentInstallationId.HasValue ? clock.GetUtcNow().AddHours(1) : null });
        execution.Status = Handler(scope,key) == "completion" || assignment.AgentInstallationId.HasValue ? "Ready" : Handler(scope,key) is "acceptance" or "manager-review" ? "WaitingForApproval" : "WaitingForHuman";
        execution.UpdatedAt = clock.GetUtcNow(); execution.Revision++;

    }

    private Task QueuePromotionBuildAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution,
        WorkDeliveryPromotion receipt, string target, string sha, CancellationToken ct)
    {
        var shared = Branches(plan).Any(b => b.RepositoryId == receipt.RepositoryId && b.Scope == WorkExecutionScopes.Release &&
            (b.SourceBranch == target || b.TargetBranch == target));
        return ProjectPipelines.QueueMergeAsync(db, plan, receipt.RepositoryId, sha, receipt.Id,
            execution.Scope, shared, clock.GetUtcNow(), ct);
    }

    private async Task DispatchDeliveryAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, WorkDeliveryScopeSnapshot scope, WorkStageExecution stage, ISet<Guid> runtimeHints, CancellationToken ct)
    {
        if (inbox is null || stage.AgentInstallationId is not { } installation) return;
        await RequireCandidateCurrentAsync(plan, execution, ct);
        if (await ResumePendingDeliveryDispatchAsync(plan, execution, stage, installation, ct))
        {
            await SaveDeliveryAsync(ct);
            runtimeHints.Add(installation);
            return;
        }
        if (stage.Attempts.Count >= 3) { Stop(execution, "The bounded review retry budget is exhausted."); return; }
        // Queue behind a leased informational report so the inbox can prioritize this
        // assignment as soon as that report finishes. Waiting to enqueue until idle
        // lets the next report claim first and can starve aggregate acceptance forever.
        // Other leased work and due capabilities still reserve production capacity.
        if (await db.AgentWorkItems.AnyAsync(x => x.AgentInstallationId == installation &&
            (x.Status == AgentWorkStatus.Leased && (x.Kind != AgentWorkKind.Event || x.Name != CSweet.Agent.SDK.ProjectHealthEvents.OwnerReportRequested) || x.Status == AgentWorkStatus.Pending &&
                x.AvailableAt <= clock.GetUtcNow() && x.Kind == AgentWorkKind.Capability), ct)) return;
        var policy = await db.WorkOrchestrationPolicies.AsNoTracking().Where(x => x.BoardId == execution.BoardId)
            .SelectMany(x => x.Revisions.Where(r => r.Id == x.PublishedRevisionId)).Include(r => r.Stages).SingleOrDefaultAsync(ct);
        if (!await new WorkCapacity(db).AvailableAsync(plan.OrganizationId, execution.BoardId, stage, policy, ct)) return;
        await AuthorizeBoardAsync(plan.OrganizationId, installation, execution.BoardId, CSweet.Contracts.WorkManagement.WorkItemActions.Read, ct);
        var attempt = new WorkExecutionAttempt { Id = Guid.NewGuid(), StageExecutionId = stage.Id, Attempt = stage.Attempts.Count + 1,
            Status = WorkExecutionAttemptStatus.Pending, CreatedAt = clock.GetUtcNow(), IdempotencyKey = $"delivery:{stage.Id:N}:{stage.Attempts.Count + 1}" };
        var handoff = await db.WorkItemComments.AsNoTracking().Where(c => c.OrganizationId == plan.OrganizationId &&
            c.WorkItemId == scope.TicketWorkflow!.TicketId && c.Kind == "correction.ready" &&
            c.AuthorKind == CSweet.Domain.Security.GrantSubjectKind.AutomationIdentity && c.AuthorSubjectId == execution.Id)
            .Select(c => c.Body).SingleOrDefaultAsync(ct);
        var assignment = new WorkExecutionAssignment(execution.Id, stage.Id, attempt.Id, plan.OrganizationId, plan.WorkstreamId,
            execution.BoardId, execution.WorkItemId, scope.Scope, plan.Id, plan.ScopeRevision, null, null, execution.Revision,
            execution.WorkItemId?.ToString("D") ?? plan.Name, null, stage.StageKey, stage.Traversal, attempt.Attempt,
            clock.GetUtcNow().AddHours(1), TicketStep(scope,stage.StageKey)!.Instructions +
                (handoff is null ? "" : "\n\n" + handoff),
            JsonSerializer.SerializeToElement(scope, Json), JsonSerializer.SerializeToElement(new WorkExecutionInputV1(plan.WorkstreamId, null, scope.PlanningRevision, scope.Planning)
                { AllowedOutcomeCodes = Handler(scope, stage.StageKey) == "quality"
                    ? ["approved", "changes_requested", "awaiting-compute"] : ["approved", "changes_requested"] }, Json),
            WorkExecutionResumeHistory.Compact(execution.Stages.OrderBy(x => x.Traversal).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .SelectMany(x => x.Attempts.OrderBy(a => a.Attempt)).Where(x => x.Status == WorkExecutionAttemptStatus.Completed && x.ResultJson != null)
                .Select(x => Decode<WorkExecutionOutcomeV1>(x.ResultJson!))
                .Where(x => x.Output.ValueKind == JsonValueKind.Object && x.Output.TryGetProperty("candidateDigest", out var digest) &&
                    digest.GetString() == Candidate(execution)!.Digest)), [], Candidate(execution))
            { OrganizationUserId = stage.OrganizationUserId!.Value, AgentInstallationId = installation,
              PlanningRevision = scope.PlanningRevision, Handler = TicketStep(scope, stage.StageKey)?.Handler,
              WorkflowTicketId = scope.TicketWorkflow?.TicketId, PermittedOutcomes = Handler(scope,stage.StageKey) is "build-readiness" or "compute-test"
                  ? ["approved", "changes_requested", "awaiting-build", "awaiting-compute"] : Handler(scope,stage.StageKey) == "quality"
                  ? ["approved", "changes_requested", "awaiting-compute"] : ["approved", "changes_requested"] };
        if (assignment.Handler == "quality" && WorkItemVerifications.VerificationGap(scope.Planning) is string gap)
        {
            stage.LastSummary = gap;
            return;
        }
        // Only a compute-tested, source-only correction may supply the source
        // surface for an otherwise unspecified release. Explicit surfaces win.
        if (assignment is { Handler: "quality", Scope: "Release" } && scope.Planning.Verifications == null &&
            await VerifiedSourceAsync(plan, execution, ct) is { } measured &&
            measured.Repair.PlanningSpecificationJson is { } spec &&
            Decode<WorkItemPlanningSpecification>(spec) is { } declared && ProjectPipelines.SourceReview(declared) &&
            declared.Verifications?.Any(v => v.RequiredSurfaces?.Contains("packaged-site") == true) == false &&
            scope.Planning.AcceptanceCriteria.All(declared.AcceptanceCriteria.Contains) &&
            execution.Stages.Any(s => Handler(scope,s.StageKey) == "build-readiness" && s.Status == WorkStageExecutionStatus.Completed &&
                s.LastOutcomeCode == "approved") &&
            !await db.Set<QualityReservation>().AnyAsync(r => r.StageId == stage.Id, ct))
            assignment = assignment with { Evidence = [.. assignment.Evidence,
                new(RetainedCorrection.Kind, measured.Record.Lock, measured.Record.Report)] };
        if (assignment.Handler == "quality" && !assignment.Evidence.Any(e => e.Kind == RetainedCorrection.Kind) &&
            assignment.Candidate is { Repositories.Count: 1, Documents.Count: 0 } candidate &&
            !ProjectPipelines.SourceReview(scope.Planning))
        {
            var repo = candidate.Repositories[0];
            var reservation = await ProjectPipelines.ReserveAsync(db, plan.OrganizationId, plan.WorkstreamId,
                repo.RepositoryId, repo.CandidateCommitSha, candidate.Digest, stage, installation, clock.GetUtcNow(), ct, ProjectPipelines.BrowserReview(scope.Planning));
            if (reservation.Wait is { } reason) { stage.LastSummary = reason; return; }
            assignment = assignment with { QualityDeployment = reservation.Deployment };
        }
        // Persist the canonical stage before admission checks read it. The outer
        // transaction commits the stage, inbox work and event outbox together.
        await SaveDeliveryAsync(ct);
        var work = await inbox.EnqueueAssignmentAsync(assignment, attempt.IdempotencyKey, ct);
        attempt.AgentWorkItemId = work.Id; stage.Attempts.Add(attempt); db.WorkExecutionAttempts.Add(attempt); stage.Status = WorkStageExecutionStatus.Dispatching;
        execution.Status = "Running"; execution.Revision++;
        await SaveDeliveryAsync(ct); // Later admissions in this transaction must count this permit.
        runtimeHints.Add(installation);
    }

    private Task AdvanceDeliveryAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, WorkDeliveryScopeSnapshot scope, WorkStageExecution completed, CancellationToken ct) =>
        AdvanceTicketAsync(plan, execution, scope, completed, ct);

    private async Task PromoteDeliveryAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, CancellationToken ct)
    {
        await ValidatePlanAuthorityAsync(plan,ct);
        if (execution.Scope == "Release") await VerifiedSourceAsync(plan, execution, ct);
        var finalPromotion=false;
        foreach(var branch in Candidate(execution)!.Repositories.Where(b=>b.SourceBranch!=b.TargetBranch))
            if(branch.TargetBranch==(await RepositoryAsync(plan.OrganizationId,branch.RepositoryId,ct)).DefaultBranch)finalPromotion=true;
        if (finalPromotion && !await ReleaseObligationsCompleteAsync(plan, ct))
            throw new InvalidOperationException("A declared release dependency is unfinished; default-branch promotion is waiting for that work.");
        await RequireCandidateCurrentAsync(plan, execution, ct);
        foreach (var candidate in Candidate(execution)!.Repositories.Where(x => x.SourceBranch != x.TargetBranch))
        {
            var receipt = execution.Promotions.SingleOrDefault(x => x.RepositoryId == candidate.RepositoryId);
            if (receipt?.Status == "Completed") continue;
            receipt ??= new WorkDeliveryPromotion { Id = Guid.NewGuid(), ExecutionId = execution.Id, RepositoryId = candidate.RepositoryId,
                SourceCommitSha = candidate.SourceCommitSha, TargetCommitSha = candidate.TargetCommitSha };
            if (!execution.Promotions.Contains(receipt)) { execution.Promotions.Add(receipt); db.WorkDeliveryPromotions.Add(receipt); }
            receipt.SourceCommitSha = candidate.SourceCommitSha; receipt.TargetCommitSha = candidate.TargetCommitSha;
            var repository = await RepositoryAsync(plan.OrganizationId, candidate.RepositoryId, ct);
            var binding = new WorkDeliveryBranchBinding(repository.Id, execution.Scope, execution.WorkItemId, candidate.SourceBranch, candidate.TargetBranch);
            var result = await sourceControl.DeliveryBranchAsync(Operation(plan, repository, binding, "promote",
                $"promote:{execution.Id:N}:{repository.Id:N}:{Candidate(execution)!.Digest}", candidate.SourceCommitSha, candidate.TargetCommitSha, candidate.CandidateCommitSha), ct);
            receipt.Status = result.Promoted ? "Completed" : "Failed"; receipt.MergeCommitSha = result.Promoted ? result.CandidateCommitSha : null;
            receipt.Error = result.Error; receipt.Revision++;
            if (result.Promoted && receipt.MergeCommitSha is { } merged)
                await QueuePromotionBuildAsync(plan, execution, receipt, candidate.TargetBranch, merged, ct);
            if (!result.Promoted)
            { Stop(execution, result.Error ?? "The provider did not confirm promotion."); return; }
        }
        execution.Status = "Completed"; execution.BlockedReason = null; execution.Revision++; execution.UpdatedAt = clock.GetUtcNow();
        await SynchronizeTicketAsync(plan,execution,ct);
    }

    internal async Task<bool> ReleaseObligationsCompleteAsync(WorkDeliveryPlan plan, CancellationToken ct)
    {
        var finalRepositories = new List<Guid>();
        foreach (var branch in Branches(plan).Where(b => b.SourceBranch != b.TargetBranch))
            if (branch.TargetBranch == (await RepositoryAsync(plan.OrganizationId, branch.RepositoryId, ct)).DefaultBranch)
                finalRepositories.Add(branch.RepositoryId);
        if (finalRepositories.Count == 0) return true;
        // Obligations survive successor plans, omission from a new request, and cancellation.
        var history = await db.WorkDeliveryPlans.AsNoTracking().Include(p=>p.Executions).Include(p=>p.Findings)
            .Where(p => p.OrganizationId == plan.OrganizationId && p.WorkstreamId == plan.WorkstreamId).ToListAsync(ct);
        var required = history.Where(p => Branches(p).Any(b => finalRepositories.Contains(b.RepositoryId)))
            .SelectMany(p => Scopes(p).SelectMany(s => s.TicketWorkflow!.FinalReleaseDependencyItemIds)).Distinct().ToArray();
        foreach (var id in required)
        {
            var task=await db.CoreWorkTasks.AsNoTracking().Include(t=>t.StageAssignments)
                .SingleOrDefaultAsync(t=>t.Id==id&&t.OrganizationId==plan.OrganizationId&&t.ArchivedAt==null,ct);
            if(task?.Status!=WorkTaskStatus.Completed)return false;
            // Done is presentation state. Reuse only accepted evidence at the current
            // planning/delivery binding; a cancelled plan or omitted obligation is no waiver.
            var applicable=history.Where(p=>p.Status is "Completed" or "Active" && !p.Findings.Any(f=>f.Status=="Open"))
                .SelectMany(p=>Scopes(p).Where(s=>
                    (s.TicketWorkflow!.TicketId==id&&s.TicketPlanningRevision==task.PlanningRevision ||
                     s.ChildPlanningRevisions.TryGetValue(id,out var revision)&&revision==task.PlanningRevision&&
                     s.ChildDeliveryDigests.TryGetValue(id,out var digest)&&digest==TaskDeliveryDigest(task,task.StageAssignments.ToList()))&&
                    p.Executions.Any(e=>e.ScopeRevision==p.ScopeRevision&&e.Scope==s.Scope&&e.WorkItemId==s.ItemId&&e.Status=="Completed")));
            if(!applicable.Any())return false;
        }
        return true;
    }


    private void Stop(WorkDeliveryExecution execution, string reason)
    {
        var status = execution.Promotions.Any(x => x.Status == "Completed") ? "PartiallyPromoted" : "Blocked";
        if (execution.Status == status && execution.BlockedReason == reason) return;
        execution.Status = status;
        execution.BlockedReason = reason; execution.Revision++; execution.UpdatedAt = clock.GetUtcNow();
    }
    private async Task RevokeDeliveryGrantsAsync(WorkDeliveryExecution execution, WorkStageExecution stage, CancellationToken ct)
    {
        var subject = stage.AgentInstallationId ?? stage.OrganizationUserId;
        var grants = await db.ScopedActionGrants.Where(x => x.GrantedBySubjectKind == GrantSubjectKind.AutomationIdentity && x.GrantedBySubjectId == execution.Id && x.SubjectId == subject && x.RevokedAt == null).ToListAsync(ct);
        foreach (var grant in grants) { grant.RevokedAt = clock.GetUtcNow(); grant.Revision++; }
    }
    private async Task RecordFindingsAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, IReadOnlyList<string> findings, CancellationToken ct)
    {
        foreach (var summary in findings.Distinct(StringComparer.Ordinal))
        {
            var digest = Digest(summary);
            if (!plan.Findings.Any(x => x.ExecutionId == execution.Id && x.CandidateDigest == Candidate(execution)!.Digest && x.FindingDigest == digest))
            {
                var finding = new WorkDeliveryFinding { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId, PlanId = plan.Id, ExecutionId = execution.Id,
                    CandidateDigest = Candidate(execution)!.Digest, FindingDigest = digest, Summary = summary, CreatedAt = clock.GetUtcNow() };
                plan.Findings.Add(finding); db.Set<WorkDeliveryFinding>().Add(finding);
            }
        }
        var itemIds = new[] { ScopeFor(plan, execution).TicketWorkflow!.TicketId };
        foreach (var id in itemIds)
        {
        // One comment per rejection: a recovered candidate rejected again with different findings gets its own comment.
        var marker = $"delivery-finding:{execution.Id:N}:{Candidate(execution)!.Digest}:{Digest(string.Join("\n", findings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))[..16]}";
        if (await db.WorkItemComments.AnyAsync(x => x.WorkItemId == id && x.Body.Contains(marker), ct)) continue;
        db.WorkItemComments.Add(new() { Id = Guid.NewGuid(), OrganizationId = plan.OrganizationId, WorkItemId = id,
            AuthorKind = GrantSubjectKind.AutomationIdentity, AuthorSubjectId = execution.Id, AuthorDisplayName = "Delivery orchestration",
            Kind = "delivery-remediation", ArtifactDigest = Candidate(execution)!.Digest, IdempotencyKey = marker,
            Body = marker + "\n" + string.Join("\n", findings), CreatedAt = clock.GetUtcNow() });
        }
        EnsureCorrections(plan);
    }
}
