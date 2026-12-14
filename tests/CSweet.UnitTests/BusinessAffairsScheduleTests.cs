using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.UI.Components.BusinessAffairs;
using AffairsSchedule = CSweet.UI.Components.BusinessAffairs.AffairsSchedule;

namespace CSweet.UnitTests;

public sealed partial class BusinessAffairsTests
{
    [Theory]
    [InlineData("CA", "2026-12-01", "2026-12-12", "2027-03-01", "2028-12-31")]
    [InlineData("CA", "2024-02-29", "2026-12-12", "2026-02-28", "2028-02-29")]
    [InlineData("DE", "2026-12-01", "2026-12-12", "2027-06-01", null)]
    [InlineData("DE", "2025-03-01", "2027-01-01", "2026-06-01", "2027-06-01")]
    [InlineData("WY", "2025-04-21", "2026-12-12", "2026-04-01", "2027-04-01")]
    [InlineData("WY", "2026-01-05", "2027-01-01", "2027-01-01", null)]
    public void EstimatesKeepRecentAndNextCycles(string state, string formed, string today, string first, string? second)
    {
        var company = new AffairsCompany { Structure = "llc", State = state, Formed = DateOnly.Parse(formed) };
        var schedule = AffairsSchedule.For(company, DateOnly.Parse(today))!;
        Assert.StartsWith("https://", schedule.Source);
        var expected = second == null ? new[] { first } : new[] { first, second };
        Assert.Equal(expected, schedule.Candidates.Select(x => x.Date.ToString("yyyy-MM-dd")));
    }

    [Fact]
    public void UnknownOrExpiredRulesNeverOfferDates()
    {
        var company = new AffairsCompany { Structure = "llc", State = "CA", Formed = new(2026, 12, 1) };
        var today = AffairsSchedule.LastReviewed;
        Assert.Null(AffairsSchedule.For(company with { State = "FL" }, today));
        Assert.Null(AffairsSchedule.For(company with { Structure = "sole" }, today));
        Assert.Null(AffairsSchedule.For(company with { Formed = null }, today));
        Assert.Null(AffairsSchedule.For(company with { Formed = today.AddDays(1) }, today));
        Assert.Empty(AffairsSchedule.For(company, today.AddDays(91))!.Candidates);
        Assert.NotEmpty(AffairsSchedule.For(company, today.AddDays(90))!.Candidates);
    }

    [Fact]
    public async Task EstimateRequiresOwnerVerificationBeforeCalendarAndNeverStartsAnUnsupportedPacket()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        var item = new AffairsRecord { Title = "Statement", Topic = "follow-up",
            Source = "planning estimate", Due = new(2027, 2, 3) };
        Assert.Throws<ArgumentException>(() => AffairsConversation.Prepare(item, new()));
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: item), default);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetReminderAsync(org, account, new(1, item.Id, 7), default));
        Assert.Empty(db.Set<BusinessCalendarEvent>());
        await service.ChangeAsync(org, account, new(1, Guid.NewGuid(), Record: item with { Source = "registry" }), default);
        await service.SetReminderAsync(org, account, new(2, item.Id, 7), default);
        Assert.Single(db.Set<BusinessCalendarEvent>());
    }
}
