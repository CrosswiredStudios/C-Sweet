using System.Text.Json;
using CSweet.Agent.SDK;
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
    private sealed record DecisionData(string Contract, SourceFacts? Facts);
    private sealed record SourceFacts(Guid BoardId, Guid WorkItemId, Guid StageId, W.WorkExecutionOutcomeV1? LatestOutcome);
    private sealed record RecoveryData(Guid Artifact, Guid Revision, Guid User, Guid Installation, string Action);
    private sealed record ReadData(Guid RevisionId);

    internal static async Task<DocumentReadInvestigation?> FindAsync(CSweetDbContext db, WorkTask task,
        Guid? observer, CancellationToken ct)
    {
        if (task is not { ArchivedAt: null, Status: WorkTaskStatus.Blocked, CorrelationId: null,
            AssignedEmployeeId: Guid owner, AssignedAgentInstallationId: Guid installation, PersonalWorkContextJson: { } json,
            SourceMessageId: null, SourceConversationId: null, ParentWorkTaskId: null, WaitingDependencyJson: null,
            ClaimEventId: null, RequiresApproval: false } || task.CreatedByOrganizationUserId != owner ||
            task.CreationIdempotencyKey?.StartsWith("requirement-action:v1:", StringComparison.Ordinal) != true)
            return null;
        try
        {
            if (JsonSerializer.Deserialize<W.PersonalTodoWorkContext>(json, JsonSerializerOptions.Web) is not
                { WorkstreamId: Guid project, BoardId: Guid board, WorkItemId: Guid ticket, DecisionId: Guid decision,
                  SprintId: Guid sprint, GateId: null, CoordinationSessionId: null, IssueId: null, IssueCommissionId: null } context)
                return null;
            var org = task.OrganizationId;
            var record = await db.WorkstreamDecisions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == decision &&
                d.OrganizationId == org && d.WorkstreamId == project && d.Status == W.DecisionStatuses.Decided &&
                d.SupersededByDecisionId == null && d.RequestedByOrganizationUserId == owner &&
                d.RequestedByInstallationId == installation && d.UpdatedAt <= task.CreatedAt, ct);
            if (record?.TypeDataJson is not { } data || record.DecidedByOrganizationUserId is not Guid manager ||
                (observer != null && observer != manager && observer != owner) ||
                JsonSerializer.Deserialize<DecisionData>(data, JsonSerializerOptions.Web) is not
                    { Contract: RequirementDecisions.Contract, Facts: { LatestOutcome: { Disposition: "Blocked", OutcomeCode: "blocked",
                        Summary: not null } stopped } facts } ||
                facts.BoardId != board || facts.WorkItemId != ticket || facts.StageId != stopped.StageExecutionId) return null;

            if (!await db.WorkBoards.AnyAsync(b => b.Id == board && b.OrganizationId == org && b.WorkstreamId == project &&
                    b.TeamId == context.TeamId && b.ManagerOrganizationUserId == owner && b.ArchivedAt == null, ct) ||
                !await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == owner && u.IsActive &&
                    u.ArchivedAt == null && u.AgentInstallationId == installation && u.ReportsToOrganizationUserId == manager, ct) ||
                !await db.CoreOrganizationUsers.AnyAsync(u => u.OrganizationId == org && u.Id == manager && u.IsActive &&
                    u.ArchivedAt == null && u.EmployeeType == EmployeeType.Agent, ct)) return null;

            var receipt = await db.WorkOrchestrationEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                e.OrganizationId == org && e.BoardId == board && e.EventType == WorkOrchestrator.AuthorSourceRecovery &&
                e.StageExecutionId == facts.StageId && e.AttemptId == stopped.AttemptId && e.OccurredAt >= task.UpdatedAt, ct);
            if (receipt == null && observer == null) return null;
            var stage = await db.WorkStageExecutions.AsNoTracking().Include(s => s.Attempts).SingleOrDefaultAsync(s =>
                s.Id == facts.StageId && s.ItemExecution!.WorkItemId == ticket &&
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
                return new(decision, stage.Id, original.Id, document, null, worker, null, null);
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
            return new(decision, stage.Id, original.Id, recovered.Artifact, recovered.Revision, recovered.User, receipt.Id, verified);
        }
        catch (JsonException) { return null; }
    }
}

public sealed partial class WorkItemMutationEngine
{
    internal async Task ReconcileDocumentInvestigationsAsync(DateTimeOffset now, CancellationToken ct)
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
            if (await DocumentReadInvestigation.FindAsync(db, task, null, ct) is not
                { VerifiedRead: not null, Recovery: not null, Revision: not null } proof) continue;
            // Retire only the unroutable investigation. The manager's existing review
            // wakes through WakeResolvedManagerReviewsAsync and closes its own receipt.
            task.Status = WorkTaskStatus.Cancelled;
            task.BoardColumnId = ColumnForStatus(task.Board!, task.Status).Id;
            task.ResultSummary = $"Superseded by verified artifact.read on document {proof.Document:D}, revision {proof.Revision:D}.";
            task.BlockReason = null;
            task.Revision++;
            task.UpdatedAt = now;
            db.WorkItemActivities.Add(new() { Id = Guid.NewGuid(), OrganizationId = task.OrganizationId,
                BoardId = task.BoardId!.Value, WorkItemId = task.Id, EventType = "work.investigation.superseded",
                ActorKind = GrantSubjectKind.AutomationIdentity, ActorSubjectId = proof.Stage, ActorDisplayName = "C-Sweet",
                Action = "artifact.read", IdempotencyKey = $"investigation-superseded:{task.Id:N}:{proof.Recovery:N}",
                OccurredAt = now, DataJson = JsonSerializer.Serialize(proof, JsonOptions) });
        }
    }
}
