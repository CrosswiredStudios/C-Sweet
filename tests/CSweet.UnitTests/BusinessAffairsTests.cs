using System.Text;
using System.Text.Json;
using CSweet.Application.WorkManagement;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UI.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class BusinessAffairsTests
{
    private readonly Guid org = Guid.NewGuid(), account = Guid.NewGuid(), actor = Guid.NewGuid();
    private readonly DbContextOptions<CSweetDbContext> options = new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private readonly EphemeralDataProtectionProvider keys = new();
    private readonly Clock clock = new();
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Time;
    }
    private BusinessCalendarService Calendar(CSweetDbContext db) =>
        new(db, clock, new EmployeeHierarchyAccessService(db), new WorkItemMutationEngine(db, clock));
    private AffairsService Service(CSweetDbContext db) => new(db, new(keys, null, null, testEnvironment: true), Calendar(db), clock);
    private void Appoint(CSweetDbContext db, Guid id, Guid user)
    {
        db.CoreOrganizationUsers.Add(new OrganizationUser { Id = id, ApplicationUserId = user, OrganizationId = org,
            IsActive = true, EmployeeType = EmployeeType.Human, DisplayName = "CEO", PermissionLevel = OrganizationPermissionLevel.Owner });
        db.LeadershipAssignments.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationUserId = id,
            PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, OrganizationId = org, StartsAt = clock.Time });
    }
    private async Task Seed()
    {
        await using var db = new CSweetDbContext(options);
        db.CoreOrganizations.Add(new Organization { Id = org, Name = "Example" });
        Appoint(db, actor, account);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task DiscoverReadyManagersByCapabilityAndIgnoreUnavailableInstallations()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        const string current = """{"rolePolicy":{"specializationKeys":["business-affairs","business-affairs-workspace-v1"]},"requires":[{"name":"business-affairs.formation-checklist.v1"}]}""";
        void Install(string name, string manifest = current, bool enabled = true,
            AgentPackageVersionStatus status = AgentPackageVersionStatus.Built, Guid? business = null)
        {
            var package = new AgentPackageVersion { Id = Guid.NewGuid(), Status = status, ManifestJson = manifest };
            var install = new AgentInstallation { Id = Guid.NewGuid(), InstallationKey = Guid.NewGuid(), PackageVersion = package,
                PackageVersionId = package.Id, IsEnabled = enabled, BusinessId = (business ?? org).ToString() };
            db.CoreOrganizationUsers.Add(new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org,
                EmployeeType = EmployeeType.Agent, DisplayName = name, AgentInstallation = install, AgentInstallationId = install.Id });
        }
        Install("Current");
        Install("Legacy", """{"rolePolicy":{"specializationKeys":["business-affairs"]}}""");
        Install("Specialist", """{"rolePolicy":{"specializationKeys":["formation-checklist"]}}""");
        Install("Malformed", "{");
        Install("Disabled", enabled: false);
        Install("Revoked", status: AgentPackageVersionStatus.Revoked);
        Install("Other business", business: Guid.NewGuid());
        await db.SaveChangesAsync();
        var available = (await Service(db).ReadAsync(org, account, default)).Assistants;
        Assert.Collection(available,
            x => { Assert.Equal("Current", x.Name); Assert.True(x.SupportsPreparation); },
            x => { Assert.Equal("Legacy", x.Name); Assert.False(x.SupportsPreparation); });
        async Task<bool> Missing() => (await Service(db).ReadAsync(org, account, default))
            .Alerts.Any(a => a.Message.Contains("specialist"));
        Assert.True(await Missing());
        var employees = await db.CoreOrganizationUsers.Where(x => x.EmployeeType == EmployeeType.Agent).ToListAsync();
        var binding = new AgentCapabilityBinding { Id = Guid.NewGuid(), OrganizationId = org.ToString(),
            RequesterInstallationId = employees.Single(x => x.DisplayName == "Current").AgentInstallationId!.Value,
            ProviderInstallationId = employees.Single(x => x.DisplayName == "Specialist").AgentInstallationId!.Value,
            Capability = "business-affairs.formation-checklist.v1" };
        db.Add(binding);
        await db.SaveChangesAsync();
        Assert.False(await Missing());
        binding.RevokedAt = clock.Time;
        await db.SaveChangesAsync();
        Assert.True(await Missing());
    }

    [Fact]
    public async Task EncryptedOriginalAndMaskedEinSurviveRestartAndOfficerReplacement()
    {
        await Seed();
        var pdf = Encoding.UTF8.GetBytes("%PDF-1.5 private sample");
        var upload = new AffairsChange(1, Guid.NewGuid(), Upload: new("confirmation.pdf", "ein", null, pdf));
        var next = Guid.NewGuid();
        await using (var db = new CSweetDbContext(options))
        {
            var service = Service(db);
            await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Ein: new("Issued", "12-3456789")), default);
            await service.ChangeAsync(org, account, upload, default);
            await service.ChangeAsync(org, account, upload, default);
            var register = await db.Set<AffairsRegister>().SingleAsync();
            Assert.DoesNotContain("123456789", register.ProtectedData);
            Assert.DoesNotContain("confirmation.pdf", register.ProtectedData);
            var encrypted = (await db.Set<AffairsOriginal>().SingleAsync()).ProtectedContent;
            Assert.False(encrypted.AsSpan().IndexOf(pdf) >= 0);
            Assert.Equal(2, register.Revision);
            (await db.LeadershipAssignments.SingleAsync()).EndsAt = clock.Time;
            Appoint(db, Guid.NewGuid(), next);
            await db.SaveChangesAsync();
        }
        await using var fresh = new CSweetDbContext(options);
        var current = Service(fresh);
        var view = await current.ReadAsync(org, next, default);
        Assert.Equal("6789", view.EinLastFour);
        Assert.DoesNotContain("123456789", JsonSerializer.Serialize(view));
        var doc = Assert.Single(view.Documents);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => current.DownloadAsync(org, account, doc.Id, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => current.RevealAsync(org, account, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => current.ReadAsync(Guid.NewGuid(), next, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => current.ChangeAsync(org, account, new(2, Guid.NewGuid(), RemoveDocument: doc.Id), default));
        Assert.Equal("12-3456789", (await current.RevealAsync(org, next, default)).Number);
        Assert.Equal(pdf, (await current.DownloadAsync(org, next, doc.Id, default)).Content);
        await current.ChangeAsync(org, next, new(2, Guid.NewGuid(), RemoveDocument: doc.Id), default);
        Assert.Empty(await fresh.Set<AffairsOriginal>().ToListAsync());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => current.DownloadAsync(org, next, doc.Id, default));
        Assert.Equal(5, await fresh.Set<AffairsAccess>().CountAsync());
    }

    [Fact]
    public async Task RequestKeyCanOnlyReplayTheSameChangeByTheSameOfficer()
    {
        await Seed();
        var next = Guid.NewGuid();
        var change = new AffairsChange(0, Guid.NewGuid(), Ein: new("Issued", "12-3456789"));
        await using (var first = new CSweetDbContext(options))
            await Service(first).ChangeAsync(org, account, change, default);
        await using (var retry = new CSweetDbContext(options))
        {
            var service = Service(retry);
            await service.ChangeAsync(org, account, change, default);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ChangeAsync(org, account,
                change with { Ein = new("Issued", "98-7654321") }, default));
            (await retry.LeadershipAssignments.SingleAsync()).EndsAt = clock.Time;
            Appoint(retry, Guid.NewGuid(), next);
            await retry.SaveChangesAsync();
        }
        await using var fresh = new CSweetDbContext(options);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Service(fresh).ChangeAsync(org, next, change, default));
        var view = await Service(fresh).ReadAsync(org, next, default);
        Assert.Single(view.Activity);
        Assert.Equal(1, view.Revision);
        Assert.Equal("6789", view.EinLastFour);
    }

    [Fact]
    public async Task InvalidFilesSecretsAndStaleEditsDoNotChangeTheRegister()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        var record = new AffairsRecord { Title = "Formation", ReminderId = Guid.NewGuid() };
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: record), default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: record), default));
        foreach (var change in new AffairsChange[] {
            new(1, Guid.NewGuid(), Upload: new("file.pdf","ein",null, "fake"u8.ToArray())),
            new(1, Guid.NewGuid(), Upload: new("../secret.pdf","company",null, "%PDF-"u8.ToArray())),
            new(1, Guid.NewGuid(), Upload: new("file.pdf","record",Guid.NewGuid(), "%PDF-"u8.ToArray())),
            new(1, Guid.NewGuid(), Ein: new("Issued", "123-45-6789")),
            new(1, Guid.NewGuid(), Record: record with { Topic = "patent" }),
            new(1, Guid.NewGuid(), Ein: new("Issued"), Record: record)
        }) await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(org, account, change, default));
        var result = await service.ReadAsync(org, account, default);
        Assert.Equal(1, result.Revision);
        Assert.Null(Assert.Single(result.Records).ReminderId);
        Assert.Empty(result.Documents);
        Assert.Single(result.Activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CalendarFollowsTheOwnerDateOnceOrCancelsWithoutLeakingContents(bool cancel)
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        var item = new AffairsRecord { Title = "Private name", Topic = "permit", Due = new(2026, 12, 21), Notes = "not public" };
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: item), default);
        await service.SetReminderAsync(org, account, new(1, item.Id, 7), default);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetReminderAsync(org, account, new(1, item.Id, 7), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(org, account,
            new(2, Guid.NewGuid(), Record: item with { Due = null }), default));
        var saved = Assert.Single((await service.ReadAsync(org, account, default)).Records);
        Assert.Equal(new DateOnly(2026, 12, 14), saved.ReminderDate);
        if (cancel) await service.SetReminderAsync(org, account, new(2, item.Id, null), default);
        clock.Time = clock.Time.AddDays(13);
        Assert.Equal(!cancel, (await service.ReadAsync(org, account, default)).Alerts.Any(a => a.Destination == "dates"));
        var calendar = Calendar(db);
        await calendar.DispatchDueAsync(default);
        await calendar.DispatchDueAsync(default);
        var alerts = await calendar.RemindersAsync(org, new CalendarActor(ApplicationUserId: account), default);
        Assert.DoesNotContain((await service.ReadAsync(org, account, default)).Alerts, a => a.Destination == "dates");
        if (cancel) Assert.Empty(alerts);
        else
        {
            var alert = Assert.Single(alerts);
            Assert.Equal("Review business paperwork", alert.Title);
            Assert.Equal(saved.ReminderId, alert.EventId);
        }
    }

    [Fact]
    public void BusinessSwitchDiscardsRecordSelection()
    {
        var other = Guid.NewGuid();
        Assert.Equal($"/organizations/{other}/business-affairs",
            BusinessNavigation.SwitchDestination($"/organizations/{org}/business-affairs/ein?record=test", other));
    }

    [Fact]
    public void PostgresModelIncludesTheRegisterMigration()
    {
        using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        Assert.Contains("20261212210000_BusinessAffairs", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
