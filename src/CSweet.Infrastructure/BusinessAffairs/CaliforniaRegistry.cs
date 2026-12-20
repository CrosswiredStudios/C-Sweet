using System.Globalization;
using System.Net;
using System.Text.Json;
using CSweet.Contracts.BusinessAffairs;
using Microsoft.Extensions.Configuration;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService
{
    public async Task<CaliforniaMatches?> CaliforniaSearchAsync(Guid org, Guid user, CaliforniaSearch search, CancellationToken ct)
    {
        await Authorize(org, user, ct);
        if (registry is not { Available: true }) return null;
        var matches = await registry.SearchAsync(search, ct);
        await Authorize(org, user, ct);
        return matches;
    }
}

// California SOS Business Entity Public Search v1. Never send a company profile or tax ID.
public sealed class CaliforniaRegistry(HttpClient http, IConfiguration config)
{
    public const string KeySetting = "BusinessAffairs:California:SubscriptionKey";
    private const string Endpoint = "https://calico.sos.ca.gov/cbc/v1/api/";
    public bool Available => !string.IsNullOrWhiteSpace(config[KeySetting]);

    public async Task<CaliforniaMatches?> SearchAsync(CaliforniaSearch input, CancellationToken ct)
    {
        var number = input.Number?.Trim();
        var name = input.Name?.Trim();
        bool byNumber = !string.IsNullOrEmpty(number);
        bool byName = !string.IsNullOrEmpty(name);
        if (byNumber == byName ||
            (byNumber ? number!.Length > 24 || !number.All(char.IsAsciiLetterOrDigit)
                      : name!.Length is < 3 or > 180 || name.Any(char.IsControl)))
            throw new ArgumentException("Use a business name of at least three characters or an entity number with letters and digits.");
        var key = config[KeySetting];
        if (string.IsNullOrWhiteSpace(key)) return null;
        var path = byNumber ? "BusinessEntityDetails?entity-number=" + number
                            : "BusinessEntityKeywordSearch?search-term=" + Uri.EscapeDataString(name!);
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + path);
        try
        {
            request.Headers.Add("Ocp-Apim-Subscription-Key", key.Trim());
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.BadRequest && byNumber) return new([], false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (byNumber && doc.RootElement.TryGetProperty("EntityID", out _))
            {
                var detail = Project(doc.RootElement);
                return detail.RegistryNumber.Equals(number, StringComparison.OrdinalIgnoreCase) && detail.Name.Length is > 0 and <= 180
                    ? new([detail], false) : null;
            }
            if (!doc.RootElement.TryGetProperty("EntityData", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return null;
            const int limit = 10;
            var matches = new List<AffairsCompany>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                var company = Project(row);
                if (company.Name.Length is 0 or > 180 || company.RegistryNumber.Length is 0 or > 24) continue;
                if (byNumber && !string.Equals(company.RegistryNumber, number, StringComparison.OrdinalIgnoreCase)) continue;
                matches.Add(company);
                if (matches.Count == limit) break;
            }
            if (rows.GetArrayLength() > 0 && matches.Count == 0) return null;
            return new(matches.ToArray(), rows.GetArrayLength() > limit ||
                doc.RootElement.TryGetProperty("RecordCount", out var count) &&
                int.TryParse(count.ToString(), out var total) && total > limit);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException or IOException or FormatException)
        {
            return null;
        }
    }

    private static AffairsCompany Project(JsonElement row)
    {
        string Value(string field) => row.TryGetProperty(field, out var v) &&
            v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString().Trim() : "";
        string Address(params string[] fields) => string.Join(", ", fields.Select(Value).Where(x => x.Length > 0));
        var filed = Value("FilingDate").Split('T')[0];
        var registration = new EntityRegistration
        {
            State = "CA", Jurisdiction = Value("Jurisdiction"), Status = Value("StatusDescription"),
            EntityType = Value("EntityType"), StatementFrequency = Value("SiFrequency"),
            Management = Value("ManagementDescription"), ForeignEntityName = Value("ForeignEntityName"),
            Filed = DateOnly.TryParseExact(filed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            MailingAddress = Address("MailingStreetAddress1", "MailingStreetAddress2", "MailingCity", "MailingState", "MailingZipCode"),
            AgentAddress = Address("AgentAddress1", "AgentAddress2", "AgentCity", "AgentState", "AgentZipCode")
        };
        return new()
        {
            Name = Value("EntityName"), RegistryNumber = Value("EntityID"), RegisteredAgent = Value("AgentName"),
            Address = Address("EntityStreetAddress1", "EntityStreetAddress2", "EntityCity", "EntityState", "EntityZipCode"),
            Structure = registration.SuggestedStructure(), Registration = registration,
            State = registration.CaliforniaFormation() ? "CA" : ""
        };
    }
}
