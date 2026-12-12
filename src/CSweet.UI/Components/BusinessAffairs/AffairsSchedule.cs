using CSweet.Contracts.BusinessAffairs;

namespace CSweet.UI.Components.BusinessAffairs;

// Owner planning only. This helper has no access to Calendar, agents, or the register.
public sealed record AffairsSchedule(string Source, DateOnly Reviewed, AffairsCandidate[] Candidates)
{
    public static readonly DateOnly LastReviewed = new(2026, 12, 12);
    public static bool NeedsReview(DateOnly today) => today < LastReviewed || today > LastReviewed.AddDays(90);

    public static AffairsSchedule? For(AffairsCompany company, DateOnly today)
    {
        if (company is not { Structure: "llc", Formed: { Year: >= 1900 and <= 2198 } formed } ||
            formed > today || today.Year > 2198) return null;
        var source = company.State switch
        {
            "CA" => "https://bpd.cdn.sos.ca.gov/bizfile/welcome-letter-llc.pdf",
            "DE" => "https://corp.delaware.gov/alt-entitytaxinstructions/",
            "WY" => "https://sos.wyo.gov/Business/docs/HowToCreateAWyomingCompany.pdf",
            _ => null
        };
        if (source == null) return null;
        if (NeedsReview(today)) return new(source, LastReviewed, []);

        List<AffairsCandidate> dates = [];
        if (company.State == "CA" && formed.AddDays(90) >= today.AddYears(-1))
            dates.Add(new("Initial Statement of Information", formed.AddDays(90), "90 days after registration"));
        // Keep the most recent elapsed cycle visible when the year changes.
        var step = company.State == "CA" ? 2 : 1;
        var year = formed.Year + Math.Max(1, (today.Year - formed.Year) / step) * step;
        AffairsCandidate Cycle(int y) => company.State switch
        {
            "CA" => new("Biennial Statement of Information", new(y, formed.Month, DateTime.DaysInMonth(y, formed.Month)),
                "End of the registration month every two years"),
            "DE" => new($"LLC annual tax for {y - 1}", new(y, 6, 1), "June 1 for the previous calendar year"),
            "WY" => new("Annual report", new(y, formed.Month, 1), "First day of the anniversary month"),
            _ => throw new InvalidOperationException()
        };
        if (Cycle(year).Date >= today && year - step > formed.Year) dates.Add(Cycle(year - step));
        dates.Add(Cycle(year));
        if (Cycle(year).Date < today) dates.Add(Cycle(year + step));
        return new(source, LastReviewed, dates.ToArray());
    }
}

public sealed record AffairsCandidate(string Title, DateOnly Date, string Basis);
