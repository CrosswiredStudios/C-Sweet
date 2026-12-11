using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static partial class BrowserObservationPreflight
{
    internal static async Task<IReadOnlyList<WorkOrchestrationValidationError>> ValidateAsync(
        CSweetDbContext db, WorkBoard board, IReadOnlyList<WorkTask> items, IReadOnlyList<WorkItemDependency> dependencies, CancellationToken token)
    {
        var errors = new List<WorkOrchestrationValidationError>();
        var prerequisites = dependencies.ToLookup(d => d.WorkItemId, d => d.DependsOnWorkItemId);
        var plans = items.ToDictionary(i => i.Id, ReadPlan);
        foreach (var report in items)
        {
            if (plans[report.Id] is not { DeliveryKind: "Artifact", AcceptanceCriteria.Count: > 0 } plan) continue;
            // The legacy planning contract expresses this input in the report criteria and the
            // measurement in its brief. Match the promised output on a direct dependency, the
            // same edge that supplies evidence to the report author at dispatch.
            var needed = plan.AcceptanceCriteria.Where(RequiresBrowserObservation).ToArray();
            if (needed.Length == 0) continue;
            var ids = prerequisites[report.Id].Where(id => id != report.Id).ToHashSet();
            var candidates = items.Where(i => ids.Contains(i.Id) && i.BoardId == board.Id &&
                i.OrganizationId == board.OrganizationId && i.ArchivedAt == null).ToList();
            var external = ids.Except(plans.Keys).ToArray();
            if (external.Length > 0)
                candidates.AddRange(await db.CoreWorkTasks.AsNoTracking().Where(i => external.Contains(i.Id) &&
                    i.OrganizationId == board.OrganizationId && i.BoardId == board.Id && i.ArchivedAt == null &&
                    i.Status == WorkTaskStatus.Completed).ToListAsync(token));
            var instructions = (plan.Requirements ?? []).Append(report.Description).SelectMany(MeasurementClauses)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var criterion in needed)
            {
                var browser = Browser().Matches(criterion).Select(m => m.Value)
                    .FirstOrDefault(b => !b.Equals("browser", StringComparison.OrdinalIgnoreCase));
                bool MeasuresTarget(string clause) => Browser().Matches(clause).Any(m => browser is null ||
                    m.Value.Equals(browser, StringComparison.OrdinalIgnoreCase)) && Version().IsMatch(clause) &&
                    (!Date().IsMatch(criterion) || Date().IsMatch(clause));
                var required = instructions.Where(MeasuresTarget).ToArray();
                bool available = false;
                foreach (var source in candidates)
                {
                    var sourcePlan = plans.GetValueOrDefault(source.Id) ?? ReadPlan(source);
                    if (sourcePlan is not { AcceptanceCriteria.Count: > 0 } ||
                        (sourcePlan.DeliveryKind == "Code" && source.ParentWorkTaskId != report.ParentWorkTaskId)) continue;
                    var outputs = sourcePlan.AcceptanceCriteria.SelectMany(MeasurementClauses).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (required.Length > 0 ? !required.All(outputs.Contains) : !outputs.Any(MeasuresTarget)) continue;
                    if (source.Status == WorkTaskStatus.Completed && !await HasDeliverableEvidenceAsync(db, board, source.Id, token)) continue;
                    available = true;
                    break;
                }
                if (available) continue;
                var detail = required.Length > 0 ? string.Join(". ", required) : criterion;
                errors.Add(new("item.browser_observation_source",
                    $"{report.Identifier ?? report.Title} needs a source for its browser observation. Link a prerequisite whose acceptance criteria require the measurement below. A completed prerequisite must have an accepted result available to the report author. {detail}", report.Id));
            }
        }
        return errors;
    }

    private static async Task<bool> HasDeliverableEvidenceAsync(CSweetDbContext db, WorkBoard board, Guid sourceId, CancellationToken token)
    {
        try
        {
            var evidence = await WorkOrchestrator.ReadDependencyEvidenceAsync(db, board.OrganizationId, board, [sourceId], token, includeCode: true);
            return evidence.Count > 0;
        }
        catch (InvalidOperationException)
        {
            // Reopened work, rejected outputs and stale revisions cannot supply the author at dispatch.
            return false;
        }
    }

    private static WorkItemPlanningSpecification? ReadPlan(WorkTask item)
    {
        if (!string.IsNullOrWhiteSpace(item.DeliverySpecificationJson) &&
            JsonSerializer.Deserialize<WorkItemDeliverySpecification>(item.DeliverySpecificationJson, JsonSerializerOptions.Web) is { } delivery)
            return new(delivery.Requirements, delivery.AcceptanceCriteria) { DeliveryKind = delivery.DeliveryKind };
        return string.IsNullOrWhiteSpace(item.PlanningSpecificationJson) ? null :
            JsonSerializer.Deserialize<WorkItemPlanningSpecification>(item.PlanningSpecificationJson, JsonSerializerOptions.Web);
    }

    private static bool RequiresBrowserObservation(string criterion) =>
        Browser().IsMatch(criterion) && VersionFloor().IsMatch(criterion) && EvidenceInput().IsMatch(criterion);

    // Compare the complete measurement, including candidate, channel and renderer details.
    // A dependency's assumptions, generic smoke checks and the consumer's own brief are not outputs.
    private static IEnumerable<string> MeasurementClauses(string text) => ClauseBoundary().Split(text)
        .Select(s => RecordAction().Match(s.Trim())).Where(m => m.Success)
        .Select(m => "Record " + Whitespace().Replace(m.Groups["measurement"].Value.TrimEnd('.'), " "));

    [GeneratedRegex(@"\b(?:Chromium|Chrome|Firefox|WebKit|Safari|Edge|browser)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Browser();
    [GeneratedRegex(@"\bversion\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Version();
    [GeneratedRegex(@"\b(?:version\s+floor|minimum\s+(?:supported\s+)?(?:\w+\s+){0,3}version|version\s+(?:minimum|baseline))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionFloor();
    [GeneratedRegex(@"\b(?:date|dated|timestamp|timestamped)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Date();
    [GeneratedRegex(@"\b(?:from|by|using|based on|citing)\b[^.!?]*\b(?:observations?|measurements?|receipts?|evidence)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex EvidenceInput();
    [GeneratedRegex(@"[.!?](?=\s|$)|[\r\n]+")]
    private static partial Regex ClauseBoundary();
    [GeneratedRegex(@"^(?:(?:pseudocode|verification|(?:QA(?:'s)?\s+)?required output(?: during the [\w -]+ stage)?)\s*:\s*)?(?:record|capture|log|measure)\s+(?<measurement>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecordAction();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
