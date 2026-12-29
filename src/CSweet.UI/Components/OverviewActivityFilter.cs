using CSweet.Contracts.Core;
using CSweet.UI.Services;
using CSweet.WorkManagement.Contracts;

namespace CSweet.UI.Components;

// A wait belongs to the viewer only when an actionable card represents the same decision.
// Team reviews, compute waits and work still executing against a related ticket stay visible.
internal sealed class OverviewActivityFilter
{
    private readonly HashSet<Guid> _teamWork = [];
    private readonly HashSet<Guid> _attentionWork = [];
    private readonly HashSet<Guid> _hires = [];
    private readonly HashSet<(string Kind, Guid Id)> _resources = [];
    private readonly HashSet<(Guid Project, string Version)> _pipelines = [];
    private readonly bool _spending;

    public OverviewActivityFilter(IEnumerable<AttentionEntry> attention, IEnumerable<OverviewIssueCard> team)
    {
        foreach (var issue in team)
            _teamWork.UnionWith(issue.Work.Select(w => w.ItemId));
        foreach (var entry in attention)
        {
            switch (entry)
            {
                case AttentionEntry.Issue(var issue):
                    _attentionWork.UnionWith(issue.Work.Select(w => w.ItemId));
                    _attentionWork.UnionWith(issue.AffectedWork.Select(w => w.ItemId));
                    foreach (var incident in issue.Incidents)
                        if (incident.HasPendingDecision && incident.AffectedWorkItemId is Guid ticket)
                            _attentionWork.Add(ticket);
                    if (issue.WorkstreamId is Guid project && issue.PipelineReviewRevision is long revision)
                        _pipelines.Add((project, $"{revision}:Proposed"));
                    break;
                case AttentionEntry.Approval({ Kind: ApprovalDashboardKinds.ResourceChange } request):
                    _resources.Add((PersonalTodoDependencyKinds.ResourceChange, request.Id));
                    break;
                case AttentionEntry.Resource(var resource):
                    _resources.Add((CSweet.Agent.SDK.ResourceCapabilities.Changed, resource.Id));
                    break;
                case AttentionEntry.Hire(var hire):
                    _hires.Add(hire.Id);
                    break;
                case AttentionEntry.Spending:
                    _spending = true;
                    break;
            }
        }
    }

    public bool Represented(CurrentActivityItem item)
    {
        var state = ActivityPresentation.ParseState(item.State);
        if (state == ActivityState.Budget) return _spending;
        if (state is not (ActivityState.Attention or ActivityState.Waiting)) return false;
        if (state == ActivityState.Waiting && item.WaitKind is ActivityWaitKind.AgentQueue
            or ActivityWaitKind.ModelCapacity or ActivityWaitKind.Compute) return false;
        if (item.HiringRecommendationId is Guid hire && _hires.Contains(hire)) return true;
        if (item.WorkItemId is Guid id && (_attentionWork.Contains(id) ||
            state == ActivityState.Attention && _teamWork.Contains(id))) return true;
        return item.WaitDependency is { } wait && (wait.Kind == ProjectPipelineCapabilities.Changed
            ? _pipelines.Contains((wait.ResourceId, wait.ObservedVersion))
            : _resources.Contains((wait.Kind, wait.ResourceId)));
    }
}
