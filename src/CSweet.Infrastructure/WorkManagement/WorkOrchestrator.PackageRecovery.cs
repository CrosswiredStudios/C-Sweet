using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Profiles;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // An installed executor update is a meaningful recovery condition. A manager wake alone is not.
    // Keep this list narrow: an update never waives a product finding, approval or authority failure.
    internal static bool IsPackageRecoverable(WorkStageExecution stage)
    {
        if (stage.StageKey == "quality" && stage.LastError ==
            "The QA compute operation is unavailable or its generation changed.") return true;
        if (stage.StageKey == "quality" && AgentWorkFailure.IsRetryableTransport(stage.LastError)) return true;
        if (stage.StageKey is not ("quality" or "specialist-execution")) return false;
        var last = stage.Attempts.OrderByDescending(x => x.Attempt).FirstOrDefault();
        if (last?.ResultJson is null) return false;
        try
        {
            var result = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(last.ResultJson, JsonOptions);
            if (result is not { Disposition: Shared.WorkExecutionDispositions.Blocked }) return false;
            // Older GitHost versions returned a generic conflict. Only reopen that specific
            // retained inspection after a verified executor update, not on every scheduler pass.
            if (stage.StageKey == "quality") return result.StageExecutionId == stage.Id && result.AttemptId == last.Id &&
                IsBusyQaInspection(stage, result, legacy: true);
            if (result.Summary == "The MCP service rejected the request: Internal Server Error") return true;
            // Only the old, undifferentiated declaration error qualifies. A new diagnostic, a second
            // failed check, or a finding must stay with its owner. The package and retry gates below apply.
            if (result.StageExecutionId == stage.Id && result.AttemptId == last.Id && result.OutcomeCode == "blocked" &&
                result.Diagnostics is [var message] && message == result.Summary && result.Evidence is [] &&
                message.EndsWith(" - [application-validation-failed] repository pipeline exited -1: Correct the version 1 repository pipeline JSON before submitting.", StringComparison.Ordinal) &&
                message.Count(c => c == '[') == 1) return true;
            // Legacy developer executors reported a proof mismatch as one unstructured diagnostic.
            // A newer executor can recheck the retained work and report the actual failing assertion.
            return result.OutcomeCode == "blocked" && result.Diagnostics is [var diagnostic] && diagnostic == result.Summary &&
                System.Text.RegularExpressions.Regex.IsMatch(diagnostic,
                    @"\A[^\[]+ - \[application-validation-failed\] regression R[0-9]+\.[0-9]+ exited -1: The negative control must fail with the named behavioral assertion\. A green control or an unrelated exit is insufficient\.\z",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        catch (JsonException) { return false; }
    }

    // A pre-6.15.43 review could stop before verdict when the notes failed a
    // compression ratio check. Do not generalize this to findings or other stops.
    private static bool IsLegacyReviewCompaction(WorkStageExecution stage)
    {
        const string error = "File evidence did not compact enough for a reliable final review.";
        if (stage is not { StageKey: "technical-review", StageType: WorkOrchestrationStageType.AgentExecution,
            Status: WorkStageExecutionStatus.Blocked, LastError: error }) return false;
        return WorkOrchestrationService.ReadCompletedOutcome(stage) is
            { Disposition: "Blocked", OutcomeCode: "blocked", Summary: error, Diagnostics: [error],
                Evidence: [], Output: { ValueKind: JsonValueKind.Object } output } &&
            output.EnumerateObject().Count() == 1 && output.TryGetProperty("reviewProcessingError", out var cause) &&
            cause.ValueKind == JsonValueKind.String && cause.GetString() == error;
    }

    internal async Task RecoverUpdatedExecutorsAsync(WorkSprintExecution execution,
        WorkOrchestrationPolicyRevision policy, DateTimeOffset now, CancellationToken token)
    {
        if (execution.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var stage in execution.Items
                     .Where(item => item.Status is WorkItemExecutionStatus.Blocked or WorkItemExecutionStatus.Failed)
                     .Select(WorkOrchestrationBoardState.CurrentStage).Where(s =>
                     (s.Status is WorkStageExecutionStatus.Blocked or WorkStageExecutionStatus.Failed) &&
                     s.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation && s.AgentInstallationId.HasValue))
        {
            if (stage.ItemExecution?.WorkItem?.Status is not (WorkTaskStatus.Blocked or WorkTaskStatus.Failed)) continue;
            var last = stage.Attempts.OrderByDescending(a => a.Attempt).FirstOrDefault();
            if (last?.AgentWorkItemId is not { } workId || last.CompletedAt is null) continue;
            var fixture = LegacyQaImageFailure(stage, last);
            var report = LegacyFixtureReport(stage, last);
            var review = IsLegacyReviewCompaction(stage);
            var response = stage.StageKey == "technical-review" &&
                IsReviewResponseFailure(WorkOrchestrationService.ReadCompletedOutcome(stage), legacy: true);
            var rejected = stage is { Traversal: 0, StageType: WorkOrchestrationStageType.AgentExecution,
                LastError: "agent-failure:v1;code=agent.rejected;retryable=false" } && last.ResultJson is null;
            if (!review && !response && !rejected && fixture is null && report is null && !IsPackageRecoverable(stage)) continue;
            var installation = await db.AgentInstallations.Include(i => i.PackageVersion).SingleOrDefaultAsync(i =>
                i.Id == stage.AgentInstallationId && i.BusinessId == execution.OrganizationId.ToString() && i.IsEnabled &&
                i.RevisionStatus == PluginRevisionStatus.Active && i.SetupState == PluginSetupState.Ready &&
                (i.ConfigurationSyncStatus == AgentConfigurationSyncStatus.Current ||
                 i.ConfigurationSyncStatus == AgentConfigurationSyncStatus.PendingNextStart), token);
            if (installation?.PackageVersion is not { } package || installation.UpdatedAt <= last.CompletedAt) continue;
            // An idle updated installation applies its package on the next start. Requiring
            // Current here deadlocks it: no work is queued to cause that start. Never hand
            // recovery to an existing runtime that has not applied the updated configuration.
            if (installation.ConfigurationSyncStatus == AgentConfigurationSyncStatus.PendingNextStart &&
                await db.AgentRuntimeInstances.AnyAsync(r => r.AgentInstallationId == installation.Id &&
                    (r.Status == AgentRuntimeStatus.Queued || r.Status == AgentRuntimeStatus.Starting ||
                     r.Status == AgentRuntimeStatus.WaitingForMcpSession || r.Status == AgentRuntimeStatus.Running ||
                     r.Status == AgentRuntimeStatus.CompletionReported || r.Status == AgentRuntimeStatus.Stopping), token)) continue;
            var priorVersion = await db.AgentRunLogs.AsNoTracking().Where(l => l.AgentWorkItemId == workId &&
                    l.AgentInstallationId == installation.Id && l.AgentPackageVersion != null)
                .OrderByDescending(l => l.StartedAt).Select(l => l.AgentPackageVersion).FirstOrDefaultAsync(token);
            // Validation can reject before the first model call, leaving no inference log.
            // Bind the prior package to the actual worker runtime, never to a nearby run.
            if (rejected && priorVersion is null)
            {
                var runtime = await db.AgentWorkAttempts.AsNoTracking().Where(a => a.AgentWorkItemId == workId)
                    .OrderByDescending(a => a.Attempt).Select(a => (Guid?)a.RuntimeInstanceId).FirstOrDefaultAsync(token);
                if (runtime is null) continue;
                var versions = await (from session in db.McpAgentSessions
                    join prior in db.AgentPackageVersions on session.PackageVersionId equals prior.Id
                    where session.RuntimeInstanceId == runtime && session.AgentInstallationId == installation.Id &&
                        session.OrganizationId == execution.OrganizationId.ToString() && prior.AgentId == package.AgentId
                    select prior.Version).Distinct().Take(2).ToArrayAsync(token);
                if (versions.Length != 1) continue;
                priorVersion = versions[0];
            }
            if (string.IsNullOrWhiteSpace(priorVersion) || BuiltInProfiles.ReleaseRepair.Compare(package.Version, priorVersion) is not > 0) continue;
            if (report != null && !await CanResumeFixtureReportAsync(execution, policy, stage, report, token)) continue;
            if (response && !await CanResumeReviewResponseAsync(execution, policy, stage, last, token)) continue;
            if (rejected && await ReadRetainedFailureAsync(execution, stage, last, token) is not
                { FailureCode: "agent.rejected", Error: "Assignment revision, traversal, and attempt must be positive." }) continue;
            var repairs = BuiltInProfiles.Repairs;
            if (review && !repairs.ReviewCompaction.AppliesTo(package.AgentId, package.Version, priorVersion)) continue;
            if (fixture is not null)
            {
                if (!repairs.ImageFixture.AppliesTo(package.AgentId, package.Version, priorVersion)) continue;
                var prefix = $"qa-checks:{stage.Id:N}:";
                var records = await db.PluginOperationalStates.AsNoTracking().Where(s => s.OrganizationId == execution.OrganizationId &&
                    s.AgentInstallationId == installation.Id && s.Kind == "agent-operating-state" && s.ExternalKey.StartsWith(prefix))
                    .Select(s => new { s.ExternalKey, s.PayloadJson }).Take(2).ToArrayAsync(token);
                if (records.Length != 1 || !OwnsFailedImage(records[0].PayloadJson, records[0].ExternalKey, prefix, fixture)) continue;
            }
            var key = $"executor-update:{stage.Id:N}:{last.Id:N}:{package.Id:N}";
            if (await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == execution.OrganizationId && e.IdempotencyKey == key, token)) continue;
            // Normal dispatch rechecks assignment, project membership, grants, source and capacity.
            // SaveBoardChangesAsync persists this state and its notification outbox in one transaction.
            var item = ResumeBlockedStage(execution, stage, now);
            db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = execution.OrganizationId,
                BoardId = execution.BoardId, SprintExecutionId = execution.Id, ItemExecutionId = item.Id,
                StageExecutionId = stage.Id, AttemptId = last.Id, EventType = "stage.executor-update.recovery",
                IdempotencyKey = key, OccurredAt = now,
                DataJson = JsonSerializer.Serialize(new { previousVersion = priorVersion, package.Version,
                    packageVersionId = package.Id, retainedAssignmentRevision = item.WorkItem!.AssignmentRevision }, JsonOptions) });
        }
    }

    // Legacy report readers returned the same untyped error for safe fixture arguments
    // on an already-resolved finding and malformed input. An updated developer must
    // revalidate the retained candidate. Never turn this diagnostic into acceptance.
    private static Shared.WorkExecutionOutcomeV1? LegacyFixtureReport(WorkStageExecution stage, WorkExecutionAttempt last)
    {
        if (stage is not { StageKey: "specialist-execution" or "development", Status: WorkStageExecutionStatus.Blocked,
                StageType: WorkOrchestrationStageType.AgentExecution, LastError: { } message,
                ItemExecution: { Status: WorkItemExecutionStatus.Blocked, WorkItem: { Status: WorkTaskStatus.Blocked,
                    ArchivedAt: null, WaitingOnOrganizationUserId: null, WaitingDependencyJson: null } task } item } ||
            task.BlockReason != message || item.BlockedReason != message ||
            !System.Text.RegularExpressions.Regex.IsMatch(message,
                @"\AR[0-9]+\.[0-9]+: supply one regressionCommand and literal fixtureArguments without a second command\.\z") ||
            WorkOrchestrationService.ReadCompletedOutcome(stage) is not { Disposition: "Blocked", OutcomeCode: "blocked" } stop ||
            stop.AttemptId != last.Id || stop.StageExecutionId != stage.Id || stop.Summary != message || !CheckpointStop(stop)) return null;
        return stop;
    }

    private async Task<bool> CanResumeFixtureReportAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, Shared.WorkExecutionOutcomeV1 stop, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        var ticket = item.WorkItem!;
        try
        {
            if (RetryAttemptCount(stage) >= policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts ||
                ticket.SprintId != run.SprintId || ticket.BoardId != run.BoardId || ticket.OrganizationId != run.OrganizationId ||
                JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(ticket.DeliverySpecificationJson ?? "null", JsonOptions)
                    is not { DeliveryKind: "Code", DeliveryPlanId: not null } delivery ||
                await ReadReviewAssignmentAsync(run, item, stage, stop, delivery, ct) is not { } prior ||
                prior.OrganizationUserId != stage.OrganizationUserId ||
                !await CurrentRepositoryAssignmentAsync(run, prior, stage.AgentInstallationId!.Value, delivery.RepositoryId, ct) ||
                !await db.WorkItemStageAssignments.AnyAsync(a => a.WorkItemId == ticket.Id && a.StageKey == stage.StageKey &&
                    a.AgentInstallationId == stage.AgentInstallationId && a.OrganizationUserId == stage.OrganizationUserId, ct)) return false;
            var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, ticket, ct);
            return plan.WorkstreamId == prior.WorkstreamId && plan.ScopeRevision == prior.ScopeRevision &&
                (await CorrectionDirectionAsync(run, stage, plan.WorkstreamId, delivery, ct)).Current;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or UnauthorizedAccessException or
                                    System.Security.Cryptography.CryptographicException) { return false; }
    }

    private static WorkItemExecution ResumeBlockedStage(WorkSprintExecution execution, WorkStageExecution stage, DateTimeOffset now)
    {
        stage.Status = WorkStageExecutionStatus.Pending; stage.LastError = null; stage.RetryAt = now; stage.UpdatedAt = now;
        var item = stage.ItemExecution!;
        item.Status = WorkItemExecutionStatus.Pending; item.BlockedReason = null; item.UpdatedAt = now;
        item.WorkItem!.Status = WorkTaskStatus.Ready; item.WorkItem.BlockReason = null;
        item.WorkItem.ClaimEventId = null; item.WorkItem.ClaimExpiresAt = null;
        item.WorkItem.WaitingReason = null; item.WorkItem.WaitingDependencyJson = null; item.WorkItem.NextReviewAt = null; item.WorkItem.WaitingOnOrganizationUserId = null;
        item.WorkItem.UpdatedAt = now; item.WorkItem.Revision++;
        execution.UpdatedAt = now; execution.Revision++;
        return item;
    }

    private static string? LegacyQaImageFailure(WorkStageExecution stage, WorkExecutionAttempt attempt)
    {
        const string prefix = "C-Sweet QA report validation exhausted three corrections. No QA verdict was accepted. Escalate this report-processing issue to management for code correction. The exact web build failed browser checks. Browser error: HTTP 404: ";
        const string suffix = "; Browser error: Failed to load resource: the server responded with a status of 404 (Not Found). Report the unresolved evidence in a nonpassing QA report.";
        if (stage.StageKey != "quality" || stage.StageType != WorkOrchestrationStageType.AgentExecution ||
            stage.LastError is not { } error || !error.StartsWith(prefix, StringComparison.Ordinal) ||
            !error.EndsWith(suffix, StringComparison.Ordinal) || attempt.ResultJson is null) return null;
        var url = error[prefix.Length..^suffix.Length];
        if (!System.Text.RegularExpressions.Regex.IsMatch(url, @"\Ahttp://127\.0\.0\.1:[0-9]{1,5}/[A-Za-z0-9_-]{1,80}\.png\z") ||
            !Uri.TryCreate(url, UriKind.Absolute, out _)) return null;
        try
        {
            var outcome = JsonSerializer.Deserialize<Shared.WorkExecutionOutcomeV1>(attempt.ResultJson, JsonOptions);
            return outcome is { Disposition: Shared.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } &&
                outcome.StageExecutionId == stage.Id && outcome.AttemptId == attempt.Id && outcome.Summary == error &&
                outcome.Diagnostics is [var diagnostic] && diagnostic == error &&
                outcome.Output.ValueKind == JsonValueKind.Object && outcome.Output.TryGetProperty("qaProcessingError", out var e) &&
                e.ValueKind == JsonValueKind.String && e.GetString() == error ? url : null;
        }
        catch (JsonException) { return null; }
    }

    // Historical QA emitted no structured recovery code. Require its own retained script and
    // bound receipt before scheduling a new attempt. The executor still rechecks the build and verdict.
    private static bool OwnsFailedImage(string json, string key, string prefix, string url)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("schemaId").GetString() != BuiltInProfiles.Repairs.ImageFixture.ReceiptSchema) return false;
            var s = root.GetProperty("payload"); var r = s.GetProperty("Report");
            var script = s.GetProperty("Script").GetString()!;
            var path = System.Text.RegularExpressions.Regex.Escape(new Uri(url).AbsolutePath);
            var checks = r.GetProperty("Checks").EnumerateArray().ToArray();
            return key == prefix + s.GetProperty("Identity").GetString() + ":local" && s.GetProperty("Complete").GetBoolean() &&
                !r.GetProperty("Passed").GetBoolean() && r.GetProperty("ScriptError").ValueKind == JsonValueKind.Null &&
                r.GetProperty("BuildSha256").GetString() == s.GetProperty("BuildSha256").GetString() &&
                r.GetProperty("SourceCommitSha").GetString() == s.GetProperty("Commit").GetString() &&
                r.GetProperty("ScriptSha256").GetString() == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script))) &&
                r.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()).SequenceEqual([
                    "HTTP 404: " + url, "Failed to load resource: the server responded with a status of 404 (Not Found)"]) &&
                checks.All(c => c.GetProperty("Satisfied").GetBoolean() && c.GetProperty("Kind").GetString() == "assertion") &&
                checks.Any(c => c.GetProperty("Evidence").GetString()?.Contains(url, StringComparison.Ordinal) == true) &&
                System.Text.RegularExpressions.Regex.IsMatch(script,
                    """\b(?:const|let)\s+(?<img>[A-Za-z_$][A-Za-z0-9_$]*)\s*=\s*document\.createElement\(\s*['"]img['"]\s*\)\s*;\s*\k<img>\.src\s*=\s*(?<q>['"])""" + path + @"\k<q>");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return false; }
    }
}
