using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Core;

namespace CSweet.Infrastructure.Finance;

public sealed class SimpleFinBridge(HttpClient client)
{
    // Only Bridge endpoints. Never follow a redirect or put Basic credentials into a request URI.
    private const string Host = @"(?:beta-)?bridge\.simplefin\.org";
    private const string ClaimFailure = "Could not claim this setup token. It may have been used or compromised. Disable it in SimpleFIN Bridge and create a fresh token.";

    internal async Task<string> ClaimAsync(string token, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 4096) throw new FormatException();
            var url = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            if (!Regex.IsMatch(url, @"\Ahttps://" + Host + @"/simplefin/claim/[a-zA-Z0-9._~-]+\z") ||
                url.EndsWith("/.") || url.EndsWith("/..")) throw new FormatException();
            using var response = await client.PostAsync(url, new ByteArrayContent([]), ct);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > 4096)
                throw new FormatException();
            string access = (await response.Content.ReadAsStringAsync(ct)).Trim();
            ValidateAccess(access);
            return access;
        }
        catch (Exception ex) when (ex is FormatException or HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ArgumentException(ClaimFailure);
        }
    }

    private static Uri ValidateAccess(string access)
    {
        if (access.Length > 4096 ||
            !Regex.IsMatch(access, @"\Ahttps://[a-zA-Z0-9._~%+-]+:[a-zA-Z0-9._~%+-]+@" + Host + @"/simplefin/?\z"))
            throw new FormatException();
        return new Uri(access);
    }

    internal async Task<BankActivity> FetchAsync(string access, DateTimeOffset now, CancellationToken ct)
        => await FetchRangeAsync(access, now.AddDays(-89), now, ct);

    internal async Task<BankActivity> FetchRangeAsync(string access, DateTimeOffset from, DateTimeOffset now, CancellationToken ct)
    {
        if (from >= now || now - from > TimeSpan.FromDays(90)) throw new ArgumentOutOfRangeException(nameof(from));
        var uri = ValidateAccess(access);
        var end = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        var since = DateTimeOffset.FromUnixTimeSeconds(from.ToUnixTimeSeconds());
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://{uri.Host}/simplefin/accounts?version=2&start-date={since.ToUnixTimeSeconds()}&end-date={end.ToUnixTimeSeconds()}");
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(uri.UserInfo))));
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new("Revoked", default, default, default, [], [], null);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Bank update failed.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return Normalize(json.RootElement, since, end);
    }

    private static string Id(JsonElement row, string key)
    {
        var value = row.GetProperty(key).GetString();
        return !string.IsNullOrWhiteSpace(value) && value.Length <= 512 ? value : throw new FormatException();
    }

    private static string Reference(params string[] ids) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ids)));

    private static decimal Amount(JsonElement field)
    {
        var text = field.GetString();
        if (text is null || !Regex.IsMatch(text, @"\A-?\d{1,16}(?:\.\d{1,12})?\z", RegexOptions.ECMAScript))
            throw new FormatException();
        return decimal.Parse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    private static string Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "Unspecified" :
        Regex.Replace(text[..Math.Min(text.Length, 160)], @"[\p{C}\p{Z}]+", " ").Trim();

    internal static BankActivity Normalize(JsonElement root, DateTimeOffset since, DateTimeOffset end)
    {
        var warnings = new HashSet<string>();
        if (root.TryGetProperty("errlist", out var errors))
            foreach (var error in errors.EnumerateArray())
                warnings.Add(error.GetProperty("code").GetString() switch
                {
                    "con.auth" or "gen.auth" => "Reauthorize the institution in SimpleFIN.",
                    "act.missingdata" => "Transaction history is incomplete.",
                    "act.failed" => "An account could not be updated.",
                    _ => "Review the provider warning in SimpleFIN."
                });
        if (root.TryGetProperty("errors", out var legacy) && legacy.GetArrayLength() > 0 && warnings.Count == 0)
            warnings.Add("Review the provider warning in SimpleFIN.");
        Dictionary<string, BankBalance> accounts = [];
        Dictionary<string, BankEntry> entries = [];
        foreach (var a in root.GetProperty("accounts").EnumerateArray())
        {
            var currency = Id(a, "currency");
            if (!Regex.IsMatch(currency, @"\A[A-Z]{3}\z"))
            {
                warnings.Add("Non-standard currency omitted.");
                continue;
            }
            var key = Reference(Id(a, "conn_id"), Id(a, "id"));
            var name = Clean(a.GetProperty("name").GetString());
            var balance = Amount(a.GetProperty("balance"));
            decimal? available = a.TryGetProperty("available-balance", out var av) && av.ValueKind != JsonValueKind.Null ? Amount(av) : null;
            var asOf = DateTimeOffset.FromUnixTimeSeconds(a.GetProperty("balance-date").GetInt64());
            if (!accounts.TryAdd(key, new(key, name, currency, balance, available, asOf)) || accounts.Count > 250)
                throw new FormatException();
            if (!a.TryGetProperty("transactions", out var tx) || tx.ValueKind != JsonValueKind.Array)
            {
                warnings.Add("Missing activity for an account.");
                continue;
            }
            foreach (var t in tx.EnumerateArray())
            {
                if (t.TryGetProperty("pending", out var pending) && pending.GetBoolean()) continue;
                var posted = DateTimeOffset.FromUnixTimeSeconds(t.GetProperty("posted").GetInt64());
                if (posted < since || posted >= end) continue;
                var reference = Reference(key, Id(t, "id"));
                var row = new BankEntry(key, posted, Amount(t.GetProperty("amount")), Clean(t.GetProperty("description").GetString()), reference);
                if (!entries.TryAdd(reference, row) && entries[reference] != row)
                    throw new FormatException();
            }
        }
        string status = warnings.Count == 0 ? "Connected" : "Partial. " + string.Join(" ", warnings);
        return new(status, default, end, since, accounts.Values.ToArray(), entries.Values.ToArray(), null);
    }
}
