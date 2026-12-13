using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Auth;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CSweet.IntegrationTests;

public sealed class FinanceDeliveryEndpointTests
{
    private sealed class FinanceAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        public const string SchemeName = "FinanceTest";
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Core-Test-UserId"],out var id))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,id.ToString("D"))], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity),SchemeName)));
        }
    }

    [Fact]
    public async Task ReviewerGetsOnlySharedTotalsAndOwnerExportsOnlyTheReviewedRevision()
    {
        var database = Guid.NewGuid().ToString();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<CSweetDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<CSweetDbContext>>();
                services.AddDbContext<CSweetDbContext>(o=>o.UseInMemoryDatabase(database));
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = FinanceAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = FinanceAuthenticationHandler.SchemeName;
                    options.DefaultForbidScheme = FinanceAuthenticationHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions,FinanceAuthenticationHandler>(
                    FinanceAuthenticationHandler.SchemeName,_=>{});
            });
        });
        var org = Guid.NewGuid();
        var member = Guid.NewGuid();
        var account = Guid.NewGuid();
        var external = Guid.NewGuid();
        using var owner = factory.CreateClient();
        using var guest = factory.CreateClient();
        const string reports = "/api/finance/reviewer/reports";
        var root = $"/api/organizations/{org}/finance";
        var books = root + "/personal/books/USD";
        Assert.Equal(HttpStatusCode.Unauthorized,(await guest.GetAsync(reports)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await guest.GetAsync(root+"/alerts")).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
            db.SystemConfigurations.Add(new CSweet.Domain.Setup.SystemConfiguration
            {
                Id=Guid.NewGuid(), IsFirstRunComplete=true,
                CreatedAt=DateTimeOffset.UtcNow, UpdatedAt=DateTimeOffset.UtcNow
            });
            db.AddRange(new Organization {Id=org,Name="Sample only"},
                new ApplicationUser {Id=external,UserName="Reviewed",Email="review@example.test",EmailConfirmed=true},
                new ApplicationUser {Id=account,UserName="Owner",Email="owner@example.test",EmailConfirmed=true},
                new OrganizationUser {Id=member,OrganizationId=org,ApplicationUserId=account,EmployeeType=EmployeeType.Human});
            await db.SaveChangesAsync();
        }
        owner.DefaultRequestHeaders.Add("X-Core-Test-UserId",account.ToString("D"));
        guest.DefaultRequestHeaders.Add("X-Core-Test-UserId",external.ToString("D"));
        Assert.Equal(HttpStatusCode.Forbidden,(await guest.GetAsync(books)).StatusCode);
        var period = new ProviderPeriod("Stripe", 2026, 1, Guid.NewGuid());
        var claim = new ProviderMatchRequest(period, Guid.NewGuid(),
            new ProviderMovement("sample", "Payout", new DateOnly(2026, 1, 4), 10m, "demo"), Guid.NewGuid());
        foreach (string path in new[] { books, root + "/business/books/USD" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(path + "/provider-report", period)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(path + "/provider-match", claim)).StatusCode);
        }
        using var pair=await guest.PostAsJsonAsync("/api/finance/reviewer/pair",new {});
        pair.EnsureSuccessStatusCode();
        Assert.True(pair.Headers.CacheControl?.NoStore);
        var reviewer=await pair.Content.ReadFromJsonAsync<ReviewPairing>();
        Assert.NotNull(reviewer);
        var view=await owner.GetFromJsonAsync<BookView>(books);
        Assert.NotNull(view);
        var due=new BookChange(view.Revision,Guid.NewGuid(),"item",view.Today,"Electric",250,Note:"private note",Kind:"Bill");
        async Task<BookView> Apply(BookChange change)
        {
            using var response=await owner.PostAsJsonAsync(books,change);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<BookView>())!;
        }
        view=await Apply(due);
        var export=new FinanceReviewRequest(view.Revision,view.Today.Year,FinanceHandoffs.Payments,[due.RequestId]);
        using var file=await owner.PostAsJsonAsync(books+"/review-packet",export);
        file.EnsureSuccessStatusCode();
        Assert.True(file.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("private note",await file.Content.ReadAsStringAsync());
        Assert.Equal(250m,(await file.Content.ReadFromJsonAsync<FinanceReviewPacket>())!.Total);
        Assert.Equal(HttpStatusCode.Forbidden,(await guest.PostAsJsonAsync(books+"/review-packet",export)).StatusCode);
        var grant=new BookChange(view.Revision,Guid.NewGuid(),"external-review",view.Today.AddDays(5),
            "Sample",view.Today.Year,reviewer.Email,Reference:reviewer.Code);
        view=await Apply(grant);
        Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync(books+"/review-packet",export)).StatusCode);
        using var access=await guest.GetAsync(reports);
        Assert.True(access.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("Electric",await access.Content.ReadAsStringAsync());
        Assert.Equal("Sample",Assert.Single((await access.Content.ReadFromJsonAsync<ExternalReview[]>())!).Label);
        var csv = "Date,Account,Currency,Amount,Description,Reference\n" +
            FormattableString.Invariant($"{view.Today:yyyy-MM-dd},Checking,USD,-250,Power company,utility-1\n");
        view = await Apply(new(view.Revision, Guid.NewGuid(), "csv", view.Today, Csv: csv));
        var entry = new BookChange(view.Revision, Guid.NewGuid(), "post", view.Today,
            Reference: Assert.Single(view.Data.Postings).Reference, Lines: [new("Utilities", 250, 0)]);
        view = await Apply(entry);
        var link = new BookChange(view.Revision, Guid.NewGuid(), "link-settlement", view.Today,
            Reference: entry.RequestId.ToString("N"), Target: due.RequestId);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.PostAsJsonAsync(books, link)).StatusCode);
        view = await Apply(link);
        Assert.Equal(view.Revision, (await Apply(link)).Revision);
        Assert.Equal(entry.RequestId, Assert.Single(view.Data.SettlementLinks).Value.Entry);
        Assert.Single(view.Data.Journal);
        Assert.True(Assert.Single(view.Data.Items).Done);
        Assert.DoesNotContain("Power company", await guest.GetStringAsync(reports));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(books + "/review-packet",
            export with { Revision = view.Revision })).StatusCode);
        await Apply(new(view.Revision,Guid.NewGuid(),"revoke-external",view.Today,Target:grant.RequestId));
        Assert.Empty((await guest.GetFromJsonAsync<ExternalReview[]>(reports))!);
    }
}
