namespace CSweet.Contracts.Core;

// An owner recording what they saw outside C-Sweet. This is never a transmission,
// signature, filing authority acknowledgement, payment, or completion of a review.
public sealed record FilingReport(int Year, string Jurisdiction, string Outcome)
{
    // Preserve the serialized request digest for every pre-alias retry.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Entity { get; init; }
}
public sealed record FilingEntry(Guid Request, DateOnly Date, FilingReport Report);

public static class FilingLog
{
    public const string Submitted = "Submitted", Accepted = "Accepted", Rejected = "Rejected",
        Resubmitted = "Resubmitted", Undo = "Undo";

    public static bool ValidEntity(string? name) => name is null || (name.Length is >= 1 and <= 20 &&
        char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || c == '-'));

    public static IEnumerable<FilingEntry> For(BookData data, int year, string area, string? entity = null) =>
        data.FilingHistory.Where(e => e.Report.Year == year && e.Report.Jurisdiction == area && e.Report.Entity == entity);

    public static string[] Choices(FilingEntry? latest) => latest?.Report.Outcome switch
    {
        null => [Submitted],
        Submitted or Resubmitted => [Accepted, Rejected, Undo],
        Rejected => [Resubmitted, Undo],
        _ => [Undo]
    };
}
