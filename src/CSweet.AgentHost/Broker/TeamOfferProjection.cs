using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Setup;

namespace CSweet.AgentHost.Broker;

internal static class TeamOfferProjection
{
    internal static IReadOnlyList<TeamOffer> Read(AgentInstallation installation)
    {
        try
        {
            using var manifest = JsonDocument.Parse(installation.PackageVersion?.ManifestJson ?? "{}");
            if (manifest.RootElement.ValueKind != JsonValueKind.Object ||
                !manifest.RootElement.TryGetProperty("provides", out var declarations) ||
                declarations.ValueKind != JsonValueKind.Array) return [];
            var granted = JsonSerializer.Deserialize<string[]>(installation.Grant?.ProvidedCapabilitiesJson ?? "[]") ?? [];
            var allowed = granted.ToHashSet(StringComparer.Ordinal);
            var result = new Dictionary<string, TeamOffer>(StringComparer.Ordinal);
            foreach (var entry in declarations.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                string Field(string key) => entry.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()! : "";
                var name = Field("name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var replay = Field("idempotency");
                var gap = !allowed.Contains(name) ? "grant_required" :
                    replay is not ("caller-key" or "work-item" or "none") ? "unknown_replay_policy" : null;
                var purpose = Field("description");
                if (!result.TryAdd(name, new(name, purpose.Length > 500 ? purpose[..500] : purpose, replay, gap)))
                    result[name] = result[name] with { Gap = "ambiguous_offer" };
            }
            return result.Values.OrderBy(o => o.Capability, StringComparer.Ordinal).ToArray();
        }
        catch (JsonException) { return []; }
    }
}
