using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Llm;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed class AffairsSources(IHttpClientFactory clients, TimeProvider clock)
{
    internal const string FormUrl = "https://www.irs.gov/pub/irs-pdf/fss4.pdf";
    internal const string FormHash = "99AB6C63F717B1B99FA12E40F83B3658516526F2DFAF260304BE0484AFC4DA84";
    private static readonly (string Key, string Url, string Digest)[] Sources =
    [
        ("CA", "https://bpd.cdn.sos.ca.gov/bizfile/welcome-letter-llc.pdf", "43e4b27369ea3372177ee10329048568e4516aa0f2219dd9ab5082e1713848a9"),
        ("WY", "https://sos.wyo.gov/Business/docs/HowToCreateAWyomingCompany.pdf", "8036a3cbeb3a0e28b9bf5f68562c2d884838af3b18919a5d338b6ddda6d22c80"),
        ("DE", "https://corp.delaware.gov/alt-entitytaxinstructions/", "6ee62a65356ce01e510ffbf41be6ab110e7a132ca8c43e035cd6fb852f3f5ad7"),
        ("SS-4", FormUrl, FormHash)
    ];

    private sealed record Snapshot(SourceReview[] Results, byte[]? Form);
    private volatile Snapshot snapshot = new(Sources.Select(x => new SourceReview(x.Key, x.Url, "Pending", default)).ToArray(), null);
    public SourceReview[] Current => snapshot.Results.Select(r =>
        r.CheckedAt != default && clock.GetUtcNow() - r.CheckedAt > TimeSpan.FromHours(30) ? r with { Status = "Stale" } : r).ToArray();

    internal byte[] Form()
    {
        var active = snapshot;
        if (active.Form == null || clock.GetUtcNow() - active.Results.Single(s => s.Key == "SS-4").CheckedAt > TimeSpan.FromHours(30))
            throw new AffairsStorageUnavailableException("The current IRS template could not be confirmed. Open the official form instead.");
        return active.Form;
    }

    internal static string Fingerprint(string key, byte[] bytes)
    {
        if (key == "DE")
        {
            var timeout = TimeSpan.FromSeconds(1);
            var text = Regex.Replace(Encoding.UTF8.GetString(bytes),
                @"<!--.*?-->|<(script|style|noscript)\b[^>]*>.*?</\1\s*>|<[^>]*>", " ",
                RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout);
            bytes = Encoding.UTF8.GetBytes(Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ", RegexOptions.None, timeout).Trim());
        }
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    // A fixed public request for each jurisdiction. No tenant, location or record data is sent.
    public async Task RefreshAsync(CancellationToken ct)
    {
        using var client = clients.CreateClient(nameof(AffairsSources));
        List<SourceReview> results = [];
        byte[]? form = null;
        foreach (var (key, url, expected) in Sources)
        {
            ct.ThrowIfCancellationRequested();
            var status = "Unavailable";
            try
            {
                using var response = await client.GetAsync(url, ct);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                    status = Fingerprint(key, bytes).Equals(expected, StringComparison.OrdinalIgnoreCase) ? "Matched" : "Changed";
                    if (key == "SS-4" && status == "Matched") form = bytes;
                    if (key != "SS-4" && AffairsSchedule.NeedsReview(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)))
                        status = "Review overdue";
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or RegexMatchTimeoutException)
            {
                ct.ThrowIfCancellationRequested();
            }
            results.Add(new(key, url, status, clock.GetUtcNow()));
        }
        snapshot = new(results.ToArray(), form);
    }
}

public sealed partial class AffairsService
{
    internal async Task CheckDatesAsync(Guid org, SourceReview[] checks, CancellationToken ct)
    {
        var officer = await InferenceBudgetService.Officers(db, org, LeadershipPositionKeys.ChiefExecutiveOfficer, Now)
            .Where(u => u.EmployeeType == EmployeeType.Human && u.ApplicationUserId != null)
            .Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        if (officer == null) return;
        var (_, data) = await Load(org, ct);
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        var next = today.AddDays(30);
        var candidates = new Dictionary<string, (string Title, string Route)>();
        foreach (var r in data.Records.Where(r => r.Stage != "Closed" && r.Due <= next))
        {
            var due = r.Due!.Value;
            var phase = due < today ? "overdue" : due <= today.AddDays(7) ? "week" : "month";
            candidates[$"date:{r.Id:N}:{due.DayNumber}:{phase}"] =
                (phase == "overdue" ? "A follow-up date has passed" : "A follow-up date is approaching", "dates");
        }
        foreach (var doc in data.Documents.Where(d => d.ReviewOn <= today))
            candidates[$"review:{doc.Id:N}:{doc.ReviewOn!.Value.DayNumber}"] = ("Review a stored document", "documents");
        foreach (var check in checks.Where(c => c.Status != "Matched" &&
            (c.Key == "SS-4" ? data.EinStage != "Issued" : data.Company.State == c.Key && data.Company.Structure == "llc")))
            candidates[$"source:{check.Key}:{check.Status}:{today.DayNumber / 7}"] =
                ("An official source needs review", check.Key == "SS-4" ? "ein" : "filings");
        if (checks.Any(s => s.Key == data.Company.State && s.Status == "Matched") &&
            AffairsSchedule.For(data.Company, today) is { } schedule)
            foreach (var estimate in schedule.Candidates.Where(e => e.Date >= today && e.Date <= next &&
                !data.Records.Any(r => r.Title == e.Title && r.Due == e.Date)))
                candidates[$"estimate:{data.Company.State}:{estimate.Date.DayNumber}"] = ("Review a possible planning date", "filings");

        // Coalesce a group of due items into one private, generic alert per destination.
        foreach (var group in candidates.GroupBy(c => c.Value.Route))
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', group.Select(g => g.Key).Order(StringComparer.Ordinal)))));
            var key = $"affairs:{officer:N}:{group.Key}:{digest}";
            if (await db.UserNotifications.AnyAsync(n => n.OrganizationId == org && n.DeduplicationKey == key, ct)) continue;
            db.UserNotifications.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, RecipientOrganizationUserId = officer.Value,
                Category = "Business Affairs", Title = group.Count() == 1 ? group.First().Value.Title : "Review Business Affairs updates",
                Body = "Check the original records and confirm any dates before acting.", DeduplicationKey = key,
                ActionUri = $"/organizations/{org}/business-affairs/{group.Key}", CreatedAt = Now });
        }
        await db.SaveChangesAsync(ct);
    }
}

