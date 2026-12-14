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
        Guid installation, Guid artifact, DateTimeOffset now, CancellationToken ct)
    {
        var reviews = await db.WorkStageExecutions.AsNoTracking()
            .Include(s => s.ItemExecution)!.ThenInclude(i => i!.SprintExecution)
            .Include(s => s.ItemExecution)!.ThenInclude(i => i!.WorkItem)!.ThenInclude(t => t!.Dependencies)
            .Where(s => s.StageKey == "quality" && s.StageType == WorkOrchestrationStageType.AgentExecution &&
                s.PrincipalKind == WorkOrchestrationPrincipalKind.AgentInstallation &&
                s.AgentInstallationId == installation && s.OrganizationUserId == user &&
                s.Status == WorkStageExecutionStatus.Running && s.ItemExecution!.CurrentStageKey == s.StageKey &&
                s.ItemExecution.Traversal == s.Traversal && s.ItemExecution.Status == WorkItemExecutionStatus.Running &&
                s.ItemExecution.SprintExecution!.OrganizationId == org &&
                s.ItemExecution.SprintExecution.Status == WorkSprintExecutionStatus.Active &&
                s.Attempts.Any(a => a.Status == WorkExecutionAttemptStatus.Running &&
                    a.AgentWorkItem!.Status == AgentWorkStatus.Leased && a.AgentWorkItem.AgentInstallationId == installation &&
                    a.AgentWorkItem.OrganizationId == org.ToString() && a.AgentWorkItem.SourceType == "WorkStageExecution" &&
                    a.AgentWorkItem.Attempts.Any(lease => lease.FinishedAt == null && lease.LeaseExpiresAt > now)))
            .ToListAsync(ct);
        Guid? pin = null;
        foreach (var review in reviews)
        {
            var item = review.ItemExecution!;
            var revision = await ReviewPinAsync(db, item.SprintExecution!, item, artifact, ct);
            if (!revision.HasValue) continue;
            if (pin.HasValue && pin != revision) return null;
            pin = revision;
        }
        return pin;
    }

    private static async Task<Guid?> ReviewPinAsync(CSweetDbContext db, WorkSprintExecution run,
        WorkItemExecution item, Guid artifact, CancellationToken ct)
    {
        if (item.WorkItem is not { ArchivedAt: null } task || task.OrganizationId != run.OrganizationId ||
            task.BoardId != run.BoardId || task.DeliverySpecificationJson is null) return null;
        try
        {
            if (JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(task.DeliverySpecificationJson, JsonOptions)
                is not { DeliveryKind: "Artifact", DeliveryPlanId: not null }) return null;
            await WorkDeliveryTaskAuthorization.RequireAsync(db, task, ct);
            var board = await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(b => b.Id == run.BoardId &&
                b.OrganizationId == run.OrganizationId && b.ArchivedAt == null, ct);
            if (board is null) return null;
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
                    r.Artifact!.OrganizationId == run.OrganizationId && r.Artifact.ArchivedAt == null)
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

    internal async Task RecoverReviewReadsAsync(WorkSprintExecution run, WorkOrchestrationPolicyRevision policy,
        DateTimeOffset now, CancellationToken ct)
    {
        if (run.Status != WorkSprintExecutionStatus.Active) return;
        foreach (var item in run.Items.Where(i => i.Status == WorkItemExecutionStatus.Blocked && i.CurrentStageKey == "quality"))
        {
            var stage = WorkOrchestrationBoardState.CurrentStage(item);
            if (stage is not { Status: WorkStageExecutionStatus.Blocked, StageType: WorkOrchestrationStageType.AgentExecution,
                PrincipalKind: WorkOrchestrationPrincipalKind.AgentInstallation, AgentInstallationId: { } installation,
                OrganizationUserId: { } user, LastError: { } error } ||
                item.WorkItem is not { Status: WorkTaskStatus.Blocked } ticket || ticket.BlockReason != error ||
                item.BlockedReason != error || !error.Contains("platform.artifact.read.v1 (Denied)", StringComparison.Ordinal) ||
                WorkOrchestrationService.ReadCompletedOutcome(stage) is not
                    { Disposition: Shared.WorkExecutionDispositions.Blocked, OutcomeCode: "blocked" } outcome ||
                outcome.Summary != error || outcome.Output.ValueKind != JsonValueKind.Object ||
                !outcome.Output.TryGetProperty("qaProcessingError", out var reason) || reason.ValueKind != JsonValueKind.String || !reason.ValueEquals(error) ||
                (outcome.Diagnostics ?? []).Contains(AgentTicketFeedback.DecisionRequiredDiagnostic) ||
                RetryAttemptCount(stage) >= policy.Stages.Single(s => s.Key == stage.StageKey).MaximumAttempts) continue;
            var key = $"review-source-access:{stage.Id:N}";
            if (db.WorkOrchestrationEvents.Local.Any(e => e.IdempotencyKey == key) ||
                await db.WorkOrchestrationEvents.AnyAsync(e => e.OrganizationId == run.OrganizationId && e.IdempotencyKey == key, ct)) continue;

            // Only a broker denial during the retained attempt can justify a new dispatch.
            var last = stage.Attempts.Single(a => a.Id == outcome.AttemptId);
            if (last.StartedAt is not { } start || last.CompletedAt is not { } end) continue;
            var denied = await db.AuditEvents.AsNoTracking().Where(e => e.OrganizationId == run.OrganizationId &&
                e.EventType == "artifact.access.denied" && e.Outcome == "Denied" && e.EntityType == "Artifact" &&
                e.ActorInstallationId == installation && e.ActorOrganizationUserId == user &&
                e.OccurredAt >= start && e.OccurredAt <= end)
                .OrderByDescending(e => e.OccurredAt).FirstOrDefaultAsync(ct);
            if (denied?.EntityId is not Guid artifact || !IsReadDenial(denied.MetadataJson) ||
                await ReviewPinAsync(db, run, item, artifact, ct) is not Guid revision) continue;
            ResumeBlockedStage(run, stage, now);
            db.WorkOrchestrationEvents.Add(new() { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                BoardId = run.BoardId, SprintExecutionId = run.Id, ItemExecutionId = item.Id, StageExecutionId = stage.Id,
                AttemptId = last.Id, EventType = "stage.review-source.recovery", IdempotencyKey = key, OccurredAt = now,
                DataJson = JsonSerializer.Serialize(new { artifact, revision, denial = denied.Id }, JsonOptions) });
        }
    }
}
