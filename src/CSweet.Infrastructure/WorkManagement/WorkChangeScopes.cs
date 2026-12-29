using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Contracts.WorkManagement;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shared = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>One scheduling pass. Hints never satisfy prerequisites, grant access or reserve files.</summary>
internal sealed class WorkChangeScopes
{
    private sealed record Scope(Guid Repository, Guid? Plan, Guid? Parent, string Branch,
        string[] Planned, string[] Submitted, WorkItemExecution Execution)
    {
        internal bool SameTarget(Scope other) => Repository == other.Repository && Plan == other.Plan &&
            Parent == other.Parent && Branch == other.Branch;
        internal bool InFlight => Execution.Status == WorkItemExecutionStatus.Running || Submitted.Length > 0;
        internal IEnumerable<string> Paths => Planned.Concat(Submitted);
    }

    private readonly Dictionary<Guid, Scope> scopes = [];
    private Dictionary<Guid, int> downstream = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static bool Safe(string? path) => path is { Length: > 0 and <= 180 } && !path.Any(char.IsControl)
        && path.IndexOfAny(['\\', ':', '*', '?', '<', '>', '"', '|']) < 0
        && path.Split('/').All(segment => segment is not ("" or "." or ".." or ".git"));

    // An advisory line in existing descriptions works with old ticket contracts. Legacy tickets
    // may only mention filenames. Those weaker hints affect ordering only.
    internal static string[] PlannedPaths(string text)
    {
        text = text[..Math.Min(text.Length, 16000)];
        var explicitPaths = text.Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("Planned edits:", StringComparison.OrdinalIgnoreCase));
        var paths = explicitPaths is not null
            ? explicitPaths["Planned edits:".Length..].Split(',').Select(p => p.Trim().Trim((char)96))
            : Regex.Matches(text, @"(?<![A-Za-z0-9_./:-])(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.[A-Za-z][A-Za-z0-9]{0,9}(?![A-Za-z0-9_./-])",
                RegexOptions.CultureInvariant).Select(m => m.Value);
        return paths.Where(Safe).Distinct(StringComparer.Ordinal).Take(24).ToArray();
    }

    internal static async Task<WorkChangeScopes> ReadAsync(CSweetDbContext db, WorkSprintExecution run, CancellationToken ct)
    {
        var result = new WorkChangeScopes();
        foreach (var item in run.Items.Where(i => i.Status is WorkItemExecutionStatus.Running or WorkItemExecutionStatus.Pending))
        {
            var ticket = item.WorkItem;
            if (ticket?.DeliverySpecificationJson is not { Length: > 0 } raw || ticket.ArchivedAt != null) continue;
            try
            {
                if (JsonSerializer.Deserialize<Shared.WorkItemDeliverySpecification>(raw, Json) is not
                    { DeliveryKind: "Code" } spec || spec.RepositoryId == Guid.Empty) continue;
                result.scopes[ticket.Id] = new(spec.RepositoryId, spec.DeliveryPlanId, ticket.ParentWorkTaskId,
                    spec.BaseBranch, PlannedPaths((ticket.Description ?? "") + "\n" + string.Join("\n", spec.Requirements ?? [])), [], item);
            }
            catch (JsonException) { } // Dispatch validates the authoritative specification.
        }
        if (result.scopes.Count < 2) return result;
        result.downstream = WorkOrchestrator.DownstreamCounts(run);
        var ids = result.scopes.Keys.ToArray();
        var publications = await (from p in db.SourceControlPublications.AsNoTracking()
            join w in db.SourceControlWorkspaces on p.WorkspaceId equals w.Id
            join t in db.CoreWorkTasks on w.WorkItemId equals t.Id
            where p.OrganizationId == run.OrganizationId && w.OrganizationId == run.OrganizationId &&
                t.OrganizationId == run.OrganizationId && t.BoardId == run.BoardId &&
                ids.Contains(t.Id) && w.AssignmentRevision == t.AssignmentRevision &&
                w.RepositoryId == p.RepositoryId && t.ArchivedAt == null && t.MergeCommitSha == null &&
                p.Status != SourceControlPublicationStatus.Superseded && p.Status != SourceControlPublicationStatus.Merged
            orderby p.CreatedAt descending, p.Id
            select new { t.Id, p.RepositoryId, p.ChangedFilesJson }).Take(ids.Length * 2).ToListAsync(ct);
        foreach (var p in publications.DistinctBy(p => p.Id))
        {
            var scope = result.scopes[p.Id];
            if (scope.Repository != p.RepositoryId || p.ChangedFilesJson is not { Length: > 0 and <= 131072 }) continue;
            try
            {
                var paths = JsonSerializer.Deserialize<string[]>(p.ChangedFilesJson) ?? [];
                result.scopes[p.Id] = scope with { Submitted = paths.Where(Safe).Distinct().Take(64).ToArray() };
            }
            catch (JsonException) { }
        }
        return result;
    }

    private IEnumerable<Scope> Peers(Guid id) => scopes.TryGetValue(id, out var own)
        ? scopes.Values.Where(s => s.Execution.WorkItemId != id && own.SameTarget(s)) : [];

    // Keep priority, worker fairness and existing repair slots. Choose an independent author
    // assignment when one is available. A failed dispatch never claims paths for the next worker.
    internal IEnumerable<WorkStageExecution> PreferIndependent(IReadOnlyList<WorkStageExecution> ready)
    {
        var slots = ready.ToArray();
        var selected = new HashSet<Guid>();
        for (var index = 0; index < slots.Length; index++)
        {
            var first = slots[index];
            var score = Overlap(first, selected);
            if (score > 0 && TaskIntegrationWorkActionExecutor.PreviousConflict(first) is null)
            {
                var best = index;
                for (var j = index + 1; j < slots.Length && score > 0; j++)
                {
                    var next = slots[j];
                    if (next.AgentInstallationId != first.AgentInstallationId || next.StageKey != first.StageKey ||
                        next.ItemExecution!.WorkItem!.Priority != first.ItemExecution!.WorkItem!.Priority ||
                        downstream.GetValueOrDefault(next.ItemExecution.WorkItemId) != downstream.GetValueOrDefault(first.ItemExecution.WorkItemId) ||
                        !scopes.ContainsKey(next.ItemExecution.WorkItemId) ||
                        TaskIntegrationWorkActionExecutor.PreviousConflict(next) is not null) continue;
                    var risk = Overlap(next, selected);
                    if (risk < score) { best = j; score = risk; }
                }
                (slots[index], slots[best]) = (slots[best], slots[index]);
            }
            var stage = slots[index];
            yield return stage;
            if (stage.Status is WorkStageExecutionStatus.Dispatching or WorkStageExecutionStatus.Running)
                selected.Add(stage.ItemExecution!.WorkItemId);
        }
    }

    internal int Overlap(WorkStageExecution stage, IReadOnlySet<Guid> selected)
    {
        if (stage.StageKey is not ("development" or "specialist-execution") ||
            !scopes.TryGetValue(stage.ItemExecution!.WorkItemId, out var own)) return 0;
        var peers = Peers(own.Execution.WorkItemId).Where(p => p.InFlight || selected.Contains(p.Execution.WorkItemId));
        return own.Paths.Intersect(peers.SelectMany(p => p.Paths), StringComparer.Ordinal).Count();
    }

    internal async Task<Shared.WorkExecutionEvidence?> DescribeAsync(CSweetDbContext db, WorkSprintExecution run,
        WorkStageExecution stage, Guid recipient, CancellationToken ct)
    {
        if (stage.StageKey is not ("development" or "specialist-execution")) return null;
        var id = stage.ItemExecution!.WorkItemId;
        var peers = Peers(id).OrderByDescending(p => scopes[id].Paths.Intersect(p.Paths, StringComparer.Ordinal).Any())
            .ThenByDescending(p => p.InFlight).ThenBy(p => p.Execution.WorkItemId).Take(12).ToArray();
        if (peers.Length == 0) return null;
        var authorization = new ScopedActionAuthorizationService(db);
        var board = await WorkResourceAuthorization.AuthorizeBoardAsync(db, authorization, run.OrganizationId,
            GrantSubjectKind.AgentInstallation, recipient, WorkItemActions.Read, run.BoardId, ct);
        var rows = new List<object>();
        foreach (var peer in peers)
        {
            var ticket = peer.Execution.WorkItem!;
            if (!board.Allowed && !(await authorization.AuthorizeAsync(run.OrganizationId, GrantSubjectKind.AgentInstallation,
                recipient, WorkItemActions.Read, GrantScopeKind.WorkItem, ticket.Id, ct)).Allowed) continue;
            rows.Add(new { ticket.Identifier, ticket.Title, stage = peer.Execution.CurrentStageKey,
                planned = peer.Planned.Take(8), submitted = peer.Submitted.Take(8),
                overlap = scopes[id].Paths.Intersect(peer.Paths, StringComparer.Ordinal).Take(8) });
            if (rows.Count == 6) break;
        }
        return rows.Count == 0 ? null : new("work.change-scope.v1", "Related work on this target",
            JsonSerializer.Serialize(rows, Json), "application/json");
    }
}
