using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CSweet.UI.Services;

internal sealed record DocumentRequestError(string? Message)
{
    public static async Task<string> ReadAsync(HttpResponseMessage response, string fallback)
    {
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Conflict))
            return fallback;

        try
        {
            var error = await response.Content.ReadFromJsonAsync<DocumentRequestError>();
            return string.IsNullOrWhiteSpace(error?.Message) ? fallback : error.Message;
        }
        catch (JsonException) { return fallback; }
    }
}