public sealed class AffairsMonitor(IServiceScopeFactory services, AffairsSources sources, ILogger<AffairsMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await sources.RefreshAsync(stoppingToken);
                var offset = 0;
                while (true)
                {
                    await using var page = services.CreateAsyncScope();
                    var ids = await page.ServiceProvider.GetRequiredService<CSweetDbContext>().Set<AffairsRegister>().AsNoTracking()
                        .OrderBy(x => x.OrganizationId).Select(x => x.OrganizationId).Skip(offset).Take(100).ToListAsync(stoppingToken);
                    foreach (var id in ids)
                    {
                        try
                        {
                            await using var scope = services.CreateAsyncScope();
                            await scope.ServiceProvider.GetRequiredService<AffairsService>().CheckDatesAsync(id, sources.Current, stoppingToken);
                        }
                        catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning("Business Affairs review deferred for {Organization} ({Reason})", id, e.GetType().Name);
                        }
                    }
                    if (ids.Count < 100) break;
                    offset += ids.Count;
                }
                await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Business Affairs checks deferred ({Reason})", e.GetType().Name);
                await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken);
            }
        }
    }
}

public static class AffairsMonitoring
{
    public static void AddBusinessAffairsMonitoring(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddHttpClient<CaliforniaRegistry>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(12);
            client.MaxResponseContentBufferSize = 1_000_000;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddHttpClient(nameof(AffairsSources), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 5_000_000;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Source-Review/1.0");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<AffairsSources>();
        if (!environment.IsEnvironment("Testing")) services.AddHostedService<AffairsMonitor>();
    }
}
