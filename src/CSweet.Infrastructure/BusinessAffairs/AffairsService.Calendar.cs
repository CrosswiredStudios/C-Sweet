using CSweet.Application.WorkManagement;
using CSweet.Contracts.BusinessAffairs;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService
{
    public async Task SetReminderAsync(Guid org, Guid user, AffairsReminder command, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (row, data) = await Load(org, ct);
        CheckRevision(row, command.Revision);
        var record = data.Records.SingleOrDefault(x => x.Id == command.RecordId) ?? throw new KeyNotFoundException();
        var due = record.Due ?? throw new ArgumentException("Add a confirmed date first.");
        var principal = new CalendarActor(ApplicationUserId: user);
        if (command.DaysBefore is { } days)
        {
            if (record.Source == "planning estimate")
                throw new ArgumentException("Verify the date and update its source before adding an alert.");
            if (record.ReminderId != null || command.Detach || days is < 0 or > 30)
                throw new ArgumentException("Choose a lead time of 0 to 30 days on a record without a reminder.");
            var day = due.AddDays(-days);
            var local = day.ToDateTime(new TimeOnly(9, 0));
            var anchor = new DateTimeOffset(local, TimeSpan.Zero);
            var view = await calendar.ReadAsync(org, principal, new(anchor.AddDays(-1), anchor.AddDays(1)), ct);
            if (!view.CanCreate || view.ActorId != actor) throw new UnauthorizedAccessException();
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(view.TimeZoneId, out var zone) ||
                zone.IsAmbiguousTime(local) || zone.IsInvalidTime(local) || TimeZoneInfo.ConvertTimeToUtc(local, zone) <= Now)
                throw new ArgumentException("Select a future reminder at 9 AM in the business time zone.");
            // The Calendar service and this register use the request's scoped context.
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            var key = $"affairs:{record.Id:N}:{record.ReminderGeneration}:{day.DayNumber}";
            var result = await calendar.CreateAsync(org, principal, new(new("Review business paperwork",
                local, local.AddMinutes(10), view.TimeZoneId, ReminderMinutes: [0]), key), ct);
            if (result.Id == Guid.Empty || result.OwnerOrganizationUserId != actor || result.Cancelled ||
                result.Event.StartLocal != local || result.Event.TimeZoneId != view.TimeZoneId)
                throw new DbUpdateConcurrencyException();
            record.ReminderId = result.Id;
            record.CalendarRevision = result.Revision;
            record.ReminderDate = day;
            record.ReminderZone = view.TimeZoneId;
            Log(org, actor, "Calendar reminder created", record.Id);
            await Save(row, data, ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return;
        }

        if (record.ReminderId is not { } id || record.CalendarRevision is not { } revision)
            throw new ArgumentException("This record has no linked reminder.");
        record.ReminderId = null;
        record.CalendarRevision = null;
        record.ReminderDate = null;
        record.ReminderZone = null;
        record.ReminderGeneration++;
        Log(org, actor, command.Detach ? "Calendar link removed" : "Calendar reminder cancelled", record.Id);
        if (command.Detach)
        {
            await Save(row, data, ct);
            return;
        }
        // CancelAsync checks rights and revision, then commits these changes and cancellation together.
        row.Revision++;
        row.ProtectedData = storage.Seal(org, System.Text.Json.JsonSerializer.Serialize(data));
        await calendar.CancelAsync(org, principal, new(id, revision), ct);
    }
}
