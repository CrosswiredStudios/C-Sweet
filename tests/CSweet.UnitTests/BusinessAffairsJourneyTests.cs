using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace CSweet.UnitTests;

public sealed class LiveAffairsSourcesFactAttribute : FactAttribute
{
    public LiveAffairsSourcesFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_AFFAIRS_SOURCES") != "1")
            Skip = "Opt in to check reviewed public sources and SS-4 form fields.";
    }
}

public sealed partial class BusinessAffairsTests
{
    private sealed class PublicClient : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 5_000_000 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Source-Review/1.0");
            return client;
        }
    }

    [LiveAffairsSourcesFact, Trait("Category", "LiveSources")]
    public async Task ReviewedSourcesAndOfficialTemplateStillMatch()
    {
        clock.Time = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var sources = new AffairsSources(new PublicClient(), clock);
        await sources.RefreshAsync(default);
        Assert.Equal(4, sources.Current.Length);
        var company = new AffairsCompany { Name = "Example Inc.", TradeName = "Example", Officers = "Exclude", Address = "Private" };
        var draft = AffairsService.Prefill(sources.Form(), company, new(0, "ss4", MailingStreet: "10 Test St", MailingCityStateZip: "City CA 90123"));
        using var pdf = PdfReader.Open(new MemoryStream(draft), PdfDocumentOpenMode.Modify);
        var annotations = pdf.Pages[0].Annotations;
        var values = Enumerable.Range(0, annotations.Count).Select(i => annotations[i].Elements)
            .Where(e => e.GetString("/V") != "").ToDictionary(e => e.GetString("/T"), e => e.GetString("/V"));
        Assert.Equal(company.Name, values["f1_2[0]"]);
        Assert.Equal(company.TradeName, values["f1_3[0]"]);
        Assert.Equal("10 Test St", values["f1_5[0]"]);
        Assert.Equal("City CA 90123", values["f1_6[0]"]);
        Assert.DoesNotContain(company.Officers, values.Values);
        Assert.DoesNotContain(company.Address, values.Values);
        clock.Time = clock.Time.AddHours(31);
        Assert.Throws<AffairsStorageUnavailableException>(() => sources.Form());
        clock.Time = clock.Time.AddHours(-31);
        Assert.All(sources.Current, s => Assert.True(s.Status == "Matched", $"{s.Key} {s.Status}"));
    }

    [Fact]
    public async Task UnverifiedTemplateAndUnsupportedDraftFailClosed()
    {
        Assert.Throws<AffairsStorageUnavailableException>(() => AffairsService.Prefill([1, 2, 3], new(), new(0, "ss4")));
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => service.PacketAsync(org, account, new(0, "ss4"), default));
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Ein: new("Issued")), default);
        await Assert.ThrowsAsync<ArgumentException>(() => service.PacketAsync(org, account, new(1, "ss4"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PacketAsync(org, account, new(1, "worksheet"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PacketAsync(org, account, new(1, "unknown"), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PacketAsync(org, Guid.NewGuid(), new(1, "attorney"), default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.PacketAsync(org, account, new(0, "attorney"), default));
    }

    [Fact]
    public async Task TextPdfProducesOnlySuggestionsAndCannotMoveEvidenceAcrossMatters()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        var item = new AffairsRecord { Topic = "trademark", Title = "<script>private</script>" };
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: item), default);
        var writer = new PdfDocumentBuilder();
        var page = writer.AddPage(600, 400);
        var font = writer.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Trademark filing accepted. Renew by April 7, 2030. private-text", 12, new PdfPoint(30, 250), font);
        await service.ChangeAsync(org, account, new(1, Guid.NewGuid(),
            Upload: new("notice.pdf", "record", item.Id, writer.Build())), default);
        var id = Assert.Single((await service.ReadAsync(org, account, default)).Documents).Id;
        var result = await service.ReviewOriginalAsync(org, account, id, new(2), default);
        Assert.Equal(new DateOnly(2030, 4, 7), result.Due);
        Assert.Equal("trademark", result.Topic);
        Assert.Equal("Accepted", result.Stage);
        Assert.DoesNotContain("private-text", JsonSerializer.Serialize(result));
        Assert.Equal("Preparing", Assert.Single((await service.ReadAsync(org, account, default)).Records).Stage);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewOriginalAsync(org, Guid.NewGuid(), id, new(2), default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.PacketAsync(org, account, new(2, "attorney", Originals: [id]), default));
        var packet = await service.PacketAsync(org, account, new(2, "worksheet", item.Id), default);
        using var archive = new ZipArchive(new MemoryStream(packet.Content));
        using var reader = new StreamReader(Assert.Single(archive.Entries).Open());
        var html = await reader.ReadToEndAsync();
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Mark and goods or services", html);
        Assert.Contains("&lt;script&gt;", html);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(org, account,
            new(2, Guid.NewGuid(), Record: item with { Id = Guid.NewGuid() }) { LinkOriginal = id }, default));
        Assert.Equal(2, (await service.ReadAsync(org, account, default)).Revision);
    }

    [Fact]
    public void NoInferredDateOnAmbiguousOrMissingText()
    {
        var mixed = AffairsService.Interpret(Guid.NewGuid(), "Due: 2028-11-01. Respond by 9/4/2028", "test");
        Assert.True(mixed.MultipleDates);
        Assert.Null(mixed.Due);
        var letter = AffairsService.Interpret(Guid.NewGuid(), "CP 575 - 12-3456789. filing accepted", "test");
        Assert.True(letter.EinLetter);
        Assert.Null(letter.Stage);
        Assert.DoesNotContain("3456789", JsonSerializer.Serialize(letter));
        Assert.False(AffairsService.Interpret(Guid.NewGuid(), " ", "test").TextFound);
    }

    [Fact]
    public async Task RepeatedDailyReviewWakesOnlyCurrentOfficerWithoutPrivateDetails()
    {
        await Seed();
        var item = new AffairsRecord { Title = "sensitive", Due = new(2026, 12, 20) };
        SourceReview[] drift = [new("SS-4", AffairsSources.FormUrl, "Changed", clock.Time)];
        await using (var db = new CSweetDbContext(options))
        {
            await Service(db).ChangeAsync(org, account, new(0, Guid.NewGuid(), Record: item), default);
            await Service(db).CheckDatesAsync(org, drift, default);
        }
        await using var fresh = new CSweetDbContext(options);
        var service = Service(fresh);
        await service.CheckDatesAsync(org, drift, default);
        var rows = await fresh.UserNotifications.ToArrayAsync();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal(actor, row.RecipientOrganizationUserId);
            Assert.DoesNotContain("sensitive", row.Body + row.Title + row.ActionUri + row.DeduplicationKey);
        });
        clock.Time = clock.Time.AddDays(14);
        await service.CheckDatesAsync(org, [], default);
        Assert.Equal(3, await fresh.UserNotifications.CountAsync());
        var unchanged = await service.ReadAsync(org, account, default);
        Assert.Equal(1, unchanged.Revision);
        Assert.Null(Assert.Single(unchanged.Records).ReminderId);
    }

    [Fact]
    public async Task ChangedOfficialPageDisablesOnlyAffectedActionsWithoutUploadingWorkspaceData()
    {
        clock.Time = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var simulated = new ChangedSources();
        var sources = new AffairsSources(simulated, clock);
        Assert.All(sources.Current, s => Assert.Equal("Pending", s.Status));
        await sources.RefreshAsync(default);
        Assert.Equal(4, simulated.Urls.Distinct().Count());
        Assert.All(sources.Current, s => Assert.Equal(s.Key == "WY" ? "Unavailable" : "Changed", s.Status));
        Assert.Throws<AffairsStorageUnavailableException>(() => sources.Form());
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Company:
            new() { Name = "Private", State = "CA", Structure = "llc", Formed = new(2026, 10, 1) }), default);
        await service.CheckDatesAsync(org, sources.Current, default);
        Assert.Equal(2, await db.UserNotifications.CountAsync());
        Assert.DoesNotContain(db.UserNotifications, row => row.Title.Contains("planning date"));
        Assert.Empty((await service.ReadAsync(org, account, default)).Records);
        clock.Time = clock.Time.AddHours(31);
        Assert.All(sources.Current, s => Assert.Equal("Stale", s.Status));
    }

    private sealed class ChangedSources : HttpMessageHandler, IHttpClientFactory
    {
        public List<Uri> Urls { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            var url = request.RequestUri!;
            Assert.Equal("https", url.Scheme);
            Assert.Empty(url.Query);
            Assert.Contains(url.Host, new[] { "www.irs.gov", "bpd.cdn.sos.ca.gov", "sos.wyo.gov", "corp.delaware.gov" });
            Urls.Add(url);
            return Task.FromResult(new HttpResponseMessage(url.Host == "sos.wyo.gov"
                ? System.Net.HttpStatusCode.Redirect : System.Net.HttpStatusCode.OK)
                { Content = new StringContent("new guidance") });
        }
    }

    [Fact]
    public async Task ApprovalReusesExistingRecordAndKeepsUnrelatedProfileDetails()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = Service(db);
        var company = new AffairsCompany { Name = "Existing", State = "CA", Structure = "llc", Address = "Existing address" };
        await service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Company: company), default);
        var plan = SetupPlan.Start(company) with { Step = 2, Topics = ["patent"] };
        await service.ChangeAsync(org, account, new(1, Guid.NewGuid()) { Setup = new(plan, true) }, default);
        var view = await service.ReadAsync(org, account, default);
        Assert.Equal(2, view.Records.Length);
        await service.ChangeAsync(org, account, new(2, Guid.NewGuid()) { Setup = new(plan, true) }, default);
        var saved = await service.ReadAsync(org, account, default);
        Assert.Equal(view.Records.Select(x => x.Id), saved.Records.Select(x => x.Id));
        Assert.Equal(company.Address, saved.Company.Address);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(org, account,
            new(3, Guid.NewGuid()) { Setup = new(plan with { Topics = ["submit"] }, true) }, default));
    }
}
