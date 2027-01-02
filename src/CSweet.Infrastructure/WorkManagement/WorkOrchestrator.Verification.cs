using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using V = CSweet.WorkManagement.Contracts.ReviewVerification;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // A measurement uses the quality assignment's limits and authority, but has a separate
    // durable identity. It can never satisfy quality, merge, or change an accepted finding.
    public static string PolicyKey(string stageKey) => stageKey == V.Stage ? "quality" : stageKey;
    internal static string PolicyKey(WorkStageExecution stage) => PolicyKey(stage.StageKey);

    // Older inboxes looked up the synthetic key as a policy stage while settling an expired
    // lease. Replay only that uncommitted acceptance, under the item lock and the normal budget.
    private async Task<bool> RestoreExpiredVerificationAsync(WorkSprintExecution run,
        WorkOrchestrationPolicyRevision policy, WorkItemExecution item, WorkStageExecution stage,
        DateTimeOffset now, CancellationToken ct)
    {
        if (stage.StageKey != V.Stage || stage.Status != WorkStageExecutionStatus.Blocked ||
            item.Status != WorkItemExecutionStatus.Blocked || item.WorkItem is not { Status: WorkTaskStatus.Blocked } ticket ||
            ticket.BlockReason != stage.LastError || item.BlockedReason != stage.LastError ||
            policy.Stages.Any(s => s.Key == stage.StageKey) || !policy.Stages.Any(s => s.Key == PolicyKey(stage)) ||
            stage.Attempts.MaxBy(a => a.Attempt) is not { AgentWorkItemId: Guid workId,
                Status: WorkExecutionAttemptStatus.Running or WorkExecutionAttemptStatus.Pending } attempt) return false;

        var faults = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.SprintExecutionId == run.Id &&
            e.ItemExecutionId == item.Id && e.StageExecutionId == stage.Id && e.AttemptId == attempt.Id &&
            e.EventType == "stage.faulted").Take(2).ToListAsync(ct);
        if (faults is not [var fault] || fault.OccurredAt != stage.UpdatedAt ||
            fault.IdempotencyKey != $"fault:{stage.Id:N}:{policy.Id:N}:{ticket.Revision - 1}:Accept.InvalidOperationException")
            return false;
        using var record = JsonDocument.Parse(fault.DataJson);
        if (!record.RootElement.TryGetProperty("assignmentRevision", out var assignment) ||
            !assignment.TryGetInt64(out var revision) || revision != ticket.AssignmentRevision ||
            !await db.AgentWorkItems.AsNoTracking().AnyAsync(w => w.Id == workId &&
                w.AgentInstallationId == stage.AgentInstallationId && w.SourceType == "WorkStageExecution" &&
                w.SourceId == stage.Id.ToString() && w.DeadlineAt <= fault.OccurredAt && w.DeadlineAt <= now &&
                (w.Status == AgentWorkStatus.Leased || w.Status == AgentWorkStatus.Pending), ct)) return false;

        stage.LastOutcomeCode = null;
        stage.LastError = item.BlockedReason = ticket.BlockReason = null;
        ticket.Status = WorkTaskStatus.Running;
        ticket.UpdatedAt = item.UpdatedAt = now;
        ticket.Revision++;
        AddEvent(run, item.Id, stage.Id, attempt.Id, "review.verification.expiry-reconciled",
            new { faultId = fault.Id, workId });
        return true;
    }

    private sealed record Question(int CriterionNumber, string Reason, string Check);
    private sealed record ReviewOutput(string SourceCommitSha, string TargetCommitSha, bool Approved,
        Question? VerificationRequest, string[]? OpenFindingIds, Assessment[]? Criteria);
    private sealed record Assessment(string CriterionText, bool? Satisfied, string? Evidence);
    private sealed record BrowserReceipt(string SourceCommitSha, string BuildSha256, string EvidenceSha256, bool Passed);
    private static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    private sealed record PendingMeasurement(V Request, long PlanningRevision, long AssignmentRevision, long ScopeRevision);

    private const string MeasurementAuthorityChanged =
        "The verification assignment, publication or authority changed. Reconcile the current review.";
    private enum MeasurementReadiness { Unavailable, Configuring, Ready }

    private async Task<bool> SupportsMeasurementAsync(Guid org, Guid installation, string skill, CancellationToken ct) =>
        await MeasurementReadinessAsync(org, installation, skill, ct) == MeasurementReadiness.Ready;

    private async Task<MeasurementReadiness> MeasurementReadinessAsync(Guid org, Guid installation, string skill, CancellationToken ct)
    {
        var actor = await db.AgentInstallations.AsNoTracking().Where(i => i.Id == installation && i.IsEnabled &&
            i.BusinessId == org.ToString() && i.RevisionStatus == PluginRevisionStatus.Active && i.SetupState == PluginSetupState.Ready &&
            i.PackageVersion != null && db.CoreOrganizationUsers.Any(u => u.OrganizationId == org && u.IsActive &&
                u.ArchivedAt == null && u.AgentInstallationId == i.Id))
            .Select(i => new { i.ConfigurationSyncStatus, i.PackageVersion!.ManifestJson }).SingleOrDefaultAsync(ct);
        if (actor is null) return MeasurementReadiness.Unavailable;
        using var manifest = JsonDocument.Parse(actor.ManifestJson);
        if (!manifest.RootElement.TryGetProperty("rolePolicy", out var role) ||
            !role.TryGetProperty("specializationKeys", out var skills) || skills.ValueKind != JsonValueKind.Array ||
            !skills.EnumerateArray().Any(k => k.ValueEquals(skill))) return MeasurementReadiness.Unavailable;
        if (actor.ConfigurationSyncStatus is AgentConfigurationSyncStatus.Refreshing or AgentConfigurationSyncStatus.Restarting)
            return MeasurementReadiness.Configuring;
        if (actor.ConfigurationSyncStatus is not (AgentConfigurationSyncStatus.Current or AgentConfigurationSyncStatus.PendingNextStart))
            return MeasurementReadiness.Unavailable;
        if (actor.ConfigurationSyncStatus == AgentConfigurationSyncStatus.PendingNextStart &&
            await db.AgentRuntimeInstances.AnyAsync(r => r.AgentInstallationId == installation &&
                (r.Status == AgentRuntimeStatus.Queued || r.Status == AgentRuntimeStatus.Starting ||
                 r.Status == AgentRuntimeStatus.WaitingForMcpSession || r.Status == AgentRuntimeStatus.Running ||
                 r.Status == AgentRuntimeStatus.CompletionReported || r.Status == AgentRuntimeStatus.Stopping), ct))
            return MeasurementReadiness.Configuring;
        return MeasurementReadiness.Ready;
    }

    internal static bool IsVerificationRequest(W.WorkExecutionOutcomeV1 outcome, int criteria)
    {
        if (outcome is not { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
            Output.ValueKind: JsonValueKind.Object, Evidence: not null, Diagnostics: not null } ||
            outcome.Diagnostics.Contains(W.WorkExecutionDiagnostics.DecisionRequired)) return false;
        try
        {
            if (outcome.Output.Deserialize<ReviewOutput>(JsonOptions) is not
                { Approved: false, OpenFindingIds: [], Criteria: { } rows, VerificationRequest: { } question } review ||
                !outcome.Output.TryGetProperty("approved", out var approved) || approved.ValueKind != JsonValueKind.False ||
                rows.Length != criteria || question.CriterionNumber < 1 || question.CriterionNumber > criteria ||
                string.IsNullOrWhiteSpace(question.Reason) || string.IsNullOrWhiteSpace(question.Check) ||
                question.Check.Length > 2048 || rows.Any(r => r?.Satisfied == null) || rows.Count(r => r.Satisfied == false) != 1 ||
                rows[question.CriterionNumber - 1].Satisfied != false || outcome.Evidence.Any(e => e == null)) return false;
            static bool Sha(string? value) => value is { Length: 40 or 64 } && value.All(Uri.IsHexDigit);
            return Sha(review.SourceCommitSha) && Sha(review.TargetCommitSha) &&
                outcome.Evidence.Where(e => e.Kind == "commit").Select(e => e.Value).SequenceEqual([review.SourceCommitSha]) &&
                outcome.Evidence.Where(e => e.Kind == "target-commit").Select(e => e.Value).SequenceEqual([review.TargetCommitSha]);
        }
        catch (JsonException) { return false; }
    }

    private async Task<W.WorkExecutionAssignment?> ReadReviewAssignmentAsync(WorkSprintExecution run,
        WorkItemExecution item, WorkStageExecution review, W.WorkExecutionOutcomeV1 outcome,
        W.WorkItemDeliverySpecification delivery, CancellationToken ct, bool historyOnly = false)
    {
        var ticket = item.WorkItem!;
        if (review.AgentInstallationId is not Guid reviewer) return null;
        var originalId = review.Attempts.Single(a => a.Id == outcome.AttemptId).AgentWorkItemId;
        var original = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == originalId &&
            w.AgentInstallationId == reviewer && w.OrganizationId == run.OrganizationId.ToString() &&
            w.SourceType == "WorkStageExecution" && w.SourceId == review.Id.ToString("D") && w.MemoryErasedAt == null, ct);
        if (original == null) return null;
        var prior = inbox.ReadPayload(original).Deserialize<W.WorkExecutionAssignment>(JsonOptions);
        if (prior == null || prior.AttemptId != outcome.AttemptId || prior.StageExecutionId != review.Id ||
            prior.StageKey != review.StageKey || prior.OrganizationId != run.OrganizationId ||
            prior.BoardId != run.BoardId || prior.PolicyRevisionId != run.PolicyRevisionId || prior.SprintId != run.SprintId ||
            prior.AgentInstallationId != reviewer || prior.ItemId != ticket.Id || prior.ExecutionId != item.Id || prior.SprintExecutionId != run.Id ||
            prior.Traversal != review.Traversal || prior.PlanningRevision != ticket.PlanningRevision ||
            prior.DeliveryPlanId != delivery.DeliveryPlanId) return null;
        if (historyOnly)
            return review.Traversal < item.Traversal && prior.AssignmentRevision < ticket.AssignmentRevision ? prior : null;
        if (prior.Traversal != item.Traversal || prior.AssignmentRevision != ticket.AssignmentRevision) return null;
        return prior;
    }

    // The old gateway rejected the SDK's optional boolean before invoking Git or the reviewer.
    // Recover this exact processing failure once per stage, within the original attempt budget.
    private async Task RecoverReviewSchemaAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct)
    {
        const string error = "Technical review could not invoke git.merge.review.v2 (ValidationFailed): " +
            "JSON Schema validation failed: $.includeSourceContext is not allowed.";
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked &&
                     i.CurrentStageKey == "technical-review" && i.BlockedReason == error))
        {
            var review = WorkOrchestrationBoardState.CurrentStage(item);
            if (item.WorkItem is not { Status: WorkTaskStatus.Blocked, BlockReason: error, ArchivedAt: null } ticket ||
                ticket.OrganizationId != run.OrganizationId || ticket.SprintId != run.SprintId || ticket.BoardId != run.BoardId ||
                review is not { Status: WorkStageExecutionStatus.Blocked, LastError: error, AgentInstallationId: { } reviewer,
                    PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, StageType: WorkOrchestrationStageType.AgentExecution } ||
                RetryAttemptCount(review) >= policy.Stages.Single(s => s.Key == review.StageKey).MaximumAttempts ||
                WorkOrchestrationService.ReadCompletedOutcome(review) is not
                    { Disposition: "Blocked", OutcomeCode: "blocked", Summary: error, Evidence: [], Diagnostics: [error],
                      Output.ValueKind: JsonValueKind.Object } outcome ||
                !outcome.Output.TryGetProperty("reviewProcessingError", out var reason) ||
                reason.ValueKind != JsonValueKind.String || !reason.ValueEquals(error) || outcome.Output.EnumerateObject().Count() != 1)
                continue;
            var key = $"review-source-schema:{review.Id:N}";
            if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct))
                continue;
            try
            {
                if (JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson ?? "null", JsonOptions)
                        is not { DeliveryKind: "Code", DeliveryPlanId: not null } delivery ||
                    await ReadReviewAssignmentAsync(run, item, review, outcome, delivery, ct) is not { } prior ||
                    !await SupportsMeasurementAsync(run.OrganizationId, reviewer, V.ReviewerSkill, ct) ||
                    !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == review.StageKey &&
                        a.AgentInstallationId == reviewer && a.OrganizationUserId == review.OrganizationUserId, ct) ||
                    !await db.WorkSprints.AnyAsync(s => s.Id == run.SprintId && s.Status == WorkSprintStatus.Active, ct)) continue;
                var (plan, branch) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
                var publication = await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct);
                if (plan.ScopeRevision != prior.ScopeRevision || branch == null || publication == null ||
                    publication.Status == SourceControlPublicationStatus.Merged || publication.RepositoryId != branch.RepositoryId ||
                    publication.RepositoryId != delivery.RepositoryId || publication.TargetBranch != branch.SourceBranch ||
                    publication.TargetBranch != delivery.BaseBranch) continue;
                var check = item.Stages.SingleOrDefault(s => s.Traversal == item.Traversal && s.StageKey == V.Stage);
                var evidence = prior.Evidence.SingleOrDefault(e => e.Kind == V.EvidenceKind);
                if (check != null || evidence != null)
                {
                    if (check is not { Status: WorkStageExecutionStatus.Completed } || evidence == null ||
                        WorkOrchestrationService.ReadCompletedOutcome(check) is not { OutcomeCode: V.Measured } measured ||
                        await MeasurementAsync(run, check, ct) is not { } request || request.ReviewStageId != review.Id ||
                        JsonSerializer.Deserialize<W.ReviewMeasurement>(evidence.Value, JsonOptions) is not { } report ||
                        report.Request != request || report.VerifierAttemptId != measured.AttemptId) continue;
                }
                ResumeBlockedStage(run, review, now);
                db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                    BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = review.Id,
                    AttemptId = outcome.AttemptId, EventType = "review.source-schema.recovered", IdempotencyKey = key,
                    OccurredAt = now, DataJson = JsonSerializer.Serialize(new { publicationId = publication.Id, measurementStageId = check?.Id }, JsonOptions) });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                logger.LogWarning(ex, "Cannot renew the rejected review assignment for {Item}", ticket.Id);
            }
        }
    }

    // Reconcile both retained stops and new requests. Do not parse diagnostic prose, retry the
    // reviewer unchanged, or create a second verifier after redelivery.
    internal async Task RecoverVerificationsAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct, Guid? onlyItem = null)
    {
        if (run.Status != WorkSprintExecutionStatus.Active || policy.Stages.Any(s => s.Key == V.Stage) ||
            policy.Stages.SingleOrDefault(s => s.Key == "quality") is not { Type: WorkOrchestrationStageType.AgentExecution } quality)
            return;
        // Older dispatchers treated a configuration refresh as lost authority. Only resume
        // an unissued dispatch with its original, still-current binding and waiting review.
        foreach (var item in run.Items.Where(i => (!onlyItem.HasValue || onlyItem == i.Id) &&
                     i.Status == WorkItemExecutionStatus.Blocked && i.CurrentStageKey == V.Stage &&
                     i.BlockedReason == MeasurementAuthorityChanged))
        {
            if (item.WorkItem is not { Status: WorkTaskStatus.Blocked, BlockReason: MeasurementAuthorityChanged,
                    WaitingDependencyJson: null, WaitingReason: null, NextReviewAt: null, WaitingOnOrganizationUserId: null,
                    ClaimEventId: null } ||
                WorkOrchestrationBoardState.CurrentStage(item) is not { Status: WorkStageExecutionStatus.Blocked,
                    LastError: MeasurementAuthorityChanged, LastOutcomeCode: null, AgentInstallationId: { } verifier,
                    PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation,
                    StageType: WorkOrchestrationStageType.AgentExecution } stage ||
                stage.Attempts.Any(a => a.Status != WorkExecutionAttemptStatus.Failed || a.ResultJson != null) ||
                RetryAttemptCount(stage) >= quality.MaximumAttempts ||
                !await SupportsMeasurementAsync(run.OrganizationId, verifier, V.VerifierSkill, ct) ||
                await MeasurementAsync(run, stage, ct) is not { } request ||
                !item.Stages.Any(r => r.Id == request.ReviewStageId && r.Traversal == stage.Traversal &&
                    r.StageKey == "technical-review" && r.Status == WorkStageExecutionStatus.Backoff && r.RetryAt == null))
                continue;
            ResumeBlockedStage(run, stage, now);
            AddEvent(run, item.Id, stage.Id, null, "review.verification.authority-revalidated",
                new { request.ReviewAttemptId, request.PublicationId, verifier });
        }
        foreach (var item in run.Items.Where(i => (!onlyItem.HasValue || onlyItem == i.Id) && i.Status == WorkItemExecutionStatus.Blocked &&
            i.CurrentStageKey == "technical-review" && i.WorkItem != null))
        {
            var ticket = item.WorkItem!;
            var review = WorkOrchestrationBoardState.CurrentStage(item);
            if (ticket is not { Status: WorkTaskStatus.Blocked, ArchivedAt: null } || ticket.BoardId != run.BoardId ||
                ticket.OrganizationId != run.OrganizationId || ticket.SprintId != run.SprintId ||
                review is not { Status: WorkStageExecutionStatus.Blocked, AgentInstallationId: { } reviewer, LastError: not null } ||
                item.Stages.Any(s => s.Traversal == item.Traversal && s.StageKey is V.Stage or "quality" or "task-integration") ||
                WorkOrchestrationService.ReadCompletedOutcome(review) is not { } outcome ||
                ticket.BlockReason != outcome.Summary || item.BlockedReason != outcome.Summary || review.LastError != outcome.Summary ||
                RetryAttemptCount(review) >= policy.Stages.Single(s => s.Key == review.StageKey).MaximumAttempts ||
                !outcome.Output.ValueKind.Equals(JsonValueKind.Object) || !outcome.Output.TryGetProperty("verificationRequest", out _)) continue;
            try
            {
                var delivery = JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson ?? "null", JsonOptions);
                if (delivery is not { DeliveryKind: "Code", DeliveryPlanId: not null } ||
                    !IsVerificationRequest(outcome, delivery.AcceptanceCriteria.Count)) continue;
                var output = outcome.Output.Deserialize<ReviewOutput>(JsonOptions)!;
                if (!output.Criteria!.Select(c => c.CriterionText).SequenceEqual(delivery.AcceptanceCriteria, StringComparer.Ordinal)) continue;
                var snapshot = JsonSerializer.Deserialize<AssignmentSnapshot[]>(run.AssignmentSnapshotJson, JsonOptions) ?? [];
                var assignedReviewer = snapshot.SingleOrDefault(a => a.WorkItemId == ticket.Id && a.StageKey == "technical-review");
                if (assignedReviewer?.AgentInstallationId != reviewer ||
                    assignedReviewer.PrincipalKind != WorkOrchestrationPrincipalKind.AgentInstallation) continue;
                var worker = snapshot.SingleOrDefault(a => a.WorkItemId == ticket.Id && a.StageKey == "quality");
                if (worker is not { AgentInstallationId: { } verifier, PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation } ||
                    verifier == reviewer || worker.OrganizationUserId != null && worker.OrganizationUserId == review.OrganizationUserId ||
                    item.Stages.Any(s => s.StageKey is "specialist-execution" or "development" &&
                        (s.AgentInstallationId == verifier || s.AgentInstallationId == reviewer)) ||
                    snapshot.Any(a => a.WorkItemId == ticket.Id &&
                        a.StageKey is "development" or "specialist-execution" && (a.AgentInstallationId == verifier ||
                        a.AgentInstallationId == reviewer || a.OrganizationUserId != null &&
                        (a.OrganizationUserId == worker.OrganizationUserId || a.OrganizationUserId == review.OrganizationUserId))) ||
                    !await SupportsMeasurementAsync(run.OrganizationId, reviewer, V.ReviewerSkill, ct) ||
                    !await SupportsMeasurementAsync(run.OrganizationId, verifier, V.VerifierSkill, ct)) continue;
                var prior = await ReadReviewAssignmentAsync(run, item, review, outcome, delivery, ct);
                if (prior == null) continue;
                var publication = await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct);
                if (publication == null || publication.CommitSha != output.SourceCommitSha ||
                    publication.RepositoryId != delivery.RepositoryId || publication.TargetBranch != delivery.BaseBranch ||
                    publication.Status == SourceControlPublicationStatus.Merged) continue;
                var q = output.VerificationRequest!;
                var request = new V(review.Id, outcome.AttemptId, publication.Id, publication.RepositoryId,
                    output.SourceCommitSha, output.TargetCommitSha, q.CriterionNumber, q.Reason, q.Check);
                var binding = new PendingMeasurement(request, prior.PlanningRevision, prior.AssignmentRevision, prior.ScopeRevision);
                if (!await MeasurementCurrentAsync(db, run, item, verifier, binding, ct)) continue;
                var check = WorkOrchestrationService.CreateStageExecution(item, quality, [new WorkItemStageAssignment
                {
                    StageKey = "quality", AgentInstallationId = verifier, OrganizationUserId = worker.OrganizationUserId,
                    PrincipalKind = worker.PrincipalKind
                }], run.StartedByOrganizationUserId, now);
                check.StageKey = item.CurrentStageKey = V.Stage;
                db.WorkStageExecutions.Add(check);
                review.Status = WorkStageExecutionStatus.Backoff;
                review.RetryAt = null;
                review.UpdatedAt = now;
                item.UpdatedAt = run.UpdatedAt = now;
                run.Revision++;
                WorkOrchestrationBoardState.SynchronizeAgentCard(policy, check, now);
                AddEvent(run, item.Id, check.Id, null, "review.verification.requested", binding);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                logger.LogWarning(error, "Cannot establish authority for review verification on {Item}", ticket.Id);
            }
        }
    }

    private static async Task<bool> MeasurementCurrentAsync(CSweetDbContext db, WorkSprintExecution run, WorkItemExecution item,
        Guid verifier, PendingMeasurement binding, CancellationToken ct)
    {
        var ticket = item.WorkItem!;
        var request = binding.Request;
        if (ticket.AssignmentRevision != binding.AssignmentRevision || ticket.PlanningRevision != binding.PlanningRevision ||
            run.Status != WorkSprintExecutionStatus.Active || ticket.ArchivedAt != null ||
            ticket.BoardId != run.BoardId || ticket.SprintId != run.SprintId || ticket.OrganizationId != run.OrganizationId ||
            !await db.WorkBoards.AnyAsync(b => b.Id == run.BoardId && b.OrganizationId == run.OrganizationId && b.ArchivedAt == null, ct) ||
            !await db.WorkSprints.AnyAsync(s => s.Id == run.SprintId && s.Status == WorkSprintStatus.Active, ct)) return false;
        var reviewer = item.Stages.Single(s => s.Id == request.ReviewStageId);
        if (reviewer.AgentInstallationId is not Guid actor || actor == verifier ||
            !reviewer.Attempts.Any(a => a.Id == request.ReviewAttemptId && a.Status == WorkExecutionAttemptStatus.Completed && a.ResultJson != null) ||
            !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == "technical-review" && a.AgentInstallationId == actor, ct) ||
            !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == "quality" && a.AgentInstallationId == verifier, ct))
            return false;
        var (plan, branch) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
        if (branch == null || plan.ScopeRevision != binding.ScopeRevision || branch.RepositoryId != request.RepositoryId) return false;
        var publication = await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct);
        return publication != null && publication.Id == request.PublicationId && publication.CommitSha == request.SourceCommitSha &&
            publication.RepositoryId == request.RepositoryId && publication.TargetBranch == branch.SourceBranch &&
            publication.Status != SourceControlPublicationStatus.Merged &&
            await db.TeamRepositoryPolicies.AnyAsync(p => p.OrganizationId == run.OrganizationId && p.RepositoryId == request.RepositoryId &&
                p.DisabledAt == null && db.WorkBoards.Any(b => b.Id == run.BoardId && b.TeamId == p.TeamId), ct);
    }

    private Task<V?> MeasurementAsync(WorkSprintExecution run, WorkStageExecution stage, CancellationToken ct) =>
        ReadMeasurementAsync(db, run, stage, ct, logger);

    internal static async Task<V?> ReadMeasurementAsync(CSweetDbContext db, WorkSprintExecution run,
        WorkStageExecution stage, CancellationToken ct, ILogger? log = null)
    {
        var json = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.StageExecutionId == stage.Id &&
            e.SprintExecutionId == run.Id && e.EventType == "review.verification.requested").Select(e => e.DataJson).SingleOrDefaultAsync(ct);
        if (json == null || stage.AgentInstallationId is not Guid verifier) return null;
        try
        {
            var binding = JsonSerializer.Deserialize<PendingMeasurement>(json, JsonOptions);
            return binding?.Request != null && await MeasurementCurrentAsync(db, run, stage.ItemExecution!, verifier, binding, ct)
                ? binding.Request : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            log?.LogWarning(error, "Cannot renew review verification authority on stage {StageId}", stage.Id);
            return null;
        }
    }

    private async Task<string?> AcceptMeasurementAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, WorkExecutionAttempt attempt, W.WorkExecutionOutcomeV1 outcome, DateTimeOffset now, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        if (outcome.StageExecutionId != stage.Id || outcome.AttemptId != attempt.Id ||
            outcome.OutcomeCode != V.Measured || outcome.Disposition != W.WorkExecutionDispositions.Completed ||
            item.CurrentStageKey != V.Stage || stage.Traversal != item.Traversal ||
            await MeasurementAsync(run, stage, ct) is not { } request ||
            outcome.Output.ValueKind != JsonValueKind.Object || outcome.Evidence == null || outcome.Evidence.Any(e => e == null || string.IsNullOrEmpty(e.Kind)) ||
            !outcome.Evidence.Where(e => e.Kind == "commit").Select(e => e.Value).SequenceEqual([request.SourceCommitSha]))
            return "The measurement does not match the exact review request and publication.";
        var review = item.Stages.Single(s => s.Id == request.ReviewStageId);
        if (review.Status != WorkStageExecutionStatus.Backoff || review.RetryAt != null)
            return "The requesting review is no longer waiting.";
        W.WorkDeliveryReviewResult observation;
        try
        {
            observation = outcome.Output.Deserialize<W.WorkDeliveryReviewResult>(JsonOptions)!;
            var delivery = JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(item.WorkItem!.DeliverySpecificationJson!, JsonOptions)!;
            if (observation?.CandidateDigest != request.SourceCommitSha || observation.Criteria == null || observation.Criteria.Any(c => c == null) || observation.Findings == null ||
                observation.Validations is not { Count: > 0 } || observation.Validations.Any(v =>
                    v == null || v.RepositoryId != request.RepositoryId || v.CommitSha != request.SourceCommitSha))
                return "A measurement requires exact-source validation receipts.";
            WorkDeliveryService.ValidateCriteria(delivery.AcceptanceCriteria, observation.Approved, observation.Summary,
                observation.Criteria, observation.Findings);
            WorkDeliveryService.ValidateQualityEvidence(new(request.SourceCommitSha, 1,
                [new(request.RepositoryId, "", delivery.BaseBranch, request.SourceCommitSha,
                    request.TargetCommitSha, request.SourceCommitSha)], []), observation);
            var planning = JsonSerializer.Deserialize<W.WorkItemPlanningSpecification>(item.WorkItem.PlanningSpecificationJson ?? "null", JsonOptions);
            if (ProjectPipelines.BrowserReview(planning) && !outcome.Evidence.Any(e => e.Kind == "browser-compute-operation"))
            {
                var receipts = outcome.Evidence.Where(e => e.Kind == "qa-runtime-browser").ToArray();
                if (receipts.Length != 1 || JsonSerializer.Deserialize<BrowserReceipt>(receipts[0].Value, JsonOptions) is not { } receipt ||
                    receipt.SourceCommitSha != request.SourceCommitSha || !ValidHash(receipt.BuildSha256) ||
                    !ValidHash(receipt.EvidenceSha256) || observation.Approved && !receipt.Passed)
                    return "Browser measurement requires the assigned worker's exact Chromium receipt.";
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return e.Message; }
        if (await ValidateBrowserEvidenceAsync(run, stage, outcome with { OutcomeCode = observation.Approved ? "passed" : "failed" },
            request.SourceCommitSha, ct) is { } error) return error;

        await RevokeAttemptGrantsAsync(run, stage, now, ct);
        attempt.Status = WorkExecutionAttemptStatus.Completed;
        attempt.CompletedAt = now;
        attempt.ResultJson = JsonSerializer.Serialize(outcome, JsonOptions);
        stage.Status = WorkStageExecutionStatus.Completed;
        stage.CompletedAt = stage.UpdatedAt = now;
        stage.LastOutcomeCode = V.Measured;
        stage.LastSummary = outcome.Summary;
        stage.LastError = null;
        review.Status = WorkStageExecutionStatus.Pending;
        review.LastError = null;
        review.UpdatedAt = item.UpdatedAt = run.UpdatedAt = now;
        item.CurrentStageKey = review.StageKey;
        item.Status = WorkItemExecutionStatus.Pending;
        item.BlockedReason = null;
        run.Revision++;
        WorkOrchestrationBoardState.SynchronizeAgentCard(policy, review, now);
        AddEvent(run, item.Id, stage.Id, attempt.Id, "review.verification.measured", request);
        return null;
    }

    private async Task<IEnumerable<W.WorkExecutionEvidence>> ReviewContextAsync(WorkStageExecution stage,
        TaskIntegrationWorkActionExecutor.CheckedPair? pair, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        var evidence = new List<W.WorkExecutionEvidence>();
        foreach (var earlier in item.Stages.Where(s => s.Traversal < stage.Traversal &&
            s.StageKey is "quality" or "technical-review").OrderByDescending(s => s.Traversal).ThenBy(s => s.StageKey).Take(4))
        {
            if (WorkOrchestrationService.ReadCompletedOutcome(earlier) is not { } result) continue;
            var details = JsonSerializer.Serialize(new { result.Summary, result.Output, result.Evidence }, JsonOptions);
            var history = JsonSerializer.Serialize(new { earlier.StageKey, earlier.Traversal, result.OutcomeCode,
                commit = result.Evidence?.FirstOrDefault(e => e.Kind == "commit")?.Value,
                excerpt = details[..Math.Min(details.Length, 12000)], truncated = details.Length > 12000 }, JsonOptions);
            evidence.Add(new(V.HistoryKind, "Historical review only", history, "application/json"));
            if (earlier.StageKey == "technical-review" && pair is not null)
            {
                if (await ReviewChangesAsync(stage, pair, result, ct) is { } changes) evidence.Add(changes);
                pair = null; // Compare only with the last completed review, never an older convenient match.
            }
        }
        if (item.Stages.SingleOrDefault(s => s.Traversal == stage.Traversal && s.StageKey == V.Stage) is { } check &&
            WorkOrchestrationService.ReadCompletedOutcome(check) is { OutcomeCode: V.Measured } measured &&
            await MeasurementAsync(item.SprintExecution!, check, ct) is { } request)
        {
            var report = new W.ReviewMeasurement(request, measured.AttemptId,
                measured.Output.Deserialize<W.WorkDeliveryReviewResult>(JsonOptions)!, measured.Evidence);
            evidence.Add(new(V.EvidenceKind, "Independent pre-integration observation", JsonSerializer.Serialize(report, JsonOptions), "application/json"));
        }
        return evidence;
    }
}
