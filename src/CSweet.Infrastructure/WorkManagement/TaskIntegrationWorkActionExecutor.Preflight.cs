using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.SourceControl;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class TaskIntegrationWorkActionExecutor
{
    private async Task<(WorkDeliveryPlan, SourceControlPublication, SourceControlRepository, WorkDeliveryBranchBinding)>
        RequireInputsAsync(WorkItemExecution execution, WorkStageExecution review, CancellationToken ct)
    {
        var item = execution.WorkItem!;
        var (plan, story) = await WorkDeliveryTaskAuthorization.RequireAsync(db, item, ct);
        if (story is null) throw new InvalidOperationException("Artifact tasks do not require Git integration.");
        var publication = await (from candidate in db.SourceControlPublications join workspace in db.SourceControlWorkspaces
            on candidate.WorkspaceId equals workspace.Id where candidate.OrganizationId == item.OrganizationId &&
            workspace.OrganizationId == item.OrganizationId && workspace.RepositoryId == candidate.RepositoryId &&
            workspace.WorkItemId == item.Id && workspace.AssignmentRevision == item.AssignmentRevision &&
            candidate.Status != SourceControlPublicationStatus.Superseded
            orderby candidate.CreatedAt descending select candidate).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Publish the exact task candidate before Technical Review.");
        if (publication.RepositoryId != story.RepositoryId || publication.TargetBranch != story.SourceBranch)
            throw new UnauthorizedAccessException("The publication targets a branch outside its story binding.");
        if (execution.Stages.Where(x => x.StageKey is "development" or "specialist-execution").Any(x =>
                x.OrganizationUserId.HasValue && x.OrganizationUserId == review.OrganizationUserId ||
                x.AgentInstallationId.HasValue && x.AgentInstallationId == review.AgentInstallationId))
            throw new InvalidOperationException("An author cannot approve their own integration.");
        var repository = await db.SourceControlRepositories.AsNoTracking().Include(x => x.Connection)
            .SingleAsync(x => x.Id == publication.RepositoryId && x.OrganizationId == item.OrganizationId, ct);
        if (repository.ArchivedAt.HasValue || repository.Status != SourceControlRepositoryStatus.Ready ||
            repository.Connection?.Status != SourceControlConnectionStatus.Connected)
            throw new InvalidOperationException("The assigned repository is unavailable.");
        if (!await db.TeamRepositoryPolicies.AnyAsync(x => x.OrganizationId == item.OrganizationId &&
                x.RepositoryId == repository.Id && x.DisabledAt == null &&
                db.WorkBoards.Any(b => b.Id == item.BoardId && b.TeamId == x.TeamId), ct))
            throw new UnauthorizedAccessException("The task team repository grant was revoked.");
        return (plan, publication, repository, new(repository.Id, WorkExecutionScopes.Task, item.Id,
            publication.TicketBranch, publication.TargetBranch));
    }

    internal sealed record CheckedPair(Guid PublicationId, string Source, string Target, ResolutionScope? Resolution);
    internal sealed record ResolutionScope(string Level, string Guidance, string[] Paths, string? SelectedSide = null,
        int? HunkCount = null);

    internal async Task<(CheckedPair? Clean, TrustedWorkActionResult? Conflict)> CheckReviewAsync(
        WorkStageExecution review, CheckedPair? previous, CancellationToken ct)
    {
        var execution = review.ItemExecution!;
        var (plan, publication, repository, binding) = await RequireInputsAsync(execution, review, ct);
        if (repository.Connection!.Provider != SourceControlProvider.InternalGit) return default;
        var key = $"task-integration:{publication.Id:N}";
        if (previous?.PublicationId == publication.Id && previous.Source == publication.CommitSha)
        {
            var current = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding,
                "inspect", key, previous.Source, previous.Target), ct);
            // Reuse a clean result only after an unambiguous read of both refs. A diagnostic
            // without an error string must not let a queued review bypass the merge check.
            if (current is { Error: null, ErrorCode: null, Promoted: false, CandidateCommitSha: null,
                    ReworkCommitSha: null, ConflictPaths.Count: 0 } &&
                current.SourceCommitSha == previous.Source && current.TargetCommitSha == previous.Target)
                return (previous, null);
        }
        var prior = PreviousConflict(review);
        var priorOutput = prior is null ? null : WorkReworkPolicy.CompletedOutcome(prior)?.Output;
        var basis = priorOutput is { ValueKind: JsonValueKind.Object } previousResult &&
            previousResult.TryGetProperty("reworkCommitSha", out var sha) && sha.ValueKind == JsonValueKind.String &&
            sha.GetString() is { Length: 40 } hash && hash.All(Uri.IsHexDigit) ? hash : null;
        var result = await host.DeliveryBranchAsync(WorkDeliveryService.Operation(plan, repository, binding,
            "preflight", key, publication.CommitSha) with { ReworkBaseSha = basis }, ct);
        // Preserve the reviewer's existing no-inference stale-publication return to the author.
        if (result.SourceCommitSha != publication.CommitSha && result.SourceCommitSha is { Length: 40 or 64 } moved &&
            moved.All(Uri.IsHexDigit) && result.ErrorCode is null && !result.Promoted && result.ConflictPaths.Count == 0)
            return default;
        if (result.ErrorCode == "integration_conflicts")
            return (null, await ConflictAsync(execution, publication, result, result.TargetCommitSha, true, ct));
        if (!result.Mergeable || result.Error is not null || result.Promoted || result.ErrorCode is not null ||
            result.SourceCommitSha != publication.CommitSha || result.CandidateCommitSha is not null || result.ReworkCommitSha is not null ||
            result.ConflictPaths is not { Count: 0 } || result.TargetCommitSha is not { Length: 40 or 64 } || !result.TargetCommitSha.All(Uri.IsHexDigit))
            throw new InvalidOperationException(result.Error ?? "GitHost could not verify this publication against its current target.");

        var resolution = prior is null ? null : AssessResolution(priorOutput, result, publication.ValidationResultsJson);
        return (new(publication.Id, publication.CommitSha, result.TargetCommitSha, resolution), null);
    }

    internal static WorkStageExecution? PreviousConflict(WorkStageExecution stage) =>
        stage.Traversal == 0 ? null : stage.ItemExecution!.Stages.SingleOrDefault(s => s.StageKey == "task-integration" &&
            s.PlatformAction == ActionName && s.Traversal == stage.Traversal - 1 &&
            s.LastOutcomeCode == "integration_conflicts" && s.Status == WorkStageExecutionStatus.Completed);

    internal static ResolutionScope AssessResolution(JsonElement? original, DeliveryBranchResult result, string validationJson)
    {
        var paths = original is { ValueKind: JsonValueKind.Object } data &&
            data.TryGetProperty("conflictPaths", out var files) && files.ValueKind == JsonValueKind.Array
            ? files.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
        ResolutionScope Full(string reason) => new("full",
            reason + " Compare the resolution with both inputs. Review interactions and test the affected behavior and regressions.", paths);
        if (paths.Length == 0 || !original!.Value.TryGetProperty("targetCommitSha", out var target) ||
            target.ValueKind != JsonValueKind.String || target.GetString() != result.TargetCommitSha)
            return Full("The original conflict no longer matches this target.");
        if (result.Resolution is not { SelectedSide: "source" or "target", HunkCount: > 0 } comparison ||
            !paths.ToHashSet(StringComparer.Ordinal).SetEquals(comparison.Paths))
            return Full("The resolution combines inputs, includes other edits or could not be verified as an unchanged choice.");
        if (!SuccessfulValidation(validationJson))
            return Full("The replacement lacks a complete set of passing validation results.");
        var selected = comparison.SelectedSide == "target" ? "Story" : "task";
        if (!comparison.RetainsBothAlternatives)
            return new("focused", $"The {selected} side was chosen verbatim. Check every discarded change against both requirements and run targeted tests for lost behavior.",
                paths, comparison.SelectedSide, comparison.HunkCount);
        return new("minimal", $"The {selected} choice retains both alternatives verbatim. Confirm intent and check smoke test evidence. No extra rewrite is indicated by the conflict alone.",
            paths, comparison.SelectedSide, comparison.HunkCount);
    }

    private static bool SuccessfulValidation(string validationJson)
    {
        try
        {
            var results = JsonSerializer.Deserialize<CSweet.Agent.SDK.GitValidationResult[]>(validationJson, JsonSerializerOptions.Web);
            return results is { Length: > 0 } && results.All(r => r is { Succeeded: true, ExitCode: 0 } && !string.IsNullOrWhiteSpace(r.Command));
        }
        catch (JsonException) { return false; }
    }

    private async Task<TrustedWorkActionResult> ConflictAsync(WorkItemExecution execution, SourceControlPublication publication,
        DeliveryBranchResult rework, string target, bool beforeReview, CancellationToken ct)
    {
        if (rework.SourceCommitSha != publication.CommitSha || rework.TargetCommitSha != target || rework.Promoted ||
            publication.CommitSha.Length is not (40 or 64) || target.Length is not (40 or 64) || !target.All(Uri.IsHexDigit) ||
            rework.ReworkCommitSha is not { Length: 40 } reworkSha || !reworkSha.All(Uri.IsHexDigit) ||
            rework.ConflictPaths.Count == 0 || rework.ErrorCode != "integration_conflicts" || rework.Error is not null)
            throw new InvalidOperationException(rework.Error ?? "The integration conflict workspace could not be prepared.");
        var item = execution.WorkItem!;
        var other = await (from receipt in db.WorkTaskIntegrationReceipts
            join ticket in db.CoreWorkTasks on receipt.WorkItemId equals ticket.Id
            where receipt.OrganizationId == item.OrganizationId && ticket.OrganizationId == item.OrganizationId &&
                ticket.BoardId == item.BoardId && receipt.RepositoryId == publication.RepositoryId &&
                receipt.CandidateCommitSha == target && receipt.Status == "Completed"
            select ticket.Identifier).FirstOrDefaultAsync(ct);
        var origins = rework.ConflictOrigins.Where(o => rework.ConflictPaths.Contains(o.Path, StringComparer.Ordinal) &&
            o.CommitSha is { Length: 40 } && o.CommitSha.All(Uri.IsHexDigit) && o.Side is "target" or "source" &&
            o.StartLine > 0 && o.LineCount > 0).Take(24).ToArray();
        var summary = (beforeReview ? "Conflict found before technical review" : "Conflict found at integration") +
            $" on revision {item.AssignmentRevision} ({publication.CommitSha[..8]} against {target[..8]}" +
            (other is null ? "). " : $", Story updated by {other}). ") +
            "The private workspace includes both inputs with conflict markers. " +
            "Preserve both requirements. Verify any discarded behavior and test interactions when combining edits. " +
            "Rerun validation and publish for fresh technical review and exact-commit QA. " +
            "Conflicting files include " + string.Join(", ", rework.ConflictPaths) + ".";
        return new(WorkExecutionDispositions.Completed, "integration_conflicts", summary.Length <= 4096 ? summary : summary[..4093] + "...",
            JsonSerializer.SerializeToElement(new { publicationId = publication.Id, repositoryId = publication.RepositoryId,
                sourceCommitSha = publication.CommitSha, targetCommitSha = target, reworkCommitSha = reworkSha,
                targetBranch = publication.TargetBranch, conflictPaths = rework.ConflictPaths,
                assignmentRevision = item.AssignmentRevision, beforeReview, targetTicket = other, origins }), []);
    }
}
