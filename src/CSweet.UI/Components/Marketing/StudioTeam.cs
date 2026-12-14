using CSweet.Contracts.Marketing;

namespace CSweet.UI.Components.Marketing;

// A suggestion only. Anyone in the authorized directory can still be selected.
internal static class StudioTeam
{
    private static readonly string[] Topics = ["marketing", "campaign", "advertis", "social media", "social-media", "copywriting"];
    private static readonly string[] Creative = ["artist", "creative", "design", "illustration"];

    public static IEnumerable<MarketingAgent> Suggested(MarketingSnapshot state, Guid? lead)
        => state.Agents.Where(a => a.Id == lead || a.Publisher || Matches(a, Topics))
            .OrderByDescending(a => a.Id == lead).ThenByDescending(a => a.Publisher)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

    public static MarketingAgent? Default(MarketingSnapshot state, Guid? lead)
        => Suggested(state, lead).FirstOrDefault() ?? state.Agents.FirstOrDefault(a => Matches(a, Creative));

    private static bool Matches(MarketingAgent agent, string[] terms)
        => agent.Skills.Append(agent.Role).Any(value => terms.Any(t => value.Contains(t, StringComparison.OrdinalIgnoreCase)));
}
