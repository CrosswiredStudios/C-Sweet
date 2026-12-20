using System.Text.Json;
using CSweet.Contracts.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

// Read immutable outputs directly. Playing a task never deploys it or takes a QA reservation.
internal static class ProjectBuildCatalog
{
    internal static async Task<IReadOnlyList<ProjectPlayableBuild>> ReadAsync(CSweetDbContext db,
        Guid org, Guid project, CancellationToken ct, bool availabilityOnly = false, bool latestOnly = false)
    {
        var limit = availabilityOnly || latestOnly ? 1 : 12;
        var now = DateTimeOffset.UtcNow;
        var previews = db.PreviewSessions.AsNoTracking().Where(s => s.OrganizationId == org &&
            s.WorkstreamId == project && s.Status == "Ready" && s.AccessReference != null && s.ExpiresAt > now);
        static string? HostedUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var url) &&
            url.Scheme is "https" or "http" && url.UserInfo.Length == 0 ? url.AbsoluteUri : null;
        var permissions = new Dictionary<Guid, bool>();
        async Task<bool> AllowedAsync(Guid repository)
        {
            if (!permissions.TryGetValue(repository, out var allowed))
                permissions[repository] = allowed = await ProjectPipelines.RepositoryAllowedAsync(db, org, project, repository, ct);
            return allowed;
        }
        var sites = db.Set<PipelineSite>().AsNoTracking();
        var runs = from r in db.Set<PipelineRun>().AsNoTracking()
                   join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
                   where p.OrganizationId == org && p.WorkstreamId == project && r.WorkstreamId == project &&
                       r.RepositoryId == p.RepositoryId && r.Status == "Succeeded" && r.BuildId != null
                   select new { Run = r, p.Engine };
        var repository = from row in runs
                         join a in db.Set<ProjectBuildAttempt>() on row.Run.BuildId equals a.Id
                         where row.Engine == ProjectPipelines.RepositoryEngine && a.RunId == row.Run.Id &&
                             a.Status == "Succeeded" && a.CompletedAt != null
                         let web = sites.Any(s => s.BuildId == a.Id)
                         orderby a.CompletedAt descending, a.Id descending
                         select new { a.Id, row.Run.RepositoryId, row.Run.CommitSha, a.CompletedAt, Web = web,
                             Url = latestOnly ? previews.Where(s => s.BuildId == a.Id).OrderByDescending(s => s.CreatedAt)
                                 .Select(s => s.AccessReference).FirstOrDefault() : null,
                             Declaration = web ? null : a.Declaration, Receipts = web ? null : a.Receipts };

        var builds = new List<ProjectPlayableBuild>();
        // Page past unsuccessful or unusable outputs without imposing a "last N runs" cutoff.
        for (var skip = 0; builds.Count < limit; skip += 16)
        {
            var batch = await repository.Skip(skip).Take(16).ToListAsync(ct);
            foreach (var item in batch)
            {
                try
                {
                    if (!await AllowedAsync(item.RepositoryId)) continue;
                    var binary = item.Web ? null : await BinaryAsync(db, item.Declaration!, item.Receipts!, ct);
                    if ((!item.Web && binary == null) ||
                        !await RepositoryBuild.CanAccessAsync(db, org, project, item.Id, ct)) continue;
                    builds.Add(new(item.Id, item.CommitSha, item.CompletedAt!.Value,
                        item.Web ? "Web" : "Binary", "Unknown", HostedUrl(item.Url), binary));
                    if (builds.Count == limit) break;
                }
                catch (JsonException) { /* A malformed historical receipt cannot be played. */ }
            }
            if (batch.Count < 16) break;
        }

        if (availabilityOnly && builds.Count != 0) return builds;

