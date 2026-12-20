using System.IO.Compression;
using System.Text.Json;
using CSweet.Api.Auth;
using CSweet.Application.Setup;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

internal static class GameDemoPackage
{
    internal static async Task<bool> CanPlayAsync(CSweetDbContext db, OrganizationUser actor, Workstream project, CancellationToken token)
    {
        var organizationId = project.OrganizationId;
        var workstreamId = project.Id;
        return actor.PermissionLevel >= OrganizationPermissionLevel.Manager || project.AccountableManagerOrganizationUserId == actor.Id ||
            await db.WorkstreamSupervisionAssignments.AnyAsync(x => x.OrganizationId == organizationId &&
                x.WorkstreamId == workstreamId && x.SupervisorOrganizationUserId == actor.Id && x.EndsAt == null, token) ||
            await db.WorkstreamTeamAssignments.AnyAsync(x => x.OrganizationId == organizationId &&
                x.WorkstreamId == workstreamId && x.EndsAt == null &&
                db.TeamMemberships.Any(m => m.OrganizationId == organizationId && m.OrganizationUserId == actor.Id &&
                    m.TeamId == x.TeamId && m.EndedAt == null), token);
    }

    private static async Task<IResult?> CheckAccessAsync(Guid organizationId, Guid workstreamId,
        HttpContext http, CSweetDbContext db, CancellationToken token)
    {
        if (http.User.GetApplicationUserId() is not { } user) return Results.Forbid();
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == user && x.IsActive, token);
        if (actor is null) return Results.Forbid();
        var project = await db.Workstreams.BusinessProjects().AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == workstreamId, token);
        if (project is null) return Results.NotFound();
        return await CanPlayAsync(db, actor, project, token) ? null : Results.Forbid();
    }

    internal static async Task<IResult> ListAsync(Guid organizationId, Guid workstreamId,
        HttpContext http, CSweetDbContext db, CancellationToken token)
    {
        if (await CheckAccessAsync(organizationId, workstreamId, http, db, token) is { } denial) return denial;
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(await ProjectBuildCatalog.ReadAsync(db, organizationId, workstreamId, token));
    }

    internal static async Task<IResult> DownloadAsync(Guid organizationId, Guid workstreamId, Guid buildId,
        HttpContext http, CSweetDbContext db, IAgentArtifactStore store, CancellationToken token)
    {
        if (await CheckAccessAsync(organizationId, workstreamId, http, db, token) is { } denial) return denial;
        var build = await db.DeliveryBuilds.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.WorkstreamId == workstreamId && x.Id == buildId && x.Status == DeliveryBuildStatuses.Succeeded, token);
        if (build is null)
        {
            var record = await (from attempt in db.Set<CSweet.Domain.WorkManagement.ProjectBuildAttempt>()
                join run in db.Set<CSweet.Domain.WorkManagement.PipelineRun>() on attempt.RunId equals run.Id
                join p in db.Set<CSweet.Domain.WorkManagement.ProjectPipeline>() on run.PipelineId equals p.Id
                where attempt.Id == buildId && attempt.Status == "Succeeded" && run.BuildId == buildId &&
                    run.Status == "Succeeded" && run.WorkstreamId == workstreamId && p.OrganizationId == organizationId &&
                    p.WorkstreamId == workstreamId && p.Engine == ProjectPipelines.RepositoryEngine
                select new { p.RepositoryId, attempt.Receipts, attempt.Declaration }).SingleOrDefaultAsync(token);
            if (record == null || !await RepositoryBuild.CanAccessAsync(db, organizationId, workstreamId, buildId, token) ||
                !await ProjectPipelines.RepositoryAllowedAsync(db, organizationId, workstreamId, record.RepositoryId, token))
                return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            if (http.Request.Query["outputs"] == "true")
            {
                using var receipt = JsonDocument.Parse(record.Receipts);
                var files = receipt.RootElement.GetProperty("downloads");
                if (files.GetArrayLength() != 0)
                {
                    var paths = JsonSerializer.Deserialize<ProjectDeclaration>(record.Declaration, JsonSerializerOptions.Web)!
                        .Outputs.Where(o => o.Kind == "file").ToDictionary(o => o.Id, o => o.Path);
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using var buffer = new MemoryStream();
                    using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                    foreach (var file in files.EnumerateArray())
                    {
                        var key = file.GetProperty("key").GetGuid();
                        var data = await db.Set<CSweet.Domain.WorkManagement.PipelineSite>().AsNoTracking()
                            .SingleOrDefaultAsync(x => x.BuildId == key, token);
                        if (data == null || Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data.Content)) !=
                            file.GetProperty("sha").GetString()) return Results.Conflict();
                        var name = file.GetProperty("id").GetString()!;
                        if (http.Request.Query["paths"] == "true" &&
                            (!paths.TryGetValue(name, out name) || !RepositoryPipelineRules.ValidPath(name) || !names.Add(name)))
                            return Results.Conflict();
                        await using var entry = zip.CreateEntry(name).Open();
                        await entry.WriteAsync(data.Content, token);
                    }
                    return Results.File(buffer.ToArray(), "application/zip", $"outputs-{buildId:N}.zip");
                }
            }
            var package = await db.Set<CSweet.Domain.WorkManagement.PipelineSite>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.BuildId == buildId, token);
            if (package == null) return Results.NotFound();
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(package.Content)) != package.Sha256)
                return Results.Conflict();
            http.Response.Headers.ETag = $"\"{package.Sha256}\"";
            return Results.File(package.Content, "application/zip", $"demo-{buildId:N}.zip");
        }
        var site = await db.Set<CSweet.Domain.WorkManagement.PipelineSite>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.BuildId == build.Id, token);
        if (site != null)
        {
            if (!await ProjectPipelines.RepositoryAllowedAsync(db, organizationId, workstreamId, build.RepositoryId, token))
                return Results.Forbid();
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(site.Content)) != site.Sha256)
                return Results.Conflict("The pinned site failed its integrity check.");
            http.Response.Headers.ETag = $"\"{site.Sha256}\"";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(site.Content, "application/zip", $"demo-{build.Id:N}.zip");
        }
        if (http.Request.Query.ContainsKey("preview")) return Results.NotFound();
        var digest = await db.ExecutionWorkloadAssignments.AsNoTracking().Where(x => x.DeliveryBuildId == buildId &&
            x.WorkloadKind == ExecutionWorkloadKind.ToolchainBuild && x.ResultArtifactDigest != null)
            .Select(x => x.ResultArtifactDigest).Distinct().SingleOrDefaultAsync(token);
        if (digest is null) return Results.NotFound();
        try
        {
            var manifest = JsonSerializer.Deserialize<BuildOutputManifestEntry[]>(build.OutputsJson, JsonSerializerOptions.Web) ?? [];
            var binary = http.Request.Query["outputs"] == "true" &&
                manifest.Any(f => f.Size > 0 && ProjectBuildCatalog.IsBinary(f.RelativePath));
            if (binary && (build.CertificationRunId != null ||
                !await ProjectPipelines.RepositoryAllowedAsync(db, organizationId, workstreamId, build.RepositoryId, token)))
                return Results.Forbid();
            await using var archive = await store.OpenReadAsync(digest, token);
            var bundle = await WebPreviewBundle.ReadAsync(archive, manifest, token, requireStaticIndex: !binary);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Stream(async output =>
            {
                await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, true, null, token);
                foreach (var (path, file) in bundle.Files)
                {
                    var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
                    await using var target = await entry.OpenAsync(token);
                    await target.WriteAsync(file.Content, token);
                }
            }, "application/zip", $"demo-{build.Id:N}.zip");
        }
        catch (InvalidDataException) { return Results.Conflict("This build has no verified static game package."); }
        catch (FileNotFoundException) { return Results.NotFound(); }
    }
}
