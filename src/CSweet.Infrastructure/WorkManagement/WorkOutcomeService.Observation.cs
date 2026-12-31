using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;
using static CSweet.Infrastructure.WorkManagement.WorkDeliveryService;

namespace CSweet.Infrastructure.WorkManagement;

public sealed record WorkOutcomeObservation(long CoverageRevision, int Requirements, int Unverified, int OpenFindings,
    string[] Reasons)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DeliveryAcceptance? Acceptance { get; init; }
    public bool Satisfied => Requirements != 0 && Unverified == 0 && OpenFindings == 0 && Reasons.Length == 0;
    public string Summary => Satisfied ? "All recorded requirements have supporting evidence."
        : "Some project requirements still need verification. Review the project outcomes for details.";
}

public sealed partial class WorkOutcomeService
{
    // A read never grants completion. Only the shared closure validator can return an acceptable result.
    public async Task<WorkOutcomeObservation> ObserveAsync(Workstream project, WorkstreamDeliveryCompletion? final,
        CancellationToken ct)
    {
        var retained = await RetainedAsync(project, null, ct);
        var pending = db.WorkOutcomeRecords.Local.FirstOrDefault(x => x.OrganizationId == project.OrganizationId &&
            x.WorkstreamId == project.Id && x.Key == ScopeKey && x.Revision == project.Revision + 1);
        var scope = pending == null ? Capture(project, retained, project.Revision) : Decode<Scope>(pending.DataJson);
        var version = await VersionAsync(project, ct);
        var header = await HeaderAsync(project, version, ct);
        var reasons = scope.Errors.ToHashSet();
        if (final == null) reasons.Add("missing-final-candidate");
        var open = await OpenFindings(project).CountAsync(ct);
        if (open > 0) reasons.Add("unresolved-finding");
        var target = final == null ? null : await FinalAsync(project, final, ct);
        if (target == null) reasons.Add("missing-final-review");
        var inventory = new List<WorkRequiredOutcome>();
        var missing = 0;
        foreach (var page in scope.Rows.Chunk(50))
        {
            var rows = await EvaluateAsync(project, scope, page, version, header, false, final, ct, target?.Proofs);
            inventory.AddRange(rows);
        }
        var evaluated = inventory.ToArray();
        await ApplyResultDependenciesAsync(project, evaluated, ct);
        foreach (var row in evaluated.Where(x => x.Status == "Unverified"))
        {
            missing++;
            reasons.UnionWith(row.Reasons);
        }
        if (!evaluated.Any(row => row.Status == "Verified")) reasons.Add("no-verified-result");
        if (target is { } current && evaluated.SelectMany(x => x.Evidence).Any(e => e.CandidateDigest != current.Candidate.Digest))
            reasons.Add("different-final-candidate");
        return new(version, scope.Rows.Length, missing, open, reasons.Order(StringComparer.Ordinal).ToArray())
        {
            Acceptance = target is { } product && missing == 0 && reasons.Count == 0
                ? new(final!, new(scope.Revision, version, scope.Hash), scope.Proposal, evaluated, product.Candidate, product.Execution)
                : null
        };
    }
}
