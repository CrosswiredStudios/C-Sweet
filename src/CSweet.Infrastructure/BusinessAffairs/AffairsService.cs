using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService(CSweetDbContext db, AffairsStorage storage,
    IBusinessCalendarService calendar, TimeProvider clock, AffairsSources? sources = null, CaliforniaRegistry? registry = null)
{
    private sealed class Register
    {
        public AffairsCompany Company { get; set; } = new();
        public SetupPlan? Plan { get; set; }
        public string EinStage { get; set; } = "Not started";
        public string? EinPreference { get; set; }
        public string? Number { get; set; }
        public List<AffairsRecord> Records { get; set; } = [];
        public List<AffairsDocument> Documents { get; set; } = [];
        public HashSet<Guid> DedicatedFiles { get; set; } = [];
        public List<Guid> Requests { get; set; } = [];
        public Dictionary<Guid, string> RequestDigests { get; set; } = [];
    }

    private DateTimeOffset Now => clock.GetUtcNow();

    private async Task<Guid> Authorize(Guid org, Guid user, CancellationToken ct)
    {
        var id = await InferenceBudgetService.Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, Now)
            .Where(x => x.EmployeeType == EmployeeType.Human && x.ApplicationUserId == user)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        return id ?? throw new UnauthorizedAccessException();
    }

    private async Task<(AffairsRegister Row, Register Data)> Load(Guid org, CancellationToken ct)
    {
        var row = await db.Set<AffairsRegister>().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        if (row == null)
        {
            var name = await db.CoreOrganizations.Where(x => x.Id == org).Select(x => x.Name).SingleAsync(ct);
            return (new AffairsRegister { OrganizationId = org }, new Register { Company = new() { Name = name } });
        }
        return (row, JsonSerializer.Deserialize<Register>(storage.Open(org, row.ProtectedData))!);
    }

    private void Log(Guid org, Guid actor, string action, Guid? subject = null) =>
        db.Add(new AffairsAccess { Id = Guid.NewGuid(), OrganizationId = org, ActorId = actor,
            Action = action, SubjectId = subject, At = Now });

    private async Task Save(AffairsRegister row, Register data, CancellationToken ct)
    {
        if (row.Revision == 0) db.Add(row);
        row.Revision++;
        row.ProtectedData = storage.Seal(row.OrganizationId, JsonSerializer.Serialize(data));
        await db.SaveChangesAsync(ct);
    }

    private static void CheckRevision(AffairsRegister row, long expected)
    {
        if (row.Revision != expected) throw new DbUpdateConcurrencyException();
    }

    public async Task<AffairsWorkspace> ReadAsync(Guid org, Guid user, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (row, data) = await Load(org, ct);
        var history = await db.Set<AffairsAccess>().AsNoTracking().Where(x => x.OrganizationId == org)
            .OrderByDescending(x => x.At).Take(30)
            .Select(x => new AffairsActivity(x.Action, x.ActorId, x.At, x.SubjectId)).ToArrayAsync(ct);
        var agents = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org && x.IsActive &&
            x.ArchivedAt == null && x.EmployeeType == EmployeeType.Agent && x.AgentInstallation != null &&
            x.AgentInstallation.IsEnabled && x.AgentInstallation.BusinessId == org.ToString() &&
            x.AgentInstallation.RevisionStatus == PluginRevisionStatus.Active &&
            x.AgentInstallation.SetupState == PluginSetupState.Ready &&
            x.AgentInstallation.PackageVersion!.Status == AgentPackageVersionStatus.Built &&
            x.AgentInstallation.PackageVersion!.PluginKind == PluginKind.Agent)
            .Select(x => new { x.Id, x.DisplayName, x.AgentInstallationId, x.AgentInstallation!.PackageVersion!.ManifestJson })
            .OrderBy(x => x.DisplayName).ToListAsync(ct);
        List<AffairsAssistant> available = [];
        Dictionary<Guid, string[]> dependencies = [];
        foreach (var agent in agents)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(agent.ManifestJson)) continue;
                using var manifest = JsonDocument.Parse(agent.ManifestJson);
                if (manifest.RootElement.ValueKind != JsonValueKind.Object ||
                    !manifest.RootElement.TryGetProperty("rolePolicy", out var role) || role.ValueKind != JsonValueKind.Object ||
                    !role.TryGetProperty("specializationKeys", out var keys) || keys.ValueKind != JsonValueKind.Array) continue;
                var capabilities = keys.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()).ToArray();
                if (capabilities.Contains("business-affairs"))
                {
                    available.Add(new(agent.Id, agent.DisplayName, capabilities.Contains("business-affairs-workspace-v1")));
                    if (manifest.RootElement.TryGetProperty("requires", out var requires) && requires.ValueKind == JsonValueKind.Array)
                        dependencies[agent.AgentInstallationId!.Value] = requires.EnumerateArray()
                            .Where(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                            .Select(r => r.GetProperty("name").GetString()!)
                            .Where(n => n.StartsWith("business-affairs.", StringComparison.Ordinal)).Distinct().ToArray();
                }
            }
            catch (JsonException) { /* An invalid installation cannot advertise assistance. */ }
        }
        var pending = data.Documents.Count(x => !data.DedicatedFiles.Contains(x.Id)) +
            (row.Revision > 0 && !AffairsStorage.UsesDedicatedKeys(row.ProtectedData) ? 1 : 0);
        return new(org, actor, row.Revision, data.Company, data.EinStage, data.Number?[^4..],
            data.Records.OrderByDescending(x => x.UpdatedAt).ToArray(), data.Documents.OrderByDescending(x => x.AddedAt).ToArray(),
            history, available.ToArray())
        {
            Protection = new(storage.SeparateKeys, storage.ScansConfigured, storage.CanSaveNumber, storage.CanStoreOriginal, pending),
            Alerts = await AlertsAsync(org, actor, available.Count, dependencies, data, ct),
            Plan = data.Plan, Sources = sources?.Current ?? [],
            EinPreference = data.EinPreference, CaliforniaLookupAvailable = registry?.Available == true
        };
    }

    public async Task ChangeAsync(Guid org, Guid user, AffairsChange input, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        if (input.RequestId == Guid.Empty ||
            new object?[] { input.Company, input.Record, input.Ein, input.Upload, input.RemoveDocument, input.Retention, input.Setup, input.EinPreference }.Count(x => x != null) != 1 ||
            input.LinkOriginal != null && input.Record == null && input.Ein == null)
            throw new ArgumentException("Choose one change at a time.");
        var (row, data) = await Load(org, ct);
        if (input.Upload?.Content is { Length: > AffairsOptions.MaxFileBytes })
            throw new ArgumentException("Choose a file up to 5 MB.");
        // An old key must never acknowledge a different write or a successor's request.
        // Keep the digest inside the protected register and retain the original ID list
        // for compatibility with registers written before digests were recorded.
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { actor, input })));
        if (data.Requests.Contains(input.RequestId))
        {
            if (data.RequestDigests.GetValueOrDefault(input.RequestId) == digest) return;
            throw new DbUpdateConcurrencyException("Refresh to check the previously saved change.");
        }
        CheckRevision(row, input.Revision);
        if (input.Setup is { } setup)
        {
            ApplyPlan(org, actor, data, setup);
        }
        else if (input.Company is { } company)
        {
            if (company.Registration is { } filing &&
                (!AffairsOptions.States.Contains(filing.State) || !Text(filing.EntityType) || !Text(filing.Status) ||
                 !Text(filing.Jurisdiction) || !Text(filing.AgentAddress, 400) || !Text(filing.MailingAddress, 400) ||
                 !Text(filing.Management) || !Text(filing.ForeignEntityName) || !Text(filing.StatementFrequency) ||
                 filing.Filed > DateOnly.FromDateTime(Now.UtcDateTime) ||
                 company.Formed > DateOnly.FromDateTime(Now.UtcDateTime)))
                throw new ArgumentException("Check the registration state, dates and address details.");
            if (!Text(company.Name, 180, true) || !Text(company.TradeName) || !Text(company.Address, 400) ||
                !Text(company.Officers, 600) || !Text(company.RegistryNumber) || !Text(company.RegisteredAgent) ||
                (company.Structure != "" && !AffairsOptions.Structures.Contains(company.Structure)) ||
                (company.State != "" && !AffairsOptions.States.Contains(company.State)))
                throw new ArgumentException("Check the company name, address, registration details and state.");
            data.Company = company with { Registration = company.Registration ?? data.Company.Registration };
            Log(org, actor, "Company details updated");
        }
        else if (input.EinPreference is { } preference)
        {
            if (preference is not ("Later" or "None" or "Unsure"))
                throw new ArgumentException("Choose how to continue with tax ID setup.");
            // Deferring a question never retracts an earlier statement or removes a number.
            if (data.EinStage == "Not started") data.EinPreference = preference;
            Log(org, actor, "Tax ID guidance preference saved");
        }
        else if (input.Ein is { } ein)
        {
            if (!AffairsOptions.EinStages.Contains(ein.Stage) || ein.RemoveNumber && ein.Number != null)
                throw new ArgumentException("Check the EIN status and choose one change.");
            if (ein.RemoveNumber) data.Number = null;
            if (ein.Number != null)
            {
                if (!storage.CanSaveNumber) throw new AffairsStorageUnavailableException("Configure a separate key directory before storing an EIN.");
                if (!Regex.IsMatch(ein.Number, @"\A[0-9]{2}-?[0-9]{7}\z") || ein.Number.Replace("-", "") == "000000000")
                    throw new ArgumentException("Enter an EIN in the format 12-3456789. Never enter a personal tax ID.");
                data.Number = ein.Number.Replace("-", "");
            }
            if (data.Number != null && ein.Stage != "Issued")
                throw new ArgumentException("An EIN is on file. Keep Issued or explicitly remove the number first.");
            data.EinStage = ein.Stage;
            data.EinPreference = null;
            Log(org, actor, ein.RemoveNumber ? "EIN removed" : ein.Number != null ? "EIN stored" : "EIN progress updated");
        }
        else if (input.Record is { } record)
        {
            var old = data.Records.Find(x => x.Id == record.Id);
            if (record.Portfolio is { } ip &&
                (!AffairsOptions.IntellectualProperty.Contains(record.Topic) || !Text(ip.Owner) ||
                !Text(ip.Contributors, null) || !Text(ip.Territory) || !Text(ip.RightsBasis, null) ||
                ip.FiledOn is { Year: < 1800 or > 2200 } || ip.DisclosureDate is { Year: < 1800 or > 2200 } ||
                ip.DisclosureDate != null && record.Disclosed == "no"))
                throw new ArgumentException("Check ownership, territory, dates and disclosure status.");
            if (record.Id == Guid.Empty || !Text(record.Title, 180, true) || !Text(record.Notes, null) ||
                !Text(record.Reference) || !AffairsOptions.Stages.Contains(record.Stage) ||
                !AffairsOptions.Filings.Concat(AffairsOptions.IntellectualProperty).Contains(record.Topic) ||
                record.Applicant is not ("individual" or "company" or "unknown") ||
                record.Disclosed is not ("yes" or "no" or "unknown") ||
                record.Due is { Year: < 1900 or > 2200 } || !AffairsOptions.Sources.Contains(record.Source) ||
                old != null && old.Topic != record.Topic)
                throw new ArgumentException("Check the record title, category, date and notes.");
            if (old?.ReminderId != null && (old.Due != record.Due || record.Source == "planning estimate"))
                throw new ArgumentException("Resolve the existing Calendar reminder before changing the date.");
            if (old == null && data.Records.Count >= 1000) throw new ArgumentException("This register holds up to 1,000 records.");
            if (old != null) data.Records.Remove(old);
            data.Records.Add(record with { UpdatedAt = Now, ReminderId = old?.ReminderId,
                CalendarRevision = old?.CalendarRevision, ReminderDate = old?.ReminderDate, ReminderZone = old?.ReminderZone,
                ReminderGeneration = old?.ReminderGeneration ?? 0 });
            Log(org, actor, AffairsOptions.Label(record.Topic) + " · " + record.Stage, record.Id);
        }
        else if (input.Upload is { } upload)
        {
            if (data.Documents.Count >= 250 || upload.Content is not { Length: > 0 and <= AffairsOptions.MaxFileBytes } ||
                !Text(upload.Name, 150, true) || upload.Name.IndexOfAny(['/', '\\', ':', '"']) >= 0 ||
                upload.Name.Any(char.IsControl) || upload.Category is not ("company" or "ein" or "record") ||
                (upload.Category == "record" ? !data.Records.Any(x => x.Id == upload.RecordId) : upload.RecordId.HasValue))
                throw new ArgumentException("Choose a PDF, PNG or JPEG up to 5 MB and a valid destination. Limit 250 originals.");
            _ = ContentType(upload.Name, upload.Content);
            if (!storage.CanSaveNumber) throw new AffairsStorageUnavailableException("Configure a separate key directory before storing an original.");
            await storage.ScanAsync(upload.Content, ct);
            var id = Guid.NewGuid();
            db.Add(new AffairsOriginal { Id = id, OrganizationId = org,
                ProtectedContent = storage.SealFile(org, id, upload.Content) });
            if (storage.SeparateKeys) data.DedicatedFiles.Add(id);
            data.Documents.Add(new(id, upload.Name, upload.Category, upload.RecordId, upload.Content.Length, Now));
            Log(org, actor, "Original stored", id);
        }
        else if (input.Retention is { } policy)
        {
            var index = data.Documents.FindIndex(d => d.Id == policy.DocumentId);
            if (index < 0) throw new KeyNotFoundException();
            if (policy.ReviewOn is { Year: < 1900 or > 2200 }) throw new ArgumentException("Choose a review date between 1900 and 2200.");
            var original = data.Documents[index];
            data.Documents[index] = original with { Keep = policy.Keep, ReviewOn = policy.ReviewOn };
            Log(org, actor, policy.Keep != original.Keep
                ? policy.Keep ? "Removal blocked" : "Removal allowed"
                : "Retention review updated", original.Id);
        }
        else if (input.RemoveDocument is { } id)
        {
            if (data.Documents.Any(x => x.Id == id && x.Keep)) throw new ArgumentException("Removal is blocked by the retention setting.");
            if (data.Documents.RemoveAll(x => x.Id == id) != 1) throw new KeyNotFoundException();
            data.DedicatedFiles.Remove(id);
            var original = await db.Set<AffairsOriginal>().SingleOrDefaultAsync(x => x.OrganizationId == org && x.Id == id, ct);
            if (original == null) throw new KeyNotFoundException();
            db.Remove(original);
            Log(org, actor, "Original removed", id);
        }
        if (input.LinkOriginal is { } originalId)
        {
            var index = data.Documents.FindIndex(d => d.Id == originalId);
            if (index < 0) throw new KeyNotFoundException();
            var document = data.Documents[index];
            if (document.Category != "company" && (document.RecordId != input.Record?.Id ||
                (document.Category == "ein") != (input.Ein != null)))
                throw new ArgumentException("The original already belongs to another record.");
            data.Documents[index] = document with { Category = input.Ein == null ? "record" : "ein", RecordId = input.Record?.Id };
            Log(org, actor, "Document suggestions reviewed", originalId);
        }
        if (data.Requests.Count >= 128)
        {
            data.RequestDigests.Remove(data.Requests[0]);
            data.Requests.RemoveAt(0);
        }
        data.Requests.Add(input.RequestId);
        data.RequestDigests[input.RequestId] = digest;
        await Save(row, data, ct);
    }

    private void ApplyPlan(Guid org, Guid actor, Register data, PlanChange change)
    {
        var draft = change.Draft;
        if (draft == null || draft.Step is < 0 or > 2 || !Text(draft.Name, 180, change.Apply) ||
            !Text(draft.Activity, null) || (draft.State != "" && !AffairsOptions.States.Contains(draft.State)) ||
            (draft.Structure != "" && !AffairsOptions.Structures.Contains(draft.Structure)) ||
            draft.Topics == null || draft.Topics.Length > 12 || draft.Topics.Distinct().Count() != draft.Topics.Length ||
            draft.Topics.Any(t => t == "follow-up" || !(AffairsOptions.Filings.Contains(t) || AffairsOptions.IntellectualProperty.Contains(t))) ||
            change.Apply && (draft.State == "" || draft.Structure == "" || draft.Step != 2))
            throw new ArgumentException("Review the company details, state, structure and selected work before continuing.");
        data.Plan = draft with { Applied = change.Apply };
        if (change.Apply)
        {
            data.Company = data.Company with { Name = draft.Name, State = draft.State, Structure = draft.Structure };
            foreach (var topic in draft.SelectedTopics())
            {
                if (data.Records.Any(r => r.Topic == topic)) continue;
                if (data.Records.Count >= 1000) throw new ArgumentException("This register holds up to 1,000 records.");
                data.Records.Add(new() { Topic = topic, Title = AffairsOptions.Label(topic), UpdatedAt = Now });
            }
        }
        Log(org, actor, change.Apply ? "Setup checklist created" : "Setup progress saved");
    }

    private static bool Text(string? text, int? limit = 240, bool required = false) =>
        text != null && (!limit.HasValue || text.Length <= limit.Value) && (!required || !string.IsNullOrWhiteSpace(text)) && !text.Contains('\0');

    private static string ContentType(string name, ReadOnlySpan<byte> content) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" when content.StartsWith("%PDF-"u8) => "application/pdf",
        ".png" when content.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]) => "image/png",
        ".jpg" or ".jpeg" when content.StartsWith((ReadOnlySpan<byte>)[255, 216, 255]) => "image/jpeg",
        _ => throw new ArgumentException("File contents must match the PDF, PNG or JPEG extension.")
    };

    public async Task<RevealedEin> RevealAsync(Guid org, Guid user, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (_, data) = await Load(org, ct);
        var number = data.Number ?? throw new KeyNotFoundException();
        Log(org, actor, "EIN viewed");
        await db.SaveChangesAsync(ct);
        return new(number.Insert(2, "-"));
    }

    public async Task<AffairsDownload> DownloadAsync(Guid org, Guid user, Guid id, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (_, data) = await Load(org, ct);
        var file = await ReadOriginal(org, data, id, ct);
        Log(org, actor, "Original downloaded", id);
        await db.SaveChangesAsync(ct);
        return file;
    }

    private async Task<AffairsDownload> ReadOriginal(Guid org, Register data, Guid id, CancellationToken ct)
    {
        var doc = data.Documents.SingleOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException();
        var body = await db.Set<AffairsOriginal>().AsNoTracking().Where(x => x.OrganizationId == org && x.Id == id)
            .Select(x => x.ProtectedContent).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        var bytes = storage.OpenFile(org, id, body, data.DedicatedFiles.Contains(id));
        var type = ContentType(doc.Name, bytes);
        await storage.ScanAsync(bytes, ct);
        return new(doc.Name, type, bytes);
    }
}
