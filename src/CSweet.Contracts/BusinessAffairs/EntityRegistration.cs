namespace CSweet.Contracts.BusinessAffairs;

// Owner-reviewed registration details. Registration in another state may postdate formation.
public sealed record EntityRegistration
{
    public string State { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string Status { get; set; } = "";
    public string Management { get; set; } = "";
    public string ForeignEntityName { get; set; } = "";
    public string Jurisdiction { get; set; } = "";
    public DateOnly? Filed { get; set; }
    public string MailingAddress { get; set; } = "";
    public string AgentAddress { get; set; } = "";
    public DateOnly? StatementDue { get; set; }
    public string StatementFrequency { get; set; } = "";

    public string SuggestedStructure()
    {
        var type = EntityType.ToUpperInvariant();
        if (type.Contains("PARTNERSHIP")) return "partnership";
        if (type.Contains("LIMITED LIABILITY COMPANY") || type.StartsWith("LLC")) return "llc";
        if (type.Contains("CORPORATION")) return "corporation";
        return "";
    }

    public bool CaliforniaFormation() => State == "CA" && Jurisdiction.ToUpperInvariant() is "CA" or "CALIFORNIA";
}

public sealed record CaliforniaSearch(string? Name, string? Number);
public sealed record CaliforniaMatches(AffairsCompany[] Companies, bool More);
