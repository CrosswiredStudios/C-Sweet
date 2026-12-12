using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService
{
    public async Task ReprotectAsync(Guid org, Guid user, long revision, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        if (!storage.SeparateKeys) throw new AffairsStorageUnavailableException("Configure a dedicated key directory first.");
        var (row, data) = await Load(org, ct);
        if (row.Revision == 0) return;
        var batch = data.Documents.Where(d => !data.DedicatedFiles.Contains(d.Id)).Take(3).ToArray();
        if (batch.Length == 0 && AffairsStorage.UsesDedicatedKeys(row.ProtectedData)) return;
        CheckRevision(row, revision);
        foreach (var doc in batch)
        {
            var original = await db.Set<AffairsOriginal>().SingleOrDefaultAsync(
                x => x.OrganizationId == org && x.Id == doc.Id, ct) ?? throw new KeyNotFoundException();
            var bytes = storage.OpenFile(org, doc.Id, original.ProtectedContent, false);
            try { original.ProtectedContent = storage.SealFile(org, doc.Id, bytes); }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            data.DedicatedFiles.Add(doc.Id);
        }
        // File ciphertext and the protected index change together under the register revision.
        Log(org, actor, "Moved records to separate keys");
        await Save(row, data, ct);
    }

    private async Task<AffairsAlert[]> AlertsAsync(Guid org, Guid actor, int assistants,
        Dictionary<Guid, string[]> dependencies, Register data, CancellationToken ct)
    {
        List<AffairsAlert> alerts = [];
        if (assistants == 0)
            alerts.Add(new("No Business Affairs assistant is ready. Check Installed Agents and hiring.", "overview"));
        var requesters = dependencies.Where(x => x.Value.Length > 0).Select(x => x.Key).ToArray();
        if (requesters.Length > 0)
        {
            var bindings = await db.Set<AgentCapabilityBinding>().AsNoTracking()
                .Where(b => requesters.Contains(b.RequesterInstallationId) && b.OrganizationId == org.ToString() &&
                    b.RevokedAt == null && b.ProviderInstallation != null && b.ProviderInstallation.IsEnabled &&
                    b.ProviderInstallation.BusinessId == org.ToString() &&
                    b.ProviderInstallation.RevisionStatus == PluginRevisionStatus.Active &&
                    b.ProviderInstallation.SetupState == PluginSetupState.Ready &&
                    b.ProviderInstallation.PackageVersion!.Status == AgentPackageVersionStatus.Built)
                .Select(b => new { b.RequesterInstallationId, b.Capability }).ToListAsync(ct);
            if (requesters.Any(id => dependencies[id].Except(bindings.Where(b => b.RequesterInstallationId == id)
                    .Select(b => b.Capability)).Any()))
                alerts.Add(new("Some specialist help is unavailable. Check the assistant’s capability bindings in Installed Agents.", "overview"));
        }

        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        if (data.Documents.Any(d => d.ReviewOn <= today))
            alerts.Add(new("A document is due for retention review. Removal always requires your decision.", "documents"));
        if (data.Records.Any(r => r.Stage != "Closed" && r.Due < today))
            alerts.Add(new("A follow-up date has passed. Check the original notice and update your record.", "dates"));

        var links = data.Records.Where(r => r.ReminderId.HasValue).ToArray();
        if (links.Length == 0) return alerts.ToArray();
        var ids = links.Select(r => r.ReminderId!.Value).ToArray();
        var events = await db.Set<BusinessCalendarEvent>().AsNoTracking()
            .Where(e => ids.Contains(e.Id) && e.OrganizationId == org && e.OwnerOrganizationUserId == actor && !e.Cancelled)
            .Select(e => new { e.Id, e.Revision }).ToDictionaryAsync(e => e.Id, e => e.Revision, ct);
        var delivered = await db.Set<BusinessCalendarReminder>().AsNoTracking()
            .Where(r => r.OrganizationId == org && ids.Contains(r.EventId) && r.RecipientId == actor)
            .Select(r => r.EventId).ToListAsync(ct);
        foreach (var link in links)
        {
            var id = link.ReminderId!.Value;
            if (!events.TryGetValue(id, out var revision) || revision != link.CalendarRevision ||
                link.ReminderDate is not { } day || link.ReminderZone is null ||
                !TimeZoneInfo.TryFindSystemTimeZoneById(link.ReminderZone, out var zone) ||
                (!delivered.Contains(id) && TimeZoneInfo.ConvertTime(Now, zone).DateTime >= day.ToDateTime(new TimeOnly(9, 15))))
            {
                alerts.Add(new("A calendar link changed or its reminder is missing. Check Calendar before relinking.", "dates"));
                break;
            }
        }
        return alerts.ToArray();
    }
}
