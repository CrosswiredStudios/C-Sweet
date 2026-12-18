using System.Net;
using System.Net.Http.Json;

namespace CSweet.UI.Components.Projects;

public sealed record PipelinePackagePin(string Url, string Integrity);

public sealed record PipelinePackageRequest(string Digest, string[] Commits, PipelinePackagePin[] Packages,
    string? ProviderVersion, Guid? ProviderInstallation, bool ChangeProvider, string? Hold)
{
    public int LockedPackageCount { get; init; }
    public Guid[] RunIds { get; init; } = [];

    public static async Task<PipelinePackageRequest?> ReadAsync(HttpClient http, string pipeline)
    {
        using var response = await http.GetAsync($"{pipeline}/packages");
        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.NoContent
            ? null : await response.Content.ReadFromJsonAsync<PipelinePackageRequest>();
    }
}
