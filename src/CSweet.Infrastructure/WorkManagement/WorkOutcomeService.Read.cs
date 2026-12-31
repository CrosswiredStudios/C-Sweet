using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed partial class WorkOutcomeService
{
    private async Task<long> VersionAsync(Workstream project, CancellationToken ct) =>
        await Records(project).Where(r => r.Key == CoverageKey).MaxAsync(r => (long?)r.Revision, ct) ?? 0;

    private async Task<Head?> HeaderAsync(Workstream project, long revision, CancellationToken ct)
    {
        if (revision == 0) return null;
        var data = await Records(project).Where(x => x.Key == CoverageKey && x.Revision == revision)
            .Select(x => x.DataJson).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Unknown coverage revision.");
        return Decode<Head>(data);
    }

    private async Task<Dictionary<string, WorkOutcomeRecord>> LatestAsync(Workstream project, string[] keys,
        long version, CancellationToken ct)
    {
        if (version == 0 || keys.Length == 0) return [];
        var records = Records(project);
        return await records.Where(r => keys.Contains(r.Key) && r.Revision <= version &&
            !records.Any(later => later.Key == r.Key && later.Revision > r.Revision && later.Revision <= version))
            .ToDictionaryAsync(r => r.Key, ct);
    }

    public async Task<WorkOutcomePage> ReadAsync(Workstream project, ReadWorkOutcomesRequest request, bool canReadCoverage,
        CancellationToken ct)
    {
        if (request.WorkstreamId != project.Id || request.PageSize is < 1 or > 50 ||
            request.ApprovedRevision is <= 0 || request.CoverageRevision is < 0 || request.Cursor?.Length > 100)
            throw new ArgumentException("Supply a project, valid revisions and a page size from 1 to 50.");
        if (!canReadCoverage && (request.ApprovedRevision.HasValue || request.CoverageRevision.HasValue))
            throw new UnauthorizedAccessException("Only authorized reviewers may inspect retained revisions.");

        var version = canReadCoverage ? await VersionAsync(project, ct) : 0;
        var revision = request.CoverageRevision ?? version;
        var header = await HeaderAsync(project, revision, ct);
        var approved = request.ApprovedRevision ?? (request.CoverageRevision.HasValue ? header?.ApprovedRevision : null);
        var historical = approved.HasValue && approved != project.Revision || revision != version;
        if (approved.HasValue && request.CoverageRevision == null && approved != project.Revision)
        {
            // The most recent coverage accepted no later than this approved change.
            revision = await Records(project).Where(x => x.Key == CoverageKey && x.ApprovedRevision <= approved)
                .MaxAsync(x => (long?)x.Revision, ct) ?? 0;
            header = await HeaderAsync(project, revision, ct);
        }
        if (approved.HasValue && header?.ApprovedRevision > approved)
            throw new ArgumentException("The selected coverage postdates the approved revision.");
        var scope = approved.HasValue && approved != project.Revision
            ? await RetainedAsync(project, approved, ct) ?? throw new KeyNotFoundException("This approved revision was not retained.")
            : Capture(project, await RetainedAsync(project, null, ct), project.Revision);
        var basis = new WorkOutcomeBasis(scope.Revision, revision, scope.Hash);
        var errors = scope.Errors.ToList();
        if (!canReadCoverage) errors.Add("coverage-restricted");
        if (historical) errors.Add("historical-view");

        var rows = canReadCoverage ? scope.Rows : scope.Rows.Where(r => r.RemovedAt is null).ToArray();
        var findings = !historical && canReadCoverage ? OpenFindings(project) : null;
        var count = rows.Length + (findings == null ? 0 : await findings.CountAsync(ct));
        var offset = 0;
        string? stamp = null;
        if (request.Cursor != null || count > request.PageSize)
        {
            stamp = await StampAsync(project, basis, canReadCoverage, count, ct);
            if (request.Cursor != null && (request.Cursor.Split('.') is not [var position, var hash] ||
                !int.TryParse(position, out offset) || offset <= 0 || offset >= count || hash != Digest(new { stamp, offset })))
                throw new DbUpdateConcurrencyException("Outcome inventory changed or invalid cursor. Read from the beginning.");
        }
        var page = rows.Skip(offset).Take(request.PageSize).ToList();
        if (findings != null && page.Count < request.PageSize)
        {
            var available = await findings.OrderBy(f => f.Id).Skip(Math.Max(0, offset - rows.Length)).Take(request.PageSize - page.Count)
                .Select(f => new { f.Id, f.Summary }).ToArrayAsync(ct);
            page.AddRange(available.Select(x => new Requirement($"finding:{x.Id:N}", "finding", x.Summary, 0, FindingId: x.Id)));
        }
        DeliveryAcceptance? accepted = null;
        if (canReadCoverage && !historical && project.Status == WorkstreamStatus.Completed)
        {
            var data = await Records(project).Where(x => x.Key == AcceptanceKey && x.Revision == project.Revision)
                .Select(x => x.DataJson).SingleOrDefaultAsync(ct);
            accepted = TryRead<DeliveryAcceptance>(data);
        }
        var product = accepted == null ? null : await FinalAsync(project, accepted.Final, ct);
        var results = await EvaluateAsync(project, scope, page, revision, header, historical, accepted?.Final, ct, product?.Proofs);
        if (findings != null)
        {
            await ApplyResultDependenciesAsync(project, results, ct);
            await IncludeFindingContributionsAsync(project, results, ct);
        }
        if (!canReadCoverage)
            results = results.Select(x => x with { ChangeProposalId = null, Reasons = ["coverage-restricted"] }).ToArray();
        var next = offset + page.Count;
        var cursor = next < count ? $"{next}.{Digest(new { stamp, offset = next })}" : null;
        return new(project.Id, basis, canReadCoverage ? scope.Proposal : null, results, cursor, errors, historical, count);
    }

    private IQueryable<WorkDeliveryFinding> OpenFindings(Workstream project) =>
        db.Set<WorkDeliveryFinding>().AsNoTracking().Where(f => f.OrganizationId == project.OrganizationId &&
            f.Plan!.OrganizationId == project.OrganizationId && f.Plan.WorkstreamId == project.Id && f.Status == "Open");

    // Project the retained links only on authorized current pages. A contribution is a
    // planning fact. It cannot supply proof, a grant or a finding disposition.
    private async Task IncludeFindingContributionsAsync(Workstream project, WorkRequiredOutcome[] page, CancellationToken ct)
    {
        var requested = page.Where(r => r.FindingId.HasValue).Select(r => r.FindingId!.Value).ToHashSet();
        if (requested.Count == 0) return;
        var links = new Dictionary<Guid,List<(Guid Item, Guid? Session)>>();
        var work = db.CoreWorkTasks.AsNoTracking().Where(t => t.OrganizationId == project.OrganizationId &&
            t.Board!.OrganizationId == project.OrganizationId && t.Board.WorkstreamId == project.Id && t.Board.ArchivedAt == null &&
            t.IsExecutable && t.ArchivedAt == null && t.Status != WorkTaskStatus.Cancelled &&
            t.PlanningSpecificationJson != null && t.PlanningSpecificationJson.Contains(EvidenceWriteScope.Prefix))
            .Select(t => new { t.Id, t.ProposalCoordinationSessionId, t.PlanningSpecificationJson });
        await foreach (var item in work.AsAsyncEnumerable().WithCancellation(ct))
        {
            var scope = WorkEvidenceOwnership.Parse(item.PlanningSpecificationJson!);
            if (scope == null) continue;
            foreach (var id in scope.FindingIds.Intersect(requested))
            {
                if (!links.TryGetValue(id,out var members)) links.Add(id,members = []);
                members.Add((item.Id,item.ProposalCoordinationSessionId));
            }
        }
        for (int i = 0; i < page.Length; i++)
        {
            var row = page[i];
            if (row.FindingId is not Guid id || !links.TryGetValue(id,out var members)) continue;
            page[i] = row with { Coverage = new(row.Key, "Declared contributions to an open finding",
                WorkItemIds: members.Select(x => x.Item).Order().ToArray(),
                ProposalSessionIds: members.Select(x => x.Session).OfType<Guid>().Distinct().Order().ToArray()) };
        }
    }

    private async Task<WorkRequiredOutcome[]> EvaluateAsync(Workstream project, Scope scope, IReadOnlyList<Requirement> rows,
        long revision, Head? header, bool historical, WorkstreamDeliveryCompletion? final, CancellationToken ct, WorkOutcomeProof[]? defaults = null)
    {
        var latest = await LatestAsync(project, rows.Select(r => r.Key).ToArray(), revision, ct);
        if (!historical && defaults is { Length: > 0 } && final != null)
            foreach (var row in rows.Where(x => x.RemovedAt == null && x.FindingId == null && !latest.ContainsKey(x.Key)))
                latest.Add(row.Key, new WorkOutcomeRecord
                {
                    DataJson = Encode(new Binding(new(row.Key, "Independent review of the integrated result",
                        final.ApprovedSource, Proofs: defaults), null, null))
                });
        var links = latest.Values.Select(r => TryRead<Binding>(r.DataJson)?.Coverage).OfType<WorkOutcomeCoverage>().ToArray();
        var facts = await FactsAsync(project, links, ct);
        if (!historical)
        {
            foreach (var execution in facts.Executions.Values.Where(x => x.Status == "Completed" && x.Plan?.Status == "Completed"))
            {
                if (candidates == null)
                {
                    facts.Stale[execution.Id] = "candidate-freshness-unconfirmed";
                    continue;
                }
                try { await candidates.CheckAsync(execution.Plan!, execution, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                // An outage cannot invalidate a recorded acceptance. Let the review worker resume
                // its read on the next pass. New approvals still fail closed when proof is unavailable.
                catch (Exception ex) when (final != null && project.Status == WorkstreamStatus.Completed &&
                    ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or
                    InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException)
                {
                    facts.Stale[execution.Id] = "candidate-or-environment-unconfirmed";
                }
            }
        }
        return rows.Select(r => facts.Evaluate(scope, r, latest.GetValueOrDefault(r.Key),
            header?.Lineage.Where(p => p.Value.Contains(r.Key)).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray() ?? [],
            historical, final)).ToArray();
    }

    private async Task<string> StampAsync(Workstream project, WorkOutcomeBasis basis, bool full, int count, CancellationToken ct)
    {
        var org = project.OrganizationId;
        var id = project.Id;
        var stamp = Digest(new { org, id, project.Revision, project.AccountableManagerOrganizationUserId, basis, full, count });
        if (!full) return stamp;
        // Check inexpensive revision columns, without loading off-page candidates, tasks or decision bodies.
        var plans = await db.WorkDeliveryPlans.Where(p => p.OrganizationId == org && p.WorkstreamId == id)
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.Revision, p.ScopeRevision, p.Status }).ToArrayAsync(ct);
        var decisions = await db.WorkstreamDecisions.Where(d => d.OrganizationId == org && d.WorkstreamId == id)
            .OrderBy(d => d.Id).Select(d => new { d.Id, d.Revision, d.Status, d.SupersededByDecisionId }).ToArrayAsync(ct);
        var issues = await db.WorkIssueCases.Where(x => x.OrganizationId == org && x.WorkstreamId == id)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Revision }).ToArrayAsync(ct);
        var work = await db.CoreWorkTasks.Where(t => t.OrganizationId == org && t.Board!.WorkstreamId == id)
            .OrderBy(t => t.Id).Select(t => new { t.Id, t.Revision, t.Status, t.ArchivedAt }).ToArrayAsync(ct);
        var sources = await db.CoreArtifacts.Where(a => a.OrganizationId == org && a.WorkstreamId == id)
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.AcceptedRevisionId, a.ArchivedAt }).ToArrayAsync(ct);
        var reviews = await Records(project).Where(r => r.Key.StartsWith("$proposal:"))
            .OrderBy(r => r.Key).Select(r => new { r.Key, r.Revision }).ToArrayAsync(ct);
        return Digest(new { stamp, plans, decisions, issues, work, sources, reviews });
    }
}
