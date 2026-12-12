using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.Realtime;

namespace CSweet.UI.Services;

public interface IActivityRealtime
{
    bool IsConnected { get; }
    event Action<AppRealtimeEventEnvelope>? EventReceived;
    event Action? Connected;
    event Action? Reconnected;
    event Action? Disconnected;
}

public interface ICurrentActivityClient
{
    Task<CurrentActivityPage> ReadAsync(Guid organizationId, bool projectsOnly, CancellationToken token);
    Task<CurrentActivityFeedPage> ReadFeedAsync(Guid organizationId, CurrentActivityItem item, long after, CancellationToken token);
}

public sealed class CurrentActivityClient(HttpClient http) : ICurrentActivityClient
{
    private static string Root(Guid org) => $"api/core/organizations/{org}/dashboard/activity";

    public async Task<CurrentActivityPage> ReadAsync(Guid organizationId, bool projectsOnly, CancellationToken token)
    {
        var items = new List<CurrentActivityItem>();
        var offset = 0;
        while (true)
        {
            var url = $"{Root(organizationId)}?offset={offset}&projectsOnly={projectsOnly.ToString().ToLowerInvariant()}";
            var page = await http.GetFromJsonAsync<CurrentActivityPage>(url, token)
                ?? throw new HttpRequestException("Empty activity response.");
            token.ThrowIfCancellationRequested();
            items.AddRange(page.Items);
            if (page.NextOffset is not int next)
                return page with { Items = items.DistinctBy(x => x.Key).ToArray() };
            if (next <= offset) throw new HttpRequestException("Activity pagination did not advance.");
            offset = next;
        }
    }

    public async Task<CurrentActivityFeedPage> ReadFeedAsync(Guid organizationId, CurrentActivityItem item, long after, CancellationToken token)
    {
        var path = item.ModelRunId is Guid model ? $"models/{model}" : item.AttemptId?.ToString()
            ?? throw new ArgumentException("Activity has no feed.", nameof(item));
        var url = $"{Root(organizationId)}/{item.EmployeeId}/{path}/feed?afterSequence={after}";
        if (item.ModelRunId is null && item.WorkItemId is Guid work) url += $"&workItemId={work}";
        return await http.GetFromJsonAsync<CurrentActivityFeedPage>(url, token)
            ?? throw new HttpRequestException("Empty feed response.");
    }
}
