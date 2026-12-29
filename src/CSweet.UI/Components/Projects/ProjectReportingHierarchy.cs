using CSweet.Contracts.Core;

namespace CSweet.UI.Components.Projects;

internal static class ProjectReportingHierarchy
{
    public static ILookup<Guid?, ProjectMember> GroupByManager(
        IEnumerable<ProjectMember> visible, IReadOnlyDictionary<Guid, Guid?>? managers)
    {
        var members = visible.ToDictionary(m => m.Id);
        var parents = new Dictionary<Guid, Guid>();
        foreach (var id in members.Keys)
        {
            // Never substitute the project manager or skip over a supervisor outside this view.
            if (managers?.GetValueOrDefault(id) is Guid parent && members.ContainsKey(parent) && managers.ContainsKey(parent))
                parents[id] = parent;
        }

        // A cycle would leave an entire branch without a root. Drop only the cyclic links,
        // preserving valid direct reports and making every member reachable.
        var checkedIds = new HashSet<Guid>();
        foreach (var id in parents.Keys.ToArray())
        {
            if (checkedIds.Contains(id)) continue;
            var path = new HashSet<Guid>();
            var current = id;
            while (!checkedIds.Contains(current) && parents.TryGetValue(current, out var manager))
            {
                if (!path.Add(current))
                {
                    while (parents.Remove(current, out var next)) current = next;
                    break;
                }
                current = manager;
            }
            checkedIds.UnionWith(path);
        }

        return members.Values.ToLookup(m => parents.TryGetValue(m.Id, out var id) ? id : (Guid?)null);
    }
}
