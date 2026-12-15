using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CSweet.Infrastructure.Setup;

// The guest supplies an opaque content key. URLs come only from the trusted exact source.
internal sealed class BuildPackageRestore(Guid buildId, Func<ComputeNodePackage, CancellationToken, Task<bool>> authorized,
    Func<Uri, CancellationToken, Task<byte[]>> download, IMemoryCache? cache = null)
{
    // Only immutable public registry bytes are shared. Authority and private lockfiles
    // belong to one workload and must never be cached across sessions.
    internal static readonly MemoryCache Verified = new(new MemoryCacheOptions { SizeLimit = 256L * 1024 * 1024 });
    private IReadOnlyDictionary<string, ComputeNodePackage>? requests;
    private readonly Dictionary<string, byte[]> received = [];
    private long total;
    private readonly SemaphoreSlim gate = new(1,1);

    internal static ComputeNodeDependencies ReadLock(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        var entry = zip.Entries.Single(e => e.FullName == "package-lock.json");
        if (entry.Length is <= 0 or > 4194304) throw new InvalidDataException("A lockfile up to 4 MiB is required.");
        using var file = entry.Open();
        var bytes = new byte[checked((int)entry.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Unexpected lockfile length.");
        using var doc = JsonDocument.Parse(bytes);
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
        if (packages.Count == 0) throw new InvalidDataException("No pinned dependencies found.");
        return new ComputeNodeDependencies(Convert.ToHexStringLower(SHA256.HashData(bytes)),
            packages.OrderBy(p => p.Url,StringComparer.Ordinal).ToArray()).Validate();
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
                var manifest = ReadLock(source);
                requests = manifest.Packages.ToDictionary(p => Key(buildId, manifest.LockfileSha256, p));
            }
            if (!requests.TryGetValue(key, out var pin)) throw new UnauthorizedAccessException("Unknown package key.");
            if (!await authorized(pin, ct)) return null;
            if (received.TryGetValue(key, out var bytes)) return bytes;
            bytes = cache?.Get<byte[]>(pin) ?? await download(new Uri(pin.Url), ct);
            if (bytes.Length is 0 or > ComputeNodeDependencies.MaximumPackageBytes ||
                total + bytes.Length > ComputeNodeDependencies.MaximumTotalBytes ||
                !CryptographicOperations.FixedTimeEquals(SHA512.HashData(bytes), Convert.FromBase64String(pin.Integrity[7..])))
                throw new InvalidDataException("Package size or integrity mismatch.");
            if (!await authorized(pin, ct)) return null;
            cache?.Set(pin, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length).SetSlidingExpiration(TimeSpan.FromMinutes(30)));
            total += bytes.Length;
            received.Add(key, bytes);
            return bytes;
        }
        finally { gate.Release(); }
    }

    internal static async Task<bool> AuthorizedAsync(CSweetDbContext db, DeliveryBuildRecord build,
        Guid runtime, string image, ComputeNodePackage pin, CancellationToken ct)
    {
        var org = build.OrganizationId;
        var project = build.WorkstreamId;
        var now = DateTimeOffset.UtcNow;
        var grants = await db.ComputeProjectPackages.AsNoTracking()
            .Where(p => p.OrganizationId == org && p.WorkstreamId == project).Select(p => p.PinsJson).SingleOrDefaultAsync(ct);
        if (grants == null || !JsonSerializer.Deserialize<ComputeNodePackage[]>(grants, ComputeProtocol.Json)!.Contains(pin)) return false;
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
