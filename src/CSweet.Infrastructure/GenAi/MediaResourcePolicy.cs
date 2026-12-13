using System.Text.Json;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.GenAi;

/// <summary>Owner-supplied estimates and limits on the selected operation. No agent-provided rates.</summary>
internal sealed record MediaResourcePolicy(decimal? UsdPerRender=null, decimal? MaxJobUsd=null,
    int? SecondsPerRender=null, int? MinimumFreeVramGiB=null, bool ReleaseIdleModels=false,
    int MaxRenders=6, int? ProjectMaxRenders=null, bool RequireIdleQueue=false)
{
    public static MediaResourcePolicy Read(GenAiOperationConfiguration operation)
    {
        if (string.IsNullOrWhiteSpace(operation.DefaultsJson)) return new();
        try
        {
            using var json=JsonDocument.Parse(operation.DefaultsJson);
            if (json.RootElement.ValueKind!=JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("mediaPolicy",out var node)) return new();
            var policy=node.Deserialize<MediaResourcePolicy>(JsonSerializerOptions.Web);
            if (policy==null || policy.UsdPerRender is <0 or >1000000 || policy.MaxJobUsd is <0 or >1000000 ||
                policy.SecondsPerRender is <1 or >86400 || policy.MinimumFreeVramGiB is <1 or >1024 ||
                policy.MaxRenders is <1 or >12 || policy.ProjectMaxRenders is <1 or >12 ||
                policy.MaxJobUsd!=null && policy.UsdPerRender==null)
                throw new InvalidOperationException("Correct the owner media policy limits and unit price.");
            return policy;
        }
        catch (JsonException e) { throw new InvalidOperationException("Invalid operation media policy.",e); }
    }

    public GenAiMediaRequest Estimate(GenAiMediaRequest request, Guid? project)
    {
        var plan=request.Production;
        var count=plan?.Local==true ? 0 : plan?.Shots?.Count ?? plan?.Variants ?? 1;
        if (count>MaxRenders || project!=null && count>ProjectMaxRenders || count*UsdPerRender>MaxJobUsd)
            throw new InvalidOperationException("This request exceeds the configured render count or estimated cost limit.");
        return request with { EstimatedCostUsd=count==0 ? 0 : count*UsdPerRender, EstimatedSeconds=count*SecondsPerRender };
    }

    public static bool Idle(JsonElement queue) => queue.GetProperty("queue_running").GetArrayLength()==0 &&
        queue.GetProperty("queue_pending").GetArrayLength()==0;

    public bool Fits(JsonElement stats) => MinimumFreeVramGiB==null ||
        stats.GetProperty("devices").EnumerateArray().FirstOrDefault(d=>d.TryGetProperty("type",out var type) &&
            type.GetString()=="cuda") is { ValueKind:JsonValueKind.Object } gpu &&
        gpu.GetProperty("vram_free").GetInt64() >= (long)MinimumFreeVramGiB.Value*1024*1024*1024;
}