        // Recipe builds may have a pinned site, time-limited preview or ingested binary.
        var delivery = from b in db.DeliveryBuilds.AsNoTracking()
                       where b.OrganizationId == org && b.WorkstreamId == project && b.CertificationRunId == null &&
                           b.Status == DeliveryBuildStatuses.Succeeded
                       let web = sites.Any(s => s.BuildId == b.Id)
                       let url = previews.Where(s => s.BuildId == b.Id).OrderByDescending(s => s.CreatedAt)
                           .Select(s => s.AccessReference).FirstOrDefault()
                       let stored = db.ExecutionWorkloadAssignments.Any(a => a.DeliveryBuildId == b.Id &&
                           a.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild && a.ResultArtifactDigest != null)
                       where web || url != null || stored
                       orderby b.UpdatedAt descending, b.Id descending
                       select new { b.Id, b.RepositoryId, b.SourceRevision, b.UpdatedAt, Web = web, Url = url,
                           Outputs = !web && stored ? b.OutputsJson : null };
        var repositoryCount = builds.Count;
        for (var skip = 0; builds.Count - repositoryCount < limit; skip += 16)
        {
            var batch = await delivery.Skip(skip).Take(16).ToListAsync(ct);
            foreach (var item in batch)
            {
                var hosted = HostedUrl(item.Url);
                if (item.Web && await AllowedAsync(item.RepositoryId))
                    builds.Add(new(item.Id, item.SourceRevision, item.UpdatedAt, "Web", "Unknown", latestOnly ? hosted : null));
                else if (hosted != null)
                    builds.Add(new(item.Id, item.SourceRevision, item.UpdatedAt, "Url", "Unknown", hosted));
                else if (item.Outputs != null && await AllowedAsync(item.RepositoryId))
                {
                    try
                    {
                        var files = JsonSerializer.Deserialize<BuildOutputManifestEntry[]>(item.Outputs, JsonSerializerOptions.Web);
                        if (files?.FirstOrDefault(f => f is { Size: > 0 } && IsBinary(f.RelativePath)) is { } binary)
                            builds.Add(new(item.Id, item.SourceRevision, item.UpdatedAt, "Binary", "Unknown", FileName: binary.RelativePath));
                    }
                    catch (JsonException) { /* Skip malformed historical manifests. */ }
                }
                if (builds.Count - repositoryCount == limit) break;
            }
            if (batch.Count < 16) break;
        }

        var latest = builds.OrderByDescending(b => b.BuiltAt).ThenByDescending(b => b.BuildId).Take(limit).ToArray();
        if (availabilityOnly || latest.Length == 0) return latest;
        var ids = latest.Select(b => b.BuildId).ToArray();
        var reviews = await (from row in runs
            join q in db.Set<QualityReservation>() on row.Run.Id equals q.RunId
            join s in db.WorkStageExecutions on q.StageId equals s.Id
            where ids.Contains(row.Run.BuildId!.Value) && q.WorkstreamId == project && q.Digest == row.Run.CommitSha
            orderby q.CreatedAt descending, q.Id descending
            select new { BuildId = row.Run.BuildId!.Value, q.Status, Stage = s.Status, s.LastOutcomeCode }).ToListAsync(ct);
        return latest.Select(b => b with
        {
            QaStatus = reviews.FirstOrDefault(r => r.BuildId == b.BuildId) switch
            {
                { Status: "Reviewing" } => "Reviewing",
                { Status: "Queued" } => "Queued",
                { Status: "Released", Stage: WorkStageExecutionStatus.Completed, LastOutcomeCode: "passed" } => "Passed",
                { Status: "Released", LastOutcomeCode: "failed" } => "Failed",
                _ => "Unknown"
            }
        }).ToArray();
    }

    // A file receipt alone can also be a report, screenshot, log or arbitrary archive.
    internal static bool IsBinary(string path) =>
        RepositoryPipelineRules.ValidPath(path) && Path.GetExtension(path).ToLowerInvariant() is
            ".exe" or ".msi" or ".msix" or ".apk" or ".aab" or ".ipa" or ".dmg" or ".pkg" or ".appimage"
            or ".deb" or ".rpm" or ".jar" or ".x86_64" or ".bin";

    private sealed record Download(string Id, Guid Key, string Sha, int Length);
    private sealed record Receipt(Download[] Downloads);

    private static async Task<string?> BinaryAsync(CSweetDbContext db, string declaration, string receipts, CancellationToken ct)
    {
        var plan = JsonSerializer.Deserialize<ProjectDeclaration>(declaration, JsonSerializerOptions.Web);
        var binary = plan?.Outputs?.FirstOrDefault(o => o is { Kind: "file" } && IsBinary(o.Path));
        if (binary == null) return null;
        var files = JsonSerializer.Deserialize<Receipt>(receipts, JsonSerializerOptions.Web)?.Downloads;
        if (files == null || !files.Any(f => f.Id == binary.Id && f.Length > 0)) return null;
        var keys = files.Select(f => f.Key).ToArray();
        var stored = await db.Set<PipelineSite>().Where(s => keys.Contains(s.BuildId))
            .Select(s => new { s.BuildId, s.Sha256 }).ToDictionaryAsync(s => s.BuildId, s => s.Sha256, ct);
        return files.All(f => stored.TryGetValue(f.Key, out var sha) && sha == f.Sha) ? binary.Path : null;
    }
}
