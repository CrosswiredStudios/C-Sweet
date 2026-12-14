using System.Net.Http.Json;

namespace CSweet.UI.Services;

public sealed record ResourcePlanSummary(string? Summary);
public sealed record ResourceSetupRequest(Guid Id, string Status, string? Condition, ResourcePlanSummary? Plan,
    Guid? ApprovalId, bool CanDecide, bool CanRetry, string? PlanHash, long Revision)
{
    public const int PageLimit = 100;
    public bool NeedsAttention => Status is "WaitingDependency" or "NeedsAttention" or "Failed";
}

internal static class ResourceSetupClient
{
    public static async Task RetryAsync(HttpClient http, Guid organization, ResourceSetupRequest request)
    {
        if (!request.CanRetry) return;
        var body = new
        {
            requestId = request.Id, decision = "Retry",
            comment = "Retry the same resource requirements; preparation does not grant approval.",
            request.PlanHash, expectedRevision = request.Revision,
            idempotencyKey = $"resource-retry:{request.Id:N}:{request.Revision}"
        };
        using var response = await http.PostAsJsonAsync(
            $"api/core/organizations/{organization:D}/resources/{request.Id:D}/retry", body);
        response.EnsureSuccessStatusCode();
    }
}
