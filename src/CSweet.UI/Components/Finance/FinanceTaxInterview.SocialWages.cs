using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.Finance;

public partial class FinanceTaxInterview
{
    public sealed record CoveredPay(decimal Box1, decimal Box3, decimal Box7);
    public sealed record WageReview(string Key, bool Joint, IReadOnlyList<CoveredPay> Jobs);

    [Parameter] public WageReview? SocialJobs { get; set; }

    private const int MaxJobs = 16;
    private readonly string[] _owners = new string[MaxJobs];

    internal static WageReview? ReadSocialJobs(string field, string answer)
    {
        if (field is not ("sswages" or "spousewages") || ReadField("personal 2025", answer) != field) return null;
        var lines = answer.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n');
        const string marker = "Schedule SE jobs · ";
        if (lines[^2] != "" || !lines[^3].StartsWith(marker, StringComparison.Ordinal) ||
            lines[^3].Length > 640 || lines.Count(line => line.StartsWith(marker, StringComparison.Ordinal)) != 1)
            return null;
        var parts = lines[^3][marker.Length..].Split(' ');
        int count = parts.Length - 2;
        if (count is < 1 or > MaxJobs || parts[0] is not ("joint" or "single") ||
            (parts[0] == "single" && field == "spousewages") ||
            !Regex.IsMatch(parts[1], @"\A[0-9a-f]{16}\z") ||
            !lines.Any(line => line.StartsWith($"W-2s {count}/{count} · ", StringComparison.Ordinal))) return null;
        var jobs = new List<CoveredPay>();
        foreach (string part in parts.Skip(2))
        {
            var amounts = part.Split(',');
            if (amounts.Length != 3 || amounts.Any(a => !Regex.IsMatch(a, @"\A(?:0|[1-9][0-9]{0,7})\.[0-9]{2}\z")))
                return null;
            decimal Box(int i) => decimal.Parse(amounts[i], CultureInfo.InvariantCulture);
            jobs.Add(new(Box(0), Box(1), Box(2)));
        }
        return new(parts[1], parts[0] == "joint", jobs);
    }

    private static string Pay(decimal value) => value.ToString("C2", CultureInfo.GetCultureInfo("en-US"));
    private string? WageAssignment(WageReview review)
    {
        var codes = review.Joint ? _owners.Take(review.Jobs.Count).ToArray() : Enumerable.Repeat("p", review.Jobs.Count).ToArray();
        return codes.All(c => c is "p" or "s") ? string.Concat(codes) : null;
    }

    private static string AssignedTotal(WageReview review, string codes, char owner)
    {
        var total = review.Jobs.Where((_, i) => codes[i] == owner).Sum(job => job.Box3 + job.Box7);
        return decimal.Round(total, 0, MidpointRounding.AwayFromZero).ToString("C0", CultureInfo.GetCultureInfo("en-US"));
    }

    private Task StageWages() =>
        SocialJobs is { } review && WageAssignment(review) is { } codes
            ? Stage.InvokeAsync($"se wages {Year} {review.Key} {codes}") : Task.CompletedTask;
}
