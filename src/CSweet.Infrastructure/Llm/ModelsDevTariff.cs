using System.Globalization;
using System.Text.Json;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.Llm;

// Models.dev v2 text prices are USD per million tokens. Keep the supplier's complete
// cost object on the immutable version so the calculation can be audited later.
public sealed class ModelsDevTariff
{
    private readonly JsonElement cost, input, output;
    private ModelsDevTariff(JsonElement cost, JsonElement input, JsonElement output) =>
        (this.cost, this.input, this.output) = (cost, input, output);

    public static ModelsDevTariff? Read(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        var cost = document.RootElement.Clone();
        var text = Field(cost, "text");
        var input = Field(text, "input");
        var output = Field(text, "output");
        if (!TokenUnit(input) || !TokenUnit(output) || Number(input, "price") is null || Number(output, "price") is null)
            return null;
        return new(cost, input, output);
    }

    public ModelListPrice Preview(DateTimeOffset checkedAt) => new(Number(input, "price")!.Value,
        Number(output, "price")!.Value, Number(Field(input, "cache"), "read"),
        Field(cost, "multipliers").ValueKind == JsonValueKind.Array ||
        Field(input, "overrides").ValueKind == JsonValueKind.Array || Field(output, "overrides").ValueKind == JsonValueKind.Array, checkedAt);

    public (decimal? Low, decimal? High) Estimate(AgentRunLog call)
    {
        long? inputCount = call.ReportedInputTokens ?? call.TokenInputCount;
        long? outputCount = call.ReportedOutputTokens ?? call.TokenOutputCount;
        if (inputCount is null or < 0 || outputCount is null or < 0 ||
            call.TokenCachedInputCount < 0 || call.TokenCachedInputCount > inputCount ||
            call.TokenReasoningCount < 0 || call.TokenReasoningCount > outputCount) return default;
        var when = call.ProviderStartedAt ?? call.StartedAt;
        try
        {
            var prompt = Charge(input, inputCount.Value, call.TokenCachedInputCount, false, inputCount.Value, when);
            var completion = Charge(output, outputCount.Value, call.TokenReasoningCount, true, inputCount.Value, when);
            var low = (prompt.Low + completion.Low) / 1_000_000m;
            var high = (prompt.High + completion.High) / 1_000_000m;
            if (cost.TryGetProperty("multipliers", out var multipliers))
            {
                foreach (var rule in multipliers.EnumerateArray())
                {
                    var matches = Matches(Field(rule, "when"), inputCount.Value, when);
                    if (matches == false) continue;
                    var factor = Field(rule, "factor");
                    if (factor.ValueKind == JsonValueKind.Object && !factor.TryGetProperty("text", out factor)) continue;
                    var value = Amount(factor);
                    low *= matches.HasValue ? value : Math.Min(value, 1);
                    high *= matches.HasValue ? value : Math.Max(value, 1);
                }
            }
            return (low, high);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            return default;
        }
    }

    private static (decimal Low, decimal High) Charge(JsonElement rate, long count, int? subset,
        bool isOutput, long context, DateTimeOffset when)
    {
        var result = AtRate(rate, rate, count, subset, isOutput);
        if (!rate.TryGetProperty("overrides", out var overrides)) return result;
        foreach (var rule in overrides.EnumerateArray())
        {
            var matches = Matches(Field(rule, "when"), context, when);
            if (matches == false) continue;
            var other = AtRate(rule, rate, count, subset, isOutput);
            result = matches == true ? other : (Math.Min(result.Low, other.Low), Math.Max(result.High, other.High));
        }
        return result;
    }

    private static (decimal Low, decimal High) AtRate(JsonElement rate, JsonElement fallback, long count, int? subset, bool isOutput)
    {
        if (!TokenUnit(rate)) throw new FormatException();
        var basic = Number(rate, "price") ?? Amount(Field(fallback, "price"));
        var cache = Field(rate, "cache");
        if (cache.ValueKind == JsonValueKind.Undefined) cache = Field(fallback, "cache");
        var special = isOutput ? Number(rate, "reasoning") ?? Number(fallback, "reasoning") ?? basic : Number(cache, "read") ?? basic;
        var min = basic;
        var max = basic;
        if (!isOutput && Field(cache, "write") is { ValueKind: not JsonValueKind.Undefined } write)
        {
            var prices = write.ValueKind == JsonValueKind.Object
                ? write.EnumerateObject().Select(x => Amount(x.Value)).ToArray() : [Amount(write)];
            foreach (var price in prices) { min = Math.Min(min, price); max = Math.Max(max, price); }
        }
        if (subset is not int known) return (count * Math.Min(min, special), count * Math.Max(max, special));
        return ((count - known) * min + known * special, (count - known) * max + known * special);
    }

