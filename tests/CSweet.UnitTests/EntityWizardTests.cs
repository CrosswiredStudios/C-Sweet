using System.Net;
using System.Text.Json;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Persistence;
using CSweet.UI.Components.BusinessAffairs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CSweet.UnitTests;

public sealed partial class BusinessAffairsTests
{
    [Theory]
    [InlineData("Later")]
    [InlineData("None")]
    [InlineData("Unsure")]
    public async Task ExistingRegistrationAndGuidanceSurviveReplayWithoutStartingFormation(string choice)
    {
        await Seed();
        var company = new AffairsCompany
        {
            Name = "Example LLC", State = "CA", Structure = "llc", RegistryNumber = "B20260000001",
            Registration = new() { State = "CA", Status = "Active", MailingAddress = "Mailing only",
                Filed = new(2026, 1, 2), StatementDue = new(2027, 2, 1) }
        };
        var start = new AffairsChange(0, Guid.NewGuid(), Company: company);
        var answer = new AffairsChange(1, Guid.NewGuid()) { EinPreference = choice };
        await using (var db = new CSweetDbContext(options))
        {
            var service = Service(db);
            await service.ChangeAsync(org, account, start, default);
            await service.ChangeAsync(org, account, answer, default);
        }
        await using var resumed = new CSweetDbContext(options);
        var fresh = Service(resumed);
        await fresh.ChangeAsync(org, account, start, default);
        await fresh.ChangeAsync(org, account, answer, default);
        var saved = await fresh.ReadAsync(org, account, default);
        Assert.Equal(2, saved.Revision);
        Assert.Equal(company, saved.Company);
        Assert.Equal(choice, saved.EinPreference);
        Assert.Equal("Not started", saved.EinStage);
        Assert.Empty(saved.Records);
        Assert.DoesNotContain("formation", SetupPlan.Start(saved.Company).SelectedTopics());
        Assert.DoesNotContain(AffairsChecklist.Build(saved), a => a.Name == "Formation");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fresh.ChangeAsync(org, account,
            answer with { RequestId = Guid.NewGuid() }, default));
        await fresh.ChangeAsync(org, account, new(2, Guid.NewGuid(), Ein: new("Issued", "12-3456789")), default);
        await fresh.ChangeAsync(org, account, answer with { Revision = 3, RequestId = Guid.NewGuid() }, default);
        saved = await fresh.ReadAsync(org, account, default);
        Assert.Null(saved.EinPreference);
        Assert.Equal("Issued", saved.EinStage);
        Assert.Equal("6789", saved.EinLastFour);
        Assert.DoesNotContain("123456789", JsonSerializer.Serialize(saved));
    }

    [Fact]
    public async Task RegistryAccessRequiresCurrentCeoAndMissingKeyDoesNotSendRequest()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        using var http = new HttpClient(new RegistryHandler(_ => throw new InvalidOperationException()));
        var service = new AffairsService(db, new(keys, null, null, testEnvironment:true), Calendar(db), clock,
            registry: new(http, new ConfigurationBuilder().Build()));
        Assert.False((await service.ReadAsync(org, account, default)).CaliforniaLookupAvailable);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.CaliforniaSearchAsync(org, Guid.NewGuid(), new("Example", null), default));
        Assert.Null(await service.CaliforniaSearchAsync(org, account, new("Example", null), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAsync(org, account, new(0, Guid.NewGuid(),
            Company: new() { Name = "Example", Registration = new() { State = "XX" } }), default));
        Assert.Equal(0, (await service.ReadAsync(org, account, default)).Revision);
    }

    private sealed class RegistryHandler(Func<HttpRequestMessage, string> result) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result(request)) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaliforniaSearchHandlesDetailAndKeywordEnvelopes(bool number)
    {
        const string row = """
        {"EntityName":"Juniper & Co","EntityID":"B20260000001","EntityType":"Limited Liability Company - CA",
         "FilingDate":"2026-02-11T18:15:00.00","Jurisdiction":"CALIFORNIA","StatusDescription":"Active",
         "AgentName":"Example Agent","MailingCity":"Oakland","AgentCity":"Fresno","EntityCity":"Irvine",
         "ManagementDescription":"One manager"}
        """;
        using var http = new HttpClient(new RegistryHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://calico.sos.ca.gov/cbc/v1/api/" + (number
                ? "BusinessEntityDetails?entity-number=B20260000001"
                : "BusinessEntityKeywordSearch?search-term=Juniper%20%26%20Co"), request.RequestUri!.AbsoluteUri);
            Assert.Equal("fixture", Assert.Single(request.Headers.GetValues("Ocp-Apim-Subscription-Key")));
            return number ? row : "{\"RecordCount\":1,\"EntityData\":[" + row + "]}";
        }));
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { [CaliforniaRegistry.KeySetting] = "fixture" }).Build();
        var registry = new CaliforniaRegistry(http, settings);
        var result = await registry.SearchAsync(number ? new(null, "B20260000001") : new("Juniper & Co", null), default);
        var record = Assert.Single(result!.Companies);
        Assert.Equal("CA", record.State);
        Assert.Equal("llc", record.Structure);
        Assert.Equal("Irvine", record.Address);
        Assert.Equal("Fresno", record.Registration!.AgentAddress);
        Assert.Equal("Oakland", record.Registration.MailingAddress);
        Assert.Equal("One manager", record.Registration.Management);
        Assert.Equal(new DateOnly(2026, 2, 11), record.Registration.Filed);
        Assert.Null(record.Formed);
        using var mismatched = new HttpClient(new RegistryHandler(_ => row));
        Assert.Null(await new CaliforniaRegistry(mismatched, settings).SearchAsync(new(null, "DifferentNumber"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => registry.SearchAsync(new("Example", "B20260000001"), default));
    }
}

public sealed class EntityWizardTests
{
    [Fact]
    public void BizfilePasteKeepsForeignRegistrationSeparateAndRejectsMultipleRecords()
    {
        const string source = """
            Juniper Books LLC (B20260000001)
            Initial Filing Date    04/05/2026
            Status: Active
            Standing - SOS Good
            Formed In
            DELAWARE
            Entity Type Limited Liability Company - Out of State
            Principal Address
            1 Sample Way
            Example CA 90000
            Mailing Address    PO Box 45
            Statement of Info Due Date 04/30/2028
            Agent for Service of Process
            Individual
            Example Agent
            2 Agent Way
            Example CA 90000
            """;
        var record = Assert.IsType<AffairsCompany>(BizfileText.Parse(source));
        Assert.Equal("Juniper Books LLC", record.Name);
        Assert.Equal("B20260000001", record.RegistryNumber);
        Assert.Equal("llc", record.Structure);
        Assert.Empty(record.State);
        Assert.Null(record.Formed);
        Assert.Equal("CA", record.Registration!.State);
        Assert.Equal("DELAWARE", record.Registration.Jurisdiction);
        Assert.Equal(new DateOnly(2026, 4, 5), record.Registration.Filed);
        Assert.Equal(new DateOnly(2028, 4, 30), record.Registration.StatementDue);
        Assert.Equal("1 Sample Way, Example CA 90000", record.Address);
        Assert.Equal("Example Agent", record.RegisteredAgent);
        Assert.Equal("2 Agent Way, Example CA 90000", record.Registration.AgentAddress);
        Assert.Null(BizfileText.Parse(source + "\n" + source));
        Assert.Null(BizfileText.Parse("Unrelated text"));
        Assert.Null(BizfileText.Parse(new string('A', 12001)));
    }
}
