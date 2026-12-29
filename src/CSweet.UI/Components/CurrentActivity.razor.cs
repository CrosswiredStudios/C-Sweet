using System.Net;
using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.Realtime;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace CSweet.UI.Components;

public partial class CurrentActivity
{
    [Parameter] public Guid OrganizationId { get; set; }
    [Parameter] public int RefreshVersion { get; set; }
    [Parameter] public RenderFragment<CurrentActivityItem>? ItemActions { get; set; }
    [Parameter] public IReadOnlyList<OverviewIssueCard> TeamIssues { get; set; } = [];
    [Parameter] public IReadOnlyList<StaffingCorrectionResponse> Corrections { get; set; } = [];
    [Parameter] public IReadOnlyList<AttentionEntry> Attention { get; set; } = [];
    [Parameter] public RenderFragment? TeamUpdates { get; set; }
    [Parameter] public EventCallback RefreshTeamIssues { get; set; }
    private (Guid, int) _scope;
    private CurrentActivityPage? _page;
    private CurrentActivityPage? _visiblePage;
    private CurrentActivityPage? _displayedPage;
    private ActivityFeedSession? _session;
    private CancellationTokenSource _requests = new();
    private bool _projectsOnly, _loading, _disposed, _refreshQueued, _pumping;
    private string? _error;
    private ElementReference _root;
    private IJSObjectReference? _module;
    private DotNetObjectReference<CurrentActivity>? _reference;
    private PeriodicTimer? _clock;
    private bool _animate = true;

    private IEnumerable<OverviewIssueCard> VisibleTeamIssues => TeamIssues.Where(x => !_projectsOnly || x.WorkstreamId is not null);
    private IEnumerable<ActivityPresentation> VisibleRows
    {
        get
        {
            var now = Clock.GetUtcNow();
            IEnumerable<CurrentActivityItem> rows = _visiblePage?.Items ?? [];
            if (_session is { IsHistory: true }) rows = rows.Append(_session.Selected);
            return rows.Select(item => ActivityPresentation.Create(item, now, Realtime.IsConnected, L))
                .OrderByDescending(card => card.IsActive);
        }
    }

    private void UpdateVisiblePage()
    {
        if (_page is null) return;
        var filter = new OverviewActivityFilter(Attention, VisibleTeamIssues);
        var items = _page.Items.Where(item => !filter.Represented(item)).ToArray();
        _visiblePage = items.Length == _page.Items.Count ? _page : _page with
        {
            Items = items, Total = _page.Total - (_page.Items.Count - items.Length)
        };
        if (_session is { } session && filter.Represented(
            _page.Items.FirstOrDefault(item => item.Key == session.Selected.Key) ?? session.Selected))
            CloseDetails();
    }

    private Task RefreshAllAsync() => RefreshTeamIssues.HasDelegate ? RefreshTeamIssues.InvokeAsync() : RefreshAsync();

