using System.Net.Http.Json;
using CSweet.Contracts.GenAi;

namespace CSweet.UI.Services;

public interface IGenAiProviderApiClient
{
    Task<IReadOnlyList<GenAiProviderProfileResponse>> ListAsync(CancellationToken cancellationToken = default);
    Task<LocalGenAiProviderDiscoveryResponse> DiscoverLocalAsync(CancellationToken cancellationToken = default);
    Task<GenAiConnectionTestResponse> TestDraftAsync(TestGenAiProviderConnectionRequest request, CancellationToken cancellationToken = default);
    Task<GenAiProviderProfileResponse> CreateAsync(CreateGenAiProviderProfileRequest request, CancellationToken cancellationToken = default);
    Task<GenAiProviderProfileResponse> UpdateAsync(Guid id, UpdateGenAiProviderProfileRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<GenAiConnectionTestResponse> TestAsync(Guid id, CancellationToken cancellationToken = default);
    Task<GenAiOperationConfigurationResponse> SaveOperationAsync(Guid providerId, Guid? operationId, SaveGenAiOperationConfigurationRequest request, CancellationToken cancellationToken = default);
    Task SetDefaultAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<GenAiJobResponse> StartTestRunAsync(StartGenAiTestRunRequest request, CancellationToken cancellationToken = default);
    Task<GenAiRequestPreviewResponse> PreviewTestRunAsync(PreviewGenAiTestRunRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GenAiJobResponse>> ListTestRunsAsync(Guid organizationId, int take = 20, CancellationToken cancellationToken = default);
    Task<GenAiJobResponse> GetJobAsync(Guid jobId, Guid organizationId, CancellationToken cancellationToken = default);
    Task<GenAiJobResponse> CancelJobAsync(Guid jobId, Guid organizationId, CancellationToken cancellationToken = default);
    Task<MediaAssetResponse> UploadMediaAsync(Guid organizationId, Stream content, string fileName, string contentType, CancellationToken cancellationToken = default);
    Task DeleteMediaAsync(Guid assetId, Guid organizationId, CancellationToken cancellationToken = default);
    /// <summary>Absolute API URL for a browser-native preview or an explicit file download.</summary>
    string MediaContentUrl(Guid assetId, Guid organizationId, bool preview = false);
}

public sealed class GenAiProviderApiClient(HttpClient http) : IGenAiProviderApiClient
{
    public async Task<IReadOnlyList<GenAiProviderProfileResponse>> ListAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<IReadOnlyList<GenAiProviderProfileResponse>>("api/genai-provider-profiles", cancellationToken) ?? [];

    public async Task<LocalGenAiProviderDiscoveryResponse> DiscoverLocalAsync(CancellationToken cancellationToken = default)
    {
        var response = await http.PostAsync("api/genai-provider-profiles/discover-local", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ApiClientException(response.StatusCode, "Local GenAI provider discovery failed.");
        return await response.Content.ReadFromJsonAsync<LocalGenAiProviderDiscoveryResponse>(cancellationToken)
            ?? throw new ApiClientException(response.StatusCode, "Local GenAI provider discovery response was empty.");
    }

    public async Task<GenAiConnectionTestResponse> TestDraftAsync(
        TestGenAiProviderConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        var response = await http.PostAsJsonAsync("api/genai-provider-profiles/test", request, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GenAiConnectionTestResponse>(cancellationToken)
            ?? throw new ApiClientException(response.StatusCode, "Connection test response was empty.");
    }

    public async Task<GenAiProviderProfileResponse> CreateAsync(CreateGenAiProviderProfileRequest request, CancellationToken cancellationToken = default)
    {
        var response = await http.PostAsJsonAsync("api/genai-provider-profiles", request, cancellationToken);
        return (await ReadAsync(response, cancellationToken)).Profile!;
    }

    public async Task<GenAiProviderProfileResponse> UpdateAsync(Guid id, UpdateGenAiProviderProfileRequest request, CancellationToken cancellationToken = default)
    {
        var response = await http.PutAsJsonAsync($"api/genai-provider-profiles/{id}", request, cancellationToken);
        return (await ReadAsync(response, cancellationToken)).Profile!;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var response = await http.DeleteAsync($"api/genai-provider-profiles/{id}", cancellationToken);
        await ReadAsync(response, cancellationToken);
    }

    public async Task<GenAiConnectionTestResponse> TestAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var response = await http.PostAsync($"api/genai-provider-profiles/{id}/test", null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GenAiConnectionTestResponse>(cancellationToken)
            ?? throw new ApiClientException(response.StatusCode, "Connection test response was empty.");
    }

    public async Task<GenAiOperationConfigurationResponse> SaveOperationAsync(Guid providerId, Guid? operationId, SaveGenAiOperationConfigurationRequest request, CancellationToken cancellationToken = default)
    {
        var response = operationId.HasValue
            ? await http.PutAsJsonAsync($"api/genai-provider-profiles/{providerId}/operations/{operationId}", request, cancellationToken)
            : await http.PostAsJsonAsync($"api/genai-provider-profiles/{providerId}/operations", request, cancellationToken);
        return (await ReadAsync(response, cancellationToken)).Operation!;
    }

    public async Task SetDefaultAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var response = await http.PostAsJsonAsync("api/genai-provider-profiles/defaults", new SetGenAiOperationDefaultRequest(operationId), cancellationToken);
        await ReadAsync(response, cancellationToken);
    }

    public async Task<GenAiJobResponse> StartTestRunAsync(StartGenAiTestRunRequest request, CancellationToken cancellationToken = default) =>
        await ReadTestRunAsync<GenAiJobResponse>(await http.PostAsJsonAsync("api/genai-test-runs", request, cancellationToken),
            "The test run could not be started.", cancellationToken);

    public async Task<GenAiRequestPreviewResponse> PreviewTestRunAsync(PreviewGenAiTestRunRequest request, CancellationToken cancellationToken = default) =>
        await ReadTestRunAsync<GenAiRequestPreviewResponse>(await http.PostAsJsonAsync("api/genai-test-runs/preview", request, cancellationToken),
            "The request preview could not be rendered.", cancellationToken);

    public async Task<IReadOnlyList<GenAiJobResponse>> ListTestRunsAsync(Guid organizationId, int take = 20, CancellationToken cancellationToken = default) =>
        await ReadTestRunAsync<IReadOnlyList<GenAiJobResponse>>(
            await http.GetAsync($"api/genai-test-runs?organizationId={organizationId:D}&take={take}", cancellationToken),
            "Recent test runs could not be loaded.", cancellationToken);

    public async Task<GenAiJobResponse> GetJobAsync(Guid jobId, Guid organizationId, CancellationToken cancellationToken = default) =>
        await ReadTestRunAsync<GenAiJobResponse>(
            await http.GetAsync($"api/genai-jobs/{jobId:D}?organizationId={organizationId:D}", cancellationToken),
            "The job could not be loaded.", cancellationToken);

    public async Task<GenAiJobResponse> CancelJobAsync(Guid jobId, Guid organizationId, CancellationToken cancellationToken = default) =>
        await ReadTestRunAsync<GenAiJobResponse>(
            await http.PostAsync($"api/genai-jobs/{jobId:D}/cancel?organizationId={organizationId:D}", null, cancellationToken),
            "The job could not be canceled.", cancellationToken);

    public async Task<MediaAssetResponse> UploadMediaAsync(Guid organizationId, Stream content, string fileName, string contentType,
        CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(content);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return await ReadTestRunAsync<MediaAssetResponse>(
            await http.PostAsync($"api/media-assets/organization/{organizationId:D}", form, cancellationToken),
            "The source file could not be uploaded.", cancellationToken);
    }

    public async Task DeleteMediaAsync(Guid assetId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        var response = await http.DeleteAsync($"api/media-assets/{assetId:D}?organizationId={organizationId:D}", cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ApiClientException(response.StatusCode, await ErrorMessageAsync(response, "The file could not be deleted.", cancellationToken));
    }

    public string MediaContentUrl(Guid assetId, Guid organizationId, bool preview = false)
    {
        // Native img, video and anchor requests bypass HttpClient. Resolve against the API
        // here so a separately hosted web frontend cannot serve its HTML fallback instead.
        var path = $"api/media-assets/{assetId:D}/content?organizationId={organizationId:D}";
        return new Uri(http.BaseAddress!, preview ? path + "&preview=true" : path).AbsoluteUri;
    }

    private static async Task<T> ReadTestRunAsync<T>(HttpResponseMessage response, string fallback, CancellationToken token)
    {
        if (!response.IsSuccessStatusCode)
            throw new ApiClientException(response.StatusCode, await ErrorMessageAsync(response, fallback, token));
        return await response.Content.ReadFromJsonAsync<T>(token)
            ?? throw new ApiClientException(response.StatusCode, fallback);
    }

    /// <summary>Reads the server's <c>message</c> field when present, so the owner sees the real reason.</summary>
    private static async Task<string> ErrorMessageAsync(HttpResponseMessage response, string fallback, CancellationToken token)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            return "You need administrator access to this business to run tests.";
        try
        {
            var body = await response.Content.ReadAsStringAsync(token);
            using var json = System.Text.Json.JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                json.RootElement.TryGetProperty("message", out var message) && message.ValueKind == System.Text.Json.JsonValueKind.String)
                return message.GetString() ?? fallback;
        }
        catch (System.Text.Json.JsonException) { }
        return fallback;
    }

    private static async Task<GenAiActionResponse> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        var result = await response.Content.ReadFromJsonAsync<GenAiActionResponse>(token)
            ?? throw new ApiClientException(response.StatusCode, "GenAI provider response was empty.");
        if (!response.IsSuccessStatusCode || !result.Succeeded)
            throw new ApiClientException(response.StatusCode, result.Message ?? "GenAI provider request failed.");
        return result;
    }
}
