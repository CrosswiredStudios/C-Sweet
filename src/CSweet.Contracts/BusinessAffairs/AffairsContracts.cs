namespace CSweet.Contracts.BusinessAffairs;

public static class AffairsOptions
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public static readonly string[] States =
        ("AL AK AZ AR CA CO CT DE DC FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY NC ND OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY").Split(' ');
    public static readonly string[] Structures = ["sole", "partnership", "llc", "corporation"];
    public static readonly string[] EinStages = ["Not started", "Checking existing EIN", "Preparing", "Submitted", "Issued", "Needs attention"];
    public static readonly string[] Filings = ["formation", "annual-report", "permit", "governance", "agreement", "privacy", "follow-up"];
    public static readonly string[] IntellectualProperty = ["patent", "trademark", "copyright", "license"];
    public static readonly string[] Stages = ["Preparing", "Under review", "Submitted", "Accepted", "Returned", "Closed"];
    public static readonly string[] Sources = ["notice", "registry", "agreement", "calendar", "planning estimate"];
    public static string Label(string key) => key switch
    {
        "sole" => "Sole proprietorship", "llc" => "LLC", "annual-report" => "Annual report",
        "ein" => "EIN", "" => "Not set", _ => char.ToUpperInvariant(key[0]) + key[1..]
    };
}

public sealed record AffairsCompany
{
    public string Name { get; set; } = "";
    public string TradeName { get; set; } = "";
    public string Structure { get; set; } = "";
    public string State { get; set; } = "";
    public DateOnly? Formed { get; set; }
    public string RegistryNumber { get; set; } = "";
    public string RegisteredAgent { get; set; } = "";
    public string Address { get; set; } = "";
    public string Officers { get; set; } = "";
    // Omit absent additions to keep replay digests for old requests stable.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EntityRegistration? Registration { get; set; }
}

public sealed record AffairsRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Topic { get; set; } = "formation";
    public string Title { get; set; } = "";
    public string Stage { get; set; } = "Preparing";
    public string Reference { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Applicant { get; set; } = "unknown";
    public string Disclosed { get; set; } = "unknown";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortfolioDetails? Portfolio { get; set; }
    public DateOnly? Due { get; set; }
    public string Source { get; set; } = "notice";
    public Guid? ReminderId { get; set; }
    public long? CalendarRevision { get; set; }
    public DateOnly? ReminderDate { get; set; }
    public string? ReminderZone { get; set; }
    public int ReminderGeneration { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record AffairsDocument(Guid Id, string Name, string Category, Guid? RecordId, int Size, DateTimeOffset AddedAt,
    DateOnly? ReviewOn = null, bool Keep = false);
public sealed record AffairsRetention(Guid DocumentId, DateOnly? ReviewOn, bool Keep);
public sealed record AffairsProtection(bool SeparateKeys, bool ScannerConfigured, bool CanSaveNumber,
    bool CanStoreOriginal, int PendingProtection);
public sealed record AffairsAlert(string Message, string Destination);
public sealed record AffairsActivity(string Action, Guid ActorId, DateTimeOffset At, Guid? SubjectId);
public sealed record AffairsAssistant(Guid EmployeeId, string Name, bool SupportsPreparation);
public sealed record AffairsWorkspace(Guid OrganizationId, Guid ActorId, long Revision, AffairsCompany Company,
    string EinStage, string? EinLastFour, AffairsRecord[] Records, AffairsDocument[] Documents,
    AffairsActivity[] Activity, AffairsAssistant[] Assistants)
{
    public AffairsProtection? Protection { get; init; }
    public AffairsAlert[] Alerts { get; init; } = [];
    public SetupPlan? Plan { get; init; }
    public string? EinPreference { get; init; }
    public bool CaliforniaLookupAvailable { get; init; }
    public SourceReview[] Sources { get; init; } = [];
}
public sealed record AffairsEin(string Stage, string? Number = null, bool RemoveNumber = false);
public sealed record AffairsUpload(string Name, string Category, Guid? RecordId, byte[] Content);
public sealed record AffairsDownload(string Name, string ContentType, byte[] Content);
public sealed record AffairsChange(long Revision, Guid RequestId, AffairsCompany? Company = null,
    AffairsEin? Ein = null, AffairsRecord? Record = null, AffairsUpload? Upload = null,
    Guid? RemoveDocument = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AffairsRetention? Retention { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PlanChange? Setup { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LinkOriginal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EinPreference { get; init; }
}
public sealed record AffairsReminder(long Revision, Guid RecordId, int? DaysBefore, bool Detach = false);
public sealed record RevealedEin(string Number);

// Only these closed selections may be copied from a record to a conversation.
public static class AffairsConversation
{
    // Only the manager supplies the current packet code. The owner chooses the
    // status in the register and must confirm each step before a message is sent.
    public static string? ProgressCommand(AffairsRecord record, AffairsCompany company,
        string? linkedRequest, string reply)
    {
        if (record.Topic == "follow-up" || linkedRequest != Prepare(record, company)) return null;
        var eligible = record.Stage switch
        {
            "Submitted" => "sent",
            "Accepted" => "accepted",
            "Returned" => "returned",
            _ => null
        };
        if (eligible == null) return null;
        var offers = System.Text.RegularExpressions.Regex.Matches(reply, "`(sent|accepted|returned) ([0-9a-f]{12})`");
        if (offers.Count == 1 && offers[0].Groups[1].Value == "sent")
            return "sent " + offers[0].Groups[2].Value;
        if (eligible == "sent" || offers.Count != 2 || offers[0].Groups[2].Value != offers[1].Groups[2].Value ||
            !offers.Any(m => m.Groups[1].Value == "accepted") || !offers.Any(m => m.Groups[1].Value == "returned"))
            return null;
        return eligible + " " + offers[0].Groups[2].Value;
    }

    public static string Prepare(AffairsRecord record, AffairsCompany company)
    {
        if (record.Id == Guid.Empty || record.Topic == "follow-up" ||
            !AffairsOptions.Filings.Concat(AffairsOptions.IntellectualProperty).Contains(record.Topic))
            throw new ArgumentException("Choose a saved record.");
        var text = $"Prepare {record.Topic} for {record.Id:N}";
        if (record.Topic == "formation")
        {
            if (AffairsOptions.States.Contains(company.State)) text += " state " + company.State;
            if (AffairsOptions.Structures.Contains(company.Structure)) text += " structure " + company.Structure;
        }
        if (record.Topic == "patent")
        {
            if (record.Applicant is "individual" or "company" or "unknown") text += " applicant " + record.Applicant;
            if (record.Disclosed is "yes" or "no" or "unknown") text += " disclosed " + record.Disclosed;
        }
        return text;
    }
}
