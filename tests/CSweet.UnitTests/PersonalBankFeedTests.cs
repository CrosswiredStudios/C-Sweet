using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class BankFeedTests
{
    private readonly Guid owner = Guid.NewGuid(), reviewerId = Guid.NewGuid(), turnId = Guid.NewGuid();
    private PersonalBankRead Request => new(turnId, 2025);
    private const string Header = "Date,Account,Currency,Amount,Description,Reference\n";
    private const string Record = "2025-03-25,Checking,USD,-15.27,\"Dental, clinic\",a\n";

    private async Task<ChatTurn> SeedPersonal(CSweetDbContext db)
    {
        clock.Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        await Seed(db);
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            OrganizationId = org,
            IsPrivate = true,
            AgentOrganizationUserId = reviewerId,
            InitiatedByOrganizationUserId = owner,
            Participants = [new() { Id = Guid.NewGuid(), OrganizationUserId = owner },
                new() { Id = Guid.NewGuid(), OrganizationUserId = reviewerId }]
        };
        var message = new ConversationMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderOrganizationUserId = owner,
            ChatTurnId = turnId,
            Role = ConversationRole.User,
            Content = "review bank"
        };
        var turn = new ChatTurn
        {
            Id = turnId,
            OrganizationId = org,
            ConversationId = conversation.Id,
            TargetAgentOrganizationUserId = reviewerId,
            UserMessageId = message.Id,
            Status = ChatTurnStatus.Running
        };
        db.AddRange(new OrganizationUser { Id = owner, OrganizationId = org },
            new OrganizationUser
            {
                Id = reviewerId,
                OrganizationId = org,
                EmployeeType = EmployeeType.Agent,
                AgentInstallationId = Guid.NewGuid()
            }, conversation, message, turn);
        await db.SaveChangesAsync();
        return turn;
    }

    private sealed class AnnualWire : HttpMessageHandler
    {
        public List<(long Start, long End)> Pages { get; } = [];
        public bool Fail;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Access) });
            }
            Assert.Equal("Basic " + Token("reader:SECRET"), request.Headers.Authorization!.ToString());
            var range = Regex.Match(request.RequestUri!.Query, @"start-date=(\d+)&end-date=(\d+)");
            long start = long.Parse(range.Groups[1].Value), end = long.Parse(range.Groups[2].Value);
            Pages.Add((start, end));
            if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""
                {"accounts":[
                 {"id":"a","conn_id":"c","name":"Selected","currency":"USD","balance":"0","balance-date":{{end}},
                  "transactions":[{"id":"s{{start}}","posted":{{start}},"amount":"-10.25","description":"Clinic"}]},
                 {"id":"b","conn_id":"c","name":"Other","currency":"USD","balance":"0","balance-date":{{end}},
                  "transactions":[{"id":"x{{start}}","posted":{{start}},"amount":"-222","description":"Other"}]}]}
                """) });
        }
    }

    [Fact]
    public async Task BrokerReleasesOnlyPostedActivityAndOnlyForTheRunningTurn()
    {
        await using var db = new CSweetDbContext(options);
        var turn = await SeedPersonal(db);
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(client), clock);
        var imported = await service.ImportPersonalAsync(org, owner, new(Guid.Empty, 2025, Header + Record), default);
        await service.SharePersonalAsync(org, owner, new(imported.Revision, reviewerId, [imported.Accounts[0].Key]), default);
        var reviewer = await db.CoreOrganizationUsers.SingleAsync(x => x.Id == reviewerId);
        var handler = new WorkforcePlatformCapabilityHandler(db, new TestAuditEventWriter(), [], [], banks: service);
        var session = new AgentSession("session", "agent", reviewer.AgentInstallationId!.Value.ToString(), org.ToString(), "runtime", "tick",
            new(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { PlatformCapabilities.FinanceProfileRead }, 1));
        async Task<CapabilityResult> Read()
        {
            var request = new RequestCapability
            {
                RequestId = Guid.NewGuid().ToString(),
                Capability = PlatformCapabilities.FinanceProfileRead,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(Request, JsonSerializerOptions.Web))
            };
            var results = new List<CapabilityResult>();
            await foreach (var response in handler.HandleAsync(session, request, default)) results.Add(response);
            return Assert.Single(results);
        }
        var result = await Read();
        Assert.True(result.Succeeded, result.Error);
        var json = result.Payload.ToStringUtf8();
        Assert.Contains("Dental, clinic", json);
        Assert.DoesNotContain("Checking", json);
        Assert.DoesNotContain("balance", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(owner.ToString(), json);
        Assert.DoesNotContain("2025-03-25,Checking", json);
        turn.Status = ChatTurnStatus.Completed;
        await db.SaveChangesAsync();
        Assert.False((await Read()).Succeeded);
    }

    [Fact]
    public async Task AnnualPersonalScanCoversEverySecondAndOnlyReleasesApprovedAccounts()
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        var wire = new AnnualWire();
        using var client = new HttpClient(wire);
        var service = new BankFeedService(db, protection, new(client), clock);
        var settings = await service.ConnectPersonalAsync(org, owner, 2025, Setup, default);
        Assert.Equal(10, settings.Posted);
        Assert.Equal(5, wire.Pages.Count);
        var boundary = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var (start, end) in wire.Pages)
        {
            Assert.Equal(boundary.ToUnixTimeSeconds(), end);
            Assert.InRange(end - start, 1, 89 * 86400);
            boundary = DateTimeOffset.FromUnixTimeSeconds(start);
        }
        Assert.Equal(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), boundary);
        var row = await db.Set<PersonalBankConnection>().SingleAsync();
        Assert.DoesNotContain("SECRET", row.ProtectedAccess);
        Assert.DoesNotContain("Clinic", row.ProtectedFeed);
        Assert.Empty((await service.ReadPersonalAsync(org, reviewerId, Request, default)).Entries);
        Assert.Empty((await service.PersonalSettingsAsync(org, ceo, default)).Accounts);
        var grant = new PersonalBankGrant(settings.Revision, reviewerId, [settings.Accounts.Single(a => a.Name == "Selected").Key]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SharePersonalAsync(org, ceo, grant, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SharePersonalAsync(org, owner, grant with { Keys = ["absent"] }, default));
        var shared = await service.SharePersonalAsync(org, owner, grant, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportPersonalAsync(org, owner, new(shared.Revision, 2025, Header + Record), default));
        Assert.Empty((await service.ReadPersonalAsync(org, reviewerId, Request with { Year = 2026 }, default)).Accounts);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadPersonalAsync(org, cfo, Request, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadPersonalAsync(Guid.NewGuid(), reviewerId, Request, default));
        await using var restarted = new CSweetDbContext(options);
        var page = await new BankFeedService(restarted, protection, new(client), clock).ReadPersonalAsync(org, reviewerId, Request, default);
        Assert.Equal("Selected", Assert.Single(page.Accounts).Name);
        Assert.Equal(5, page.Entries.Length);
        Assert.All(page.Entries, e => Assert.Equal(-10.25m, e.Amount));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshPersonalAsync(org, owner, 2025, shared.Revision, default));
        clock.Now = clock.Now.AddHours(7);
        wire.Fail = true;
        var stale = await service.RefreshPersonalAsync(org, owner, 2025, shared.Revision, default);
        Assert.StartsWith("Stale", stale.Status);
        Assert.Null(stale.ReviewerId);
        Assert.Empty((await service.ReadPersonalAsync(org, reviewerId, Request, default)).Entries);
        Assert.Empty((await service.DisconnectPersonalAsync(org, owner, stale.Revision, default)).Accounts);
        Assert.Empty(db.Set<PersonalBankConnection>());
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("group")]
    [InlineData("public")]
    [InlineData("observer")]
    [InlineData("removed")]
    [InlineData("reinstalled")]
    [InlineData("revoked")]
    [InlineData("replaced")]
    public async Task StatementPagesRecheckAuthorityAndRevision(string change)
    {
        await using var db = new CSweetDbContext(options);
        var turn = await SeedPersonal(db);
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(client), clock);
        var csv = Header + Record + Record + string.Concat(Enumerable.Range(1, 100).Select(i => $"2025-06-01,Checking,USD,-8,School,{i}\n"));
        var settings = await service.ImportPersonalAsync(org, owner, new(Guid.Empty, 2025, csv), default);
        Assert.Equal(101, settings.Posted);
        var grant = new PersonalBankGrant(settings.Revision, reviewerId, [Assert.Single(settings.Accounts).Key]);
        var shared = await service.SharePersonalAsync(org, owner, grant, default);
        var first = await service.ReadPersonalAsync(org, reviewerId, Request, default);
        Assert.Equal(100, first.NextOffset);
        Assert.Equal("Dental, clinic", first.Entries.First().Description);
        var next = Request with { Offset = 100, Revision = first.Revision };
        Assert.Single((await service.ReadPersonalAsync(org, reviewerId, next, default)).Entries);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadPersonalAsync(org, reviewerId, next with { Revision = null }, default));
        switch (change)
        {
            case "completed": turn.Status = ChatTurnStatus.Completed; break;
            case "group": turn.Conversation!.Kind = ConversationKind.Team; break;
            case "public": turn.Conversation!.IsPrivate = false; break;
            case "observer": db.Add(new ConversationParticipant { Id = Guid.NewGuid(), ConversationId = turn.ConversationId, OrganizationUserId = ceo }); break;
            case "removed": (await db.CoreOrganizationUsers.SingleAsync(x => x.Id == owner)).IsActive = false; break;
            case "reinstalled": (await db.CoreOrganizationUsers.SingleAsync(x => x.Id == reviewerId)).AgentInstallationId = Guid.NewGuid(); break;
            case "revoked": await service.SharePersonalAsync(org, owner, new(shared.Revision, null, []), default); break;
            case "replaced": await service.ImportPersonalAsync(org, owner, new(shared.Revision, 2025, Header + Record), default); break;
        }
        await db.SaveChangesAsync();
        if (change is "group" or "completed" or "observer" or "public")
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadPersonalAsync(org, reviewerId, next, default));
        else
            Assert.Empty((await service.ReadPersonalAsync(org, reviewerId, next, default)).Entries);
    }

    [Theory]
    [InlineData("2024-01-01,Checking,USD,-5,Dental,x")]
    [InlineData("2025-02-01,Checking,USD,-5,Dental,a")]
    [InlineData("2025-02-01,Checking,USD,-5.311,Dental,b")]
    [InlineData("2025-02-01,Checking,USD,=cmd,Dental,b")]
    [InlineData("2025-02-01,Checking,USD,-1,Dental,")]
    public async Task InvalidStatementCannotPartiallyReplaceEvidence(string invalid)
    {
        await using var db = new CSweetDbContext(options);
        await SeedPersonal(db);
        using var client = new HttpClient(new AnnualWire());
        var service = new BankFeedService(db, protection, new(client), clock);
        var original = await service.ImportPersonalAsync(org, owner, new(Guid.Empty, 2025, Header + Record), default);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ImportPersonalAsync(org, owner, new(original.Revision, 2025, Header + Record + invalid), default));
        Assert.Equal(original.Revision, (await service.PersonalSettingsAsync(org, owner, default)).Revision);
    }

    [Fact]
    public void PersonalBankMigrationMatchesTheRelationalModel()
    {
        using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
