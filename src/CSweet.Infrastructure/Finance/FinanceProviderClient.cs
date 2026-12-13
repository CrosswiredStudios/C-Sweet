using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Core;
using Microsoft.Extensions.Configuration;

namespace CSweet.Infrastructure.Finance;

public sealed class FinanceProviderClient(HttpClient http, IConfiguration settings)
{
    private const int PageLimit = 20;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static string Key(string source, string reference) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "/" + reference)));

    internal async Task<ProviderReport> ReadAsync(Guid org, ProviderPeriod period, DateOnly today, CancellationToken token)
    {
        if (period.Provider is not ("Stripe" or "Gusto") || period.Year < 2000 || period.Year > today.Year ||
            period.Month is < 1 or > 12 || new DateOnly(period.Year, period.Month, 1) > today)
            throw new ArgumentException("Select an available provider and a current or past month.");
        var config = settings.GetSection($"CSweet:Finance:Providers:{org:N}:{period.Provider}");
        var mode = config["Mode"];
        var live = mode == "Live";
        var credential = config["AccessToken"];
        const string setup = "Configure this organization's read-only provider access on the server first.";
        if (mode is not ("Test" or "Live") || string.IsNullOrWhiteSpace(credential) ||
            credential.Length > 4096 || credential.Any(ch => ch <= ' ' || ch > '~'))
            throw new ArgumentException(setup);

        var start = new DateOnly(period.Year, period.Month, 1);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            if (period.Provider == "Stripe")
            {
                if (!credential.StartsWith(live ? "rk_live_" : "rk_test_", StringComparison.Ordinal))
                    throw new ArgumentException(setup);
                return await Payouts(start, live, credential, timeout.Token);
            }
            if (!Guid.TryParse(config["CompanyId"], out var company) || company == Guid.Empty)
                throw new ArgumentException(setup);
            return await Payroll(start, live, credential, company, timeout.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or
            KeyNotFoundException or FormatException or JsonException or InvalidOperationException or OverflowException or
            ArgumentOutOfRangeException)
        {
            throw new ArgumentException("Could not verify the complete provider response. Check the connection, access and dates. No changes were saved.");
        }
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.OK) return response;
        var code = (int)response.StatusCode;
        response.Dispose();
        throw new ArgumentException(code switch
        {
            401 or 403 => "Provider access failed. Ask the administrator to check read permissions and renew the access token.",
            429 => "Provider request limit reached. Retry later.",
            _ => "Provider unavailable. Retry later. No changes were saved."
        });
    }

    private static long Epoch(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).ToUnixTimeSeconds();

    private async Task<ProviderReport> Payouts(DateOnly start, bool live, string secret, CancellationToken ct)
    {
        var rows = new List<ProviderMovement>();
        var seen = new HashSet<string>();
        int excluded = 0;
        var end = start.AddMonths(1);
        var endpoint = FormattableString.Invariant($"https://api.stripe.com/v1/payouts?limit=100&arrival_date[gte]={Epoch(start)}&arrival_date[lt]={Epoch(end)}");
        string cursor = "";
        for (int page = 1; page <= PageLimit; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + cursor);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(secret + ":")));
            request.Headers.Add("Stripe-Version", "2026-11-18.endive");
            using var response = await Send(request, ct);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var list = document.RootElement;
            var items = list.GetProperty("data");
            if (list.GetProperty("object").GetString() != "list" || items.GetArrayLength() > 100) throw new FormatException();
            foreach (var payout in items.EnumerateArray())
            {
                var id = payout.GetProperty("id").GetString()!;
                if (id is null || !Regex.IsMatch(id, @"\Apo_[A-Za-z0-9]{1,120}\z") || !seen.Add(id) ||
                    payout.GetProperty("object").GetString() != "payout" || payout.GetProperty("livemode").GetBoolean() != live)
                    throw new FormatException();
                cursor = "&starting_after=" + id;
                var date = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(payout.GetProperty("arrival_date").GetInt64()).UtcDateTime);
                if (date < start || date >= end) throw new FormatException();
                long amount = payout.GetProperty("amount").GetInt64();
                if (payout.GetProperty("status").GetString() != "paid" || payout.GetProperty("currency").GetString() != "usd" ||
                    amount <= 0 || payout.TryGetProperty("reversed_by", out var reversal) && reversal.ValueKind != JsonValueKind.Null)
                {
                    excluded++;
                    continue;
                }
                rows.Add(new(Key("Stripe", id), "Payout", date, amount / 100m, id[^Math.Min(8, id.Length)..]));
            }
            if (!list.GetProperty("has_more").GetBoolean())
                return new("Stripe", live, start.Year, start.Month, rows.ToArray(), excluded);
            if (items.GetArrayLength() == 0) throw new FormatException();
        }
        throw new ArgumentException("More than 20 pages of payouts. Compare the provider report manually.");
    }

    private static decimal Dollars(JsonElement totals, string field)
    {
        var text = totals.GetProperty(field).GetString();
        if (text == null || !Regex.IsMatch(text, @"\A[0-9]{1,12}(?:\.[0-9]{1,2})?\z")) throw new FormatException();
        return decimal.Parse(text, NumberStyles.AllowDecimalPoint, Invariant);
    }

    private async Task<ProviderReport> Payroll(DateOnly start, bool live, string token, Guid company, CancellationToken ct)
    {
        var host = live ? "api.gusto.com" : "api.gusto-demo.com";
        var end = start.AddMonths(1).AddDays(-1);
        var endpoint = FormattableString.Invariant($"https://{host}/v1/companies/{company:D}/payrolls?processing_statuses=processed&payroll_types=regular&date_filter_by=check_date&start_date={start:yyyy-MM-dd}&end_date={end:yyyy-MM-dd}&include=totals&per=100");
        var rows = new List<ProviderMovement>();
        var seen = new HashSet<Guid>();
        int? pages = null;
        int excluded = 0;
        for (int page = 1; page <= PageLimit; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "&page=" + page.ToString(Invariant));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Gusto-API-Version", "2026-02-01");
            using var response = await Send(request, ct);
            if (!response.Headers.TryGetValues("X-Total-Pages", out var values) ||
                !int.TryParse(values.Single(), NumberStyles.None, Invariant, out var count) ||
                count > PageLimit || pages.HasValue && count != pages) throw new FormatException();
            pages = count;
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var batch = document.RootElement;
            if (batch.GetArrayLength() > 100 || (count == 0 && batch.GetArrayLength() != 0) ||
                (batch.GetArrayLength() == 0 && count > 1)) throw new FormatException();
            foreach (var payroll in batch.EnumerateArray())
            {
                var id = payroll.GetProperty("uuid").GetGuid();
                if (id == Guid.Empty || !seen.Add(id) || payroll.GetProperty("company_uuid").GetGuid() != company ||
                    !payroll.GetProperty("processed").GetBoolean() || payroll.GetProperty("off_cycle").GetBoolean())
                    throw new FormatException();
                var date = DateOnly.ParseExact(payroll.GetProperty("check_date").GetString() ?? "", "yyyy-MM-dd", Invariant);
                if (date < start || date > end) throw new FormatException();
                var totals = payroll.GetProperty("totals");
                var debit = Dollars(totals, "company_debit");
                (string Field, string Kind)[] parts = [
                    ("net_pay_debit", "Direct deposits"), ("tax_debit", "Payroll taxes"),
                    ("reimbursement_debit", "Reimbursements"), ("child_support_debit", "Child support")
                ];
                if (parts.Sum(part => Dollars(totals, part.Field)) != debit) throw new FormatException();
                if (debit == 0) excluded++;
                foreach (var (field, kind) in parts)
                {
                    var amount = Dollars(totals, field);
                    if (amount > 0) rows.Add(new(Key("Gusto", $"{company:N}/{id:N}/{field}"), kind, date, -amount, id.ToString("N")[^8..]));
                }
            }
            if (page >= count) return new("Gusto", live, start.Year, start.Month, rows.ToArray(), excluded);
        }
        throw new FormatException();
    }
}
