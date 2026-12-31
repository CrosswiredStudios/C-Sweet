using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;

namespace CSweet.UI.Services;

public sealed class PreparedChoices
{
    private readonly Dictionary<(Guid Chat, Guid Decision, string Option), DecisionWordingResponse> _copy = [];

    internal void Add(Guid chat, Guid decision, string option, DecisionWordingResponse copy) =>
        _copy[(chat, decision, option)] = copy;

    public DecisionWordingResponse? Find(Guid chat, Guid decision, string option) =>
        _copy.GetValueOrDefault((chat, decision, option));
}

/// <summary>One concurrency budget for the visible Overview page. Never posts an answer or a follow-up.</summary>
public sealed class DecisionPreparation(HttpClient http)
{
    private readonly SemaphoreSlim _slots = new(3);
    public sealed record Request(Guid Chat, ExecutiveDecisionCardResponse Decision);

    public static Request[] Requests(OverviewIssueCard issue)
    {
        if (!issue.RequiresUserAction) return [];
        return issue.Questions.Select(q => new Request(q.ConversationId, q.Decision))
            .Concat(issue.Incidents.Where(i => (issue.IsCollaborationFailure ? i.HasPendingDecision : i.HasUserAction)
                    && i.ReportConversationId.HasValue && i.ResolutionDecision is not null)
                .Select(i => new Request(i.ReportConversationId!.Value, i.ResolutionDecision!)))
            .Where(r => OverviewAttentionItems.IsPending(r.Decision.Status))
            .DistinctBy(r => r.Decision.Id).ToArray();
    }

    private static IEnumerable<ExecutiveDecisionOptionResponse> ToExplain(ExecutiveDecisionCardResponse decision)
    {
        var choices = decision.Options.Where(o => !decision.AllowFreeText || o.Id != "provide-direction").ToArray();
        // Incident outcomes come from the resolution contract. A fixed action already describes its effect.
        if (decision.IncidentId.HasValue || !decision.AllowFreeText && choices.Length == 1)
            return choices.Where(o => string.IsNullOrWhiteSpace(o.Impact) &&
                (choices.Length > 1 || string.IsNullOrWhiteSpace(o.Description)));
        return choices.Where(o => string.IsNullOrWhiteSpace(o.Impact));
    }

    public async Task<PreparedChoices> PrepareAsync(Guid organization, Request[] requests, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var jobs = requests.SelectMany(r => ToExplain(r.Decision).Select(o => (r.Chat, r.Decision.Id, Option: o.Id))).Distinct().ToArray();
        var results = await Task.WhenAll(jobs.Select(async job =>
        {
            try { await _slots.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) { return null; }
            try
            {
                return await DecisionExplanationResult.GetWordingAsync(http, organization, job.Chat, job.Id, job.Option, deadline.Token);
            }
            finally { _slots.Release(); }
        }));
        var prepared = new PreparedChoices();
        for (var i = 0; i < jobs.Length; i++)
            if (results[i] is { } copy) prepared.Add(jobs[i].Chat, jobs[i].Id, jobs[i].Option, copy);
        return prepared;
    }
}
