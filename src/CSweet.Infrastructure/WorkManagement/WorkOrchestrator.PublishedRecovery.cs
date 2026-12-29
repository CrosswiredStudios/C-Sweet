using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    private const string PublicationRecovery = "stage.publication.recovered";
    private sealed record PublishedRecovery(Guid AuditId, Guid PublicationId, Guid StateId, long StateRevision,
        W.WorkExecutionOutcomeV1 OriginalStop, W.WorkExecutionOutcomeV1 Submission);
    private sealed record CleanupAudit(CleanupGitWorkspaceRequest? Arguments, JsonElement Result);
    private sealed record Candidate(Guid RepositoryId, string SourceBranch, string CommitSha, string? PullRequestUrl,
        string Summary, JsonElement Validations, bool ResubmitsIntegratedCandidate);

    // Compatibility for workers whose final cleanup exception obscured a saved
    // submission. Neither a published branch alone nor a checkpoint is a submission.
    private async Task<PublishedRecovery?> PublishedBeforeCleanupAsync(WorkOrchestrationPolicyRevision policy,
        WorkStageExecution stage, WorkExecutionAttempt last, W.WorkExecutionOutcomeV1 stop,
        W.WorkItemDeliverySpecification delivery, BusyCall call, CancellationToken ct)
    {
        const string code = "code-published";
        var ticket = stage.ItemExecution!.WorkItem!;
        var installation = stage.AgentInstallationId!.Value;
        if (TaskIntegrationRework.Transition(policy, stage, code) is not { ToStageKey: "technical-review" } ||
            JsonSerializer.Deserialize<CleanupAudit>(call.Payload, JsonOptions) is not
                { Arguments: { RetainOnFailure: true } args, Result: { ValueKind: JsonValueKind.Object } result } ||
            args.AssignmentRevision != ticket.AssignmentRevision ||
            !result.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String ||
            !error.ValueEquals(call.Error) || !JsonElement.DeepEquals(result, JsonSerializer.Deserialize<JsonElement>(stop.Summary)) ||
            !await ProjectPipelines.GrantedAsync(db, installation, ticket.OrganizationId, GitWorkspaceCapabilities.Publish, ct) ||
            await IntegratedCandidateResubmission.CurrentPublicationAsync(db, ticket, ct) is not
                { Status: SourceControlPublicationStatus.AwaitingValidation, CommitSha: { Length: 40 } sha } publication ||
            publication.WorkspaceId != args.WorkspaceId || publication.RepositoryId != delivery.RepositoryId ||
            publication.TargetBranch != delivery.BaseBranch || publication.CreatedAt < call.ClaimedAt ||
            publication.CreatedAt > call.OccurredAt || !sha.All(Uri.IsHexDigit) ||
            !await db.SourceControlWorkspaces.AnyAsync(w => w.OrganizationId == ticket.OrganizationId &&
                w.Id == args.WorkspaceId && w.AgentInstallationId == installation && w.WorkItemId == ticket.Id &&
                w.RepositoryId == publication.RepositoryId && w.AssignmentRevision == ticket.AssignmentRevision &&
                w.Status == SourceControlWorkspaceStatus.Published && w.BaseCommitSha == sha &&
                w.BranchName == publication.TicketBranch, ct)) return null;

        var key = $"development/candidate/{ticket.Id:N}/{ticket.AssignmentRevision}";
        var state = await db.PluginOperationalStates.AsNoTracking().SingleOrDefaultAsync(s =>
            s.OrganizationId == ticket.OrganizationId && s.AgentInstallationId == installation &&
            s.Kind == "agent-operating-state" && s.ExternalKey == key, ct);
        if (state == null || state.UpdatedAt < publication.CreatedAt || state.UpdatedAt > call.OccurredAt ||
            JsonSerializer.Deserialize<AgentOperatingStateResponse>(state.PayloadJson, JsonOptions) is not
                { Status: "Active", SchemaId: "software-development.published-candidate.v1", SchemaVersion: 1,
                    SourceRevisions: { } revisions, Payload: { ValueKind: JsonValueKind.Object } output } saved ||
            saved.AttentionReviewId != last.Id || saved.DecisionFingerprint != sha || revisions.GetValueOrDefault("commit") != sha ||
            output.Deserialize<Candidate>(JsonOptions) is not { ResubmitsIntegratedCandidate: false } candidate ||
            candidate.RepositoryId != publication.RepositoryId || candidate.CommitSha != sha ||
            candidate.SourceBranch != publication.TicketBranch || candidate.PullRequestUrl != publication.PullRequestUrl ||
            string.IsNullOrWhiteSpace(candidate.Summary) || candidate.Validations.ValueKind != JsonValueKind.Array ||
            !JsonElement.DeepEquals(candidate.Validations, JsonSerializer.Deserialize<JsonElement>(publication.ValidationResultsJson)) ||
            candidate.Validations.Deserialize<GitValidationResult[]>(JsonOptions) is not { Length: > 0 } checks ||
            checks.Any(v => v == null || !v.Succeeded || v.ExitCode != 0 || string.IsNullOrWhiteSpace(v.Command)))
            return null;

        List<W.WorkExecutionEvidence> evidence = [new("commit", "Source commit", sha)];
        if (publication.PullRequestUrl is { } url) evidence.Add(new("pull-request", "Proposed change", url));
        var submission = new W.WorkExecutionOutcomeV1(stage.Id, last.Id, W.WorkExecutionDispositions.Completed,
            code, candidate.Summary, output, evidence, []);
        return ValidateOutcome(policy, stage, last, submission) == null
            ? new(call.Id, publication.Id, state.Id, state.Revision, stop, submission) : null;
    }
}
