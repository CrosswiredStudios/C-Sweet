using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // The document API takes a document ID. Never choose between conflicting revision pins.
    public static async Task<Guid?> AssignedPrerequisiteAsync(CSweetDbContext db, Guid org, Guid user,
        Guid installation, Guid artifact, DateTimeOffset now, CancellationToken ct, Guid? runtimeId = null)
    {
        var assignments = await db.WorkStageExecutions.AsNoTracking()
            .Include(s => s.ItemExecution)!.ThenInclude(i => i!.SprintExecution)
            .Include(s => s.ItemExecution)!.ThenInclude(i => i!.WorkItem)!.ThenInclude(t => t!.Dependencies)
            .Where(s => (s.StageKey == "quality" || s.StageKey == "specialist-execution" || s.StageKey == "development") &&
                s.StageType == WorkOrchestrationStageType.AgentExecution &&
                s.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation &&
                s.AgentInstallationId == installation && s.OrganizationUserId == user &&
                s.Status == WorkStageExecutionStatus.Running && s.ItemExecution!.CurrentStageKey == s.StageKey &&
                s.ItemExecution.Traversal == s.Traversal && s.ItemExecution.Status == WorkItemExecutionStatus.Running &&
                s.ItemExecution.SprintExecution!.OrganizationId == org &&
                s.ItemExecution.SprintExecution.Status == WorkSprintExecutionStatus.Active &&
                s.Attempts.Any(a => a.Status == WorkExecutionAttemptStatus.Running &&
                    a.AgentWorkItem!.Status == AgentWorkStatus.Leased && a.AgentWorkItem.AgentInstallationId == installation &&
                    a.AgentWorkItem.OrganizationId == org.ToString() && a.AgentWorkItem.SourceType == "WorkStageExecution" &&
                    a.AgentWorkItem.SourceId == s.Id.ToString() && a.AgentWorkItem.DeadlineAt > now &&
                    a.AgentWorkItem.Attempts.Any(lease => lease.FinishedAt == null && lease.LeaseExpiresAt > now &&
                        lease.Attempt == a.AgentWorkItem.AttemptCount &&
                        (s.StageKey == "quality" || runtimeId.HasValue && lease.RuntimeInstanceId == runtimeId))))
            .ToListAsync(ct);
        Guid? pin = null;
        foreach (var stage in assignments)
        {
            var item = stage.ItemExecution!;
            var revision = await PrerequisitePinAsync(db, item.SprintExecution!, stage, artifact, ct);
            if (!revision.HasValue) continue;
            if (pin.HasValue && pin != revision) return null;
            pin = revision;
        }
        return pin;
    }

    private static async Task<Guid?> PrerequisitePinAsync(CSweetDbContext db, WorkSprintExecution run,
        WorkStageExecution stage, Guid artifact, CancellationToken ct)
    {
        var item = stage.ItemExecution!;
        if (item.WorkItem is not { ArchivedAt: null } task || task.OrganizationId != run.OrganizationId ||
            task.BoardId != run.BoardId || task.DeliverySpecificationJson is null) return null;
        try
        {
            if (JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(task.DeliverySpecificationJson, JsonOptions)
                is not { DeliveryKind: "Artifact", DeliveryPlanId: not null }) return null;
            var (plan, _) = await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
            var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(b => b.Id == run.BoardId &&
                b.OrganizationId == run.OrganizationId && b.ArchivedAt == null, ct);
            if (board is null || board.WorkstreamId != plan.WorkstreamId) return null;
            if (stage.StageKey != "quality" &&
                (!await db.WorkItemStageAssignments.AnyAsync(a => a.OrganizationId == run.OrganizationId &&
                    a.BoardId == run.BoardId && a.WorkItemId == task.Id && a.StageKey == stage.StageKey &&
                    a.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation &&
                    a.AgentInstallationId == stage.AgentInstallationId && a.OrganizationUserId == stage.OrganizationUserId, ct) ||
                 !await db.ProjectParticipants.AnyAsync(p => p.OrganizationId == run.OrganizationId && p.WorkstreamId == plan.WorkstreamId &&
                    p.OrganizationUserId == stage.OrganizationUserId && p.RemovedAt == null, ct))) return null;
            var planning = JsonSerializer.Deserialize<Shared.WorkItemPlanningSpecification>(task.PlanningSpecificationJson ?? "null", JsonOptions);
            var evidence = await ReadPrerequisitesAsync(db, board, planning,
                task.Dependencies.Select(d => d.DependsOnWorkItemId).Distinct().Order().ToArray(), false, ct);
            Guid? pin = null;
            foreach (var source in evidence.Where(e => e.Kind is "artifact-revision" or "dependency-document.v1"))
            {
                if (!Shared.WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(source.Value), out var reference) ||
                    reference.ArtifactId != artifact) continue;
                if (pin.HasValue && pin != reference.RevisionId) return null;
                var content = await db.ArtifactRevisions.AsNoTracking().Where(r => r.Id == reference.RevisionId &&
                    r.OrganizationId == run.OrganizationId && r.ArtifactId == artifact &&
                    r.Artifact!.OrganizationId == run.OrganizationId && r.Artifact.ArchivedAt == null &&
                    (r.Artifact.WorkstreamId == null || r.Artifact.WorkstreamId == board.WorkstreamId) &&
                    (r.Artifact.TeamId == null || r.Artifact.TeamId == board.TeamId))
                    .Select(r => r.Content).SingleOrDefaultAsync(ct);
                if (content is null || !string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))),
                    reference.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
                pin = reference.RevisionId;
            }
            return pin;
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
    }

    private static bool IsReadDenial(string? metadata)
    {
        if (metadata is null) return false;
        try
        {
            using var data = JsonDocument.Parse(metadata);
            return data.RootElement.ValueKind == JsonValueKind.Object &&
                data.RootElement.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String &&
                action.ValueEquals("artifact.read");
        }
        catch (JsonException) { return false; }
    }

    internal const string LegacyDocumentDenial =
        """{"code":"Denied","message":"The agent has no grant for this action on this exact document."}""";
    internal const string AuthorSourceRecovery = "stage.author-source.recovery";

    internal static async Task<AuditEvent?> DeniedReadAsync(CSweetDbContext db, Guid org, Guid installation,
        Guid user, WorkExecutionAttempt attempt, bool author, CancellationToken ct)
    {
        if (attempt.StartedAt is not { } start || attempt.CompletedAt is not { } end) return null;
        var denials = await db.AuditEvents.AsNoTracking().Where(e => e.OrganizationId == org &&
            e.EventType == "artifact.access.denied" && e.Outcome == "Denied" && e.EntityType == "Artifact" &&
            e.ActorInstallationId == installation && e.ActorOrganizationUserId == user &&
            e.OccurredAt >= start && e.OccurredAt <= end)
            .OrderByDescending(e => e.OccurredAt).Take(author ? 2 : 1).ToListAsync(ct);
        // A generic author failure cannot distinguish multiple denials within the lease.
        return denials is [{ EntityId: not null } denial] && (!author || denial.IdentityVerified) &&
            IsReadDenial(denial.MetadataJson) ? denial : null;
    }

    // The old author result lost both the operation and target. Require its exact empty
    // failure shape, the original lease AND the dispatched input before reopening it.
    private async Task<bool> MatchesAuthorReadAsync(WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt last, AuditEvent denial, Guid artifact, Guid revision, CancellationToken ct)
    {
        if (last.AgentWorkItemId is not Guid workId || stage.ItemExecution?.WorkItem is not { } ticket ||
            ticket.SprintId != run.SprintId || ticket.WaitingDependencyJson != null || ticket.WaitingOnOrganizationUserId != null ||
            !await db.CoreOrganizationUsers.AnyAsync(u => u.Id == stage.OrganizationUserId && u.OrganizationId == run.OrganizationId &&
                u.AgentInstallationId == stage.AgentInstallationId && u.EmployeeType == EmployeeType.Agent && u.IsActive && u.ArchivedAt == null, ct))
            return false;
        var work = await db.AgentWorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == workId &&
            w.OrganizationId == run.OrganizationId.ToString() && w.AgentInstallationId == stage.AgentInstallationId &&
            w.SourceType == "WorkStageExecution" && w.SourceId == stage.Id.ToString() &&
            w.Name == Shared.WorkManagementCapabilityNames.ExecutionRun && w.Status == AgentWorkStatus.Completed &&
            w.MemoryErasedAt == null && w.Attempts.Any(a => a.Attempt == w.AttemptCount && a.WorkSucceeded == true &&
                a.ClaimedAt <= denial.OccurredAt && a.FinishedAt >= denial.OccurredAt), ct);
        if (work is null) return false;
        try
        {
            var dispatched = inbox.ReadPayload(work).Deserialize<Shared.WorkExecutionAssignment>(JsonOptions);
            return dispatched is not null && dispatched.OrganizationId == run.OrganizationId && dispatched.BoardId == run.BoardId &&
                dispatched.SprintExecutionId == run.Id && dispatched.ItemId == ticket.Id && dispatched.StageExecutionId == stage.Id &&
                dispatched.AttemptId == last.Id && dispatched.Traversal == stage.Traversal && dispatched.StageKey == stage.StageKey &&
                dispatched.OrganizationUserId == stage.OrganizationUserId && dispatched.AgentInstallationId == stage.AgentInstallationId &&
                dispatched.AssignmentRevision == ticket.AssignmentRevision && dispatched.PlanningRevision == ticket.PlanningRevision &&
                dispatched.Evidence?.Any(e => e.Kind is "artifact-revision" or "dependency-document.v1" &&
                    Shared.WorkArtifactDelivery.TryRead(JsonSerializer.Deserialize<JsonElement>(e.Value), out var pin) &&
                    pin.ArtifactId == artifact && pin.RevisionId == revision) == true;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    internal async Task RecoverReviewReadsAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked &&
                     i.CurrentStageKey is "quality" or "specialist-execution" or "development"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                OrganizationUserId: { } user, LastError: { } error } ||
                item.WorkItem is not { Status: WorkTaskStatus.Blocked } ticket || ticket.BlockReason != error ||
                item.BlockedReason != error ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                    { Disposition: Shared.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } outcome ||
                outcome.Summary != error || outcome.Output.ValueKind != JsonValueKind.Object ||
                (outcome.Diagnostics ?? []).Contains(AgentTicketFeedback.DecisionRequiredDiagnostic) ||
                RetryAttemptCount(stage) >= policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts) continue;
            var author = stage.StageKey != "quality";
            if (author)
            {
                if (error != LegacyDocumentDenial || outcome.Diagnostics is not [LegacyDocumentDenial] ||
                    outcome.Evidence is not [] || outcome.Output.EnumerateObject().Any()) continue;
            }
            else if (!error.Contains("platform.artifact.read.v1 (Denied)", StringComparison.Ordinal) ||
                !outcome.Output.TryGetProperty("qaProcessingError", out var reason) ||
                reason.ValueKind != JsonValueKind.String || !reason.ValueEquals(error)) continue;
            var key = author ? $"author-source-access:{stage.Id:N}" : $"review-source-access:{stage.Id:N}";
            if (db.WorkOrchestrationEvents.Local.Any(e => e.IdempotencyKey == key) ||
                await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct)) continue;

            // Only a broker denial during the retained attempt can justify a new dispatch.
            var last = stage.Attempts.Single(a => a.Id == outcome.AttemptId);
            var denied = await DeniedReadAsync(db, run.OrganizationId, installation, user, last, author, ct);
            if (denied?.EntityId is not Guid artifact ||
                await PrerequisitePinAsync(db, run, stage, artifact, ct) is not Guid revision ||
                author && !await MatchesAuthorReadAsync(run, stage, last, denied, artifact, revision, ct)) continue;
            ResumeBlockedStage(run, stage, now);
            if (author)
                await PublishDiscussionAsync(run, new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId, WorkItemId = ticket.Id,
                    AuthorKind = Domain.Security.GrantSubjectKind.AutomationIdentity, AuthorSubjectId = stage.Id,
                    AuthorDisplayName = "C-Sweet", CreatedAt = now, IdempotencyKey = key,
                    Body = $"The previous attempt was denied artifact.read on document {artifact:D}. " +
                        $"The assigned author can now read approved revision {revision:D} during execution. " +
                        "The original stage is eligible for a retry. No permanent document access was granted." }, last.Id, ct);
            db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
                AttemptId = last.Id, EventType = author ? AuthorSourceRecovery : "stage.review-source.recovery", IdempotencyKey = key, OccurredAt = now,
                DataJson = JsonSerializer.Serialize(new { artifact, revision, denial = denied.Id, action = "artifact.read", installation, user }, JsonOptions) });
        }
    }
}
