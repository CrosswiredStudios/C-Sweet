using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

// An uncorrelated SDK decision action can still be traced to its exact failed attempt.
// Neither the follow-up's title nor a manager's own file permissions identify the failure.
internal sealed record DocumentReadInvestigation(Guid Decision, Guid Stage, Guid Attempt,
    Guid Document, Guid? Revision, Guid Worker, Guid? Recovery, Guid? VerifiedRead)
{
    public int AttemptsUsed { get; init; }
    public W.WorkOperationFacts Operation(Guid org) => new(Stage,
        MutationContent.Digest(new { org, Stage, Attempt, Document }),
        MutationContent.Digest(new { org, Document, Revision }),
        VerifiedRead.HasValue ? W.WorkOperationFacts.Confirmed :
            Recovery.HasValue ? W.WorkOperationFacts.Waiting : W.WorkOperationFacts.Stopped,
        Recovery, VerifiedRead, AttemptsUsed, null, null);

    private sealed record RecoveryData(Guid Artifact, Guid Revision, Guid User, Guid Installation, string Action);
    private sealed record ReadData(Guid RevisionId);

    internal static async Task<DocumentReadInvestigation?> FindAsync(CSweetDbContext db, WorkTask task,
        Guid? observer, CancellationToken ct)
    {
        if (await RequirementInvestigation.SourceAsync(db, task, observer, ct) is not { } source) return null;
        return await ReadAsync(db, task, source, observer, ct);
    }

    internal static async Task<DocumentReadInvestigation?> ReadAsync(CSweetDbContext db, WorkTask task,
        RequirementInvestigation source, Guid? observer, CancellationToken ct)
    {
        if (source.Sprint is not Guid sprint) return null;
        var org = task.OrganizationId;
        var (decision, board, ticket, _, stopped) = source;
        try
        {
            var receipt = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                e.OrganizationId == org && e.BoardId == board && e.EventType == WorkOrchestrator.AuthorSourceRecovery &&
                e.StageExecutionId == stopped.StageExecutionId && e.AttemptId == stopped.AttemptId && e.OccurredAt >= task.UpdatedAt, ct);
            if (receipt == null && observer == null) return null;
            var stage = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts).SingleOrDefaultAsync(s =>
                s.Id == stopped.StageExecutionId && s.ItemExecution!.WorkItemId == ticket &&
                s.ItemExecution.SprintExecution!.OrganizationId == org && s.ItemExecution.SprintExecution.BoardId == board &&
                s.ItemExecution.SprintExecution.SprintId == sprint, ct);
            if (stage?.Attempts.SingleOrDefault(a => a.Id == stopped.AttemptId) is not { } original ||
                stage.OrganizationUserId is not Guid worker || stage.AgentInstallationId is not Guid executor) return null;
            if (receipt == null)
            {
                // A current denial can be explained without a recovery. Only repeat the document
                // ID already in the decision, confirmed by both the failed stage and the broker.
                if (stage.Status != WorkStageExecutionStatus.Blocked ||
                    WorkOrchestrationService.ReadCompletedOutcome(stage) is not { Disposition: "Blocked" } actual ||
                    actual.AttemptId != original.Id || actual.Summary != stopped.Summary ||
                    !stopped.Summary.Contains("artifact.read", StringComparison.Ordinal) ||
                    await WorkOrchestrator.DeniedReadAsync(db, org, executor, worker, original, true, ct) is not { EntityId: Guid document } ||
                    !stopped.Summary.Contains(document.ToString("D"), StringComparison.OrdinalIgnoreCase)) return null;
                return new(decision, stage.Id, original.Id, document, null, worker, null, null)
                    { AttemptsUsed = WorkOrchestrator.RetryAttemptCount(stage) };
            }
            if (stopped.Summary != WorkOrchestrator.LegacyDocumentDenial || stage.ItemExecutionId != receipt.ItemExecutionId ||
                JsonSerializer.Deserialize<RecoveryData>(receipt.DataJson, JsonSerializerOptions.Web) is not { Action: "artifact.read" } recovered ||
                recovered.Installation != executor || recovered.User != worker) return null;
            Guid? verified = null;
            // Dispatch and lease alone prove nothing. Require an accepted result and the
            // corresponding broker read of this revision inside the successor attempt.
            if (stage.Status == WorkStageExecutionStatus.Completed &&
                WorkOrchestrationService.ReadCompletedOutcome(stage) is { Disposition: "Completed" } success &&
                stage.Attempts.Single(a => a.Id == success.AttemptId) is { StartedAt: { } start, CompletedAt: { } end } next &&
                next.Attempt > original.Attempt && start >= receipt.OccurredAt)
            {
                var reads = await db.AuditEvents.AsNoTracking().Where(e => e.OrganizationId == org &&
                    e.IdentityVerified && e.EntityType == "Artifact" && e.EventType == "artifact.read" &&
                    e.Outcome == "Completed" && e.EntityId == recovered.Artifact &&
                    e.ActorInstallationId == recovered.Installation && e.ActorOrganizationUserId == recovered.User &&
                    e.OccurredAt >= start && e.OccurredAt <= end).OrderBy(e => e.OccurredAt)
                    .Select(e => new { e.Id, e.MetadataJson }).Take(32).ToListAsync(ct);
                verified = reads.FirstOrDefault(r => r.MetadataJson is { } metadata &&
                    JsonSerializer.Deserialize<ReadData>(metadata, JsonSerializerOptions.Web)?.RevisionId == recovered.Revision)?.Id;
            }
            return new(decision, stage.Id, original.Id, recovered.Artifact, recovered.Revision, recovered.User, receipt.Id, verified)
                { AttemptsUsed = WorkOrchestrator.RetryAttemptCount(stage) };
        }
        catch (JsonException) { return null; }
    }
}

