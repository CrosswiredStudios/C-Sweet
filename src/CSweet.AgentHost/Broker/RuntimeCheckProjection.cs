using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.AgentHost.Broker;

internal static class RuntimeCheckProjection
{
    // Never project private state, paths, session identifiers or unadvertised skills.
    // A new runtime cannot inherit observations from an older one, even for the same installation.
    internal static async Task ApplyAsync(CSweetDbContext db, Guid organization, List<AgentTeammate> page, CancellationToken ct)
    {
        var ids = page.Where(m => m is { IsAvailable: true, RuntimeEligibility: "Eligible", AgentInstallationId: not null })
            .Select(m => m.AgentInstallationId!.Value).Distinct().ToArray();
        if (ids.Length == 0) return;
        var records = await db.PluginOperationalStates.AsNoTracking().Where(s =>
            s.OrganizationId == organization && ids.Contains(s.AgentInstallationId) &&
            s.Kind == "agent-operating-state" && s.ExternalKey == RuntimeChecks.StateKey)
            .ToDictionaryAsync(s => s.AgentInstallationId, ct);
        if (records.Count == 0) return;
        var active = (await db.AgentRuntimeInstances.AsNoTracking().Where(r =>
            ids.Contains(r.AgentInstallationId) && r.DeliveryBuildId == null && r.Status == AgentRuntimeStatus.Running)
            .Select(r => new { r.Id, r.AgentInstallationId, r.StartedAt }).ToListAsync(ct))
            .ToLookup(x => x.AgentInstallationId);
        for (var i = 0; i < page.Count; i++)
        {
            var member = page[i];
            if (!member.IsAvailable || member.RuntimeEligibility != "Eligible" ||
                member.AgentInstallationId is not Guid id || !records.TryGetValue(id, out var record) ||
                active[id].ToArray() is not [var worker] || worker.StartedAt is null || record.UpdatedAt < worker.StartedAt)
                continue;
            try
            {
                var saved = PluginOperationsCapabilityHandler.ToOperatingStateResponse(record);
                if (saved is not { SchemaId: RuntimeChecks.Schema, SchemaVersion: 1, Status: "Active" } ||
                    saved.Payload.Deserialize<RuntimeChecks>(JsonSerializerOptions.Web) is not { } report ||
                    !report.Matches(worker.Id)) continue;
                page[i] = member with { RuntimeObservations = report.Checks
                    .Where(c => member.SpecializationKeys.Contains(c.Specialization, StringComparer.Ordinal))
                    .Select(c => new RuntimeObservation(c.Specialization, c.Available, saved.Revision, saved.UpdatedAt)).ToArray() };
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* An unreadable optional observation is unknown. */ }
        }
    }
}
