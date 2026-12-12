using System.Reflection;
using System.Security.Cryptography;
using CSweet.Agent.SDK;
using CSweet.Contracts.BusinessAffairs;

namespace CSweet.BusinessAffairsWorkflow.Tests;

public sealed class ManagerUpgradeFactAttribute : FactAttribute
{
    public ManagerUpgradeFactAttribute()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "previous", "manager-0.3.1.dll")))
            Skip = "Use the verified public release inputs to run the 0.3.1 upgrade check.";
    }
}

public sealed partial class BusinessAffairsJourneyTests
{
    [ManagerUpgradeFact]
    public async Task ExistingSubmissionSurvivesManagerUpgradeWithoutResubmission()
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "previous", "manager-0.3.1.dll"));
        Assert.Equal("A5AB4C5C43F7B97AD6EFC3AF785CA9D4B71F464A7DBAB285C1A3A489C84D958F",
            Convert.ToHexString(SHA256.HashData(bytes)));
        var type = Assembly.Load(bytes).GetType("CSweet.Agent.ChiefBusinessAffairsOfficer.BusinessAffairsOfficer", true)!;
        Task<string> Before(string input, Guid? turn = null) =>
            Say(input, turn, (CSweetAgentBase)Activator.CreateInstance(type)!);
        await BindAsync("formation");
        var company = new AffairsCompany { State = "CA", Structure = "llc" };
        var record = new AffairsRecord { Topic = "formation", Stage = "Submitted" };
        var open = AffairsConversation.Prepare(record, company);
        var packet = await Before(open);
        foreach (var action in new[] { "share", "research", "guide" })
            packet = await Before(Command(packet, action));
        var submit = Command(packet, "sent");
        var delivery = Guid.NewGuid();
        var old = await Before(submit, delivery);
        var stale = Command(old, "accepted");
        await Before("start permit");
        Assert.Contains("No changes were saved", await Before(open));

        Assert.Contains("Already recorded", await Say(submit, delivery));
        var resumed = await Say(open);
        Assert.Contains("Owner-reported progress · sent", resumed);
        Assert.Contains("review the current", await Say(stale));
        record.Stage = "Accepted";
        var current = AffairsConversation.ProgressCommand(record, company, open, resumed);
        Assert.NotEqual(stale, current);
        Assert.Equal(Command(resumed, "accepted"), current);
        Assert.Contains("Owner-reported progress · accepted", await Say(current!));
        await ConfirmAsync("document");
        Assert.Contains("Owner-reported progress · accepted", Assert.Single(documents).Content);
        Assert.Equal(3, requests.Count);
        Assert.Equal(3, sent.Distinct().Count());
        Assert.Single(downloads);
    }

    [Theory]
    [InlineData("formation", "Accepted", "accepted")]
    [InlineData("patent", "Returned", "returned")]
    public async Task WorkspaceSharesOnlyConfirmedProgressAndResumesAfterEinHelp(string topic, string stage, string outcome)
    {
        await BindAsync(topic);
        var company = new AffairsCompany { Name = "Private company", State = "CA", Structure = "llc" };
        var record = new AffairsRecord { Topic = topic, Title = "Private title", Applicant = "company",
            Disclosed = "yes", Reference = "Private receipt", Notes = "Private notes" };
        var start = AffairsConversation.Prepare(record, company);
        var preview = await Say(start);
        var review = await Say(Command(preview, "share"));
        var research = await Say(Command(review, "research"));
        var guide = await Say(Command(research, "guide"));
        Assert.Null(AffairsConversation.ProgressCommand(record, company, start, guide));
        record.Stage = "Submitted";
        Assert.Null(AffairsConversation.ProgressCommand(record with { Id = Guid.NewGuid() }, company, start, guide));
        var submitted = AffairsConversation.ProgressCommand(record, company, start, guide);
        Assert.Equal(Command(guide, "sent"), submitted);
        var turn = Guid.NewGuid();
        var receipt = await Say(submitted!, turn);
        Assert.Contains("Already recorded", await Say(submitted!, turn));
        Assert.Null(AffairsConversation.ProgressCommand(record, company, start, receipt));

        Assert.Contains("irs.gov", await Say("ein prepare"));
        Assert.Contains("147C", await Say("ein recover"));
        Assert.Contains("iss4", await Say("ein alternatives"));
        var resumed = await Say(start);
        Assert.Contains("Owner-reported progress · sent", resumed);
        record.Stage = stage;
        var response = AffairsConversation.ProgressCommand(record, company, start, resumed);
        Assert.Equal(Command(receipt, outcome), response);
        var delivery = Guid.NewGuid();
        var completed = await Say(response!, delivery);
        Assert.Contains("Already recorded", await Say(response!, delivery));
        Assert.Null(AffairsConversation.ProgressCommand(record, company, start, completed));
        Assert.Contains("Owner-reported progress · " + outcome, await Say(start));
        await ConfirmAsync("document");
        var draft = Assert.Single(documents);
        Assert.Contains("Owner-reported progress · " + outcome, draft.Content);
        Assert.DoesNotContain("Private receipt", draft.Content);
        Assert.DoesNotContain("147C", draft.Content);
        Assert.Equal(3, requests.Count);
        Assert.Single(downloads);
    }

    [Theory]
    [InlineData("formation", "state registry")]
    [InlineData("patent", "confirm applicant status")]
    [InlineData("permit", "issuing office")]
    [InlineData("trademark", "filing basis")]
    [InlineData("copyright", "deposit instructions")]
    public async Task PagePreparationThroughRealProvidersProducesOneCompanyDraft(string topic, string expected)
    {
        await BindAsync(topic);
        var record = new AffairsRecord
        {
            Topic = topic, Applicant = "company", Disclosed = "yes", Title = "private label",
            Notes = "sensitive notes", Reference = "agency receipt", Due = new(2028, 5, 26)
        };
        var profile = new AffairsCompany { Name = "Private name", RegistryNumber = "private number", State = "CA", Structure = "llc" };
        var input = AffairsConversation.Prepare(record, profile);
        var forbidden = new[] { "private label", "sensitive notes", "agency receipt", "2028-05-26", "Private name", "private number" };
        Assert.All(forbidden, value => Assert.DoesNotContain(value, input));
        var preview = await Say(input);
        var reviewed = await Say(Command(preview, "share"));
        var checkedSource = await Say(Command(reviewed, "research"));
        var guide = await Say(Command(checkedSource, "guide"));
        Assert.Contains(expected, guide);
        var create = Command(guide, "document");
        var id = Guid.NewGuid();
        Assert.Contains(docId.ToString(), await Say(create, id));
        await Say(create, id);
        Assert.Contains(docId.ToString(), await Say(input));
        Assert.Equal(3, requests.Count);
        var saved = Assert.Single(documents);
        Assert.Contains(expected, saved.Content);
        Assert.All(forbidden.Append(record.Id.ToString("N")), value =>
        {
            Assert.DoesNotContain(value, saved.Content);
            Assert.All(requests, r => Assert.DoesNotContain(value, r.Arguments.GetRawText()));
        });
    }
}
