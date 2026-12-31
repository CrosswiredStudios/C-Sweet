using System.Text.Json;
using System.Text.RegularExpressions;
using CSweet.Contracts.Communications;
using CSweet.Domain.Core;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Communications;

public sealed partial class ExecutiveDecisionService
{
    // Keep authored text and evidence immutable. The owner gets links to verified versions only.
    private async Task<Dictionary<Guid, IReadOnlyList<DecisionDocumentResponse>>> DecisionDocumentsAsync(
        Guid org, Guid? viewer, ICollection<WorkstreamDecisionRecord> sources, CancellationToken token)
    {
        Dictionary<Guid, IReadOnlyList<DecisionDocumentResponse>> result = [];
        if (sources.Count == 0 || !viewer.HasValue || !await db.CoreOrganizationUsers.AsNoTracking().AnyAsync(u =>
            u.Id == viewer && u.OrganizationId == org && u.IsActive && u.EmployeeType == EmployeeType.Human &&
            u.PermissionLevel == OrganizationPermissionLevel.Owner, token)) return result;

        var requests = sources.Where(x => x.Status == DecisionStatuses.Pending).Select(source => new
        {
            source.Id, source.WorkstreamId,
            References = (JsonSerializer.Deserialize<EvidenceReference[]>(source.EvidenceJson, JsonOptions) ?? [])
                .Where(e => e is { Kind: "artifact", RevisionId: not null }).ToArray(),
            // Older cards sometimes identified a source solely by its content digest.
            Hashes = Regex.Matches(source.Summary, @"\b[0-9a-fA-F]{64}\b").Select(m => m.Value.ToLowerInvariant()).Distinct().Take(8).ToArray()
        }).ToArray();
        var revisions = requests.SelectMany(x => x.References).Select(x => x.RevisionId!.Value).Distinct().ToArray();
        var hashes = requests.SelectMany(x => x.Hashes).Distinct().ToArray();
        if (revisions.Length == 0 && hashes.Length == 0) return result;
        var projects = requests.Select(x => x.WorkstreamId).Distinct().ToArray();
        // A document accepted before a project was created may still belong to the original
        // conversation. Only an exact evidence reference can connect it to this project.
        var gates = hashes.Length == 0 ? [] : await db.WorkstreamGates.AsNoTracking()
            .Where(g => g.OrganizationId == org && projects.Contains(g.WorkstreamId) && g.Status == WorkstreamGateStatuses.Approved)
            .Select(g => new { g.WorkstreamId, g.EvidenceJson }).ToArrayAsync(token);
        var approved = gates.SelectMany(g => (JsonSerializer.Deserialize<EvidenceReference[]>(g.EvidenceJson, JsonOptions) ?? [])
            .Where(e => e is { Kind: "artifact", RevisionId: not null, Digest: not null })
            .Select(e => (g.WorkstreamId, e.ResourceId, e.RevisionId, e.Digest))).ToHashSet();
        var rows = await (from file in db.CoreArtifacts.AsNoTracking()
            join version in db.ArtifactRevisions.AsNoTracking() on file.Id equals version.ArtifactId
            where file.OrganizationId == org && version.OrganizationId == org && file.ArchivedAt == null &&
                (!file.WorkstreamId.HasValue || projects.Contains(file.WorkstreamId.Value)) &&
                (revisions.Contains(version.Id) || hashes.Contains(version.ContentSha256))
            select new { file.WorkstreamId, file.Title, file.AcceptedRevisionId, version.Id, version.ArtifactId,
                version.Number, version.Status, version.ContentSha256 }).ToArrayAsync(token);
        foreach (var request in requests)
        {
            var candidates = rows.Where(x => x.WorkstreamId == request.WorkstreamId || !x.WorkstreamId.HasValue).ToArray();
            var exact = candidates.Where(x => request.References.Any(e => e.ResourceId == x.ArtifactId && e.RevisionId == x.Id &&
                (e.Digest is null || string.Equals(e.Digest, x.ContentSha256, StringComparison.OrdinalIgnoreCase))));
            var legacy = candidates.Where(x => request.Hashes.Contains(x.ContentSha256) &&
                (x.WorkstreamId == request.WorkstreamId || approved.Contains((request.WorkstreamId, x.ArtifactId, x.Id, x.ContentSha256))))
                .GroupBy(x => x.ContentSha256)
                .Where(g => g.Count() == 1).Select(g => g.Single());
            result[request.Id] = legacy.Concat(exact).DistinctBy(x => x.Id)
                .Select(x => new DecisionDocumentResponse(x.ArtifactId, x.Id, x.Title, x.Number,
                    x.Status == ArtifactRevisionStatus.Accepted && x.AcceptedRevisionId != x.Id ? "Superseded" : x.Status.ToString())).ToArray();
        }
        return result;
    }
}
