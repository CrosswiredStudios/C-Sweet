using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using DomainSession = CSweet.Domain.Communications.AgentCoordinationSession;

namespace CSweet.Infrastructure.Communications;

public sealed partial class AgentCoordinationService
{
    // A missed deadline alone says nothing about what a previous speaker did.
    // Only the original, still-owned and unanswered invitation is eligible.
    private async Task<bool> InterruptedReadOnlyTurnAsync(DomainSession session, AgentWorkItem failed, CancellationToken token)
    {
        if (session.SourceKind != "Chat" || session.WorkstreamId is not Guid project ||
            session.IsFinalization || session.NextTurnOrdinal != 1 || session.CurrentAgentWorkItemId != null ||
            session.CurrentOrganizationUserId != null || failed.AgentInstallationId != session.TargetInstallationId ||
            failed.OrganizationId != session.OrganizationId.ToString("D") || failed.Name != AgentCoordinationEvents.TurnRequested ||
            failed.Kind != Domain.Setup.AgentWorkKind.Event || failed.MemoryErasedAt != null ||
            failed.CompletedAt != null || failed.ResultHash != null || failed.ProtectedResult != null ||
            !Guid.TryParse(failed.CausationId, out var invitation)) return false;

        var turns = await db.AgentCoordinationTurns.AsNoTracking().Where(t => t.SessionId == session.Id)
            .Select(t => new { t.Id, t.Ordinal, t.AgentWorkItemId, t.SpeakerOrganizationUserId, t.Disposition })
            .Take(2).ToArrayAsync(token);
        if (turns is not [{ Ordinal: 0, Disposition: AgentCoordinationDispositions.Continue } first] ||
            first.Id != invitation || first.AgentWorkItemId != failed.Id ||
            first.SpeakerOrganizationUserId != session.InitiatorOrganizationUserId) return false;

        var tracker = TrackedCollaboration.Correlation(session.Id);
        var cards = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == session.OrganizationId &&
            t.CorrelationId == tracker && t.ArchivedAt == null && t.Status == WorkTaskStatus.Blocked &&
            t.AssignedEmployeeId == session.InitiatorOrganizationUserId && t.AssignedAgentInstallationId == session.InitiatorInstallationId &&
            t.Board != null && t.Board.Kind == WorkBoardKind.Personal && t.Board.ArchivedAt == null &&
            t.Board.OwnerOrganizationUserId == session.InitiatorOrganizationUserId)
            .Select(t => t.PersonalWorkContextJson).Take(2).ToArrayAsync(token);
        if (cards is not [string context] || CSweetDbContext.ReadGuidProperty(context, "coordinationSessionId") != session.Id ||
            CSweetDbContext.ReadGuidProperty(context, "workstreamId") != project ||
            !await db.Workstreams.AnyAsync(p => p.Id == project && p.OrganizationId == session.OrganizationId &&
                (p.Status == WorkstreamStatus.Approved || p.Status == WorkstreamStatus.Active), token)) return false;

        var attempts = await db.AgentWorkAttempts.AsNoTracking().Where(a => a.AgentWorkItemId == failed.Id).Take(2).ToArrayAsync(token);
        if (attempts is not [{ Attempt: 1, Error: AgentWorkInbox.LeaseExpiredError, FinishedAt: { } end,
                CompletionHash: null, WorkSucceeded: null, LastOperationDigest: null } lease] ||
            lease.LeaseExpiresAt > end || lease.ClaimedAt >= failed.DeadlineAt ||
            !await db.AgentRuntimeInstances.AnyAsync(r => r.Id == lease.RuntimeInstanceId &&
                r.AgentInstallationId == failed.AgentInstallationId && r.CompletedAt != null &&
                r.CompletedAt <= end && !ActiveRuntimeStatuses.Contains(r.Status), token)) return false;

        // Check both sides of every broker call. An unpaired start may be a write
        // whose result never made it back to the interrupted runtime.
        const int limit = 128;
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.ActorRuntimeInstanceId == lease.RuntimeInstanceId &&
            e.OccurredAt >= lease.ClaimedAt && e.OccurredAt <= end &&
            (e.EventType == "agent.capability.started" || e.EventType == "agent.capability.executed"))
            .Select(e => new { e.Id, e.OrganizationId, e.EntityId, e.ActorInstallationId, e.IdentityVerified,
                e.EventType, e.Outcome, e.ParentEventId, e.CorrelationId, e.MetadataJson }).Take(limit + 1).ToArrayAsync(token);
        if (events.Length is 0 or > limit || events.Any(e => !e.IdentityVerified || e.OrganizationId != session.OrganizationId ||
            e.ActorInstallationId != failed.AgentInstallationId || string.IsNullOrEmpty(e.CorrelationId))) return false;
        var starts = events.Where(e => e.EventType == "agent.capability.started").ToArray();
        var results = events.Where(e => e.EventType == "agent.capability.executed").ToLookup(e => e.ParentEventId);
        if (starts.Length * 2 != events.Length) return false;
        try
        {
            foreach (var start in starts)
            {
                if (start.EntityId != lease.Id || results[start.Id].ToArray() is not [{ Outcome: "Completed" } result] ||
                    result.CorrelationId != start.CorrelationId ||
                    JsonSerializer.Deserialize<BrokerCall>(start.MetadataJson ?? "null", JsonOptions) is not { Capability.Length: > 0 } call ||
                    JsonSerializer.Deserialize<BrokerCall>(result.MetadataJson ?? "null", JsonOptions) is not { ExecutionPolicy: "ReadOnly" } receipt ||
                    receipt.Capability != call.Capability) return false;
            }
        }
        catch (JsonException) { return false; }
        return true;
    }

    private sealed record BrokerCall(string? Capability, string? ExecutionPolicy);
}
