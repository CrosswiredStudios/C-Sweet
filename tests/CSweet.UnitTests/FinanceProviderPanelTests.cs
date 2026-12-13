using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private sealed class PayrollMatchHandler : HttpMessageHandler
    {
        public readonly Guid Entry = Guid.NewGuid();
        public readonly DateOnly Day = new(2026, 2, 26);
        public readonly BookView Book = new(Guid.NewGuid(), "USD", new(2026, 5, 15), new BookData());
        public readonly List<ProviderMatchRequest> Attempts = [];
        private readonly ProviderMovement _pay = new("demo", "Payroll taxes", new(2026, 2, 27), -120m, "test");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var period = new ProviderPeriod("Gusto", 2026, 2, Book.Revision);
            if (request.RequestUri!.AbsolutePath.EndsWith("/provider-report"))
            {
                Assert.Equal(period, await request.Content!.ReadFromJsonAsync<ProviderPeriod>(ct));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProviderReport("Gusto", true, 2026, 2, [_pay], 0)) };
            }
            Assert.EndsWith("/provider-match", request.RequestUri.AbsolutePath);
            var match = (await request.Content!.ReadFromJsonAsync<ProviderMatchRequest>(ct))!;
            Assert.Equal(period, match.Period);
            Assert.Equal(_pay, match.Movement);
            Assert.Equal(Entry, match.Journal);
            Attempts.Add(match);
            if (Attempts.Count == 1) throw new HttpRequestException("Response lost");
            var result = Book with { Revision = Guid.NewGuid(), Data = new BookData
            {
                ProviderMatches = { new(match.RequestId, "Gusto", _pay, Entry) }
            }};
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }

    [Fact]
    public async Task FinanceWorkspaceProviderRetryKeepsIdentityMonthAndSource()
    {
        var handler = new PayrollMatchHandler();
        handler.Book.Data.Postings.Add(new("ref", handler.Day, "Cash", -120m, "Debit", null, false, false, "CSV"));
        handler.Book.Data.Journal.Add(new(handler.Entry, handler.Day, "Payroll",
            [new("Payroll",120,0), new("Cash",0,120)], ["ref"]));
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new ChatEvents(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            BookView? saved = null;
            var id = await renderer.OpenProviders(handler.Book, b => saved = b);
            await renderer.Select(id, 0, "Gusto");
            await renderer.Select(id, 1, "2");
            await renderer.Click(id, "Compare with bank");
            await renderer.Click(id, "Review");
            await renderer.Select(id, 3, handler.Entry.ToString());
            Assert.Empty(handler.Attempts);
            await renderer.Click(id, "Confirm match");
            Assert.Null(saved);
            await renderer.Click(id, "Retry the same confirmation");
            Assert.Equal(2, handler.Attempts.Count);
            Assert.Equal(handler.Attempts[0], handler.Attempts[1]);
            Assert.NotNull(saved);
            await renderer.OpenProviders(saved, b => saved = b, id);
            Assert.True(renderer.Shows(id, "Match saved"));
            Assert.True(renderer.Shows(id, "Payroll taxes"));
        });
    }
}
