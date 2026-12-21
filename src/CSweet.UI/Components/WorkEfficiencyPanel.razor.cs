using CSweet.Contracts.Analytics;
using CSweet.Contracts.Core;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components;

public partial class WorkEfficiencyPanel
{
    private const int PageSize = 60;
    private int _limit = PageSize + 1; // Keep the project total above the first page of tickets.
    private readonly List<(WorkEfficiencyRow Row, int Depth)> _visible = [];
    private IReadOnlyList<WorkEfficiencyRow> _roots = [];
    private ILookup<Guid, WorkEfficiencyRow> _children = Enumerable.Empty<WorkEfficiencyRow>().ToLookup(x => x.Id);
    private HashSet<Guid> _branches = [];
    private Dictionary<Guid, ProjectInspectionResource> _tickets = [];
    private Dictionary<Guid, WorkEfficiencyRow> _items = [];
    private ElementReference _detail;
    private Guid? _focusedRecord;

    // The service already attributes usage to each ancestor. Index only the relationships here.
    // Filtering before linking also keeps a missing or out-of-project parent from hiding a ticket.
    private void BuildHierarchy(WorkEfficiencyResponse report)
    {
        _items = report.WorkItems.Where(x => WorkstreamId is null || x.WorkstreamId == WorkstreamId).ToDictionary(x => x.Id);
        var projects = report.Projects.Select(x => x.Id).ToHashSet();
        _children = _items.Values.OrderBy(x => x.Kind switch { "Epic" => 0, "Story" => 1, _ => 2 })
            .ThenBy(x => x.Title).ThenBy(x => x.Id)
            .ToLookup(x => x.ParentId is Guid parent && parent != x.Id && _items.ContainsKey(parent) ? parent :
                x.WorkstreamId is Guid project && projects.Contains(project) ? project : Guid.Empty);
        _roots = SelectedScope is { } scope ? [scope] : [.. report.Projects, .. _children[Guid.Empty]];
        _branches = _children.Select(group => group.Key).Where(_items.ContainsKey).ToHashSet();
        _collapsed.IntersectWith(Records is null ? _children.Select(group => group.Key) : _branches);
        UpdateVisibleRows();
    }

    private void Toggle(Guid id)
    {
        if (!_collapsed.Add(id)) _collapsed.Remove(id);
        UpdateVisibleRows();
    }

    private void CollapseAll()
    {
        _collapsed.UnionWith(_branches);
        UpdateVisibleRows();
    }

    private void ExpandAll()
    {
        _collapsed.Clear();
        UpdateVisibleRows();
    }

    private void UpdateVisibleRows()
    {
        _visible.Clear();
        var visited = new HashSet<Guid>();
        var pending = new Stack<(WorkEfficiencyRow Row, int Depth)>();
        foreach (var root in _roots.Reverse()) pending.Push((root, 0));
        while (pending.TryPop(out var node))
        {
            if (!visited.Add(node.Row.Id)) continue;
            _visible.Add(node);
            if (_collapsed.Contains(node.Row.Id)) continue;
            foreach (var child in _children[node.Row.Id].Reverse())
                pending.Push((child, node.Depth + 1));
        }
        if (Records?.RequestedId is Guid id)
            _limit = Math.Max(_limit, _visible.FindIndex(x => x.Row.Id == id) + 1);
    }

    private void RevealRecord()
    {
        if (Records?.RequestedId is not Guid id) return;
        var seen = new HashSet<Guid>();
        while (_items.TryGetValue(id, out var row) && row.ParentId is Guid parent && seen.Add(parent))
        {
            _collapsed.Remove(parent);
            id = parent;
        }
        UpdateVisibleRows();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_report is null || _focusedRecord == Records?.RequestedId) return;
        _focusedRecord = Records?.RequestedId;
        if (_focusedRecord.HasValue && _visible.Any(x => x.Row.Id == _focusedRecord))
            await _detail.FocusAsync();
    }
}
