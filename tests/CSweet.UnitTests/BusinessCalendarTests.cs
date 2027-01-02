using CSweet.Application.WorkManagement;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UI.Services;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class BusinessCalendarTests
{
    private sealed class Reporter(bool reread, Dictionary<Guid,DateTimeOffset> ledger) : CSweetAgentBase
    {
        public override string AgentId => reread ? "reports.peer" : "reports.assigned";
        public override string Version => "1.0.0";
        public override async Task<PersonalTodoResult> HandlePersonalTodoAsync(PersonalTodoItem item,
            AgentRuntimeContext context, CancellationToken cancellationToken)
        {
            if (reread)
            {
                var directory = await context.Platform.PersonalTodo.ListAsync(cancellationToken);
                var retained = Assert.Single(directory.Boards.SelectMany(b => b.Items), t => t.Id == item.Id);
                Assert.Equal((item.OwnerOrganizationUserId, item.DueDate), (retained.OwnerOrganizationUserId, retained.DueDate));
                item = retained;
            }
            // A second execution is a failure even if the platform later deduplicates completion.
            ledger.Add(item.Id,item.DueDate!.Value);
            return PersonalTodoResult.Completed($"Report for {item.DueDate:yyyy-MM}");
        }
    }

    private sealed class Scheduler(string identity) : CSweetAgentBase
    {
        public override string AgentId => identity;
        public override string Version => "1.0.0";

        protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
            AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken token)
        {
            var command = request.Arguments.Deserialize<CreateCalendarEventRequest>(JsonSerializerOptions.Web)!;
            var series = await context.Platform.Calendar.ScheduleAsync(command,token);
            return AgentWorkResult.Success(series);
        }
    }

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false,false,null)]
    [InlineData(true,false,null)]
    [InlineData(false,true,null)]
    [InlineData(true,true,null)]
    [InlineData(false,true,"revoke")]
    [InlineData(true,true,"edit")]
    [InlineData(false,false,"cancel")]
    public async Task O1_duplicate_trigger_preserves_two_identical_monthly_assignments(bool alternate,bool legacy,string? change)
    {
        await using var f = await Fixture.Create();
        var start = f.Start.AddMonths(1);
        var recipient = f.Owner;
        if (change == "revoke")
        {
            (await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == f.Owner)).PermissionLevel =
                OrganizationPermissionLevel.Manager;
            recipient = (await f.Member(OrganizationPermissionLevel.Contributor)).OrganizationUserId!.Value;
            (await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == recipient)).ReportsToOrganizationUserId = f.Owner;
            await f.Db.SaveChangesAsync();
        }
        var command = new CreateCalendarEventRequest(Event(start) with {
            Title="Reconcile ledger", Recurrence=new("Monthly",Count:2),
            Work=new("Instructions",recipient,"Reconcile the ledger for this period.")
        },"authorized-reconciliation");
        async Task<Guid> Deliver(bool substitute)
        {
            var runtime = new AgentTestRuntime().RegisterCapability<CreateCalendarEventRequest,CalendarEventView>(
                CalendarCapabilities.Schedule,(request,token) => f.Service.CreateAsync(f.Org,f.Actor,request,token));
            var host = new AgentTestHost(new Scheduler(substitute ? "operations.peer" : "operations.scheduler"),runtime);
            var result = await host.ExecuteCapabilityAsync("schedule",command);
            Assert.True(result.Succeeded,result.Error);
            await f.Service.DispatchDueAsync(default);
            return result.Value!.Value.Deserialize<CalendarEventView>(JsonSerializerOptions.Web)!.Id;
        }
        f.Clock.Now = new DateTimeOffset(start,TimeSpan.Zero);
        if (legacy)
        {
            // Historical dispatch recorded the same item for two different due periods.
            var original = await f.Service.CreateAsync(f.Org,f.Actor,command,default);
            var engine = new WorkItemMutationEngine(f.Db,f.Clock);
            var item = await engine.AddAsync(f.Org,new(f.Owner,null),
                new(command.Event.Title,command.Event.Work!.Instructions,"Medium",f.Clock.Now.AddHours(1),
                    $"calendar:{original.Id:N}:{start.Ticks}:work",recipient,CorrelationId:original.Id.ToString()),default);
            foreach (var date in new[] { start,start.AddMonths(1) })
                f.Db.Add(new BusinessCalendarDispatch { Id=Guid.NewGuid(), EventId=original.Id,
                    OccurrenceLocal=date, DueAt=new(date,TimeSpan.Zero), RecipientId=recipient,
                    Status="Delivered", WorkItemId=item.Id });
            await f.Db.SaveChangesAsync();
            f.Db.ChangeTracker.Clear();
        }
        var series = await Deliver(alternate);
        var first = await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync();
        Assert.Equal(series,await Deliver(!alternate));
        Assert.Equal(first.Id,(await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync()).Id);
        if (change == "revoke")
        {
            (await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == recipient)).ReportsToOrganizationUserId = null;
            await f.Db.SaveChangesAsync();
        }
        if (change == "edit")
            await f.Service.UpdateAsync(f.Org,f.Actor,new(series,1,command.Event with { Title="Updated request" }),default);
        if (change == "cancel")
            await f.Service.CancelAsync(f.Org,f.Actor,new(series,1,start.AddMonths(1)),default);
        f.Clock.Now = f.Clock.Now.AddMonths(1);
        Assert.Equal(series,await Deliver(alternate));
        Assert.Equal(series,await Deliver(!alternate));
        var deliveries = await f.Db.Set<BusinessCalendarDispatch>().AsNoTracking()
            .Where(d => d.EventId == series && d.Kind == "work").OrderBy(d => d.OccurrenceLocal).ToArrayAsync();
        if (change != null)
        {
            Assert.Equal(first.Id,(await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync()).Id);
            Assert.Equal(first.Id,deliveries[0].WorkItemId);
            if (change == "cancel") Assert.Single(deliveries);
            else
            {
                Assert.Equal(2,deliveries.Length);
                Assert.Equal("Blocked",deliveries[1].Status);
                Assert.Null(deliveries[1].WorkItemId);
                Assert.False(string.IsNullOrEmpty(deliveries[1].Error));
                Assert.Single(await f.Service.RemindersAsync(f.Org,f.Actor,default));
            }
            return;
        }
        Assert.Equal(new[] { start,start.AddMonths(1) },deliveries.Select(d => d.OccurrenceLocal));
        Assert.All(deliveries,d => Assert.True(d.Status == "Delivered",d.Error));
        Assert.Equal(first.Id,deliveries[0].WorkItemId);
        Assert.NotEqual(first.Id,deliveries[1].WorkItemId);
        var tasks = await f.Db.CoreWorkTasks.AsNoTracking().ToArrayAsync();
        Assert.Equal(2,tasks.Length);
        Assert.Equal(legacy ? 1 : 0,await f.Db.Set<BusinessCalendarChange>()
            .CountAsync(c => c.EventId == series && c.Action == "OccurrenceReconciled"));
        foreach (var d in deliveries)
        {
            var item = Assert.Single(tasks,t => t.Id == d.WorkItemId);
            Assert.Equal(first.Title,item.Title);
            Assert.Equal(first.Description,item.Description);
            Assert.Equal($"calendar:{series:N}:{d.OccurrenceLocal.Ticks}:work",item.CreationIdempotencyKey);
        }
    }

    [Fact]
    public void RecurrencePreservesLocalTimeAcrossDaylightSaving()
    {
        var input = Event(new DateTime(2026, 3, 7, 9, 0, 0)) with { TimeZoneId = "America/Los_Angeles", Recurrence = new("Daily", Count: 3) };
        var starts = CalendarRecurrenceEngine.Starts(input, new DateTime(2026, 3, 10)).Select(x => CalendarRecurrenceEngine.ToInstant(x, input.TimeZoneId)).ToArray();
        Assert.Equal(3, starts.Length);
        Assert.Equal(TimeSpan.FromHours(23), starts[1] - starts[0]);
        Assert.Equal(9, TimeZoneInfo.ConvertTime(starts[1], CalendarRecurrenceEngine.Zone(input.TimeZoneId)).Hour);
    }

    [Fact]
    public void MonthAndLeapYearRulesSkipMissingDates()
    {
        var monthly = Event(new DateTime(2026, 1, 31)) with { Recurrence = new("Monthly", Count: 3) };
        Assert.Equal(new[] { 1, 3, 5 }, CalendarRecurrenceEngine.Starts(monthly, new DateTime(2026, 12, 31)).Select(x => x.Month));
        var yearly = Event(new DateTime(2024, 2, 29)) with { Recurrence = new("Yearly", Count: 2) };
        Assert.Equal(new[] { 2024, 2028 }, CalendarRecurrenceEngine.Starts(yearly, new DateTime(2030, 1, 1)).Select(x => x.Year));
    }

    [Fact]
    public void DstGapAndFoldAreDeterministic()
    {
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero), CalendarRecurrenceEngine.ToInstant(new(2026, 3, 8, 2, 30, 0), "America/Los_Angeles"));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 30, 0, TimeSpan.Zero), CalendarRecurrenceEngine.ToInstant(new(2026, 11, 1, 1, 30, 0), "America/Los_Angeles"));
    }

    [Theory, Trait("Category","AgentHarness")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task O4_missed_period_and_two_late_wakes_retain_distinct_assignments(bool alternate, bool loseReply)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var f = await Fixture.Create(connection);
        var installation = new CSweet.Domain.Setup.AgentInstallation {
            Id = Guid.NewGuid(), BusinessId = f.Org.ToString(), IsEnabled = true,
            Scope = CSweet.Domain.Setup.PluginInstallationScope.Organization,
            RevisionStatus = CSweet.Domain.Setup.PluginRevisionStatus.Active };
        f.Db.AgentInstallations.Add(installation);
        (await f.Db.CoreOrganizationUsers.SingleAsync()).PermissionLevel = OrganizationPermissionLevel.Manager;
        var worker = new OrganizationUser { Id = Guid.NewGuid(),OrganizationId = f.Org, DisplayName = "Reporting",
            EmployeeType = EmployeeType.Agent, AgentInstallationId = installation.Id, ReportsToOrganizationUserId = f.Owner };
        f.Db.CoreOrganizationUsers.Add(worker);
        await f.Db.SaveChangesAsync();
        var actor = new PersonalTodoActor(worker.Id,installation.Id);
        var ledger = new Dictionary<Guid,DateTimeOffset>();
        var committed = new List<Guid>();
        Guid? lost = null;
        var start = f.Start.AddMonths(1);
        var command = new CreateCalendarEventRequest(Event(start) with {
            Title = "Reconcile the previous period", Recurrence = new("Monthly",Count:2),
            Work = new("Instructions", worker.Id, "Return a separate report for this period.")
        }, "monthly-report");
        async Task<Guid> Schedule(bool substitute)
        {
            var runtime = new AgentTestRuntime().RegisterCapability<CreateCalendarEventRequest,CalendarEventView>(
                CalendarCapabilities.Schedule,(request,token) => f.Service.CreateAsync(f.Org,f.Actor,request,token));
            var host = new AgentTestHost(new Scheduler(substitute ? "operations.peer" : "operations.scheduler"),runtime);
            var result = await host.ExecuteCapabilityAsync("schedule",command);
            Assert.True(result.Succeeded,result.Error);
            return result.Value!.Value.Deserialize<CalendarEventView>(JsonSerializerOptions.Web)!.Id;
        }
        var series = await Schedule(alternate);
        await f.Service.DispatchDueAsync(default);
        Assert.Empty(await f.Db.CoreWorkTasks.ToArrayAsync());
        f.Clock.Now = new DateTimeOffset(start.AddMonths(1), TimeSpan.Zero);
        Guid[]? first = null;
        for (int i = 0; i < 3; i++)
        {
            f.Db.ChangeTracker.Clear();
            if (i > 0) Assert.Equal(series,await Schedule(i == 1 ? !alternate : alternate));
            var service = new BusinessCalendarService(f.Db,f.Clock,new EmployeeHierarchyAccessService(f.Db),
                new WorkItemMutationEngine(f.Db,f.Clock));
            await service.DispatchDueAsync(default);
            var records = await f.Db.Set<BusinessCalendarDispatch>().AsNoTracking().Where(d => d.EventId == series && d.Kind == "work")
                .OrderBy(d => d.OccurrenceLocal).ToArrayAsync();
            Assert.Equal([start,start.AddMonths(1)],records.Select(d => d.OccurrenceLocal));
            Assert.All(records, d => Assert.Equal("Delivered",d.Status));
            var tasks = await f.Db.CoreWorkTasks.AsNoTracking().ToArrayAsync();
            Assert.Equal(2,tasks.Length);
            foreach (var record in records)
            {
                var task = Assert.Single(tasks,t => t.Id == record.WorkItemId);
                Assert.Equal($"calendar:{series:N}:{record.OccurrenceLocal.Ticks}:work",task.CreationIdempotencyKey);
            }
            var ids = records.SelectMany(d => new[] { d.Id, d.WorkItemId!.Value }).ToArray();
            Assert.Equal(4,ids.Distinct().Count());
            first ??= ids;
            Assert.Equal(first,ids);
            var wakes = await f.Db.AgentPlatformEventOutbox.AsNoTracking()
                .Where(e => e.EventType == PersonalTodoEvents.Available && e.TargetInstallationId == installation.Id)
                .ToArrayAsync();
            Assert.NotEmpty(wakes);
            foreach (var wake in wakes.Reverse())
            {
                f.Db.ChangeTracker.Clear();
                var work = new PersonalTodoService(f.Db,f.Clock);
                AgentTestHost Host(bool peer)
                {
                    var runtime = new AgentTestRuntime()
                        .RegisterCapability<object,PersonalTodoDirectory>(PersonalTodoCapabilities.Read,(_,ct)=>work.ListAsync(f.Org,actor,false,ct))
                        .RegisterCapability<ClaimPersonalTodoItemRequest,PersonalTodoClaim>(PersonalTodoCapabilities.Claim,(r,ct)=>work.ClaimAsync(f.Org,actor,r,ct))
                        .RegisterCapability<CompletePersonalTodoItemRequest,PersonalTodoItem>(PersonalTodoCapabilities.Complete,async (r,ct) =>
                        {
                            var receipt = await work.CompleteAsync(f.Org, actor, r, ct);
                            committed.Add(receipt.Id);
                            if (loseReply && lost is null)
                            {
                                lost = receipt.Id;
                                throw new IOException("Lost the report completion reply.");
                            }
                            return receipt;
                        });
                    return new AgentTestHost(new Reporter(peer,ledger),runtime,installationId:installation.Id.ToString(),businessId:f.Org.ToString());
                }
                var peer = alternate != (i == 1);
                var data = JsonSerializer.Deserialize<PersonalTodoAvailableEvent>(wake.DataJson,JsonSerializerOptions.Web)!;
                if (loseReply && lost is null)
                {
                    await Assert.ThrowsAsync<IOException>(() => Host(peer).DeliverEventAsync(wake.EventType,data,wake.Id));
                    f.Db.ChangeTracker.Clear();
                    var saved = await f.Db.CoreWorkTasks.AsNoTracking().SingleAsync(t => t.Id == lost);
                    Assert.Equal(WorkTaskStatus.Completed, saved.Status);
                    Assert.Equal($"Report for {ledger[saved.Id]:yyyy-MM}", saved.ResultSummary);
                    peer = !peer;
                }
                var delivery = await Host(peer).DeliverEventAsync(wake.EventType,data,wake.Id);
                Assert.True(delivery.Succeeded,delivery.Error);
            }
            Assert.Equal(2,ledger.Count);
            Assert.Equal(loseReply, lost.HasValue);
            Assert.Equal(ledger.Keys.Order(), committed.Order());
            foreach (var record in records)
                Assert.Equal(new DateTimeOffset(record.OccurrenceLocal.AddHours(1),TimeSpan.Zero),ledger[record.WorkItemId!.Value]);
            Assert.All(await f.Db.CoreWorkTasks.AsNoTracking().ToArrayAsync(), t =>
            {
                Assert.Equal(WorkTaskStatus.Completed,t.Status);
                Assert.Equal($"Report for {ledger[t.Id]:yyyy-MM}", t.ResultSummary);
            });
        }
    }

    [Fact]
    public async Task OwnershipViewerAndBusinessBoundariesAreEnforced()
    {
        await using var f = await Fixture.Create();
        var created = await f.Service.CreateAsync(f.Org, f.Actor, new(Event(f.Start), "own"), default);
        var viewer = await f.Member(OrganizationPermissionLevel.Viewer);
        Assert.Single((await f.Service.ReadAsync(f.Org, viewer, f.Query, default)).Occurrences);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.CreateAsync(f.Org, viewer, new(Event(f.Start), "denied"), default));
        var peer = await f.Member(OrganizationPermissionLevel.Contributor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.UpdateAsync(f.Org, peer, new(created.Id, 1, Event(f.Start)), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ReadAsync(Guid.NewGuid(), f.Actor, f.Query, default));
        var manager = await f.Member(OrganizationPermissionLevel.Manager);
        var edited = await f.Service.UpdateAsync(f.Org, manager, new(created.Id, 1, Event(f.Start) with { Title = "Manager edit" }), default);
        Assert.Equal(2, edited.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => f.Service.CancelAsync(f.Org, f.Actor, new(created.Id, 1), default));
        Assert.Equal(2, await f.Db.Set<BusinessCalendarChange>().CountAsync());
    }

    [Fact]
    public async Task OccurrenceOverrideAndCancellationDoNotChangeOtherOccurrences()
    {
        await using var f = await Fixture.Create();
        var input = Event(f.Start) with { Recurrence = new("Daily", Count: 3) };
        var e = await f.Service.CreateAsync(f.Org, f.Actor, new(input, "series"), default);
        await f.Service.UpdateAsync(f.Org, f.Actor, new(e.Id, 1, Event(f.Start.AddDays(1).AddHours(2)) with { Title = "Moved" }, f.Start.AddDays(1)), default);
        await f.Service.CancelAsync(f.Org, f.Actor, new(e.Id, 2, f.Start.AddDays(2)), default);
        var read = await f.Service.ReadAsync(f.Org, f.Actor, f.Query, default);
        Assert.Equal(2, read.Occurrences.Count);
        Assert.Equal("Moved", read.Occurrences.Last().Event.Title);
        Assert.Equal(f.Start.AddDays(1), read.Occurrences.Last().OccurrenceLocal);
    }

    [Fact]
    public async Task RemindersAreDurableCoalescedAndPrivateToRecipient()
    {
        await using var f = await Fixture.Create();
        await f.Service.CreateAsync(f.Org, f.Actor, new(Event(f.Start) with { ReminderMinutes = [60, 15, 0] }, "reminder"), default);
        await f.Service.DispatchDueAsync(default);
        await f.Service.DispatchDueAsync(default);
        var reminders = await f.Service.RemindersAsync(f.Org, f.Actor, default);
        Assert.Single(reminders);
        Assert.Equal(2, await f.Db.Set<BusinessCalendarDispatch>().CountAsync(x => x.Status == "Skipped"));
        var peer = await f.Member(OrganizationPermissionLevel.Contributor);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service.MarkReadAsync(f.Org, peer, reminders[0].Id, default));
        await f.Service.MarkReadAsync(f.Org, f.Actor, reminders[0].Id, default);
        Assert.Empty(await f.Service.RemindersAsync(f.Org, f.Actor, default));
    }

    [Fact]
    public async Task RetriedOneTimeEventAlertsTheAttendeeOnceAndCancellationSuppressesDelivery()
    {
        await using var f = await Fixture.Create();
        var recipient = await f.Member(OrganizationPermissionLevel.Contributor);
        var request = new CreateCalendarEventRequest(Event(f.Start) with
        {
            AttendeeIds = [recipient.OrganizationUserId!.Value],
            ReminderMinutes = [0]
        }, "paperwork-review");
        var scheduled = await f.Service.CreateAsync(f.Org, f.Actor, request, default);
        var retried = await f.Service.CreateAsync(f.Org, f.Actor, request, default);
        Assert.Equal(scheduled.Id, retried.Id);
        var cancelled = await f.Service.CreateAsync(f.Org, f.Actor, request with { IdempotencyKey = "other-review" }, default);
        await f.Service.CancelAsync(f.Org, f.Actor, new(cancelled.Id, cancelled.Revision), default);
        await f.Service.DispatchDueAsync(default);
        await f.Service.DispatchDueAsync(default);
        var alert = Assert.Single(await f.Service.RemindersAsync(f.Org, recipient, default));
        Assert.Equal(scheduled.Id, alert.EventId);
        Assert.Empty(await f.Db.CoreWorkTasks.ToListAsync());
    }

    [Fact]
    public async Task SchedulingPeerIsDeniedAndLatestMissedWorkCreatesOnlyOneAssignment()
    {
        await using var f = await Fixture.Create();
        var peer = await f.Member(OrganizationPermissionLevel.Contributor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.CreateAsync(f.Org, f.Actor,
            new(Event(f.Start) with { Work = new("Instructions", peer.OrganizationUserId!.Value, "Do work") }, "peer"), default));
        var input = Event(f.Start.AddDays(-3)) with { Recurrence = new("Daily", Count: 4), Work = new("Instructions", f.Owner, "Prepare the business report") };
        await f.Service.CreateAsync(f.Org, f.Actor, new(input, "work"), default);
        await f.Service.DispatchDueAsync(default);
        await f.Service.DispatchDueAsync(default);
        Assert.Equal(3, await f.Db.Set<BusinessCalendarDispatch>().CountAsync(x => x.Status == "Skipped"));
        var delivered = await f.Db.Set<BusinessCalendarDispatch>().SingleAsync(x => x.Status != "Skipped");
        Assert.True(delivered.Status == "Delivered", delivered.Error);
        Assert.NotNull(delivered.WorkItemId);
        Assert.Single(await f.Db.CoreWorkTasks.Where(x => x.CreationIdempotencyKey != null && x.CreationIdempotencyKey.StartsWith("calendar:")).ToListAsync());
    }

    [Fact]
    public async Task CreationRetryAfterManagerEditKeepsOriginalEventIdentity()
    {
        await using var f = await Fixture.Create();
        var created = await f.Service.CreateAsync(f.Org, f.Actor, new(Event(f.Start), "stable"), default);
        var manager = await f.Member(OrganizationPermissionLevel.Manager);
        await f.Service.UpdateAsync(f.Org, manager, new(created.Id, 1, Event(f.Start) with { Title = "Edited" }), default);
        var retry = await f.Service.CreateAsync(f.Org, f.Actor, new(Event(f.Start), "stable"), default);
        Assert.Equal(created.Id, retry.Id);
        Assert.Equal("Edited", retry.Event.Title);
        Assert.Single(await f.Db.Set<BusinessCalendarEvent>().ToListAsync());
    }

    [Fact]
    public async Task ExistingWorkActivatesOnceAndCancellationPreventsDispatch()
    {
        await using var f = await Fixture.Create();
        var engine = new WorkItemMutationEngine(f.Db, new FixedClock());
        var item = await engine.AddAsync(f.Org, new(f.Owner, null),
            new AddPersonalTodoItemRequest("Existing", "Prepare report", "Medium", null, "existing") { StartInBacklog = true }, default);
        var input = Event(f.Start) with { Work = new("ExistingItem", f.Owner, ItemId: item.Id) };
        await f.Service.CreateAsync(f.Org, f.Actor, new(input, "activate"), default);
        await f.Service.DispatchDueAsync(default);
        var dispatched = await f.Db.Set<BusinessCalendarDispatch>().SingleAsync();
        Assert.True(dispatched.Status == "Delivered", dispatched.Error);
        Assert.Equal(item.Id, dispatched.WorkItemId);
        await f.Service.DispatchDueAsync(default);
        Assert.Single(await f.Db.CoreWorkTasks.ToListAsync());

        var cancelled = await f.Service.CreateAsync(f.Org, f.Actor,
            new(Event(f.Start) with { Work = new("Instructions", f.Owner, "Cancelled work"), ReminderMinutes = [0] }, "cancel"), default);
        await f.Service.CancelAsync(f.Org, f.Actor, new(cancelled.Id, 1), default);
        await f.Service.DispatchDueAsync(default);
        Assert.False(await f.Db.Set<BusinessCalendarDispatch>().AnyAsync(x => x.EventId == cancelled.Id));
    }

    [Fact]
    public async Task RevokedAgentSchedulingGrantBlocksDueWork()
    {
        await using var f = await Fixture.Create();
        var installation = new CSweet.Domain.Setup.AgentInstallation {
            Id = Guid.NewGuid(), BusinessId = f.Org.ToString(), IsEnabled = true,
            Scope = CSweet.Domain.Setup.PluginInstallationScope.Organization,
            RevisionStatus = CSweet.Domain.Setup.PluginRevisionStatus.Active };
        f.Db.AgentInstallations.Add(installation);
        var owner = await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == f.Owner);
        owner.AgentInstallationId = installation.Id; owner.EmployeeType = EmployeeType.Agent;
        var grant = new CSweet.Domain.Setup.AgentInstallationGrant { Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
            RequiredCapabilitiesJson = System.Text.Json.JsonSerializer.Serialize(CalendarCapabilities.All) };
        f.Db.AgentInstallationGrants.Add(grant);
        await f.Db.SaveChangesAsync();
        var actor = new CalendarActor(InstallationId: installation.Id);
        await f.Service.CreateAsync(f.Org, actor,
            new(Event(f.Start) with { Work = new("Instructions", f.Owner, "Report") }, "agent-work"), default);
        grant.RequiredCapabilitiesJson = "[]"; await f.Db.SaveChangesAsync();
        await f.Service.DispatchDueAsync(default);
        var result = await f.Db.Set<BusinessCalendarDispatch>().SingleAsync();
        Assert.Equal("Blocked", result.Status);
        Assert.Contains(CalendarCapabilities.Schedule, result.Error);
        Assert.Empty(await f.Db.CoreWorkTasks.ToListAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service.ReadAsync(f.Org, actor, f.Query, default));
    }
    [Fact]
    public async Task CeoCanScheduleAnUnattachedWorker()
    {
        await using var f = await Fixture.Create();
        var owner = await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == f.Owner);
        owner.PermissionLevel = OrganizationPermissionLevel.Owner;
        await f.Db.SaveChangesAsync();
        var worker = await f.Member(OrganizationPermissionLevel.Contributor);
        await f.Service.CreateAsync(f.Org, f.Actor,
            new(Event(f.Start) with { Work = new("Instructions", worker.OrganizationUserId!.Value, "Prepare report") }, "ceo"), default);
        await f.Service.DispatchDueAsync(default);
        var result = await f.Db.Set<BusinessCalendarDispatch>().SingleAsync();
        Assert.True(result.Status == "Delivered", result.Error);
    }
    [Theory]
    [InlineData("Month")]
    [InlineData("Week")]
    [InlineData("Agenda")]
    public void SwitchingBusinessPreservesCalendarView(string view)
    {
        var target = Guid.NewGuid();
        Assert.Equal($"/organizations/{target}/calendar?view={view}", BusinessNavigation.SwitchDestination($"/organizations/{Guid.NewGuid()}/calendar?view={view}", target));
    }

    [Fact]
    public async Task MovingDispatchedOneTimeEventPreservesAssignmentWithoutReplaying()
    {
        await using var f = await Fixture.Create();
        var input = Event(f.Start) with { Work = new("Instructions", f.Owner, "Report") };
        var created = await f.Service.CreateAsync(f.Org, f.Actor, new(input, "move-once"), default);
        await f.Service.DispatchDueAsync(default);
        var item = (await f.Db.Set<BusinessCalendarDispatch>().SingleAsync()).WorkItemId;
        await f.Service.UpdateAsync(f.Org, f.Actor, new(created.Id, created.Revision,
            input with { StartLocal = f.Start.AddHours(1), EndLocal = f.Start.AddHours(2) }), default);
        await f.Service.DispatchDueAsync(default);
        Assert.Single(await f.Db.CoreWorkTasks.ToListAsync());
        Assert.Equal(item, (await f.Service.ReadAsync(f.Org, f.Actor, f.Query, default)).Occurrences.Single().WorkItemId);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DueWorkRechecksReportingAuthorityAndTargetStatus(bool deactivate)
    {
        await using var f = await Fixture.Create();
        var manager = await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == f.Owner);
        manager.PermissionLevel = OrganizationPermissionLevel.Manager;
        var workerActor = await f.Member(OrganizationPermissionLevel.Contributor);
        var worker = await f.Db.CoreOrganizationUsers.SingleAsync(x => x.Id == workerActor.OrganizationUserId);
        worker.ReportsToOrganizationUserId = manager.Id;
        await f.Db.SaveChangesAsync();
        await f.Service.CreateAsync(f.Org, f.Actor,
            new(Event(f.Start) with { Work = new("Instructions", worker.Id, "Report") }, "hierarchy"), default);
        if (deactivate) worker.IsActive = false;
        else worker.ReportsToOrganizationUserId = null;
        await f.Db.SaveChangesAsync();
        await f.Service.DispatchDueAsync(default);
        var dispatch = await f.Db.Set<BusinessCalendarDispatch>().SingleAsync();
        Assert.Equal("Blocked", dispatch.Status);
        Assert.False(string.IsNullOrWhiteSpace(dispatch.Error));
        Assert.Empty(await f.Db.CoreWorkTasks.ToListAsync());
    }
    private static CalendarEventInput Event(DateTime start) => new("Planning", start, start.AddHours(1));
    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 9, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required CSweetDbContext Db { get; init; }
        public Guid Org { get; } = Guid.NewGuid();
        public Guid Owner { get; } = Guid.NewGuid();
        public DateTime Start => new(2026, 9, 8, 9, 0, 0);
        public CalendarActor Actor => new(OrganizationUserId: Owner);
        public CalendarQuery Query => new(new DateTimeOffset(Start, TimeSpan.Zero).AddDays(-1), new DateTimeOffset(Start, TimeSpan.Zero).AddDays(7));
        public BusinessCalendarService Service { get; private set; } = null!;
        public FixedClock Clock { get; } = new();
        public static async Task<Fixture> Create(Microsoft.Data.Sqlite.SqliteConnection? connection = null)
        {
            var builder = new DbContextOptionsBuilder<CSweetDbContext>();
            if (connection == null) builder.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else builder.UseSqlite(connection)
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer,PluginAccountUpgradeTests.SqliteModelCustomizer>()
                .AddInterceptors(new SqliteRealtimeSequence());
            var f = new Fixture { Db = new(builder.Options) };
            if (connection != null) await f.Db.Database.EnsureCreatedAsync();
            f.Db.CoreOrganizations.Add(new Organization { Id = f.Org, Name = "Calendar business" });
            f.Db.CoreOrganizationUsers.Add(new OrganizationUser { Id = f.Owner, OrganizationId = f.Org, DisplayName = "Owner", PermissionLevel = OrganizationPermissionLevel.Contributor });
            foreach (var action in new[] { "work.personal-todo.add.v1", "work.personal-todo.activate.v1" })
                f.Db.ScopedActionGrants.Add(new ScopedActionGrant { Id = Guid.NewGuid(), OrganizationId = f.Org, SubjectId = f.Owner,
                    SubjectKind = GrantSubjectKind.OrganizationUser, ScopeKind = GrantScopeKind.Organization, ScopeId = f.Org, Action = action, GrantedAt = DateTimeOffset.UtcNow });
            await f.Db.SaveChangesAsync();
            var clock = f.Clock;
            f.Service = new(f.Db, clock, new EmployeeHierarchyAccessService(f.Db), new WorkItemMutationEngine(f.Db, clock));
            return f;
        }
        public async Task<CalendarActor> Member(OrganizationPermissionLevel permission)
        {
            var id = Guid.NewGuid(); Db.CoreOrganizationUsers.Add(new OrganizationUser { Id = id, OrganizationId = Org, PermissionLevel = permission, DisplayName = "Worker" });
            await Db.SaveChangesAsync(); return new(OrganizationUserId: id);
        }
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
