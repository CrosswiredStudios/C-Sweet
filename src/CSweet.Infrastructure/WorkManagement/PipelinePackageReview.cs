using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public sealed record PipelinePackageReview(string Digest, string[] Commits, ComputeNodePackage[] Packages,
    string? ProviderVersion, Guid? ProviderInstallation, bool ChangeProvider, string? Hold)
{
    public int LockedPackageCount { get; init; }
    public Guid[] RunIds { get; init; } = [];

    internal static IQueryable<DeliveryBuildRecord> Missing(CSweetDbContext db, Guid org) =>
        db.DeliveryBuilds.Where(b => b.OrganizationId == org && b.Status == "Failed" &&
            (b.FailureCode == "npm-approval-required" ||
             (b.FailureCode == "node-toolchain-failed" && b.FailureSummary != null && b.FailureSummary.Contains("ENOTCACHED"))));

    // Recreate the proposal from immutable snapshots. The browser submits only the digest it reviewed.
    public static async Task<PipelinePackageReview?> ReviewAsync(CSweetDbContext db, ITrustedSourceControlHostClient host,
        Guid org, Guid project, Guid user, string? accept, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u =>
            u.OrganizationId == org && u.ApplicationUserId == user && u.EmployeeType == EmployeeType.Human &&
            u.IsActive && u.ArchivedAt == null && u.PermissionLevel == OrganizationPermissionLevel.Owner, ct)
            ?? throw new UnauthorizedAccessException();
        var pipeline = await db.Set<ProjectPipeline>().AsTracking().SingleOrDefaultAsync(p => p.OrganizationId == org &&
            p.WorkstreamId == project && p.Status == "Active" && p.ApprovedBy != null, ct);
        if (pipeline?.Engine != "Recipe") return null;
        var spec = ProjectPipelines.Recipe(pipeline);
        var rows = await (from run in db.Set<PipelineRun>().AsTracking()
            join build in Missing(db, org) on run.BuildId equals build.Id
            // A provider interruption can block dispatch even when the linked build
            // independently finishes with a terminal package failure.
            where run.WorkstreamId == project && run.PipelineId == pipeline.Id &&
                (run.Status == "Failed" || run.Status == "Blocked") &&
                build.WorkstreamId == project && run.RepositoryId == pipeline.RepositoryId && build.RepositoryId == run.RepositoryId &&
                build.SourceRevision == run.CommitSha && build.ProviderInstallationId == spec.ProviderInstallationId &&
                build.ToolchainDefinitionId == spec.ToolchainDefinitionId && build.CertificationRunId == null &&
                db.Set<QualityReservation>().Any(q => q.WorkstreamId == project && q.RunId == run.Id && q.Status == "Queued")
            orderby run.Id select new { Run = run, Build = build }).Take(32).ToListAsync(ct);
        if (rows.Count == 0) return null;
        if (!await db.Workstreams.AnyAsync(w => w.Id == project && w.OrganizationId == org &&
                (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved), ct) ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, pipeline.RepositoryId, ct) ||
            !await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct))
            throw new UnauthorizedAccessException();
        var repository = await db.SourceControlRepositories.AsNoTracking().Include(x => x.Connection)
            .SingleAsync(r => r.Id == pipeline.RepositoryId && r.OrganizationId == org && r.IsPrivate, ct);
        var pins = new HashSet<ComputeNodePackage>();
        foreach (var row in rows.DistinctBy(r => r.Run.CommitSha))
        {
            var source = await ToolchainTrustedSource.PrepareAsync(host, repository, row.Build, 512L * 1024 * 1024, ct);
            pins.UnionWith(BuildPackageRestore.ReadLock(source.Archive).Packages);
            if (pins.Count > 2048) throw new InvalidOperationException("Too many project packages.");
        }
        var policy = await db.ComputeProjectPackages.AsTracking().SingleOrDefaultAsync(p =>
            p.OrganizationId == org && p.WorkstreamId == project, ct);
        var prior = JsonSerializer.Deserialize<ComputeNodePackage[]>(policy?.PinsJson ?? "[]", ComputeProtocol.Json)!;
        var additions = pins.Except(prior).OrderBy(p => p.Url, StringComparer.Ordinal)
            .ThenBy(p => p.Integrity, StringComparer.Ordinal).ToArray();
        var current = await db.ToolchainAdapterDefinitions.AsNoTracking().SingleAsync(x => x.Id == spec.ToolchainDefinitionId, ct);
        var options = await (from d in db.ToolchainAdapterDefinitions.AsNoTracking()
            join e in db.ToolchainInstallationEligibilities on d.Id equals e.ToolchainDefinitionId
            where d.ProviderPackageId == current.ProviderPackageId && d.Key == current.Key && e.OrganizationId == org &&
                e.ExpiresAt > now && e.RevokedAt == null
            orderby e.ProviderInstallationId == spec.ProviderInstallationId descending, d.Id == current.Id descending, e.CertifiedAt descending
            select new { Definition = d, e.ProviderInstallationId }).Take(16).ToListAsync(ct);
        WorkDeliveryBuildSpecification? selected = null;
        string? version = null;
        string? providerGap = null;
        foreach (var option in options)
        {
            var def = option.Definition;
            using var manifest = JsonDocument.Parse(def.DefinitionJson);
            if (!manifest.RootElement.TryGetProperty("dependencyRestore", out var restore) || restore.GetString() != "npm-pinned-v1" ||
                !manifest.RootElement.GetProperty("allowedDependencyRegistryHosts").EnumerateArray()
                    .Any(h => h.GetString() == ComputeNodeDependencies.Registry)) continue;
            var next = spec with { ToolchainDefinitionId = def.Id, ProviderInstallationId = option.ProviderInstallationId };
            if (await PipelineAuthority.ProviderGapAsync(db, org, next, now, ct, pipeline.WebRoot != null) is { } gap)
            {
                providerGap ??= gap;
                continue;
            }
            version = def.ProviderPackageVersion;
            selected = next;
            break;
        }
        var change = selected != null && (selected.ToolchainDefinitionId != spec.ToolchainDefinitionId ||
            selected.ProviderInstallationId != spec.ProviderInstallationId);
        var hold = selected == null ? providerGap ?? "Install and certify a compatible Node provider with approved package restore." :
            prior.Length + additions.Length > 2048 ? "Review the project package limit in Compute." : null;
        if (!change && hold == null)
            hold = await PipelineAuthority.ActiveGapAsync(db, pipeline, now, ct);
        if (change && (await db.Set<QualityReservation>().AnyAsync(q => q.WorkstreamId == project && q.Status == "Reviewing", ct) ||
            await db.Set<PipelineRun>().AnyAsync(r => r.PipelineId == pipeline.Id && (r.Status == "Building" || r.Status == "Queued"), ct) ||
            await db.Set<QualityReservation>().CountAsync(q => q.WorkstreamId == project && q.Status == "Queued", ct) != rows.Count))
            hold = "Finish other builds and reviews before switching the project's provider.";
        var digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            org, project, pipeline.Id, pipeline.Revision, pipeline.Specification, selected, version, policyRevision = policy?.Revision,
            additions, runs = rows.Select(x => new { x.Run.Id, x.Run.Revision, x.Run.BuildId, x.Run.CommitSha })
        })));
        var review = new PipelinePackageReview(digest, rows.Select(x => x.Run.CommitSha).ToArray(), additions,
            version, selected?.ProviderInstallationId, change, hold)
        {
            LockedPackageCount = pins.Count,
            RunIds = rows.Select(x => x.Run.Id).ToArray()
        };
        if (accept == null) return review;
        if (accept != digest || hold != null || selected == null) throw new InvalidOperationException("Refresh package review.");

        if (additions.Length > 0)
        {
            if (policy == null) db.ComputeProjectPackages.Add(policy = new() { OrganizationId = org, WorkstreamId = project });
            policy.ApprovedBy = owner.Id;
            policy.PinsJson = JsonSerializer.Serialize(prior.Concat(additions), ComputeProtocol.Json);
            policy.UpdatedAt = now;
            policy.Revision++;
        }
        if (change)
        {
            // Keep historical configuration and build receipts immutable. The existing
            // reservation reconciler binds each waiting stage to the new active revision.
            var revision = await db.Set<ProjectPipeline>().Where(p => p.WorkstreamId == project).MaxAsync(p => p.Revision, ct);
            pipeline.Status = "Paused";
            await db.SaveChangesAsync(ct);
            var replacement = new ProjectPipeline { Id = Guid.NewGuid(), WorkstreamId = project, OrganizationId = org,
                RepositoryId = pipeline.RepositoryId, InstallationId = pipeline.InstallationId, ActorId = pipeline.ActorId,
                Revision = revision + 1, ApprovedBy = owner.Id, Status = "Active", CreatedAt = now, WebRoot = pipeline.WebRoot,
                Specification = JsonSerializer.Serialize(selected, JsonSerializerOptions.Web) };
            db.Add(replacement);
            foreach (var row in rows)
                db.Add(new PipelineRun { Id = Guid.CreateVersion7(), PipelineId = replacement.Id,
                    WorkstreamId = project, RepositoryId = pipeline.RepositoryId, CommitSha = row.Run.CommitSha,
                    Trigger = row.Run.Trigger, TriggerId = row.Run.TriggerId, DeployDevelopment = row.Run.DeployDevelopment,
                    DueAt = now, CreatedAt = now });
        }
        else foreach (var row in rows)
        {
            var run = row.Run;
            run.Status = "Queued";
            run.Diagnostic = null;
            run.Failures = 0;
            run.BuildId = null;
            run.Revision++;
            run.Retry++;
            run.DueAt = now;
        }
        await PipelineAssessment.InvalidateAsync(db, org, project, null, new { projectId = project, change = "pipeline.run" }, now, ct);
        await db.SaveChangesAsync(ct);
        return review;
    }
}
