using System.IO.Compression;
using System.Text;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.BusinessAffairsWorkflow.Tests;

public sealed partial class BusinessAffairsJourneyTests
{
    [Fact]
    public async Task OneCompanySwitchesBetweenSpecialistsWithoutMixingApprovals()
    {
        await BindAsync(null);
        var company = new AffairsCompany { State = "WY", Structure = "llc" };
        var topics = new[] { "formation", "patent", "annual-report" };
        var work = topics.Select(t => new AffairsRecord { Topic = t, Title = "private-topic-" + t }).ToArray();
        var responses = new List<string>();
        foreach (var item in work)
        {
            var open = AffairsConversation.Prepare(item, company);
            var reply = await Say(open);
            if (responses.Count != 0)
            {
                await Say(Command(responses.Last(), "sent"));
                Assert.DoesNotContain("Owner-reported progress", await Say(open));
            }
            await ConfirmAsync("share");
            await ConfirmAsync("research");
            responses.Add(await ConfirmAsync("guide"));
            Assert.Equal((responses.Count * 3), requests.Count);
            Assert.Equal(item.Topic, requests[^3].Arguments.GetProperty("topic").GetString());
            Assert.Equal(requests[^2].Arguments.GetProperty("source").GetString(), requests[^1].Arguments.GetProperty("source").GetString());
        }
        Assert.Equal(3, requests.Where((_, i) => i % 3 == 0).Select(r => r.Capability).Distinct().Count());
        Assert.Contains("147C", await Say("ein recover"));
        foreach (var item in work.Reverse())
        {
            var open = AffairsConversation.Prepare(item, company);
            var reply = await Say(open);
            Assert.DoesNotContain("Owner-reported progress", reply);
            var command = AffairsConversation.ProgressCommand(item with { Stage = "Submitted" }, company, open, reply);
            Assert.Equal(Command(reply, "sent"), command);
            var turn = Guid.NewGuid();
            Assert.Contains("Owner-reported progress · sent", await Say(command!, turn));
            Assert.Contains("Already recorded", await Say(command!, turn));
        }
        Assert.Equal(9, requests.Count);
        Assert.Equal(9, sent.Distinct().Count());
        Assert.Equal(3, downloads.Distinct().Count());
        Assert.Empty(documents);
    }

