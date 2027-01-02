using CSweet.Application.WorkManagement;
using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class BusinessCalendarService
{
    public async Task DispatchDueAsync(CancellationToken token)
    {
        var ids = await db.Set<BusinessCalendarEvent>().AsNoTracking().Where(x => !x.Cancelled).Select(x => x.Id).ToListAsync(token);
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            await using var transaction = await Transaction(token);
            try
            {
                // All changes to the event row participate in serializable transactions. Updating its
                // concurrency token also makes dispatch conflict with cancellation and competing schedulers.
                var e = await db.Set<BusinessCalendarEvent>().SingleAsync(x => x.Id == id, token);
                if (e.Cancelled) continue;
                var now = clock.GetUtcNow();
                var exceptions = await db.Set<BusinessCalendarException>().Where(x => x.EventId == id).ToListAsync(token);
                var occurrences = Expand(e, exceptions, now.AddDays(31)).OrderBy(x =>
                    CalendarRecurrenceEngine.ToInstant(x.Input.StartLocal, x.Input.TimeZoneId)).ToArray();
                var records = await db.Set<BusinessCalendarDispatch>().Where(x => x.EventId == id).ToListAsync(token);
                var due = occurrences.Where(x => x.Input.Work != null &&
                    CalendarRecurrenceEngine.ToInstant(x.Input.StartLocal, x.Input.TimeZoneId) <= now).ToArray();
                var recurring = Input(e).Recurrence != null;
                var workRecords = records.Where(x => x.Kind == "work").ToArray();
                var byOccurrence = workRecords.ToLookup(x => x.OccurrenceLocal);
                var aliases = recurring ? await AliasedOccurrencesAsync(e,workRecords,token) : [];
                var touched = false;
                // Keep the current period eligible even when a long outage needs several passes.
                var remainingCatchUp = 32;
                foreach (var occurrence in due)
                {
                    if (!recurring && workRecords.Any(x => x.Status == "Delivered")) continue;
                    var record = byOccurrence[occurrence.Key].FirstOrDefault();
                    var repair = record != null;
                    if (record == null)
                    {
                        var dueAt = CalendarRecurrenceEngine.ToInstant(occurrence.Input.StartLocal, occurrence.Input.TimeZoneId);
                        // Instructions create one independently keyed assignment per period.
                        // Never backdate an edit, or repeatedly activate the same existing item.
                        var earlier = occurrence.Key != due[^1].Key;
                        var recover = earlier && recurring && occurrence.Input.Work!.Kind == "Instructions" &&
                            dueAt >= e.UpdatedAt && dueAt >= e.CreatedAt;
                        if (recover && remainingCatchUp-- <= 0) continue;
                        record = new BusinessCalendarDispatch { Id = Guid.NewGuid(), EventId = id,
                            OccurrenceLocal = occurrence.Key, DueAt = dueAt,
                            RecipientId = occurrence.Input.Work!.TargetOrganizationUserId };
                        db.Add(record); records.Add(record); touched = true;
                        if (earlier && !recover) { record.Status = "Skipped"; continue; }
                    }
                    else
                    {
                        if (!aliases.Contains(record.Id)) continue;
                        Change(e,e.SchedulingOrganizationUserId,"OccurrenceReconciled",
                            new { record.Id,record.OccurrenceLocal,previousWorkItemId=record.WorkItemId });
                        record.Revision++;
                        record.WorkItemId = null;
                        touched = true;
                    }
                    var actor = new CalendarActor(InstallationId: occurrence.Exception is null ? e.SchedulingInstallationId : occurrence.Exception.SchedulingInstallationId,
                        OrganizationUserId: occurrence.Exception is null ? e.SchedulingOrganizationUserId : occurrence.Exception.SchedulingOrganizationUserId);
                    try
                    {
                        var user = await Authorize(e.OrganizationId, actor, CalendarCapabilities.Schedule, token);
                        await ValidateAsync(e.OrganizationId, user, actor, occurrence.Input, token);
                        var assignment = occurrence.Input.Work!;
                        if (repair && (e.Revision != 1 || assignment.Kind != "Instructions" ||
                            assignment.TargetOrganizationUserId != record.RecipientId))
                            throw new InvalidOperationException("The series changed after a shared dispatch. Confirm the original period and recipient before scheduling it again.");
                        var key = WorkKey(id,occurrence.Key);
                        var workActor = new PersonalTodoActor(user.Id, actor.InstallationId);
                        PersonalTodoItem item;
                        if (assignment.Kind == "Instructions")
                        {
                            item = await work.AddAsync(e.OrganizationId, workActor,
                                new AddPersonalTodoItemRequest(occurrence.Input.Title, assignment.Instructions, "Medium",
                                    CalendarRecurrenceEngine.ToInstant(occurrence.Input.EndLocal, occurrence.Input.TimeZoneId), key,
                                    assignment.TargetOrganizationUserId, CorrelationId: recurring ? key : id.ToString()), token);
                        }
                        else
                        {
                            var existing = await db.CoreWorkTasks.SingleAsync(x => x.Id == assignment.ItemId && x.OrganizationId == e.OrganizationId, token);
                            item = await work.ActivateAsync(e.OrganizationId, workActor,
                                new ActivatePersonalTodoItemRequest(existing.Id, existing.Revision, key), token);
                        }
                        record.WorkItemId = item.Id; record.Status = "Delivered";
                    }
                    catch (System.Exception ex) when (ex is UnauthorizedAccessException or ArgumentException || (ex is InvalidOperationException && !IsDatabaseFailure(ex)))
                    {
                        record.Status = "Blocked"; record.Error = ex.Message;
                        AddReminder(e, e.OwnerOrganizationUserId, $"Scheduled work blocked: {occurrence.Input.Title}. {ex.Message}", record.DueAt, now);
                    }
                }

                // One reminder per occurrence/recipient/offset. During recovery only the latest due
                // reminder for each recipient is delivered; older keys remain durable skipped records.
                var candidates = occurrences.SelectMany(o => (o.Input.ReminderMinutes ?? []).Distinct()
                    .SelectMany(minutes => (o.Input.AttendeeIds ?? []).Append(e.OwnerOrganizationUserId).Distinct()
                        .Select(recipient => new { Occurrence = o, Minutes = minutes, Recipient = recipient,
                            DueAt = CalendarRecurrenceEngine.ToInstant(o.Input.StartLocal, o.Input.TimeZoneId).AddMinutes(-minutes) })))
                    .Where(x => x.DueAt <= now && !records.Any(r => r.OccurrenceLocal == x.Occurrence.Key &&
                        r.Kind == $"reminder:{x.Minutes}" && r.RecipientId == x.Recipient)).ToArray();
                foreach (var group in candidates.GroupBy(x => x.Recipient))
                {
                    var latest = group.OrderByDescending(x => x.DueAt).First();
                    foreach (var candidate in group)
                    {
                        db.Add(new BusinessCalendarDispatch { Id = Guid.NewGuid(), EventId = id, OccurrenceLocal = candidate.Occurrence.Key,
                            Kind = $"reminder:{candidate.Minutes}", RecipientId = candidate.Recipient, DueAt = candidate.DueAt,
                            Status = ReferenceEquals(candidate, latest) ? "Delivered" : "Skipped" });
                        touched = true;
                    }
                    if (!await db.CoreOrganizationUsers.AnyAsync(x => x.Id == group.Key && x.OrganizationId == e.OrganizationId && x.IsActive, token)) continue;
                    var reminder = AddReminder(e, group.Key, latest.Occurrence.Input.Title,
                        CalendarRecurrenceEngine.ToInstant(latest.Occurrence.Input.StartLocal, latest.Occurrence.Input.TimeZoneId), now);
                    var installation = await db.CoreOrganizationUsers.Where(x => x.Id == group.Key && x.OrganizationId == e.OrganizationId)
                        .Select(x => x.AgentInstallationId).SingleAsync(token);
                    if (installation is { } installationId)
                    {
                        db.Add(new AgentPlatformEventOutboxItem { Id = reminder.Id, OrganizationId = e.OrganizationId,
                            TargetInstallationId = installationId, EventType = CalendarEvents.ReminderDue,
                            DataJson = Encode(new CalendarReminderDueEvent(reminder.Id, id, reminder.Start, reminder.Title, group.Key)),
                            IdempotencyKey = $"calendar-reminder:{reminder.Id:N}", OccurredAt = now, NextAttemptAt = now });
                    }
                }
                if (touched)
                {
                    // Do not increment the public event revision for delivery progress; a separate
                    // concurrency write still participates in the serializable event snapshot.
                    db.Entry(e).Property(x => x.UpdatedAt).IsModified = true;
                    await db.SaveChangesAsync(token);
                }
                if (transaction != null) await transaction.CommitAsync(token);
            }
            catch (System.Exception ex) when (ex is DbUpdateException || IsRetryableTransactionConflict(ex))
            {
                if (transaction != null) await transaction.RollbackAsync(token);
                // A competing scheduler or editor won. Retry from a fresh snapshot next pulse.
            }
            finally { db.ChangeTracker.Clear(); }
        }
    }

    private static string WorkKey(Guid series, DateTime occurrence) => $"calendar:{series:N}:{occurrence.Ticks}:work";

    // Before occurrence-scoped correlation a later dispatch could point to the first period's
    // task. Only recover a provable alias. Preserve the original task and every skipped period.
    private async Task<HashSet<Guid>> AliasedOccurrencesAsync(BusinessCalendarEvent series,
        BusinessCalendarDispatch[] records, CancellationToken token)
    {
        var duplicates = records.Where(r => r.Status == "Delivered" && r.WorkItemId.HasValue)
            .GroupBy(r => r.WorkItemId!.Value).Where(g => g.Count() > 1).ToArray();
        if (duplicates.Length == 0) return [];
        var ids = duplicates.Select(g => g.Key).ToArray();
        var correlation = series.Id.ToString();
        var originals = await db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == series.OrganizationId &&
            ids.Contains(t.Id) && t.CorrelationId == correlation)
            .ToDictionaryAsync(t => t.Id,t => t.CreationIdempotencyKey,token);
        var aliases = new HashSet<Guid>();
        foreach (var group in duplicates)
        {
            if (!originals.TryGetValue(group.Key,out var key)) continue;
            var original = group.SingleOrDefault(d => WorkKey(series.Id,d.OccurrenceLocal) == key);
            if (original == null) continue;
            foreach (var other in group.Where(d => d.Id != original.Id && d.RecipientId == original.RecipientId))
                aliases.Add(other.Id);
        }
        return aliases;
    }

    private static bool IsDatabaseFailure(System.Exception error) =>
        error is System.Data.Common.DbException or DbUpdateException ||
        error.InnerException is { } inner && IsDatabaseFailure(inner);

    private static bool IsRetryableTransactionConflict(System.Exception error) =>
        error is Npgsql.PostgresException { SqlState: "40001" or "40P01" } ||
        error.InnerException is { } inner && IsRetryableTransactionConflict(inner);
    private BusinessCalendarReminder AddReminder(BusinessCalendarEvent e, Guid recipient, string title, DateTimeOffset start, DateTimeOffset now)
    {
        var reminder = new BusinessCalendarReminder { Id = Guid.NewGuid(), OrganizationId = e.OrganizationId,
            EventId = e.Id, RecipientId = recipient, Title = title, Start = start, CreatedAt = now };
        db.Add(reminder); return reminder;
    }
}
