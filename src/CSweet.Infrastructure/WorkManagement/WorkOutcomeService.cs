using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

/// <summary>Approved project fields are authoritative. Plans and agents cannot delete or rename requirements.</summary>
public sealed partial class WorkOutcomeService(CSweetDbContext db, TimeProvider clock, IOutcomeCandidateCheck? candidates = null)
{
    private const string ScopeKey = "$scope";
    private const string CoverageKey = "$coverage";

    private sealed record Requirement(string Key, string Origin, string Statement, long IntroducedAt,
        long? RemovedAt = null, Guid? ChangeProposalId = null, Guid? FindingId = null);
    private sealed record Scope(long Revision, Guid? Owner, Guid? Proposal, Requirement[] Rows, string[] Errors)
    {
        [System.Text.Json.Serialization.JsonIgnore] public string Hash => Digest(new { Proposal, Rows, Errors });
    }
    private sealed record Binding(WorkOutcomeCoverage Coverage, WorkOutcomePolicy? Policy, Guid? Authority);
    private sealed record Head(long ApprovedRevision, string Digest, string[] Keys, Dictionary<string, string[]> Lineage);

    private IQueryable<WorkOutcomeRecord> Records(Workstream project) => db.WorkOutcomeRecords.AsNoTracking()
        .Where(x => x.OrganizationId == project.OrganizationId && x.WorkstreamId == project.Id);

    private void Append(Workstream project, string key, long revision, Guid? actor, object data) =>
        db.WorkOutcomeRecords.Add(new()
        {
            OrganizationId = project.OrganizationId, WorkstreamId = project.Id, Key = key, Revision = revision,
            ApprovedRevision = key == ScopeKey ? revision : project.Revision,
            CreatedAt = clock.GetUtcNow(), ActorId = actor, DataJson = Encode(data)
        });

    private async Task<Scope?> RetainedAsync(Workstream project, long? approved, CancellationToken ct)
    {
        var json = await Records(project).Where(x => x.Key == ScopeKey && (!approved.HasValue || x.Revision == approved))
            .OrderByDescending(x => x.Revision).Select(x => x.DataJson).FirstOrDefaultAsync(ct);
        return json is null ? null : Decode<Scope>(json);
    }

    private static Scope Capture(Workstream project, Scope? prior, long revision, Guid? change = null)
    {
        var errors = new HashSet<string>();
        var values = new List<(string Kind, string Text)>();
        if (!string.IsNullOrWhiteSpace(project.Outcome)) values.Add(("outcome", project.Outcome.Trim()));
        try
        {
            var criteria = JsonSerializer.Deserialize<string[]>(project.SuccessCriteriaJson ?? "null");
            if (criteria is null) errors.Add("invalid-criteria");
            foreach (var criterion in criteria ?? [])
                if (string.IsNullOrWhiteSpace(criterion)) errors.Add("invalid-criteria");
                else values.Add(("criterion", criterion.Trim()));
        }
        catch (JsonException) { errors.Add("invalid-criteria"); }
        if (values.Count == 0) errors.Add("missing-approved-requirements");

        var previous = prior?.Rows ?? [];
        var byText = previous.Select((row, index) => (row, index)).Where(x => x.row.RemovedAt is null)
            .GroupBy(x => (x.row.Origin, x.row.Statement)).ToDictionary(g => g.Key, g => new Queue<int>(g.Select(x => x.index)));
        var existing = previous.Select(x => new PlanningObligationIdentity(x.Key, x.Statement, [x.Origin])
            { IsCurrent = x.RemovedAt is null }).ToArray();
        var selections = values.OrderBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.Text, StringComparer.Ordinal)
            .Select(x => new PlanningObligationJudgment(x.Text, [x.Kind],
                byText.TryGetValue(x, out var matches) && matches.TryDequeue(out var index) ? index : null)).ToArray();
        // The first projection is deterministic even if only the project's name or lifecycle has changed.
        var rows = PlanningObligationCatalog.Bind(existing, selections,
            $"project:{project.OrganizationId:N}:{project.Id:N}:{(prior is null ? 0 : revision)}:{Digest(selections)}", true);
        var selected = rows.Select(x => x.Key).ToHashSet();
        var result = previous.Select(x => x.RemovedAt is null && !selected.Contains(x.Key)
            ? x with { RemovedAt = revision, ChangeProposalId = change } : x).ToList();
        for (int i = 0; i < rows.Count; i++)
            if (selections[i].ExistingIndex is null)
                result.Add(new(rows[i].Key, selections[i].Sources.Single(), rows[i].Statement,
                    prior is null ? 1 : revision, ChangeProposalId: change));
        return new(revision, project.AccountableManagerOrganizationUserId, project.SourceProposalId, result.ToArray(), errors.ToArray());
    }

    // Called inside the existing approved-change transaction, before the workstream revision increments.
    public async Task RecordScopeChangeAsync(Workstream project, string previousOutcome, string previousCriteria,
        Guid proposal, Guid approver, CancellationToken ct)
    {
        if (previousOutcome == project.Outcome && previousCriteria == project.SuccessCriteriaJson) return;
        var retained = await RetainedAsync(project, null, ct);
        var before = Capture(new Workstream
        {
            Id = project.Id, OrganizationId = project.OrganizationId, SourceProposalId = project.SourceProposalId,
            AccountableManagerOrganizationUserId = project.AccountableManagerOrganizationUserId,
            Outcome = previousOutcome, SuccessCriteriaJson = previousCriteria
        }, retained, project.Revision);
        if (retained?.Revision != before.Revision) Append(project, ScopeKey, before.Revision, null, before);
        var after = Capture(project, before, project.Revision + 1, proposal);
        Append(project, ScopeKey, after.Revision, approver, after);
    }
}
