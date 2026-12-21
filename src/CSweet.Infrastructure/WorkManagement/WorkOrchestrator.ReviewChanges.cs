using System.Text.Json;
using CSweet.Domain.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOrchestrator
{
    // Compare immutable diff entries, not branch names or a developer's list of fixes.
    // These are navigation hints only. Even identical patches can interact with a new target.
    private async Task<Shared.WorkExecutionEvidence?> ReviewChangesAsync(WorkStageExecution stage,
        TaskIntegrationWorkActionExecutor.CheckedPair pair, Shared.WorkExecutionOutcomeV1 prior, CancellationToken ct)
    {
        if (prior.Evidence?.Where(e => e.Kind == "commit").ToArray() is not [var source] ||
            prior.Evidence.Where(e => e.Kind == "target-commit").ToArray() is not [var target]) return null;
        var item = stage.ItemExecution!.WorkItem!;
        var publications = await (from p in db.SourceControlPublications.AsNoTracking()
            join w in db.SourceControlWorkspaces on p.WorkspaceId equals w.Id
            where p.OrganizationId == item.OrganizationId && w.OrganizationId == item.OrganizationId &&
                w.WorkItemId == item.Id && w.RepositoryId == p.RepositoryId &&
                (p.Id == pair.PublicationId && p.CommitSha == pair.Source || p.CommitSha == source.Value)
            select new { p.Id, p.RepositoryId, p.CommitSha, p.ReviewPatch }).Take(3).ToListAsync(ct);
        if (publications.SingleOrDefault(p => p.Id == pair.PublicationId && p.CommitSha == pair.Source) is not { } current ||
            publications.Where(p => p.RepositoryId == current.RepositoryId && p.CommitSha == source.Value).ToArray() is not [var previous] ||
            PatchEntries(previous.ReviewPatch) is not { Count: > 0 } before ||
            PatchEntries(current.ReviewPatch) is not { Count: > 0 } after) return null;
        var changed = after.Where(kv => !before.TryGetValue(kv.Key, out var old) || old != kv.Value).Select(kv => kv.Key).ToArray();
        var omitted = before.Keys.Except(after.Keys, StringComparer.Ordinal).ToArray();
        var value = JsonSerializer.Serialize(new
        {
            pair.PublicationId, pair.Source, pair.Target, priorSource = source.Value, priorTarget = target.Value,
            changedPatchEntries = changed, absentFromCurrentPatch = omitted, identicalPatchEntries = after.Count - changed.Length
        }, JsonOptions);
        return value.Length <= 12000 ? new(Shared.ReviewVerification.HistoryKind, "Technical review changes", value, "application/json") : null;
    }

    private static Dictionary<string, string>? PatchEntries(string? patch)
    {
        if (string.IsNullOrEmpty(patch)) return null;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        const string marker = "diff --git ";
        var start = patch.StartsWith(marker, StringComparison.Ordinal) ? 0 : patch.IndexOf("\n" + marker, StringComparison.Ordinal) + 1;
        while (start < patch.Length && patch.AsSpan(start).StartsWith(marker, StringComparison.Ordinal))
        {
            var header = patch.IndexOf('\n', start);
            if (header < 0) return null;
            var next = patch.IndexOf("\n" + marker, header, StringComparison.Ordinal);
            var end = next < 0 ? patch.Length : next + 1;
            if (!entries.TryAdd(patch[(start + marker.Length)..header].TrimEnd('\r'), patch[start..end])) return null;
            start = end;
        }
        return entries;
    }
}
