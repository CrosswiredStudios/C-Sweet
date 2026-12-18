using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using CSweet.Infrastructure.Packages;

namespace CSweet.Infrastructure.Setup;

// The guest supplies an opaque content key. URLs come only from the trusted exact source.
internal sealed class BuildPackageRestore(Guid buildId, Func<ComputeNodePackage, CancellationToken, Task<bool>> authorized,
    VerifiedPackageService packages)
{
    internal sealed class AuthorizationInterruptedException : Exception;
    private ComputeNodeDependencies? manifest;
    private IReadOnlyDictionary<string, ComputeNodePackage>? requests;
    private readonly Dictionary<string, byte[]> received = [];
    private long total;
    private readonly SemaphoreSlim gate = new(1,1);

    internal static string Inventory(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        var pins = new HashSet<ComputeNodePackage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries.Where(e => e.FullName == "package-lock.json" ||
            e.FullName.EndsWith("/package-lock.json", StringComparison.Ordinal)))
        {
            if (!seen.Add(entry.FullName) || seen.Count > 32) throw new InvalidDataException("Invalid lockfile set.");
            var packages = ReadPins(entry).Packages;
            pins.UnionWith(packages);
            if (pins.Count > ComputeNodeDependencies.MaximumPackages) throw new InvalidDataException("Too many packages.");
        }
        return JsonSerializer.Serialize(pins.OrderBy(p => p.Url, StringComparer.Ordinal)
            .ThenBy(p => p.Integrity, StringComparer.Ordinal), ComputeProtocol.Json);
    }

    internal static ComputeNodeDependencies ReadLock(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        return ReadPins(zip.Entries.Single(e => e.FullName == "package-lock.json")).Validate();
    }

    private static ComputeNodeDependencies ReadPins(ZipArchiveEntry entry)
    {
        if (entry.Length is <= 0 or > 4194304) throw new InvalidDataException("A lockfile up to 4 MiB is required.");
        using var file = entry.Open();
        var bytes = new byte[checked((int)entry.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Unexpected lockfile length.");
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var packages = new HashSet<ComputeNodePackage>();
        foreach (var item in doc.RootElement.GetProperty("packages").EnumerateObject())
        {
            if (item.Name == "") continue;
            var url = item.Value.GetProperty("resolved").GetString();
            var integrity = item.Value.GetProperty("integrity").GetString();
            if (url == null || integrity == null || !url.StartsWith("https://registry.npmjs.org/", StringComparison.Ordinal)
                || !url.Contains("/-/", StringComparison.Ordinal) || url.Contains('\\') || url.Contains("..", StringComparison.Ordinal)
                || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.AbsoluteUri != url)
                throw new InvalidDataException("Only locked public npm registry tarballs can be approved.");
            packages.Add(new(url, integrity));
            if (packages.Count > ComputeNodeDependencies.MaximumPackages) throw new InvalidDataException("Too many packages.");
        }
        var manifest = new ComputeNodeDependencies(Convert.ToHexStringLower(SHA256.HashData(bytes)),
            packages.OrderBy(p => p.Url,StringComparer.Ordinal).ToArray());
        return packages.Count == 0 ? manifest : manifest.Validate();
    }

    internal static string Key(Guid build, string digest, ComputeNodePackage pin) =>
        $"csweet-npm://build/{build:N}/{digest}/{ComputeNodeDependencies.FileName(pin)[..^4]}";

    internal async Task<byte[]?> GetAsync(string key, byte[] source, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (requests == null)
            {
                manifest = ReadLock(source);
                requests = manifest.Packages.ToDictionary(p => Key(buildId, manifest.LockfileSha256, p));
            }
            if (!requests.TryGetValue(key, out var pin)) throw new UnauthorizedAccessException("Unknown package key.");
            if (received.TryGetValue(key, out var bytes)) return await authorized(pin, ct) ? bytes : null;
            bytes = await packages.FetchAsync(manifest!, pin, ComputeNodeDependencies.MaximumTotalBytes - total,
                token => authorized(pin, token), ct);
            if (bytes == null) return null;
            total += bytes.Length;
            received.Add(key, bytes);
            return bytes;
        }
        finally { gate.Release(); }
    }

    internal static async Task<bool> AuthorizedAsync(CSweetDbContext db, DeliveryBuildRecord build,
        Guid runtime, string image, ComputeNodePackage pin, CancellationToken ct)
    {
        // Only a missing pin on an otherwise valid build can request owner approval.
        if (!await HasBuildAccessAsync(db, build, runtime, image, ct))
            throw new AuthorizationInterruptedException();
        var artifact = await db.ExecutionWorkloadAssignments.AsNoTracking()
            .Where(x => x.AgentRuntimeInstanceId == runtime && x.DeliveryBuildId == build.Id &&
                x.Status == Domain.Setup.ExecutionAssignmentStatus.Running && x.GuestImageDigest == image)
            .Select(x => x.ArtifactDigest).SingleOrDefaultAsync(ct);
        if (artifact == null) throw new AuthorizationInterruptedException();
        if (await Compute.ComputeSoftware.LegacyAsync(db, build, image, artifact, DateTimeOffset.UtcNow, true, ct,
            [Compute.ComputeSoftware.Package(pin)]) != null)
        {
            await db.SaveChangesAsync(ct);
            return false;
        }
        var grants = await db.ComputeProjectPackages.AsNoTracking()
            .Where(p => p.OrganizationId == build.OrganizationId && p.WorkstreamId == build.WorkstreamId)
            .Select(p => p.PinsJson).SingleOrDefaultAsync(ct);
        return grants != null && JsonSerializer.Deserialize<ComputeNodePackage[]>(grants, ComputeProtocol.Json)!.Contains(pin);
    }

    private static async Task<bool> HasBuildAccessAsync(CSweetDbContext db, DeliveryBuildRecord build,
        Guid runtime, string image, CancellationToken ct)
    {
        var org = build.OrganizationId;
        var project = build.WorkstreamId;
        var now = DateTimeOffset.UtcNow;
        if (!await db.DeliveryBuilds.AnyAsync(b => b.Id == build.Id && b.OrganizationId == org && b.WorkstreamId == project &&
            b.SourceRevision == build.SourceRevision && b.RepositoryId == build.RepositoryId &&
            b.ProviderInstallationId == build.ProviderInstallationId && b.ToolchainDefinitionId == build.ToolchainDefinitionId &&
            b.CertificationRunId == null && b.CancelRequestedAt == null && b.ClaimId != null &&
            (b.Status == "Claimed" || b.Status == "Running") && b.LeaseExpiresAt > now &&
            db.ExecutionWorkloadAssignments.Any(a => a.DeliveryBuildId == b.Id && a.AgentRuntimeInstanceId == runtime &&
                a.Status == CSweet.Domain.Setup.ExecutionAssignmentStatus.Running), ct)) return false;
        var pipeline = await (from p in db.Set<ProjectPipeline>().AsNoTracking()
            join r in db.Set<PipelineRun>() on p.Id equals r.PipelineId
            where r.BuildId == build.Id && r.Status == "Building" && r.CommitSha == build.SourceRevision &&
                p.OrganizationId == org && p.WorkstreamId == project && p.RepositoryId == build.RepositoryId &&
                p.Status == "Active" && p.ApprovedBy != null && p.InstallationId == build.RequestedByInstallationId
            select p).FirstOrDefaultAsync(ct);
        if (pipeline == null || !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, build.RepositoryId, ct) ||
            !await ProjectPipelines.GrantedAsync(db, pipeline.InstallationId, org,
                CSweet.WorkManagement.Contracts.DeliveryEvidenceCapabilityNames.BuildRequestV2, ct) ||
            !await db.SourceControlRepositories.AnyAsync(r => r.Id == build.RepositoryId && r.OrganizationId == org &&
                r.IsPrivate && r.ArchivedAt == null && r.Status == CSweet.Domain.Setup.SourceControlRepositoryStatus.Ready &&
                r.Connection != null && r.Connection.Status == CSweet.Domain.Setup.SourceControlConnectionStatus.Connected, ct) ||
            await PipelineAuthority.ActiveGapAsync(db, pipeline, now, ct) != null) return false;
        var spec = ProjectPipelines.Definition(pipeline).Build;
        return spec.ToolchainDefinitionId == build.ToolchainDefinitionId && spec.ProviderInstallationId == build.ProviderInstallationId &&
            spec.RecipeKey == build.RecipeKey && spec.TargetKey == build.TargetKey &&
            await db.ToolchainInstallationEligibilities.AnyAsync(e => e.OrganizationId == org &&
                e.ToolchainDefinitionId == build.ToolchainDefinitionId && e.ProviderInstallationId == build.ProviderInstallationId &&
                e.EnvironmentImageDigest == image && e.RevokedAt == null && e.ExpiresAt > now, ct);
    }
}
