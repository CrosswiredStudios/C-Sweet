using System.Net;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.UI.Localization;
using CSweet.UI.Services;

namespace CSweet.UI.Components;

// One session per open card. Closing it invalidates both discovery and outstanding feed reads.
public sealed class ActivityFeedSession(
    Guid organizationId, CurrentActivityItem item, ICurrentActivityClient client,
    IModelInspectionClient inspection, TimeProvider clock, IAppLocalizer localizer, Action changed) : IDisposable
{
    private readonly CancellationTokenSource _requests = new();
    private readonly List<CurrentActivityFeedEntry> _entries = [];
    private readonly HashSet<(Guid, string)> _seen = [];
    private long _sequence;
    private DateTimeOffset? _expires;
    private bool _disposed;

    public CurrentActivityItem Selected { get; private set; } = item;
    public IReadOnlyList<CurrentActivityFeedEntry> Rows { get; private set; } = [];
    public bool HasMore { get; private set; }
    public bool Omitted { get; private set; }
    public bool EvidenceUnavailable { get; private set; }
    public bool Loading { get; private set; }
    public bool Failed { get; private set; }
    public bool IsHistory => _expires.HasValue;
    public bool Expired => _expires is { } expires && expires <= clock.GetUtcNow();
    public bool Follow { get; set; } = true;
    public StreamStatus? Status { get; private set; }

    public bool Matches(CurrentActivityItem next) =>
        Selected.Key == next.Key && Selected.EmployeeId == next.EmployeeId &&
        Selected.AttemptId == next.AttemptId && Selected.WorkItemId == next.WorkItemId &&
        Selected.ModelRunId == next.ModelRunId && Selected.CanInspect == next.CanInspect;

    public Task OpenAsync()
    {
        if (Selected is { CanInspect: true, AttemptId: not null })
            _ = FollowAttemptAsync(_requests.Token);
        return RefreshAsync();
    }

    public void Update(CurrentActivityItem next)
    {
        _expires = null;
        // Attempt discovery can be ahead of the dashboard snapshot.
        if (Selected is { CanInspect: true, AttemptId: not null, InspectionRunId: not null })
            next = next with { InspectionRunId = Selected.InspectionRunId, Model = Selected.Model };
        if (next.InspectionRunId != Selected.InspectionRunId) Status = null;
        Selected = next;
    }

    public void RetainHistory()
    {
        _expires ??= clock.GetUtcNow().AddMinutes(1);
        Selected = Selected with { State = "Finished", CurrentAction = localizer["CurrentActivity.History"], Generation = null };
    }

    public void StreamChanged(StreamUpdate update)
    {
        if (!_disposed && Selected.CanInspect && Selected.InspectionRunId == update.RunId)
            Status = update.Status;
    }

    private async Task FollowAttemptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var delay = 1000;
            try
            {
                var runs = await inspection.DiscoverAsync(organizationId, Selected.EmployeeId,
                    Selected.AttemptId, Selected.WorkItemId, token);
                if (token.IsCancellationRequested) return;
                var latest = runs.FirstOrDefault();
                if (latest is null || (!IsHistory && latest.CompletedAt.HasValue)) delay = 300;
                if (latest is not null && latest.Id != Selected.InspectionRunId)
                {
                    Selected = Selected with { InspectionRunId = latest.Id, Model = latest.Model };
                    Status = null;
                    changed();
                }
            }
            catch (HttpRequestException error) when (AccessLost(error))
            {
                if (!token.IsCancellationRequested) Revoke();
                return;
            }
            catch (Exception error) when (error is OperationCanceledException or HttpRequestException or JsonException)
            {
                if (token.IsCancellationRequested) return;
            }
            try { await Task.Delay(TimeSpan.FromMilliseconds(delay), clock, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task RefreshAsync()
    {
        if (_disposed || Loading || !Selected.CanInspect || (Selected.AttemptId is null && Selected.ModelRunId is null)) return;
        var token = _requests.Token;
        Loading = true;
        Failed = false;
        try
        {
            // Bound catch-up per wake. Further pages are available via the feed controls.
            for (var pageNumber = 0; pageNumber < 4; pageNumber++)
            {
                var page = await client.ReadFeedAsync(organizationId, Selected, _sequence, token);
                if (token.IsCancellationRequested) return;
                foreach (var entry in page.Entries)
                    if (_seen.Add((entry.Id, entry.Key))) _entries.Add(entry);
                _sequence = Math.Max(_sequence, page.NextSequence);
                HasMore = page.HasMore;
                Omitted |= page.EarlierEntriesOmitted;
                EvidenceUnavailable |= page.EvidenceUnavailable;
                if (_entries.Count > 1000)
                {
                    _entries.RemoveRange(0, _entries.Count - 1000);
                    _seen.Clear();
                    foreach (var entry in _entries) _seen.Add((entry.Id, entry.Key));
                    Omitted = true;
                }
                if (!HasMore) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (token.IsCancellationRequested) return;
            Failed = true;
            if (error is HttpRequestException http && AccessLost(http)) Revoke();
        }
        finally
        {
            Loading = false;
            if (!token.IsCancellationRequested)
                Rows = _entries.GroupBy(x => x.Key).Select(Merge)
                    .OrderBy(x => x.OccurredAt).ThenBy(x => x.Sequence).ToArray();
        }
    }

    private CurrentActivityFeedEntry Merge(IGrouping<string, CurrentActivityFeedEntry> group)
    {
        var first = group.MinBy(x => x.Sequence)!;
        if (!first.Append) return group.MaxBy(x => x.Sequence)!;
        var text = string.Concat(group.OrderBy(x => x.StreamSequence ?? x.Sequence).ThenBy(x => x.Sequence).Select(x => x.Text));
        if (text.Length > 32000) text = localizer["CurrentActivity.Feed.Omitted"] + "\n" + text[^32000..];
        return first with { Text = text };
    }

    private static bool AccessLost(HttpRequestException error) =>
        error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound;

    private void Revoke()
    {
        Selected = Selected with { CanInspect = false, InspectionRunId = null, Provider = null, Model = null };
        Status = StreamStatus.Restricted;
        Failed = true;
        Dispose();
        changed();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _requests.Cancel();
        _requests.Dispose();
        _entries.Clear();
        _seen.Clear();
        Rows = [];
    }
}