public sealed partial class WorkItemMutationEngine
{
    internal async Task ReconcileRequirementInvestigationsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await db.CoreWorkTasks.Include(t => t.Board).ThenInclude(b => b!.Columns)
            .Where(t => t.Status == WorkTaskStatus.Blocked && t.ArchivedAt == null && t.IsExecutable &&
                t.Board!.Kind == WorkBoardKind.Personal && t.Board.OwnerOrganizationUserId == t.AssignedEmployeeId &&
                t.AssignedEmployeeId == t.CreatedByOrganizationUserId && t.CorrelationId == null &&
                t.CreationIdempotencyKey != null && t.CreationIdempotencyKey.StartsWith("requirement-action:v1:") &&
                t.PersonalWorkContextJson != null && t.BlockReason != null &&
                t.BlockReason.EndsWith("personal commitment has no supported authoritative correlation."))
            .ToListAsync(ct);
        foreach (var task in candidates)
        {
            if (await RequirementInvestigation.SourceAsync(db, task, null, ct) is not { } source) continue;
            var stage = source.Stopped.StageExecutionId;
            (Guid Receipt, string Action, string Summary, object Proof) resolved;
            if (await source.VerifiedRetestAsync(db, task, ct) is Guid passed)
                resolved = (passed, "quality.passed", $"Superseded by independent QA attempt {passed:D} on the original commit.",
                    new { source.Decision, source.Ticket, source.Stopped.AttemptId, passed });
            else if (await DocumentReadInvestigation.ReadAsync(db, task, source, null, ct) is
                { VerifiedRead: not null, Recovery: Guid recovery, Revision: not null } proof)
                resolved = (recovery, "artifact.read", $"Superseded by verified artifact.read on document {proof.Document:D}, revision {proof.Revision:D}.", proof);
            else continue;
            // Retire only the unroutable investigation. The manager's existing review
            // wakes through WakeResolvedManagerReviewsAsync and closes its own receipt.
            task.Status = WorkTaskStatus.Cancelled;
            task.BoardColumnId = ColumnForStatus(task.Board!, task.Status).Id;
            task.ResultSummary = resolved.Summary;
            task.BlockReason = null;
            task.Revision++;
            task.UpdatedAt = now;
            db.WorkItemActivities.Add(new() { Id = Guid.NewGuid(), OrganizationId = task.OrganizationId,
                BoardId = task.BoardId!.Value, WorkItemId = task.Id, EventType = "work.investigation.superseded",
                ActorKind = GrantSubjectKind.AutomationIdentity, ActorSubjectId = stage, ActorDisplayName = "C-Sweet",
                Action = resolved.Action, IdempotencyKey = $"investigation-superseded:{task.Id:N}:{resolved.Receipt:N}",
                OccurredAt = now, DataJson = JsonSerializer.Serialize(resolved.Proof, JsonOptions) });
        }
    }
}
