using System.Security.Cryptography;
using System.Text;
using CSweet.Agent.BusinessAffairs.FilingCoordinator;
using CSweet.Agent.BusinessAffairs.PublicResearchSpecialist;

namespace CSweet.BusinessAffairsWorkflow.Tests;

public sealed partial class BusinessAffairsJourneyTests
{
    private async Task<string> ConfirmAsync(string action)
    {
        var command = Command(await Say("packet"), action);
        var id = Guid.NewGuid();
        var result = await Say(command, id);
        Assert.Contains("Already recorded", await Say(command, id));
        return result;
    }

    [Theory]
    [InlineData("formation", "state DE;structure llc;have name", "de", "registered agent", "state registry", "accepted")]
    [InlineData("formation", "state CA;structure corporation", "ca", "Name Reservations", "state registry", "returned")]
    [InlineData("formation", "state WY;structure llc", "wy", "Registered Agent Information", "state registry", "accepted")]
    [InlineData("formation", "state CA;structure sole", "us", "Register your business", "local offices", "accepted")]
    [InlineData("formation", "state OR;structure partnership", "us", "Register your business", "local offices", "returned")]
    [InlineData("patent", "applicant company;disclosed yes", "patent", "Patent Center", "confirm applicant status", "accepted")]
    [InlineData("patent", "applicant individual;disclosed no", "patent", "Patent Center", "account access", "returned")]
    [InlineData("patent", "applicant unknown", "patent", "Patent Center", "confirm applicant status", "returned")]
    [InlineData("trademark", "have goods", "trademark", "Trademark basics", "filing basis", "accepted")]
    [InlineData("copyright", "have creators", "copyright", "Registration Portal", "deposit instructions", "accepted")]
    [InlineData("permit", "due 2028-05-26 notice", "permit", "licenses and permits", "issuing office", "returned")]
    [InlineData("annual-report", "due 2028-05-26 registry", "annual-report", "Manage your business", "issuing office", "accepted")]
    public async Task ReviewResearchHandoffAndOwnerReceiptSurviveFreshHosts(
        string topic, string setup, string source, string match, string path, string outcome)
    {
        await BindAsync(topic);
        await Say("start " + topic);
        foreach (var field in setup.Split(';')) await Say(field);
        Assert.Empty(requests);
        Assert.Contains("Specialist follow-up", await ConfirmAsync("share"));
        var old = await Say("packet");
        Assert.DoesNotContain("`guide ", old);
        var checkedPage = await ConfirmAsync("research");
        Assert.Contains(match, checkedPage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-history", checkedPage);
        var url = Assert.Single(downloads);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Page(url)));
        Assert.Contains(hash, checkedPage);
        await Say(Command(old, "document"));
        Assert.Empty(documents);
        var packet = (await Say("packet")).Split("\n\nSpecialist review recorded.")[0];
        var guided = await ConfirmAsync("guide");
        Assert.Contains(path, guided);
        Assert.Equal(3, requests.Count);
        Assert.Equal(3, sent.Distinct().Count());
        Assert.Equal(ResearchAgent.Capability, requests[1].Capability);
        Assert.Equal(source, requests[1].Arguments.GetProperty("source").GetString());
        Assert.Equal(2, requests[1].Arguments.EnumerateObject().Count());
        Assert.Equal(FilingAgent.Capability, requests[2].Capability);
        var guide = requests[2].Arguments;
        Assert.Equal(source, guide.GetProperty("source").GetString());
        Assert.Equal(hash, guide.GetProperty("sourceHash").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(packet))), guide.GetProperty("packetHash").GetString());
        var report = Command(await Say("packet"), "sent");
        await Say(report.Replace("sent", "accepted"));
        Assert.DoesNotContain("Owner-reported progress", await Say("status"));
        Assert.Contains("Owner-reported progress · sent", await ConfirmAsync("sent"));
        Assert.Contains("Owner-reported progress · " + outcome, await ConfirmAsync(outcome));
        await Say(report);
        Assert.Contains(docId.ToString(), await ConfirmAsync("document"));
        var draft = Assert.Single(documents);
        Assert.Equal(owner, draft.StewardOrganizationUserId);
        Assert.Contains(path, draft.Content);
        Assert.Contains("Private worksheet", draft.Content);
        Assert.Contains("Authorized signer and review date ______", draft.Content);
        Assert.Contains(hash, draft.Content);
        Assert.Contains("No agency verification", draft.Content);
        Assert.Contains("Owner-reported progress · " + outcome, draft.Content);
        Assert.DoesNotContain("private-history", draft.Content);
        Assert.Equal(3, requests.Count);
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("packet")]
    [InlineData("source")]
    [InlineData("representation")]
    [InlineData("authority")]
    public async Task UnsafeHandoffCannotAdvanceAndOwnerCanRecover(string failure)
    {
        await BindAsync("patent");
        await Say("start patent");
        await Say("applicant company");
        await ConfirmAsync("share");
        var action = failure is "redirect" or "expired" or "revoked" ? "research" : "guide";
        if (action == "guide") await ConfirmAsync("research");
        fault = failure;
        var before = await Say("packet");
        var failedTurn = Guid.NewGuid();
        await Say(Command(before, action), failedTurn);
        authorized = true;
        await Say(Command(before, action), failedTurn);
        authorized = true;
        Assert.Equal(before, await Say("packet"));
        Assert.Empty(documents);
        fault = null;
        if (action == "research") await ConfirmAsync("research");
        Assert.Contains("confirm applicant status", await ConfirmAsync("guide"));
        var attempts = requests.Where(r => r.Capability == (action == "research"
            ? ResearchAgent.Capability : FilingAgent.Capability)).ToList();
        Assert.Equal(3, attempts.Count);
        Assert.Equal(attempts[0].Arguments.GetRawText(), attempts[1].Arguments.GetRawText());
        Assert.NotEqual(attempts[0].Arguments.GetProperty("idempotencyKey").GetString(),
            attempts[2].Arguments.GetProperty("idempotencyKey").GetString());
    }

    [Fact]
    public async Task LaunchWithFormationPatentAndPermitKeepsEachPacketSeparate()
    {
        await BindAsync(null);
        await Say("start formation");
        await Say("state CA");
        await Say("structure llc");
        await ConfirmAsync("share");
        await ConfirmAsync("research");
        var formation = Command(await Say("packet"), "guide");
        await Say("start patent");
        await Say("applicant company");
        await Say("disclosed yes");
        await Say(formation);
        Assert.Equal(2, requests.Count);
        await ConfirmAsync("share");
        await ConfirmAsync("research");
        await ConfirmAsync("guide");
        var patentDocument = Command(await Say("packet"), "document");
        await Say("start permit");
        await Say("due 2028-05-26 notice");
        await ConfirmAsync("share");
        await ConfirmAsync("research");
        await ConfirmAsync("guide");
        await Say(patentDocument);
        Assert.Empty(documents);
        await ConfirmAsync("document");
        await Say("open 1");
        Assert.Contains("state registry", await Say(formation));
        await ConfirmAsync("document");
        await Say("open 2");
        await ConfirmAsync("document");
        Assert.Equal(5, requests.Select(r => r.Capability).Distinct().Count());
        Assert.Equal(9, sent.Distinct().Count());
        Assert.Equal(3, documents.Select(d => d.IdempotencyKey).Distinct().Count());
        Assert.Contains("2028-05-26", documents[0].Content);
        Assert.DoesNotContain("disclosure timeline", documents[0].Content);
        Assert.Contains("members and management", documents[1].Content);
        Assert.DoesNotContain("2028-05-26", documents[1].Content);
        Assert.Contains("disclosure timeline", documents[2].Content);
        Assert.DoesNotContain("members and management", documents[2].Content);
    }

    [Fact]
    public async Task CorrectionRequiresANewSpecialistReviewAndAConfirmedDestination()
    {
        await BindAsync("formation");
        await Say("start formation");
        await Say("state CA");
        await Say("structure llc");
        await ConfirmAsync("share");
        await ConfirmAsync("research");
        var stale = Command(await Say("packet"), "guide");
        await Say("state DE");
        await Say(stale);
        Assert.Equal(2, requests.Count);
        Assert.DoesNotContain("Public source checked", await Say("status"));
        await ConfirmAsync("research");
        var withoutReview = Command(await Say("packet"), "share");
        await Say(withoutReview.Replace("share", "guide"));
        Assert.Equal(3, requests.Count);
        await ConfirmAsync("share");
        Assert.Contains("state registry", await ConfirmAsync("guide"));
        Assert.Equal("de", requests.Last().Arguments.GetProperty("source").GetString());
        Assert.Equal(2, downloads.Distinct().Count());
    }
}
