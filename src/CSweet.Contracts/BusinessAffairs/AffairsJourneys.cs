namespace CSweet.Contracts.BusinessAffairs;

public sealed record PortfolioDetails
{
    public string Owner { get; set; } = "";
    public string Contributors { get; set; } = "";
    public string Territory { get; set; } = "";
    public DateOnly? DisclosureDate { get; set; }
    public DateOnly? FiledOn { get; set; }
    public string RightsBasis { get; set; } = "";
}

public sealed record SetupPlan
{
    public int Step { get; set; }
    public bool Existing { get; set; }
    public string Name { get; set; } = "";
    public string Structure { get; set; } = "";
    public string State { get; set; } = "";
    public string Activity { get; set; } = "";
    public string[] Topics { get; set; } = [];
    public bool Applied { get; init; }
    public static SetupPlan Start(AffairsCompany company) => new()
    {
        Existing = company.Registration != null || company.Formed != null || company.RegistryNumber.Length > 0,
        Name = company.Name, Structure = company.Structure, State = company.State
    };

    public IEnumerable<string> SelectedTopics()
    {
        if (!Existing && Structure is "llc" or "corporation" && !Topics.Contains("formation"))
            yield return "formation";
        foreach (var topic in Topics) yield return topic;
    }
}

public sealed record PlanChange(SetupPlan Draft, bool Apply);
public sealed record SourceReview(string Key, string Url, string Status, DateTimeOffset CheckedAt);
public sealed record StorageReport(bool SeparateKeys, bool KeyRoundTrip, bool ScannerConfigured, bool ScanPassed,
    bool CertificateConfigured, bool ImageReaderConfigured);
public sealed record IntakeRequest(long Revision, string? Excerpt = null);
public sealed record NoticeProposal(Guid DocumentId, string? Topic, string? Stage, DateOnly? Due,
    bool EinLetter, bool TextFound, bool MultipleDates, string Method);
public sealed record PacketRequest(long Revision, string Kind, Guid? RecordId = null,
    bool IncludeNotes = false, Guid[]? Originals = null, string Questions = "",
    string MailingStreet = "", string MailingCityStateZip = "");
public sealed record PreparationItem(string Name, string Section, bool Complete, string Detail, Guid? RecordId = null);

public static class AffairsChecklist
{
    public static PreparationItem[] Build(AffairsWorkspace view)
    {
        var company = view.Company;
        List<PreparationItem> items = [new("Company profile", "company",
            company.Name.Length > 0 && company.State != "" && company.Structure != "",
            string.Join(" · ", new[] { AffairsOptions.Label(company.Structure), company.State }.Where(x => x != "")))];
        if (company.Registration == null && company.Structure is "llc" or "corporation" && !view.Records.Any(r => r.Topic == "formation"))
            items.Add(new("Formation", company.Formed.HasValue ? "company" : "filings", company.Formed.HasValue,
                company.Formed.HasValue ? "Date recorded" : "Confirm an existing formation or start a filing"));
        items.Add(new("Federal EIN", "ein", view.EinStage == "Issued", view.EinStage));
        if (view.EinStage == "Issued")
        {
            var stored = view.Documents.Any(d => d.Category == "ein");
            items.Add(new("Confirmation letter", "documents", stored, stored ? "Stored" : "Optional original"));
        }
        foreach (var record in view.Records.OrderByDescending(r => r.Stage == "Returned").ThenBy(r => r.Due ?? DateOnly.MaxValue))
        {
            var done = record.Stage is "Accepted" or "Closed";
            items.Add(new(record.Title, AffairsOptions.IntellectualProperty.Contains(record.Topic) ? "ip" : "filings",
                done, record.Stage, record.Id));
            var linked = view.Documents.Count(d => d.RecordId == record.Id);
            if (linked > 0 || record.Stage is "Submitted" or "Accepted" or "Returned")
                items.Add(new($"Evidence · {record.Title}", "documents", linked > 0,
                    linked == 0 ? "Optional receipt or response" : $"{linked} linked", record.Id));
            if (record.Due != null && record.Stage != "Closed")
                items.Add(new($"Follow up · {record.Title}", "dates", record.ReminderId != null,
                    record.Source == "planning estimate" ? "Verify date" : record.ReminderId != null ? "Alert linked" : "Set alert", record.Id));
        }
        return items.ToArray();
    }

    public static string[] Missing(AffairsCompany company, AffairsRecord? item)
    {
        List<string> fields = [];
        if (string.IsNullOrWhiteSpace(company.Name)) fields.Add("Registered name");
        if (company.Structure == "") fields.Add("Structure");
        if (company.State == "") fields.Add("Formation state");
        if (string.IsNullOrWhiteSpace(company.Address)) fields.Add("Business address");
        if (item?.Topic == "formation" && string.IsNullOrWhiteSpace(company.RegisteredAgent))
            fields.Add("Registered agent, if applicable");
        if (item?.Topic == "patent" && item.Applicant == "unknown") fields.Add("Applicant type");
        if (item?.Topic == "patent" && item.Disclosed == "unknown") fields.Add("Disclosure status");
        if (item != null && AffairsOptions.IntellectualProperty.Contains(item.Topic) &&
            string.IsNullOrWhiteSpace(item.Portfolio?.Owner)) fields.Add("Rights owner");
        return fields.ToArray();
    }
}
