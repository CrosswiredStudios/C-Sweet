using System.Text.Json;
using CSweet.Infrastructure.Setup;

namespace CSweet.Infrastructure.Profiles;

// These are reviewed, assembly-owned policies. An installation, project or uploaded archive
// must never be able to declare its own access exceptions or package recovery thresholds.
internal static class BuiltInProfiles
{
    private static T Read<T>(string name)
    {
        using var stream = typeof(BuiltInProfiles).Assembly.GetManifestResourceStream($"CSweet.Profiles.{name}.json")
            ?? throw new InvalidDataException($"Missing built-in profile: {name}");
        return JsonSerializer.Deserialize<T>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException($"Empty built-in profile: {name}");
    }

    private static readonly SharedTeam[] Teams = Read<SharedTeam[]>("SharedTeams");
    internal static readonly LegacyRepairs Repairs = Read<LegacyRepairs>("LegacyRepairs");
    internal static readonly RepositoryInputs Repository = Read<RepositoryInputs>("RepositoryInputs");

    internal static string? SharedTeamSupervisor(string? key, int? version) =>
        Teams.SingleOrDefault(rule => rule.ProfileKey == key && rule.MinimumVersion > 0 &&
            version >= rule.MinimumVersion)?.SupervisorRole;

    private sealed record SharedTeam(string ProfileKey, int MinimumVersion, string SupervisorRole);
    internal sealed record RepositoryInputs(string[] IgnoredDirectories, string[] TextExtensions, string[] ManifestNames);
    internal sealed record LegacyRepairs(HandoffRepair PlanningHandoff, ReleaseRepair ReviewCompaction, ImageRepair ImageFixture);
    internal sealed record HandoffRepair(string AgentId, Version FixedVersion, string RequestType, string Diagnostic);
    internal sealed record ImageRepair(string AgentId, string FixedVersion, string ReceiptSchema)
        : ReleaseRepair(AgentId, FixedVersion);

    // A matching package must have crossed this exact fix since the retained failure.
    internal record ReleaseRepair(string AgentId, string FixedVersion)
    {
        internal bool AppliesTo(string id, string installed, string prior) =>
            AgentId == id && Compare(prior, FixedVersion) < 0 && Compare(installed, FixedVersion) >= 0;

        // Historical telemetry can predate validated package versions. An indeterminate
        // comparison must never establish that the executor has been updated.
        internal static int? Compare(string current, string prior)
        {
            if (current.Split('+', 2)[0].Split('-', 2)[0].Split('.').Length != 3 ||
                prior.Split('+', 2)[0].Split('-', 2)[0].Split('.').Length != 3) return null;
            try { return SemanticVersionComparer.Compare(current, prior); }
            catch (FormatException) { return null; }
        }
    }
}
