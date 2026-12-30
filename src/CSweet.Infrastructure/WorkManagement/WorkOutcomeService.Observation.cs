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
    public bool Satisfied => Requirements != 0 && Unverified == 0 && OpenFindings == 0 && Reasons.Length == 0;
    public string Summary => Satisfied ? "All recorded requirements have supporting evidence."
        : "Some project requirements still need verification. Review the project outcomes for details.";
}

public sealed partial class WorkOutcomeService
{
    // Observation only. Persist the comparison alongside the existing completion event, never grant completion here.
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
        var missing = 0;
        foreach (var page in scope.Rows.Chunk(50))
        {
            var rows = await EvaluateAsync(project, scope, page, version, header, false, final, ct);
            foreach (var row in rows.Where(x => x.Status == "Unverified"))
            {
                missing++;
                reasons.UnionWith(row.Reasons);
            }
        }
        return new(version, scope.Rows.Length, missing, open, reasons.Order(StringComparer.Ordinal).ToArray());
    }
}