    // Cross the UI's public contracts, protected register, agent callbacks and Calendar.
    // Each delivery gets a fresh manager. Reopen the register between owner decisions too.
    [Theory]
    [InlineData("formation", "Articles of organization. Filing accepted", "Accepted", "attorney", "ca")]
    [InlineData("patent", "Patent application returned for correction", "Returned", "patent", "patent")]
    [InlineData("permit", "Permit application approved", "Accepted", "accountant", "permit")]
    public async Task GuidedSetupToNoticeAndPrivateReviewSurvivesReplay(
        string topic, string line, string outcome, string role, string source)
    {
        await BindAsync(null);
        var org = Guid.NewGuid();
        var account = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var keys = new EphemeralDataProtectionProvider();
        var clock = TimeProvider.System;
        AffairsService Service(CSweetDbContext db) => new(db, new(keys, keys, null, testEnvironment: true),
            new BusinessCalendarService(db, clock, new EmployeeHierarchyAccessService(db), new WorkItemMutationEngine(db, clock)), clock);
        var plan = new SetupPlan { Name = "private-company", Activity = "private-purpose", Structure = "llc", State = "CA",
            Topics = ["patent", "permit"], Step = 1 };
        await using (var db = new CSweetDbContext(options))
        {
            db.CoreOrganizations.Add(new Organization { Id = org, Name = "Example" });
            db.CoreOrganizationUsers.Add(new OrganizationUser { Id = owner, OrganizationId = org, ApplicationUserId = account,
                EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true, DisplayName = "CEO" });
            db.LeadershipAssignments.Add(new LeadershipAssignment { Id = Guid.NewGuid(), OrganizationId = org, OrganizationUserId = owner,
                PositionKey = LeadershipPositionKeys.ChiefExecutiveOfficer, StartsAt = clock.GetUtcNow().AddDays(-1) });
            await db.SaveChangesAsync();
            await Service(db).ChangeAsync(org, account, new(0, Guid.NewGuid()) { Setup = new(plan, false) }, default);
        }

        AffairsRecord record;
        AffairsChange approval;
        Guid original;
        await using (var db = new CSweetDbContext(options))
        {
            var service = Service(db);
            var draft = await service.ReadAsync(org, account, default);
            Assert.Empty(draft.Records);
            Assert.Equal(plan.Activity, draft.Plan!.Activity);
            var create = new AffairsChange(draft.Revision, Guid.NewGuid()) { Setup = new(draft.Plan with { Step = 2 }, true) };
            await service.ChangeAsync(org, account, create, default);
            await service.ChangeAsync(org, account, create, default);
            var view = await service.ReadAsync(org, account, default);
            Assert.Equal(2, view.Revision);
            Assert.Equal(3, view.Records.Length);
            record = Assert.Single(view.Records, r => r.Topic == topic);
            Assert.Contains(AffairsChecklist.Build(view), t => t.RecordId == record.Id && !t.Complete);
            record.Notes = "private-notes";
            if (topic == "patent")
            {
                record.Portfolio = new() { Owner = "private-owner", RightsBasis = "private-basis" };
                record.Applicant = "company";
                record.Disclosed = "no";
            }
            await service.ChangeAsync(org, account, new(2, Guid.NewGuid(), Record: record), default);
            Assert.Empty(requests);
            var open = AffairsConversation.Prepare(record, view.Company);
            Assert.DoesNotContain("private-", open);
            await Say(open);
            await ConfirmAsync("share");
            await ConfirmAsync("research");
            var reply = await ConfirmAsync("guide");
            Assert.Equal(topic, requests[0].Arguments.GetProperty("topic").GetString());
            Assert.Equal(source, requests[1].Arguments.GetProperty("source").GetString());
            Assert.Equal(source, requests[2].Arguments.GetProperty("source").GetString());
            Assert.Null(AffairsConversation.ProgressCommand(record, view.Company, open, reply));
            var another = view.Records.First(r => r.Id != record.Id);
            Assert.Null(AffairsConversation.ProgressCommand(another with { Stage = "Submitted" }, view.Company, open, reply));
            Assert.Contains("irs.gov", await Say("ein prepare"));

            await service.ChangeAsync(org, account, new(3, Guid.NewGuid(), Upload:
                new("private-notice.pdf", "company", null, "%PDF-1.5 private-original"u8.ToArray())), default);
            original = Assert.Single((await service.ReadAsync(org, account, default)).Documents).Id;
            var proposal = await service.ReviewOriginalAsync(org, account, original,
                new(4, line + ". Respond by 2030-05-26. private-excerpt"), default);
            Assert.Equal(topic, proposal.Topic);
            Assert.Equal(outcome, proposal.Stage);
            Assert.Equal(new DateOnly(2030, 5, 26), proposal.Due);
            var before = await service.ReadAsync(org, account, default);
            Assert.Null(Assert.Single(before.Records, r => r.Id == record.Id).Due);
            Assert.Null(Assert.Single(before.Documents).RecordId);
            approval = new(4, Guid.NewGuid(), Record: record with { Stage = proposal.Stage!, Due = proposal.Due }) { LinkOriginal = original };
            await service.ChangeAsync(org, account, approval, default);
        }
        await using (var db = new CSweetDbContext(options))
        {
            var service = Service(db);
            await service.ChangeAsync(org, account, approval, default);
            var approved = await service.ReadAsync(org, account, default);
            Assert.Equal(5, approved.Revision);
            Assert.Equal(record.Id, Assert.Single(approved.Documents).RecordId);
            Assert.Contains(AffairsChecklist.Build(approved), step =>
                step.Section == "documents" && step.RecordId == record.Id && step.Complete);
            var saved = Assert.Single(approved.Records, r => r.Id == record.Id);
            Assert.Null(saved.ReminderId);
            var open = AffairsConversation.Prepare(saved, approved.Company);
            var reply = await Say(open);
            foreach (var action in new[] { "sent", outcome.ToLowerInvariant() })
            {
                var confirm = AffairsConversation.ProgressCommand(saved, approved.Company, open, reply);
                Assert.Equal(Command(reply, action), confirm);
                var delivery = Guid.NewGuid();
                reply = await Say(confirm!, delivery);
                Assert.Contains("Already recorded", await Say(confirm!, delivery));
            }
            Assert.Contains("Owner-reported progress · " + outcome.ToLowerInvariant(), await Say(open));
            await ConfirmAsync("document");
            Assert.DoesNotContain("private-", Assert.Single(documents).Content);
            Assert.Equal(3, requests.Count);
            Assert.Equal(3, sent.Distinct().Count());
            Assert.Single(downloads);
            Assert.All(requests, request => Assert.DoesNotContain("private-", request.Arguments.GetRawText()));
            await service.SetReminderAsync(org, account, new(5, record.Id, 7), default);
        }
        await using (var db = new CSweetDbContext(options))
        {
            var service = Service(db);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetReminderAsync(org, account, new(5, record.Id, 7), default));
            var view = await service.ReadAsync(org, account, default);
            Assert.Single(view.Records, r => r.ReminderId != null && r.Id == record.Id && r.ReminderDate == new DateOnly(2030, 5, 19));
            Assert.Contains(AffairsChecklist.Build(view), step =>
                step.Section == "dates" && step.RecordId == record.Id && step.Complete);
            var file = await service.PacketAsync(org, account, new(6, role, record.Id), default);
            using var zip = new ZipArchive(new MemoryStream(file.Content));
            using var reader = new StreamReader(Assert.Single(zip.Entries).Open(), Encoding.UTF8);
            var html = await reader.ReadToEndAsync();
            Assert.Contains(outcome, html);
            Assert.DoesNotContain("private-notes", html);
            Assert.DoesNotContain("private-notice", html);
            Assert.DoesNotContain("private-basis", html);
            if (topic == "patent") Assert.Contains("private-owner", html);
            var consent = await service.PacketAsync(org, account, new(6, role, record.Id, true, [original]), default);
            using var full = new ZipArchive(new MemoryStream(consent.Content));
            Assert.Equal(2, full.Entries.Count);
            Assert.NotNull(full.GetEntry("originals/1.pdf"));
            Assert.Single(documents);
        }
    }
}
