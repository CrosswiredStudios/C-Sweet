using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// Bind the additional input to a completed direct dependency. Its previous
// result establishes provenance only. Never reopen its task or grant a lease on it.
internal sealed record EarlierCheckout(Guid TaskId, RetainedCorrection Source, Guid OldRequest)
{
    internal const string Kind = "correction.checkout.v1";
    internal sealed record Reference(Guid Inventory, Guid Session);

    internal static Task<EarlierCheckout> RequireAsync(CSweetDbContext db, WorkTask task,
        Guid sprintExecution, RetainedCorrection current, Guid inventory, CancellationToken ct) =>
        RequireAsync(db, task, sprintExecution, current.Parent, "Paused", current.Candidate, current.Quality, current.Reviewer, inventory, ct);

    internal static async Task<EarlierCheckout> RequireAsync(CSweetDbContext db, WorkTask task, Guid sprintExecution,
        Guid parent, string status, WorkDeliveryCandidate candidate, Guid quality, Guid reviewer, Guid inventory, CancellationToken ct)
    {
        var spec = WorkDeliveryService.Decode<WorkItemDeliverySpecification>(task.DeliverySpecificationJson!);
        var record = await db.WorkItemComments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == inventory &&
            c.OrganizationId == task.OrganizationId && c.AuthorKind == GrantSubjectKind.AutomationIdentity &&
            c.Kind == RetainedCorrection.Kind && c.Revision == 1 && c.DeletedAt == null && c.EditedAt == null, ct);
        if (record == null || !spec.DependencyItemIds.Contains(record.WorkItemId))
            throw new UnauthorizedAccessException("An unmodified inventory from a declared dependency is required.");
        var item = await db.WorkItemExecutions.AsNoTracking().Include(i => i.WorkItem).Include(i => i.Stages)
            .ThenInclude(s => s.Attempts).SingleOrDefaultAsync(i => i.SprintExecutionId == sprintExecution &&
                i.WorkItemId == record.WorkItemId && i.Status == WorkItemExecutionStatus.Completed &&
                i.WorkItem!.OrganizationId == task.OrganizationId && i.WorkItem.BoardId == task.BoardId &&
                i.WorkItem.SprintId == task.SprintId && i.WorkItem.Status == WorkTaskStatus.Completed, ct);
        if (item?.WorkItem is not { } earlier || item.Stages.SingleOrDefault(s => s.StageKey == "quality" &&
            s.Traversal == item.Traversal && s.Status == WorkStageExecutionStatus.Completed &&
            s.LastOutcomeCode == "passed") is not { } stage ||
            WorkOrchestrationService.ReadCompletedOutcome(stage) is not { OutcomeCode: "passed" } pass ||
            pass.StageExecutionId != stage.Id ||
            pass.Evidence.Where(e => e.Kind == "qa-development-launch").ToArray() is not [var receipt] ||
            JsonSerializer.Deserialize<Launch>(receipt.Value, JsonSerializerOptions.Web) is not { Passed: true } launch ||
            launch.RequestId == Guid.Empty)
            throw new UnauthorizedAccessException("The earlier independent checkout is unavailable.");
        var data = await db.WorkOrchestrationEvents.AsNoTracking().Where(e => e.OrganizationId == task.OrganizationId &&
            e.BoardId == task.BoardId && e.ItemExecutionId == item.Id && e.StageExecutionId == stage.Id &&
            e.EventType == RetainedCorrection.Event).Select(e => e.DataJson).SingleOrDefaultAsync(ct);
        var successor = await db.WorkDeliveryPlans.AsNoTracking().SingleAsync(p => p.Id == parent &&
            p.OrganizationId == task.OrganizationId && p.Status == status, ct);
        if (data == null || WorkDeliveryService.Decode<RetainedVerification>(data) is not { } bound ||
            bound.Inventory != inventory || bound.Reviewer != stage.AgentInstallationId ||
            bound.Assignment != earlier.AssignmentRevision || bound.Planning != earlier.PlanningRevision ||
            await RetainedCorrection.FromSuccessorAsync(db, earlier, successor, ct) is not { } source ||
            source.Quality != bound.Reviewer || source.Quality != quality || source.Reviewer != reviewer ||
            source.Candidate.Repositories.Single().RepositoryId != spec.RepositoryId || source.Candidate.Digest != bound.Digest ||
            record.Body != source.Record || record.CausationId != source.Key(bound.Attempt) || record.ArtifactDigest != source.Lock ||
            launch.SourceCommitSha != source.Commit || launch.CandidateDigest != bound.Digest ||
            source.Commit == candidate.Repositories.Single().CandidateCommitSha || bound.Digest == candidate.Digest ||
            !spec.AcceptanceCriteria.Any(c => c.Contains(source.Commit, StringComparison.OrdinalIgnoreCase) &&
                c.Contains(bound.Digest, StringComparison.OrdinalIgnoreCase) && !c.Contains(candidate.Digest, StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException("The earlier original, approved inventory or qualification changed.");
        return new(earlier.Id, source, launch.RequestId);
    }

    internal sealed record Launch(Guid RequestId, string SourceCommitSha, string CandidateDigest, bool Passed,
        string LockSha256, string RestoredLockSha256, string[] Steps);

    internal bool Matches(WorkExecutionOutcomeV1 result, WorkDeliveryCandidate current, string currentLock)
    {
        Launch? Read(string kind, WorkDeliveryCandidate expected, string expectedLock)
        {
            if (result.Evidence.Where(e => e.Kind == kind).ToArray() is not [var evidence] ||
                JsonSerializer.Deserialize<Launch>(evidence.Value, JsonSerializerOptions.Web) is not { Passed: true, Steps.Length: 5 } run ||
                run.RequestId == Guid.Empty || run.RequestId == OldRequest || run.SourceCommitSha != expected.Repositories.Single().CandidateCommitSha ||
                run.CandidateDigest != expected.Digest || run.LockSha256 != expectedLock ||
                run.RestoredLockSha256 != expectedLock) return null;
            return run;
        }
        return Read("qa-prior-launch", Source.Candidate, Source.Lock) is { } first &&
            Read("qa-development-launch", current, currentLock) is { } last &&
            first.RequestId != last.RequestId && result.Output.TryGetProperty("validations", out var records) &&
            records.Deserialize<CSweet.Agent.SDK.GitValidationResult[]>(JsonSerializerOptions.Web) is [var a, var b] &&
            Valid(a, first) && Valid(b, last);

        static bool Valid(CSweet.Agent.SDK.GitValidationResult v, Launch r) =>
            v is { Succeeded: true, ExitCode: 0, DiagnosticExcerpt: { } text } &&
            text.StartsWith($"{r.RequestId:D} {r.SourceCommitSha} {r.CandidateDigest}\n", StringComparison.Ordinal) &&
            r.Steps.All(step => !string.IsNullOrWhiteSpace(step) && text.Contains(step, StringComparison.Ordinal));
    }
}
