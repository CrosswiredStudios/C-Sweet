using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    // Keep provisional results and proof. A linked owner choice is a
    // prerequisite to acceptance, even after a later coverage update.
    private async Task ApplyResultDependenciesAsync(Workstream project, WorkRequiredOutcome[] rows, CancellationToken ct)
    {
        var subjects = rows.Where(x => x.RemovedAt == null && x.FindingId == null && x.Status is "Verified" or "Unverified")
            .Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (subjects.Count == 0) return;
        var links = new Dictionary<string,HashSet<WorkOutcomeDecision>>(StringComparer.Ordinal);
        var proposals = Records(project).Where(r => r.Key.StartsWith("$proposal:")).Select(r => r.DataJson);
        await foreach (var json in proposals.AsAsyncEnumerable().WithCancellation(ct))
        {
            foreach (var result in Decode<AcceptedProposal>(json).Proposal.Results)
            {
                if (result.AwaitingDecision is not { } wait) continue;
                foreach (var key in result.OutcomeKeys.Where(subjects.Contains))
                {
                    if (!links.TryGetValue(key,out var references)) links[key] = references = [];
                    references.Add(wait);
                }
            }
        }
        if (links.Count == 0) return;
        var decisions = await db.WorkstreamDecisions.AsNoTracking().Where(d => d.OrganizationId == project.OrganizationId &&
            d.WorkstreamId == project.Id).Select(d => new { d.Id,d.Status,d.Revision,d.SelectedOptionId,d.UpdatedAt,
                d.SupersedesDecisionId,d.SupersededByDecisionId }).ToDictionaryAsync(d => d.Id,ct);
        for (var i=0;i<rows.Length;i++)
        {
            var row = rows[i];
            if (!links.TryGetValue(row.Key,out var references)) continue;
            var reasons = new HashSet<string>();
            foreach (var wait in references)
            {
                if (!decisions.TryGetValue(wait.DecisionId,out var decision) || decision.Revision < wait.Revision)
                {
                    reasons.Add("result-decision-unconfirmed");
                    continue;
                }
                var visited = new HashSet<Guid> {decision.Id};
                while (decision.SupersededByDecisionId is Guid next && visited.Add(next) &&
                    decisions.TryGetValue(next,out var replacement) && replacement.SupersedesDecisionId == decision.Id)
                    decision = replacement;
                if (decision.Status == DecisionStatuses.Pending) reasons.Add("pending-result-decision");
                else if (decision.Status != DecisionStatuses.Decided || decision.SupersededByDecisionId != null ||
                    string.IsNullOrWhiteSpace(decision.SelectedOptionId) || decision.UpdatedAt == default ||
                    decision.Id == wait.DecisionId && decision.Revision <= wait.Revision)
                    reasons.Add("result-decision-unconfirmed");
                else if (row.Evidence.Any(e => e.ReviewedAt <= decision.UpdatedAt))
                    reasons.Add("review-predates-result-decision");
            }
            if (reasons.Count != 0)
                rows[i] = row with { Status = "Unverified", Reasons = row.Reasons.Union(reasons).Order(StringComparer.Ordinal).ToArray() };
        }
    }
}
