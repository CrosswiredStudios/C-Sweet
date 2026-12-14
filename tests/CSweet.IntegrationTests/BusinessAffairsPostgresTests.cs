using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CSweet.IntegrationTests;

public sealed class AffairsPostgresFactAttribute : FactAttribute
{
    public AffairsPostgresFactAttribute(bool restore = false)
    {
        var variable = restore ? "CSWEET_AFFAIRS_RESTORE_POSTGRES" : "CSWEET_AFFAIRS_TEST_POSTGRES";
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
            Skip = $"Set {variable} to a disposable affairs_validation database.";
    }
}

public sealed class BusinessAffairsPostgresTests
{
    private static AffairsStorage Storage(IDataProtectionProvider legacy)
    {
        var path = Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_TEST_KEY_DIRECTORY");
        var scanner = Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_TEST_CLAM_PORT");
        var keys = path == null ? null : DataProtectionProvider.Create(new DirectoryInfo(path),
            builder => builder.SetApplicationName("CSweet.BusinessAffairs"));
        return new(legacy, keys, scanner == null ? null : int.Parse(scanner), testEnvironment: scanner == null);
    }

    [AffairsPostgresFact(restore: true)]
    public async Task RestoreIndependentKeysAndDatabaseWithoutDuplicateReminders()
    {
        var connection = Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_RESTORE_POSTGRES")!;
        Assert.Equal("affairs_validation_restore", new NpgsqlConnectionStringBuilder(connection).Database);
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection).Options);
        var org = await db.CoreOrganizations.SingleAsync(o => o.Name == "Synthetic company");
        var user = (await db.CoreOrganizationUsers.SingleAsync(x => x.OrganizationId == org.Id)).ApplicationUserId!.Value;
        var clock = TimeProvider.System;
        var calendar = new BusinessCalendarService(db, clock,
            new EmployeeHierarchyAccessService(db), new WorkItemMutationEngine(db, clock));
        var unkeyed = new AffairsService(db, new(new EphemeralDataProtectionProvider(), null, null), calendar, clock);
        await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => unkeyed.ReadAsync(org.Id, user, default));
        var desk = new AffairsService(db, Storage(new EphemeralDataProtectionProvider()), calendar, clock);
        var view = await desk.ReadAsync(org.Id, user, default);
        Assert.True(view.Protection!.SeparateKeys);
        Assert.Equal(0, view.Protection.PendingProtection);
        Assert.Equal("12-3456789", (await desk.RevealAsync(org.Id, user, default)).Number);
        var doc = Assert.Single(view.Documents);
        Assert.Equal("%PDF-1.5 sample"u8.ToArray(), (await desk.DownloadAsync(org.Id, user, doc.Id, default)).Content);
        Assert.Null(Assert.Single(view.Records).ReminderId);
        Assert.True((await db.Set<BusinessCalendarEvent>().SingleAsync(x => x.OrganizationId == org.Id)).Cancelled);
        Assert.Equal(2, await db.Set<BusinessCalendarChange>().CountAsync(x => x.OrganizationId == org.Id));
    }

    [AffairsPostgresFact]
    public async Task ProtectedRecordsSurviveRestartAndReminderRollbackWithoutDuplicateEffects()
    {
        var connection = Environment.GetEnvironmentVariable("CSWEET_AFFAIRS_TEST_POSTGRES")!;
        Assert.StartsWith("affairs_validation", new NpgsqlConnectionStringBuilder(connection).Database);
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection).Options;
        var org = Guid.NewGuid();
        var account = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var clock = TimeProvider.System;
        var record = new AffairsRecord { Title = "Private company permit", Topic = "permit",
            Due = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(40) };
        var original = new AffairsChange(2, Guid.NewGuid(), Upload: new("private.pdf", "record", record.Id, "%PDF-1.5 sample"u8.ToArray()));

        ServiceProvider Keys()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CSweetDbContext>(o => o.UseNpgsql(connection));
            services.AddDataProtection().SetApplicationName("CSweet").PersistKeysToDbContext<CSweetDbContext>();
            return services.BuildServiceProvider();
        }
        AffairsService Desk(CSweetDbContext db, ServiceProvider services) => new(db,
            Storage(services.GetRequiredService<IDataProtectionProvider>()), new BusinessCalendarService(db, clock,
                new EmployeeHierarchyAccessService(db), new WorkItemMutationEngine(db, clock)), clock);

        await using (var startup = Keys())
        await using (var db = new CSweetDbContext(options))
        {
            await db.Database.MigrateAsync();
            db.Users.Add(new ApplicationUser { Id = account, UserName = account.ToString() });
            db.CoreOrganizations.Add(new Organization { Id = org, Name = "Synthetic company" });
            db.CoreOrganizationUsers.Add(new OrganizationUser { Id = actor, ApplicationUserId = account,
                OrganizationId = org, DisplayName = "Owner", EmployeeType = EmployeeType.Human, IsActive = true,
                PermissionLevel = OrganizationPermissionLevel.Owner });
            db.LeadershipAssignments.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org,
                OrganizationUserId = actor, PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = clock.GetUtcNow().AddDays(-1) });
            await db.SaveChangesAsync();
            var service = Desk(db, startup);
            await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: record), default);
            await service.ChangeAsync(org, account, new(1, Guid.NewGuid(), Ein: new("Issued", "12-3456789")), default);
            await service.ChangeAsync(org, account, original, default);
        }

        await using var restarted = Keys();
        var fail = new DbContextOptionsBuilder<CSweetDbContext>(options).AddInterceptors(new FailRegisterSave()).Options;
        var reminder = new AffairsReminder(3, record.Id, 7);
        await using (var interrupted = new CSweetDbContext(fail))
            await Assert.ThrowsAsync<SimulatedInterruption>(() =>
                Desk(interrupted, restarted).SetReminderAsync(org, account, reminder, default));

        await using (var check = new CSweetDbContext(options))
        {
            Assert.Empty(await check.Set<BusinessCalendarEvent>().Where(x => x.OrganizationId == org).ToListAsync());
            Assert.Empty(await check.Set<BusinessCalendarChange>().Where(x => x.OrganizationId == org).ToListAsync());
            var service = Desk(check, restarted);
            await service.ChangeAsync(org, account, original, default);
            var saved = await service.ReadAsync(org, account, default);
            Assert.Equal(3, saved.Revision);
            Assert.Equal(3, saved.Activity.Length);
            Assert.Null(Assert.Single(saved.Records).ReminderId);
            Assert.Equal("6789", saved.EinLastFour);
            Assert.Equal("12-3456789", (await service.RevealAsync(org, account, default)).Number);
            var document = Assert.Single(saved.Documents);
            Assert.Equal(original.Upload!.Content, (await service.DownloadAsync(org, account, document.Id, default)).Content);
        }

        async Task<bool> Schedule(int lead)
        {
            await using var db = new CSweetDbContext(options);
            try
            {
                await Desk(db, restarted).SetReminderAsync(org, account, reminder with { DaysBefore = lead }, default);
                return true;
            }
            catch (DbUpdateConcurrencyException) { return false; }
        }
        Assert.Single(await Task.WhenAll(Schedule(1), Schedule(7), Schedule(14)), accepted => accepted);
        await using (var verify = new CSweetDbContext(options))
        {
            var service = Desk(verify, restarted);
            var saved = await service.ReadAsync(org, account, default);
            var linked = Assert.Single(saved.Records).ReminderId;
            var appointment = Assert.Single(await verify.Set<BusinessCalendarEvent>().Where(x => x.OrganizationId == org).ToListAsync());
            Assert.Equal(appointment.Id, linked);
            Assert.DoesNotContain(record.Title, appointment.PayloadJson);
            Assert.Single(saved.Activity, item => item.Action == "Calendar reminder created");
            await service.SetReminderAsync(org, account, new(saved.Revision, record.Id, null), default);
        }
        await using var final = new CSweetDbContext(options);
        var after = await Desk(final, restarted).ReadAsync(org, account, default);
        Assert.Null(Assert.Single(after.Records).ReminderId);
        Assert.True((await final.Set<BusinessCalendarEvent>().SingleAsync(x => x.OrganizationId == org)).Cancelled);
        Assert.Equal(2, await final.Set<BusinessCalendarChange>().CountAsync(x => x.OrganizationId == org));
    }

    private sealed class SimulatedInterruption : Exception;

    private sealed class FailRegisterSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AffairsRegister>().Any(e => e.State == EntityState.Modified))
                throw new SimulatedInterruption();
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
