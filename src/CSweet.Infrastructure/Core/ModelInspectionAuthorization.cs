using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Application.Security;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

// The application user comes from the authenticated human session. A runtime grant,
// chat perspective or supplied employee ID is never sufficient for inspection.
public sealed class ModelInspectionAuthorization(CSweetDbContext db, CurrentActivityService activity, ISecurityAuditService audit)
{
    public async Task<AgentRunLog> RequireAsync(Guid org, Guid user, Guid id, CancellationToken ct)
    {
        var run = await db.AgentRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OrganizationId == org &&
            (x.InspectionHostId != null || x.EvidenceDigest != null), ct) ?? throw new KeyNotFoundException();
        if (run.EmployeeId is not Guid employee || run.AgentInstallationId is not Guid installation)
            throw new UnauthorizedAccessException();
        var (actor, people) = await activity.ActorAsync(org, user, ct);
        if (!EmployeeAuditAccess.CanRead(people, employee, actor.Id) ||
            !people.Any(p => p.Id == employee && p.AgentInstallationId == installation && p.ArchivedAt == null))
            throw new UnauthorizedAccessException();
        if (run.AgentWorkAttemptId is Guid attempt)
        {
            var bound = await activity.RequireAttemptAsync(org, user, employee, attempt, run.WorkItemId, ct);
            if (bound.AgentWorkItemId != run.AgentWorkItemId) throw new UnauthorizedAccessException();
        }
        else await activity.RequireBoardAsync(org, actor.Id, run.WorkItemId, ct);
        return run;
    }

    public async Task<ModelRunSummary[]> DiscoverAsync(Guid org, Guid user, Guid employee, Guid? attempt,
        Guid? workItem, CancellationToken ct)
    {
        var (actor, people) = await activity.ActorAsync(org, user, ct);
        if (!EmployeeAuditAccess.CanRead(people, employee, actor.Id)) throw new UnauthorizedAccessException();
        var installation = people.Single(x => x.Id == employee).AgentInstallationId ?? throw new UnauthorizedAccessException();
        if (attempt is Guid id) await activity.RequireAttemptAsync(org, user, employee, id, workItem, ct);
        else await activity.RequireBoardAsync(org, actor.Id, workItem, ct);
        var candidates = await db.AgentRunLogs.AsNoTracking().Where(x => x.OrganizationId == org && x.EmployeeId == employee &&
            x.AgentInstallationId == installation && x.InspectionHostId != null &&
            (attempt == null ? x.CompletedAt == null : x.AgentWorkAttemptId == attempt) &&
            ((attempt == null && workItem == null) || x.WorkItemId == workItem))
            .OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.Id).Take(20)
            .Select(x => new ModelRunSummary(x.Id, x.Model, x.Status, x.StartedAt, x.CompletedAt)).ToArrayAsync(ct);
        if (attempt != null) return candidates;
        // An employee-wide query may span several boards. Check each distinct binding.
        var allowed = new List<ModelRunSummary>();
        foreach (var summary in candidates)
        {
            try { await RequireAsync(org, user, summary.Id, ct); allowed.Add(summary); }
            catch (Exception ex) when (ex is KeyNotFoundException or UnauthorizedAccessException) { }
        }
        return allowed.ToArray();
    }

    public async Task<ModelRunEvidenceResponse> ReadAsync(AgentRunLog run, CancellationToken ct)
    {
        if (run.MemoryErasedAt != null || run.EvidenceDigest == null) throw new KeyNotFoundException();
        var org = run.OrganizationId!.Value;
        var terminal = await db.AuditEvents.AsNoTracking().Where(x => x.OrganizationId == org &&
            x.EntityId == run.Id && x.EntityType == nameof(AgentRunLog) && x.EventType == "model.call.completed")
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        // While outbox delivery is pending, the commit-bound digest is authoritative.
        if (terminal is Guid id)
        {
            var receipt = await audit.GetAsync(org, id, ct);
            if (receipt is not { IntegrityStatus: "Verified", PayloadContent: { } json })
                throw new CryptographicException();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("source", out var source) ||
                !source.TryGetProperty(nameof(AgentRunLog.EvidenceDigest), out var digest) || digest.GetString() != run.EvidenceDigest)
                throw new CryptographicException();
        }
        var row = await db.ModelRunEvidence.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.Id, ct)
            ?? throw new KeyNotFoundException();
        return ModelEvidenceCodec.Open(db, row, run.EvidenceDigest);
    }
}
