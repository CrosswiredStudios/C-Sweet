using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;

namespace CSweet.Infrastructure.Finance;

public sealed partial class BankFeedService
{
    private async Task<FinanceBook> ProviderBookAsync(Guid org, Guid actor, bool personal, string currency, CancellationToken ct)
    {
        if (personal) throw new UnauthorizedAccessException();
        if (currency != "USD") throw new ArgumentException("Provider matching currently supports USD business books.");
        return await BookAsync(org, actor, false, currency, ct);
    }

    public async Task<ProviderReport> ProviderReportAsync(Guid org, Guid actor, bool personal, string currency,
        ProviderPeriod period, FinanceProviderClient provider, CancellationToken ct)
    {
        var row = await ProviderBookAsync(org, actor, personal, currency, ct);
        if (period == null || row.Revision != period.Revision) throw RefreshWorkspace();
        var report = await provider.ReadAsync(org, period, Today, ct);
        var current = await ProviderBookAsync(org, actor, personal, currency, ct);
        if (current.Revision != period.Revision) throw RefreshWorkspace();
        return report;
    }

    public async Task<BookView> MatchProviderAsync(Guid org, Guid actor, bool personal, string currency,
        ProviderMatchRequest request, FinanceProviderClient provider, CancellationToken ct)
    {
        var row = await ProviderBookAsync(org, actor, personal, currency, ct);
        if (request is not { Period: { }, Movement: { } } || request.RequestId == Guid.Empty || request.Journal == Guid.Empty)
            throw new ArgumentException("Select a provider movement and a posted bank entry.");
        var data = Read(row);
        var digest = Digest("provider-match/" + JsonSerializer.Serialize(request));
        var prior = data.Events.SingleOrDefault(e => e.RequestId == request.RequestId);
        if (prior != null)
        {
            if (prior.Actor != actor || prior.Digest != digest) throw RefreshWorkspace();
            return new(row.Revision, currency, Today, data);
        }
        if (row.Revision != request.Period.Revision) throw RefreshWorkspace();
        var payment = ProviderReconciliation.BankEntries(data).SingleOrDefault(p => p.Entry == request.Journal);
        if (payment == null || data.ProviderMatches.Any(m => m.Movement.Key == request.Movement.Key))
            throw new ArgumentException("Choose an unused bank entry and an unmatched provider movement.");

        // The browser's preview is never authority for a financial record. Re-read
        // provider values, access and book revision before storing the association.
        var report = await ProviderReportAsync(org, actor, personal, currency, request.Period, provider, ct);
        if (!report.Live) throw new ArgumentException("Test connections are preview only.");
        var confirmed = report.Rows.SingleOrDefault(r => r == request.Movement);
        if (confirmed == null || !ProviderReconciliation.Matches(confirmed, payment)) throw RefreshWorkspace();
        data.ProviderMatches.Add(new(request.RequestId, report.Provider, confirmed, payment.Entry));
        return await SaveBook(row, data, actor, request.RequestId, "provider-match", digest,
            $"{report.Provider} · {confirmed.Kind} · {confirmed.Hint} · matched to {payment.Entry:N}", ct);
    }
}
