using System.Text.Json;
using CSweet.Infrastructure.Profiles;
using CSweet.Domain.Communications;

namespace CSweet.Infrastructure.Communications;

internal static class PlanningHandoffRecovery
{
    private static BuiltInProfiles.HandoffRepair Repair => BuiltInProfiles.Repairs.PlanningHandoff;
    internal static string LegacyDiagnostic => Repair.Diagnostic;
    internal static string RequestType => Repair.RequestType;

    internal static AgentCoordinationTurn? FindLegacyRejection(AgentCoordinationSession session)
    {
        if (session.Status != AgentCoordinationStatus.Blocked || session.SourceKind != "Board") return null;
        var response = session.Turns.Where(t => t.SpeakerOrganizationUserId == session.TargetOrganizationUserId)
            .MaxBy(t => t.Ordinal);
        if (response is not { Disposition: "Blocked", ArtifactType: null } || response.Content != LegacyDiagnostic) return null;
        var request = session.Turns.Where(t => t.Ordinal < response.Ordinal &&
                t.SpeakerOrganizationUserId == session.InitiatorOrganizationUserId && t.ArtifactType != null)
            .MaxBy(t => t.Ordinal);
        if (request is not { ArtifactPayloadJson: { } payload } || request.ArtifactType != RequestType) return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            // The old validator rejected these source references before it reached outline generation.
            return root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("storyReview", out _) &&
                root.TryGetProperty("progressivePlanning", out var planning) && planning.ValueKind == JsonValueKind.Object &&
                planning.TryGetProperty("phase", out var phase) && phase.ValueKind == JsonValueKind.String &&
                phase.GetString() is "Outline" or "Direction" or "Epic" &&
                root.TryGetProperty("documentReferences", out var references) && references.ValueKind == JsonValueKind.Array &&
                references.GetArrayLength() > 0 ? response : null;
        }
        catch (JsonException) { return null; }
    }

    internal static bool IncludesRepair(string? agentId, string? version) =>
        agentId == Repair.AgentId && Version.TryParse(version, out var installed) && installed >= Repair.FixedVersion;
}
