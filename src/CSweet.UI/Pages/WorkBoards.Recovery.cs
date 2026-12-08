using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.WorkManagement;

namespace CSweet.UI.Pages;

public partial class WorkBoards
{
    private readonly SemaphoreSlim _boardReadLock = new(1, 1);
    private CancellationTokenSource _boardReadCancellation = new();
    private bool _disposed;

    private async Task WatchForActiveSprintAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await InvokeAsync(() => CheckForActiveSprintAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task CheckForActiveSprintAsync(CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || _realtimeRefreshRunning ||
            _detail is null || _detailError is not null || _boardWorkspace?.WaitingForActiveSprint != true) return;

        // A missed start hint can leave an open board between sprints until the next reconnect.
        // Read only the sprint list here. The normal refresh reads tickets and execution together.
        try
        {
            var sprints = await Http.GetFromJsonAsync<IReadOnlyList<WorkSprintResponse>>(
                $"api/organizations/{OrganizationId:D}/work/boards/{_detail.Board.Id:D}/sprints", cancellationToken);
            if (!cancellationToken.IsCancellationRequested && _boardWorkspace?.WaitingForActiveSprint == true &&
                sprints?.Any(s => s.Status is "Active" or "Paused") == true)
                QueueRealtimeRefresh();
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException) { }
        catch (System.Text.Json.JsonException) { }
    }

    // Retry reads only. Mutations keep their existing revision/idempotency handling.
    private async Task<HttpResponseMessage> GetBoardReadAsync(string uri, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await Http.GetAsync(uri, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    response.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (attempt == 3 || !IsTransientBoardStatus(response.StatusCode)) return response;
                response.Dispose();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < 3) { }
            catch (HttpRequestException exception) when (attempt < 3 &&
                (exception.StatusCode is null || IsTransientBoardStatus(exception.StatusCode.Value))) { }

            await Task.Delay(TimeSpan.FromSeconds(1 << attempt), cancellationToken);
        }
    }

    private static bool IsTransientBoardStatus(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout || (int)status >= 500;

    private async Task RunBoardReadAsync(Func<CancellationToken, Task> read)
    {
        if (_disposed) return;
        var cancellationToken = _boardReadCancellation.Token;
        try
        {
            await _boardReadLock.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await read(cancellationToken);
            }
            finally { _boardReadLock.Release(); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
