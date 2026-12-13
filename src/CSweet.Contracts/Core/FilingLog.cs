namespace CSweet.Contracts.Core;

// An owner recording what they saw outside C-Sweet. This is never a transmission,
// signature, filing authority acknowledgement, payment, or completion of a review.
public sealed record FilingReport(int Year, string Jurisdiction, string Outcome);
public sealed record FilingEntry(Guid Request, DateOnly Date, FilingReport Report);

public static class FilingLog
{
    public const string Submitted = "Submitted", Accepted = "Accepted", Rejected = "Rejected",
        Resubmitted = "Resubmitted", Undo = "Undo";

    public static IEnumerable<FilingEntry> For(BookData data, int year, string area) =>
        data.FilingHistory.Where(e => e.Report.Year == year && e.Report.Jurisdiction == area);

    public static string[] Choices(FilingEntry? latest) => latest?.Report.Outcome switch
    {
        null => [Submitted],
        Submitted or Resubmitted => [Accepted, Rejected, Undo],
        Rejected => [Resubmitted, Undo],
        _ => [Undo]
    };
}
