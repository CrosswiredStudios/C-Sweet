using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.Llm;

// The supplier's context window bounds every accepted input, including server formatting.
// Use the entire window at the most expensive input rate. Never infer a bound from prompt length.
internal static class DeepSeekTestTariff
{
    internal const string PricingUrl = "https://api-docs.deepseek.com/quick_start/pricing/";
    internal const string Prompt = "Reply with the single word Ready.";
    internal const int OutputTokens = 32;
    internal const int ContextTokens = 1_048_576;
    internal static bool Direct(LlmProviderProfile profile) =>
        profile.IsEnabled && profile.ProviderType == LlmProviderType.DeepSeek &&
        Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "api.deepseek.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.AbsolutePath.TrimEnd('/') is "" or "/v1";

    internal static decimal Maximum(string model, string? catalog, string page, bool agentRequest = false)
    {
        static InvalidOperationException Unavailable() => new("DeepSeek’s published limits and current catalog price could not be verified. Refresh the price before testing.");
        if (catalog == null || page.Length > 1_000_000) throw Unavailable();
        // Accept only the published two-period text tariff. A new billing dimension needs review.
        var table = Regex.Matches(page, @"<table\b[^>]*>.*?</table>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
            .Select(m => m.Value).FirstOrDefault(t => Regex.IsMatch(t, @">\s*MODEL\s*</t[dh]>", RegexOptions.IgnoreCase)) ?? throw Unavailable();
        var rows = Regex.Matches(table, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
            .Select(r => Regex.Matches(r.Groups[1].Value, @"<t[dh]\b[^>]*>(.*?)</t[dh]>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Select(c => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(c.Groups[1].Value, @"<sup>.*?</sup>", ""), @"<[^>]*>", " ")).Trim()).ToArray())
            .ToList();
        var header = rows.SingleOrDefault(r => r.FirstOrDefault() == "MODEL") ?? throw Unavailable();
        var firstPrice = rows.FindIndex(r => r.FirstOrDefault() == "PRICING");
        if (firstPrice < 0 || rows.Count < firstPrice + 6 ||
            rows[firstPrice].ElementAtOrDefault(1) != "1M INPUT TOKENS (CACHE HIT)" ||
            rows[firstPrice + 2].FirstOrDefault() != "1M INPUT TOKENS (CACHE MISS)" ||
            rows[firstPrice + 4].FirstOrDefault() != "1M OUTPUT TOKENS" ||
            !(rows.Count == firstPrice + 6 || rows.Count == firstPrice + 7 && rows[firstPrice + 6].FirstOrDefault() == "Concurrency Limit"))
            throw Unavailable();
        var column = Array.IndexOf(header, model);
        if (column < 1 || rows.SingleOrDefault(r => r.FirstOrDefault() == "CONTEXT LENGTH") is not ["CONTEXT LENGTH", "1M"])
            throw Unavailable();
        decimal Rate(string label, bool peak)
        {
            var index = rows.FindIndex(r => r.Contains(label));
            if (index < 0 || index + 1 >= rows.Count) throw Unavailable();
            var row = rows[index + (peak ? 1 : 0)];
            var period = Array.IndexOf(row, peak ? "PEAK" : "OFF-PEAK");
            if (period < 0 || row.Length - period != header.Length || !row[period + column].StartsWith('$') ||
                !decimal.TryParse(row[period + column].AsSpan(1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
                throw Unavailable();
            return value;
        }
        var input = Rate("1M INPUT TOKENS (CACHE MISS)", false);
        var cache = Rate("1M INPUT TOKENS (CACHE HIT)", false);
        var output = Rate("1M OUTPUT TOKENS", false);
        var peakInput = Rate("1M INPUT TOKENS (CACHE MISS)", true);
        var peakCache = Rate("1M INPUT TOKENS (CACHE HIT)", true);
        var peakOutput = Rate("1M OUTPUT TOKENS", true);
        var factor = peakInput / input;
        if (factor < 1 || peakCache != factor * cache || peakOutput != factor * output ||
            !page.Contains("01:00 - 04:00 and 06:00 - 10:00 UTC, Monday through Friday, excluding Chinese public holidays", StringComparison.Ordinal))
            throw Unavailable();
        var tariff = JsonNode.Parse(catalog);
        var expected = JsonNode.Parse("""{"text":{"input":{"price":0,"cache":{"read":0}},"output":{"price":0,"reasoning":0}},"multipliers":[{"when":{"utc_days":{"in":["mon","tue","wed","thu","fri"]},"any":[{"all":[{"utc_hours":{"gte":"01:00"}},{"utc_hours":{"lt":"04:00"}}]},{"all":[{"utc_hours":{"gte":"06:00"}},{"utc_hours":{"lt":"10:00"}}]}],"not":{"holiday":{"equals":"CN"}}},"factor":0}]}""")!;
        expected["text"]!["input"]!["price"] = input;
        expected["text"]!["input"]!["cache"]!["read"] = cache;
        expected["text"]!["output"]!["price"] = output;
        expected["text"]!["output"]!["reasoning"] = output;
        expected["multipliers"]![0]!["factor"] = factor;
        if (!JsonNode.DeepEquals(tariff, expected)) throw Unavailable();
        // SDKs can omit or override a requested output limit. Bound every accepted
        // employee request by the supplier's full output window, including reasoning.
        if (agentRequest && !rows.Any(r => r.Length == 2 && r[0] == "MAX OUTPUT" &&
            Regex.Replace(r[1], @"\s+", " ") == "MAXIMUM: 384K")) throw Unavailable();
        var outputLimit = agentRequest ? 384 * 1024 : OutputTokens;
        return decimal.Ceiling(100m * (ContextTokens * Math.Max(peakInput, peakCache) + outputLimit * peakOutput) / 1_000_000m) / 100m;
    }
}