    protected override void OnInitialized()
    {
        Realtime.EventReceived += OnEvent;
        Realtime.Connected += OnConnect;
        Realtime.Reconnected += OnConnect;
        Realtime.Disconnected += OnDisconnect;
        _clock = new(TimeSpan.FromSeconds(1), Clock);
        _ = UpdateClockAsync();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_scope == (OrganizationId, RefreshVersion))
        {
            // The attention queue can finish loading after the activity snapshot.
            UpdateVisiblePage();
            return;
        }
        var changedOrganization = _scope.Item1 != OrganizationId;
        _scope = (OrganizationId, RefreshVersion);
        if (changedOrganization) ResetScope();
        await RefreshAsync();
    }

    private async Task FilterAsync(bool projects)
    {
        if (_projectsOnly == projects) return;
        _projectsOnly = projects;
        ResetScope();
        await RefreshAsync();
    }

    private void ResetScope()
    {
        _requests.Cancel();
        _requests.Dispose();
        _requests = new();
        _loading = false;
        _page = _visiblePage = null;
        _displayedPage = null;
        CloseDetails();
    }

    private async Task RefreshAsync()
    {
        if (_loading || _disposed) { _refreshQueued = true; return; }
        var token = _requests.Token;
        _loading = true; _error = null;
        try
        {
            var page = await Client.ReadAsync(OrganizationId, _projectsOnly, token);
            if (token.IsCancellationRequested) return;
            _page = page;
            UpdateVisiblePage();
            if (_session is { } session)
                await ReconcileAsync(session, page.Items.FirstOrDefault(x => x.Key == session.Selected.Key));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (token.IsCancellationRequested) return;
            if (error is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
            {
                _error = L["CurrentActivity.AccessLost"];
                _page = _visiblePage = null;
                _displayedPage = null;
                CloseDetails();
            }
            else _error = L["CurrentActivity.RefreshError"];
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _loading = false;
                // A version change can arrive while the initial parameter read is in flight.
                if (_refreshQueued && !_pumping) QueueRefresh();
            }
        }
    }

    private async Task ReconcileAsync(ActivityFeedSession session, CurrentActivityItem? updated)
    {
        if (updated is null)
        {
            if (!session.Selected.CanInspect || !session.Selected.InspectionRunId.HasValue || session.Expired)
            {
                CloseDetails();
                return;
            }
            session.RetainHistory();
        }
        else if (!session.Matches(updated))
        {
            // A permission transition invalidates the old feed even when the attempt is unchanged.
            await OpenAsync(updated);
            return;
        }
        else session.Update(updated);
        await session.RefreshAsync();
    }

    private Task ToggleStreamAsync(CurrentActivityItem item)
    {
        if (_session?.Selected.Key != item.Key) return OpenAsync(item);
        CloseDetails();
        return Task.CompletedTask;
    }

    private Task OpenAsync(CurrentActivityItem item)
    {
        _session?.Dispose();
        _session = new(OrganizationId, item, Client, Inspection, Clock, L, StateHasChanged);
        return _session.OpenAsync();
    }

    [JSInvokable]
    public void CloseDetails()
    {
        _session?.Dispose();
        _session = null;
        if (!_disposed) StateHasChanged();
    }

    [JSInvokable]
    public void StopFollowing()
    {
        if (_session is not null) _session.Follow = false;
        if (!_disposed) StateHasChanged();
    }

    private void OnEvent(AppRealtimeEventEnvelope e)
    {
        if (e.OrganizationId != OrganizationId || _disposed) return;
        if (e.EventType == AppRealtimeEvents.AuditChanged && (e.Data.ValueKind != JsonValueKind.Object ||
            !e.Data.TryGetProperty("employeeIds", out var employees) || employees.ValueKind != JsonValueKind.Array || employees.GetArrayLength() == 0)) return;
        if (e.EventType is AppRealtimeEvents.CurrentActivityChanged or AppRealtimeEvents.AuditChanged or AppRealtimeEvents.WorkBoardChanged or AppRealtimeEvents.EmployeeDirectoryChanged or AppRealtimeEvents.ComputeChanged)
            QueueRefresh();
    }
    private void OnConnect() => QueueRefresh();
    private void OnDisconnect() { if (!_disposed) _ = InvokeAsync(StateHasChanged); }
    private void QueueRefresh() { if (!_disposed) _ = InvokeAsync(PumpAsync); }
    private async Task PumpAsync()
    {
        _refreshQueued = true;
        if (_pumping) return;
        _pumping = true;
        try
        {
            while (_refreshQueued && !_disposed)
            {
                _refreshQueued = false;
                await Task.Delay(TimeSpan.FromMilliseconds(750), Clock, _requests.Token);
                await RefreshAsync();
                if (!_disposed) StateHasChanged();
            }
        }
        catch (OperationCanceledException) { }
        finally { _pumping = false; }
    }
    private async Task UpdateClockAsync()
    {
        try
        {
            while (await _clock!.WaitForNextTickAsync())
            {
                if (_disposed) return;
                await InvokeAsync(() =>
                {
                    if (_session?.Expired == true) CloseDetails();
                    else StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) { }
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed) return;
        try
        {
            _module ??= await JavaScript.InvokeAsync<IJSObjectReference>("import", "./_content/CSweet.UI/currentActivity.js");
            _reference ??= DotNetObjectReference.Create(this);
            if (_module is not null) await _module.InvokeVoidAsync("sync", _root, _reference, _session?.Selected.Key);
        }
        catch (Exception error) when (error is JSException or InvalidOperationException or TaskCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _clock?.Dispose();
        _requests.Cancel();
        _session?.Dispose();
        Realtime.EventReceived -= OnEvent;
        Realtime.Connected -= OnConnect;
        Realtime.Reconnected -= OnConnect;
        Realtime.Disconnected -= OnDisconnect;
        if (_module is not null)
        {
            try
            {
                await _module.InvokeVoidAsync("dispose", _root);
                await _module.DisposeAsync();
            }
            catch (Exception e) when (e is JSException or TaskCanceledException) { }
        }
        _reference?.Dispose();
        _requests.Dispose();
    }
}
