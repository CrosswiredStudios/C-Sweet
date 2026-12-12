using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.BusinessAffairsWorkflow.Tests;

public sealed partial class BusinessAffairsJourneyTests
{
    [Theory]
    [InlineData("permit", "notice", true)]
    [InlineData("annual-report", "registry", false)]
    [InlineData("agreement", "agreement", true)]
    public async Task RenewalReviewSchedulesOnlyOneCalendarEventAndCancelsTheRightRevision(
        string topic, string category, bool loseReceipt)
    {
        await BindAsync(topic);
        var accepted = new Dictionary<string, CalendarEventView>();
        var creates = new List<CreateCalendarEventRequest>();
        var cancels = new List<CancelCalendarEventRequest>();
        const string zone = "America/Los_Angeles";
        var local = new DateTime(2028, 5, 26, 9, 0, 0, DateTimeKind.Unspecified);
        var instant = new DateTimeOffset(local, TimeSpan.FromHours(-7));
        platform.RegisterCapability<CalendarQuery, BusinessCalendarView>(CalendarCapabilities.Read, (q, _) =>
        {
            Assert.InRange(instant, q.From, q.To);
            return Task.FromResult(new BusinessCalendarView(zone, 1, self, true, false, [],
                accepted.Values.Where(x => !x.Cancelled).Select(x =>
                    new CalendarOccurrence(x.Id, local, instant, instant.AddMinutes(10), x, x.Event)).ToArray()));
        });
        platform.RegisterCapability<CreateCalendarEventRequest, CalendarEventView>(CalendarCapabilities.Create, (r, _) =>
        {
            creates.Add(r);
            accepted.TryAdd(r.IdempotencyKey, new(Guid.NewGuid(), 7, self, r.Event, false, true));
            if (loseReceipt && creates.Count == 1)
                throw new PlatformCapabilityException(CalendarCapabilities.Create, PlatformCapabilityErrorCode.Conflict, "lost acknowledgement");
            return Task.FromResult(accepted[r.IdempotencyKey]);
        });
        platform.RegisterCapability<CancelCalendarEventRequest, CalendarEventView>(CalendarCapabilities.Cancel, (r, _) =>
        {
            cancels.Add(r);
            var current = Assert.Single(accepted);
            Assert.Equal(current.Value.Id, r.EventId);
            Assert.Equal(7, r.ExpectedRevision);
            return Task.FromResult(accepted[current.Key] = current.Value with { Cancelled = true, Revision = 8 });
        });

        await Say("start " + topic);
        await Say("due 2028-05-26 " + category);
        var old = Command(await Say("reminder"), "remind");
        await ConfirmAsync("share");
        if (topic != "agreement")
        {
            await ConfirmAsync("research");
            await ConfirmAsync("guide");
        }
        await Say(old);
        Assert.Empty(creates);
        var preview = await Say("reminder");
        Assert.Contains("shared business calendar", preview);
        var command = Command(preview, "remind");
        var turn = Guid.NewGuid();
        if (loseReceipt)
        {
            await Say(command, turn);
            Assert.Single(accepted);
            Assert.Contains("unconfirmed", await Say("status"));
            Assert.Equal(command, Command(await Say("reminder"), "remind"));
        }
        Assert.Contains("Scheduled on Calendar", await Say(command, turn));
        await Say(command, turn);
        await Say(command);
        Assert.Equal(loseReceipt ? 2 : 1, creates.Count);
        var saved = Assert.Single(accepted);
        Assert.All(creates, r => Assert.Equal(saved.Key, r.IdempotencyKey));
        Assert.Equal(local, saved.Value.Event.StartLocal);
        Assert.Equal(DateTimeKind.Unspecified, saved.Value.Event.StartLocal.Kind);
        Assert.Equal(zone, saved.Value.Event.TimeZoneId);
        Assert.Equal("Review paperwork · #1", saved.Value.Event.Title);
        Assert.Null(saved.Value.Event.Description);
        Assert.Null(saved.Value.Event.Work);
        Assert.Equal(owner, Assert.Single(saved.Value.Event.AttendeeIds!));
        Assert.Equal(0, Assert.Single(saved.Value.Event.ReminderMinutes!));
        Assert.Contains("calendar link", await Say("clear date"));
        Assert.Contains("calendar link", await Say(Command(await Say("packet"), "forget")));
        var cancel = Command(await Say("reminder"), "cancel");
        var cancellation = Guid.NewGuid();
        Assert.Contains("cancelled", await Say(cancel, cancellation));
        await Say(cancel, cancellation);
        Assert.True(Assert.Single(accepted).Value.Cancelled);
        Assert.Single(cancels);
        await Say(command);
        Assert.Single(accepted);
        Assert.Contains("No date recorded", await Say("clear date"));
    }
}
