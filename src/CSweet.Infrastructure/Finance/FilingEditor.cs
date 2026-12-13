using CSweet.Contracts.Core;

namespace CSweet.Infrastructure.Finance;

internal sealed partial class BookEditor
{
    private string RecordFiling()
    {
        if (currency != "USD" || c.Filing is not { } report ||
            report.Year < 1901 || report.Year >= today.Year ||
            !FinanceHandoffs.Jurisdictions.Contains(report.Jurisdiction))
            throw Invalid("Choose a completed calendar year and a US jurisdiction in a USD book.");

        if (!FilingLog.ValidEntity(report.Entity))
            throw Invalid("Use a short entity alias with lowercase letters and hyphens only.");
        var latest = FilingLog.For(data, report.Year, report.Jurisdiction, report.Entity).LastOrDefault();
        if (c.Target != latest?.Request || !FilingLog.Choices(latest).Contains(report.Outcome))
            throw Invalid("Check the latest reported filing event before recording another.");
        var label = $"Owner report · {report.Jurisdiction} {report.Year}";
        if (report.Entity != null) label += $" · {report.Entity}";
        if (report.Outcome == FilingLog.Undo)
        {
            if (latest == null) throw Invalid("Choose the last event to correct.");
            data.FilingHistory.Remove(latest);
            return $"{label} · corrected entry {latest.Request:N} ({latest.Report.Outcome} on {latest.Date:yyyy-MM-dd})";
        }
        if (c.Date.Year <= report.Year || c.Date > today || (latest != null && c.Date < latest.Date))
            throw Invalid("Use the actual event date after year-end, in sequence and no later than today.");
        data.FilingHistory.Add(new(c.RequestId, c.Date, report));
        return $"{label} · {report.Outcome} on {c.Date:yyyy-MM-dd}";
    }
}
