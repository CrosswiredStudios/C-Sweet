using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private sealed record QaSourceCheck(string Criterion, bool? Satisfied, bool Unverifiable, string? MissingEvidence);
    private sealed record QaSourceReport(string SourceCommitSha, bool? Passed, string[] Findings, QaSourceCheck[] Criteria);

    // A site-only observation gap can be reassessed with a checkout. An indexed check
    // needs a documented gap. Do not infer its cause from the reviewer's wording.
    private static bool MissingSourceChecks(W.WorkExecutionOutcomeV1 outcome, W.WorkItemPlanningSpecification planning, string sha)
    {
        if (outcome.Output.ValueKind != JsonValueKind.Object ||
            outcome.Output.Deserialize<QaSourceReport>(JsonOptions) is not
                { Passed: false, Findings.Length: 0, Criteria.Length: > 0 } report ||
            report.SourceCommitSha != sha || report.Criteria.Length != planning.AcceptanceCriteria.Count) return false;

        var browser = W.WorkItemVerifications.InteractionCriteria(planning);
        var missing = false;
        for (var i = 0; i < report.Criteria.Length; i++)
        {
            var check = report.Criteria[i];
            if (check == null || check.Criterion != planning.AcceptanceCriteria[i] ||
                check.Satisfied == null || check.Satisfied == check.Unverifiable) return false;
            if (check.Unverifiable && (!browser.Contains(i) || !string.IsNullOrWhiteSpace(check.MissingEvidence))) missing = true;
        }
        return missing;
    }

    private async Task<bool> CurrentRepositoryAssignmentAsync(WorkSprintExecution run, W.WorkExecutionAssignment prior,
        Guid installation, Guid repository, CancellationToken ct)
    {
        var org = run.OrganizationId;
        var current = from board in db.WorkBoards
                      join sprint in db.WorkSprints on board.Id equals sprint.BoardId
                      join access in db.TeamRepositoryPolicies on board.TeamId equals access.TeamId
                      join member in db.TeamMemberships on access.TeamId equals member.TeamId
                      join user in db.CoreOrganizationUsers on member.OrganizationUserId equals user.Id
                      where board.Id == run.BoardId && board.OrganizationId == org && board.ArchivedAt == null &&
                          board.WorkstreamId == prior.WorkstreamId && sprint.Id == run.SprintId &&
                          sprint.OrganizationId == org && sprint.Status == WorkSprintStatus.Active &&
                          access.OrganizationId == org && access.RepositoryId == repository && access.DisabledAt == null &&
                          member.OrganizationId == org && member.EndedAt == null && user.OrganizationId == org &&
                          user.Id == prior.OrganizationUserId && user.AgentInstallationId == installation &&
                          user.IsActive && user.ArchivedAt == null
                      select user.Id;
        return await current.AnyAsync(ct);
    }

    // Old reports have only the SDK's rendered diagnostic. Match the complete machine-generated
    // stop for a single declared interaction. Never interpret free-form findings or mixed gaps.
    private static int? MissingQaJourney(W.WorkExecutionOutcomeV1 outcome, W.WorkItemPlanningSpecification planning)
    {
        if (outcome is not { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked",
                Evidence.Count: 0, Diagnostics: [var diagnostic], Output.ValueKind: JsonValueKind.Object } ||
            diagnostic != outcome.Summary || outcome.Output.EnumerateObject().Count() != 1 ||
            !outcome.Output.TryGetProperty("qaProcessingError", out var error) ||
            error.ValueKind != JsonValueKind.String || error.GetString() != diagnostic) return null;

        const string prefix = "C-Sweet QA report validation exhausted three corrections. No QA verdict was accepted. " +
            "Escalate this report-processing issue to management for code correction. Collect the missing evidence or report the unresolved gap. ";
        foreach (var index in W.WorkItemVerifications.InteractionCriteria(planning))
            if (index >= 0 && index < planning.AcceptanceCriteria.Count &&
                diagnostic == prefix + $"Criterion {index + 1} requires an independent criterion-linked journey in one run.")
                return index;
        return null;
    }

    private static W.WorkExecutionAssignment WithJourneyRequirements(W.WorkExecutionAssignment assignment,
        W.WorkItemPlanningSpecification? planning, bool measurementRecovery)
    {
        if (planning is null || W.WorkItemVerifications.InteractionCriteria(planning).Count == 0) return assignment;
        var stop = assignment.PriorOutcomes.LastOrDefault(o => o.StageExecutionId == assignment.StageExecutionId &&
            o.Disposition == W.WorkExecutionDispositions.Blocked);
        var gap = stop == null ? null : measurementRecovery ? MeasurementGap(stop, planning) : MissingQaJourney(stop, planning);
        var focus = gap is int index
            ? $"The last report lacked independent evidence for criterion {index + 1} (zero-based index {index}). " +
              "Reuse valid checks on this candidate. Collect the missing measurement before proposing another pass. "
            : "";
        return assignment with { Instructions = assignment.Instructions + "\n" + focus +
            "For each ordered browser journey, independently exercise the whole sequence from normal entry in one run. " +
            "Link the assertions to its zero-based acceptance criterion index, even if shared scenarios already cite it. " +
            "Separate runs, scenario checks and observations alone cannot establish that journey. Report any unresolved gaps." +
            (measurementRecovery && gap is int target ? MeasurementInstructions(target) : "") };
    }

    // Reconcile a retained evidence gap once. The normal dispatcher still owns the
    // lease, attempt-scoped Git grants and the independent verdict on the integrated SHA.
    private async Task RecoverQaSourceAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active ||
            policy.Stages.SingleOrDefault(s => s.Key == "quality") is not { Type: WorkOrchestrationStageType.AgentExecution } quality) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked && i.CurrentStageKey == "quality"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                    PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                    OrganizationUserId: { } user, LastError: { } error } ||
                item.WorkItem is not { Status: WorkTaskStatus.Blocked, ArchivedAt: null, MergeCommitSha: { Length: 40 } sha,
                    WaitingOnOrganizationUserId: null, WaitingDependencyJson: null,
                    PlanningSpecificationJson: { } spec, DeliverySpecificationJson: { } json } ticket ||
                ticket.OrganizationId != run.OrganizationId || ticket.BoardId != run.BoardId || ticket.SprintId != run.SprintId ||
                ticket.BlockReason != error || item.BlockedReason != error || RetryAttemptCount(stage) >= quality.MaximumAttempts ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                    { Disposition: W.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } outcome ||
                outcome.Summary != error) continue;

            try
            {
                if (JsonSerializer.Deserialize<W.WorkItemPlanningSpecification>(spec, JsonOptions) is not { } planning ||
                    W.WorkItemVerifications.ValidatePlanning(planning).Count != 0 ||
                    JsonSerializer.Deserialize<W.WorkItemDeliverySpecification>(json, JsonOptions) is not
                        { DeliveryKind: "Code", DeliveryPlanId: not null } delivery ||
                    !delivery.AcceptanceCriteria.SequenceEqual(planning.AcceptanceCriteria)) continue;

                var gap = MissingQaJourney(outcome, planning);
                var measurement = gap == null && ticket.WaitingReason == null && ticket.NextReviewAt == null &&
                    outcome.Evidence is [{ Kind: "commit" } candidate] && candidate.Value == sha
                    ? MeasurementGap(outcome, planning) : null;
                gap ??= measurement;
                if (gap == null && (outcome.Evidence is not [{ Kind: "commit" } commit] || commit.Value != sha ||
                    outcome.Diagnostics?.Contains(W.WorkExecutionDiagnostics.DecisionRequired) != true ||
                    outcome.Diagnostics.Contains(W.WorkExecutionDiagnostics.AgentDefect) ||
                    !ProjectPipelines.LegacyInteractionTask(planning) || !MissingSourceChecks(outcome, planning, sha))) continue;

                var kind = gap == null ? "qa-source" : measurement == null ? "qa-journey" : "qa-measurement";
                var key = $"{kind}:{stage.Id:N}:{sha}";
                if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct) ||
                    await ReadReviewAssignmentAsync(run, item, stage, outcome, delivery, ct) is not
                        { Scope: W.WorkExecutionScopes.Task } prior ||
                    prior.OrganizationUserId != user ||
                    !await CurrentRepositoryAssignmentAsync(run, prior, installation, delivery.RepositoryId, ct) ||
                    !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Prepare, ct) ||
                    !await ProjectPipelines.GrantedAsync(db, installation, run.OrganizationId, GitWorkspaceCapabilities.Inspect, ct)) continue;

                string data;
                if (gap is int index)
                {
                    if (measurement != null && !await HasIncompleteMeasurementAsync(prior, planning, installation, sha, index, ct))
                        continue;
                    // Bind the original protected lease to the same approved plan and trusted merge.
                    if (!ProjectPipelines.IndependentTask(planning) || prior.QualityDeployment != null || prior.Verification != null ||
                        prior.Input.Deserialize<W.WorkExecutionInputV1>(JsonOptions)?.Planning is not { } original ||
                        !original.AcceptanceCriteria.SequenceEqual(planning.AcceptanceCriteria) ||
                        !W.WorkItemVerifications.InteractionCriteria(original).Contains(index) ||
                        !item.Stages.Any(s => s.Traversal == stage.Traversal && s.StageKey == "task-integration" &&
                            s.StageType == WorkOrchestrationStageType.TrustedPlatformAction && s.Status == WorkStageExecutionStatus.Completed &&
                            prior.PriorOutcomes.Any(o => o.StageExecutionId == s.Id && o.OutcomeCode == "merged" &&
                                o.Disposition == W.WorkExecutionDispositions.Completed && o.Output.TryGetProperty("mergeCommitSha", out var merged) &&
                                merged.GetString() == sha))) continue;
                    data = JsonSerializer.Serialize(new { criterionIndex = index, delivery.RepositoryId, sha }, JsonOptions);
                }
                else
                {
                    if (prior.QualityDeployment is not { } site || site.StageId != stage.Id || site.CandidateDigest != sha ||
                        site.Deployment.CommitSha != sha || site.Deployment.RepositoryId != delivery.RepositoryId ||
                        !await db.Set<QualityReservation>().AnyAsync(q => q.Id == site.ReservationId && q.StageId == stage.Id &&
                            q.WorkstreamId == prior.WorkstreamId && q.InstallationId == installation && q.Status == "Released" &&
                            q.Generation == site.Deployment.Generation && q.Digest == sha && q.DownloadedByAttempt == outcome.AttemptId, ct)) continue;
                    data = JsonSerializer.Serialize(new { site.ReservationId, site.Deployment.BuildId, delivery.RepositoryId, sha }, JsonOptions);
                }

                var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
                if (plan.ScopeRevision != prior.ScopeRevision || plan.WorkstreamId != prior.WorkstreamId ||
                    await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct) is not { } publication ||
                    publication.RepositoryId != delivery.RepositoryId ||
                    !await db.WorkTaskIntegrationReceipts.AnyAsync(r => r.OrganizationId == run.OrganizationId &&
                        r.PlanId == plan.Id && r.ScopeRevision == plan.ScopeRevision && r.WorkItemId == ticket.Id &&
                        r.PublicationId == publication.Id && r.RepositoryId == delivery.RepositoryId &&
                        r.SourceCommitSha == publication.CommitSha && r.Status == "Completed" && r.CandidateCommitSha == sha, ct)) continue;

                ResumeBlockedStage(run, stage, now);
                db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                    BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
                    AttemptId = outcome.AttemptId, EventType = $"stage.{kind}.recovered", IdempotencyKey = key, OccurredAt = now,
                    DataJson = data });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                logger.LogWarning(ex, "Cannot verify retained QA source assignment for {Item}", ticket.Id);
            }
        }
    }
}
