using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CSweet.Contracts.Core;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace CSweet.UI.Services;

public interface IModelInspectionClient
{
    Task<ModelRunSummary[]> DiscoverAsync(Guid org, Guid employee, Guid? attempt, Guid? item, CancellationToken token);
    Task<ModelRunEvidenceResponse?> ReadAsync(Guid org, Guid id, CancellationToken token);
    IAsyncEnumerable<ModelStreamEvent> WatchAsync(Guid org, Guid id, CancellationToken token);
}

public sealed class ModelInspectionClient(HttpClient http) : IModelInspectionClient
{
    private static string Root(Guid org) => $"api/core/organizations/{org}/model-inspection";
    public async Task<ModelRunSummary[]> DiscoverAsync(Guid org, Guid employee, Guid? attempt, Guid? item, CancellationToken token) =>
        await http.GetFromJsonAsync<ModelRunSummary[]>($"{Root(org)}/runs?employeeId={employee}&attemptId={attempt}&workItemId={item}", token) ?? [];

    public async Task<ModelRunEvidenceResponse?> ReadAsync(Guid org, Guid id, CancellationToken token)
    {
        using var response = await http.GetAsync($"{Root(org)}/{id}", token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted) return null;
        return await response.Content.ReadFromJsonAsync<ModelRunEvidenceResponse>(token);
    }

    public async IAsyncEnumerable<ModelStreamEvent> WatchAsync(Guid org, Guid id,
        [EnumeratorCancellation] CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Root(org)}/{id}/stream");
        request.SetBrowserResponseStreamingEnabled(true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            yield return new(id, 0, "Finished", null, [], true);
            yield break;
        }
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
        long last = -1;
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var frame = JsonSerializer.Deserialize<ModelStreamEvent>(line[5..]);
            if (frame == null || frame.RunId != id || frame.Sequence <= last) continue;
            last = frame.Sequence;
            yield return frame;
            if (frame.Terminal) yield break;
        }
        throw new IOException("Inspection disconnected.");
    }
}
