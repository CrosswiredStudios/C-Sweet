using CSweet.Contracts.WorkManagement;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static class TicketForecast
{
    internal sealed record OpenItem(Guid Id, decimal Points, IReadOnlyList<Guid> Dependencies);

    internal static async Task<WorkSprintForecastResponse> RefineAsync(
        CSweetDbContext db, Guid organization, Guid board, WorkSprintForecastResponse fallback,
        IReadOnlyList<WorkSprintSnapshotResponse> history, IReadOnlyDictionary<Guid, decimal> delivered,
        OpenItem[] open, CancellationToken token)
    {
        var sizes = open.Select(i => i.Points).Distinct().Order().ToArray();
        // Use the estimate recorded at delivery, even if a ticket has since been edited or moved.
        var points = history.SelectMany(s => s.Items
                .Where(i => i.Completed && i.EstimatePoints is > 0 && sizes.Contains(i.EstimatePoints.Value))
                .Select(i => (Key: (s.SprintId, i.ItemId), Points: i.EstimatePoints!.Value)))
            .ToDictionary(x => x.Key, x => x.Points);
        foreach (var (id, size) in delivered)
            if (sizes.Contains(size)) points[(fallback.SprintId, id)] = size;
        if (points.Count == 0) return fallback;

        var now = fallback.GeneratedAt;
        var sprintIds = points.Keys.Select(k => k.SprintId).Append(fallback.SprintId).Distinct().ToArray();
        // Item execution rows are created together at sprint start. Measure from first dispatch
        // so time spent waiting for an upstream ticket isn't counted again downstream.
        var runs = await db.WorkItemExecutions.AsNoTracking()
            .Where(x => x.SprintExecution!.OrganizationId == organization && x.SprintExecution.BoardId == board &&
                sprintIds.Contains(x.SprintExecution.SprintId) &&
                (x.SprintExecution.SprintId == fallback.SprintId
                    ? x.SprintExecution.Status == WorkSprintExecutionStatus.Active
                    : x.SprintExecution.Status == WorkSprintExecutionStatus.Completed &&
                      x.Status == WorkItemExecutionStatus.Completed && x.CompletedAt <= now))
            .Select(x => new { x.SprintExecution!.SprintId, x.WorkItemId, x.CompletedAt, x.Status,
                Start = x.Stages.SelectMany(s => s.Attempts).Min(a => (DateTimeOffset?)a.CreatedAt) })
            .ToListAsync(token);
        var samples = runs.Where(x => x.Status == WorkItemExecutionStatus.Completed && x.CompletedAt <= now &&
                x.Start > DateTimeOffset.MinValue && x.Start < x.CompletedAt &&
                points.ContainsKey((x.SprintId, x.WorkItemId)))
            .OrderByDescending(x => x.CompletedAt).DistinctBy(x => x.WorkItemId)
            .GroupBy(x => points[(x.SprintId, x.WorkItemId)])
            .ToDictionary(g => g.Key, g => g.Take(20)
                .Select(x => (x.CompletedAt!.Value - x.Start!.Value).TotalSeconds).ToArray());
        if (samples.Count == 0) return fallback;

        var basis = "First dispatch to completion on this board · " +
            string.Join(", ", sizes.Select(size =>
            {
                if (!samples.TryGetValue(size, out var times)) return FormattableString.Invariant($"{size:0.##} pts (no samples)");
                return FormattableString.Invariant($"{size:0.##} pts (n={times.Length}, {times.Min()/60:0.##}–{times.Max()/60:0.##} min)");
            })) + ".";
        if (samples.Count < sizes.Length || samples.Values.Any(times => times.Length < 2))
            return fallback with { Basis = $"{basis} Matching requires two tickets per size. {fallback.Basis}" };

        var result = fallback with { HistoricalSampleCount = samples.Values.Sum(s => s.Length),
            EarliestCompletionAt = null, LatestCompletionAt = null };
        var started = runs.Where(x => x.SprintId == fallback.SprintId && x.CompletedAt == null &&
                x.Start > DateTimeOffset.MinValue && x.Start <= now)
            .GroupBy(x => x.WorkItemId).ToDictionary(g => g.Key, g => g.Min(x => x.Start!.Value));
        var fastest = new Dictionary<Guid, double>();
        double serial = 0;
        foreach (var item in open)
        {
            var elapsed = started.TryGetValue(item.Id, out var start) ? (now - start).TotalSeconds : 0;
            var times = samples[item.Points];
            if (elapsed >= times.Max())
                return result with { Basis = $"{basis} An open ticket has exceeded the observed range." };
            fastest[item.Id] = Math.Max(0, times.Min() - elapsed);
            serial += times.Max() - elapsed;
        }

        // The optimistic finish allows parallel tickets but must respect the longest prerequisite chain.
        var pending = open.ToDictionary(i => i.Id, i => i.Dependencies.Count(fastest.ContainsKey));
        var downstream = open.SelectMany(i => i.Dependencies.Select(d => (Source: d, Target: i.Id)))
            .ToLookup(edge => edge.Source, edge => edge.Target);
        var ready = new Queue<Guid>(pending.Where(p => p.Value == 0).Select(p => p.Key));
        var finish = new Dictionary<Guid, double>(fastest);
        while (ready.TryDequeue(out var id))
        {
            foreach (var target in downstream[id])
            {
                finish[target] = Math.Max(finish[target], finish[id] + fastest[target]);
                if (--pending[target] == 0) ready.Enqueue(target);
            }
        }
        if (pending.Values.Any(n => n > 0) || serial >= (DateTimeOffset.MaxValue - now).TotalSeconds)
            return result with { Basis = $"{basis} The remaining work cannot be scheduled within a valid range." };
        return result with { EarliestCompletionAt = now.AddSeconds(finish.Values.Max()),
            LatestCompletionAt = now.AddSeconds(serial),
            Basis = $"{basis} Fastest parallel to slowest sequential delivery, allowing for dependencies and elapsed work. New waits can extend the forecast." };
    }
}