    // A missing billing dimension (for example a regional holiday or a negotiated tier)
    // leaves both possibilities in the estimate. Known context and UTC windows narrow it.
    private static bool? Matches(JsonElement conditions, long context, DateTimeOffset when)
    {
        if (conditions.ValueKind != JsonValueKind.Object) return null;
        var results = conditions.EnumerateObject().Select(p => p.Name switch
        {
            "all" => Combine(p.Value.EnumerateArray().Select(x => Matches(x, context, when)), true),
            "any" => Combine(p.Value.EnumerateArray().Select(x => Matches(x, context, when)), false),
            "not" => !Matches(p.Value, context, when),
            "holiday" when p.Value.ValueKind == JsonValueKind.Object && p.Value.EnumerateObject().Count() == 1 &&
                Field(p.Value, "equals") is { ValueKind: JsonValueKind.String } region && region.GetString() == "CN" =>
                ChinaPublicHoliday(when),
            "utc_days" when Field(p.Value, "in").ValueKind == JsonValueKind.Array =>
                Field(p.Value, "in").EnumerateArray().Any(day => day.GetString() == when.UtcDateTime.ToString("ddd", CultureInfo.InvariantCulture).ToLowerInvariant()),
            "context" => Compare(p.Value, context, x => x.GetDecimal()),
            "utc_hours" => Compare(p.Value, (decimal)when.UtcDateTime.TimeOfDay.TotalMinutes,
                x => TimeOnly.ParseExact(x.GetString()!, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan().Ticks / (decimal)TimeSpan.TicksPerMinute),
            _ => null
        });
        return Combine(results, true);
    }

    // Official annual State Council schedules, including observed public holidays.
    // https://en.bjhd.gov.cn/workinginhaidian/supportingservices/publicholidays/202512/t20251211_4797062.shtml
    // https://english.www.gov.cn/policies/latestreleases/202611/06/content_WS6aed74dcc6d00ca5f9a0e22e.html
    private static bool? ChinaPublicHoliday(DateTimeOffset instant)
    {
        var date = instant.ToOffset(TimeSpan.FromHours(8));
        var day = date.Month * 100 + date.Day;
        return date.Year switch
        {
            2026 => day is >= 101 and <= 103 or >= 215 and <= 223 or >= 404 and <= 406 or >= 501 and <= 505
                or >= 619 and <= 621 or >= 925 and <= 927 or >= 1001 and <= 1007,
            2027 => day is >= 101 and <= 103 or >= 205 and <= 213 or >= 403 and <= 405 or >= 501 and <= 505
                or 609 or 915 or >= 1001 and <= 1007,
            _ => null
        };
    }

    private static bool? Compare(JsonElement terms, decimal value, Func<JsonElement, decimal> number) =>
        Combine(terms.EnumerateObject().Select<JsonProperty, bool?>(p => p.Name switch
        {
            "gt" => value > number(p.Value), "gte" => value >= number(p.Value),
            "lt" => value < number(p.Value), "lte" => value <= number(p.Value),
            "equals" => value == number(p.Value), _ => null
        }), true);

    private static bool? Combine(IEnumerable<bool?> values, bool all)
    {
        bool? result = all;
        foreach (var value in values)
        {
            if (value == !all) return !all;
            if (value is null) result = null;
        }
        return result;
    }

    private static JsonElement Field(JsonElement x, string name) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var field) ? field : default;
    private static bool TokenUnit(JsonElement x) =>
        Field(x, "unit") is { ValueKind: JsonValueKind.Undefined } || Field(x, "unit") is { ValueKind: JsonValueKind.String } u && u.GetString() == "token";
    private static decimal? Number(JsonElement x, string name) =>
        Field(x, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDecimal(out var d) && d >= 0 ? d : null;
    private static decimal Amount(JsonElement x) =>
        x.ValueKind == JsonValueKind.Number && x.TryGetDecimal(out var d) && d >= 0 ? d : throw new FormatException();
}
