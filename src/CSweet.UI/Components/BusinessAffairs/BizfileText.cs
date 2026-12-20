using System.Globalization;
using System.Text.RegularExpressions;
using CSweet.Contracts.BusinessAffairs;

namespace CSweet.UI.Components.BusinessAffairs;

// Read one selected public details panel. Never submit or keep the original clipboard text.
public static class BizfileText
{
    private static readonly string[] Labels =
    [
        "Entity Name", "Entity Number", "Initial Filing Date", "Registration Date", "Status",
        "Standing - SOS", "Standing - FTB", "Standing - Agent", "Standing - VCFCF",
        "Formed In", "Jurisdiction", "Entity Type", "Principal Address", "Mailing Address", "Management",
        "Statement of Info Due Date", "Statement of Information Due Date", "Agent for Service of Process",
        "Agent Address", "Agent", "View History", "Request Access", "File Statement of Information"
    ];

    public static AffairsCompany? Parse(string text)
    {
        if (text.Length > 12000) return null;
        var fields = new Dictionary<string, string>();
        string? current = null;
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var header = Regex.Match(line, @"^(.{1,180})\s+\(([a-zA-Z0-9]{6,24})\)$", RegexOptions.NonBacktracking);
            if (header.Success)
            {
                if (!fields.TryAdd("Entity Name", header.Groups[1].Value.Trim()) ||
                    !fields.TryAdd("Entity Number", header.Groups[2].Value)) return null;
                current = null;
                continue;
            }
            var key = Labels.FirstOrDefault(k => line.StartsWith(k, StringComparison.OrdinalIgnoreCase) &&
                (line.Length == k.Length || line[k.Length] == ':' || char.IsWhiteSpace(line[k.Length])));
            if (key != null)
            {
                current = key;
                if (!fields.TryAdd(key, line[key.Length..].TrimStart(' ', '\t', ':'))) return null;
            }
            else if (current is "Agent" or "Agent for Service of Process" && fields[current].Length > 0)
            {
                if (fields[current] is "Individual" or "Entity" or "Corporation") fields[current] = line;
                else
                {
                    current = "Agent Address";
                    fields.TryAdd(current, line);
                }
            }
            else if (current != null)
            {
                if (fields[current].Length == 0) fields[current] = line;
                else if (current.EndsWith("Address", StringComparison.Ordinal) && fields[current].Length < 400)
                    fields[current] += ", " + line;
            }
        }
        string Get(string label) => fields.GetValueOrDefault(label, "");
        DateOnly? Date(string key) => DateOnly.TryParseExact(Get(key), ["M/d/yyyy", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;
        var id = Get("Entity Number");
        var name = Get("Entity Name");
        if (name.Length is 0 or > 180 || id.Length is < 6 or > 24 || !id.All(char.IsAsciiLetterOrDigit)) return null;
        var registration = new EntityRegistration
        {
            State = "CA", EntityType = Get("Entity Type"), Status = Get("Status"), Management = Get("Management"),
            Jurisdiction = fields.GetValueOrDefault("Formed In", Get("Jurisdiction")),
            Filed = Date("Initial Filing Date") ?? Date("Registration Date"),
            StatementDue = Date("Statement of Info Due Date") ?? Date("Statement of Information Due Date"),
            MailingAddress = Get("Mailing Address"), AgentAddress = Get("Agent Address")
        };
        return new()
        {
            Name = name, RegistryNumber = id, Address = Get("Principal Address"),
            RegisteredAgent = fields.GetValueOrDefault("Agent for Service of Process", Get("Agent")),
            Registration = registration, Structure = registration.SuggestedStructure(),
            State = registration.CaliforniaFormation() ? "CA" : ""
        };
    }
}
