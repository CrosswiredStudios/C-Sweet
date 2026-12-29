using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSweet.Application.SourceControl;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static partial class RepositoryBuild
{
    internal static string MissingDeclaration(string path) =>
        $"Add {path} to the repository or propose a different pipeline path.";

    internal const string FailedCommand = "Repository command exited unsuccessfully. ";

    internal static string FailureCode(ProjectBuildAttempt attempt, string path)
    {
        // Only diagnostics emitted by the build service select a repair. Never inspect command output.
        if (string.IsNullOrEmpty(attempt.Declaration))
            return attempt.Diagnostic == MissingDeclaration(path) ? "pipeline-declaration-missing" : "pipeline-declaration-invalid";
        return attempt.Diagnostic switch
        {
            "The selected site directory has no HTML entry point." or
            "The site directory differs from the reviewed binding." or
            "Review the pipeline binding for web output." => "repository-output-failed",
            string detail when detail.StartsWith("Missing output ", StringComparison.Ordinal) => "repository-output-failed",
            string detail when detail.StartsWith(FailedCommand, StringComparison.Ordinal) => "build-command-failed",
            _ => "repository-build-failed"
        };
    }

    private static readonly JsonSerializerOptions Schema = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict
    };

    public static void ValidateBinding(RepositoryExecution binding)
    {
        if (binding.Version != 1 || !WebPreviewBundle.ValidPath(binding.Path) ||
            binding.EnvironmentId.HasValue != binding.Generation.HasValue ||
            binding.EnvironmentId == Guid.Empty || binding.Generation is <= 0)
            throw new ArgumentException("Provide a version 1 declaration path and, for commands, the exact guest and generation.");
    }

    internal static ProjectDeclaration Parse(byte[] json) => RepositoryPipelineRules.Parse(json);

    internal static Dictionary<string, WebPreviewFile> Files(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        if (zip.Entries.Count > WebPreviewBundle.MaximumFiles) throw new InvalidDataException("Too many files.");
        var files = new Dictionary<string, WebPreviewFile>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            var mode = (entry.ExternalAttributes >> 16) & 0xf000;
            if (name.EndsWith('/') && mode is 0 or 0x4000 && WebPreviewBundle.ValidPath(name[..^1])) continue;
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || mode is not (0 or 0x8000) || !WebPreviewBundle.ValidPath(name) ||
                entry.Length > WebPreviewBundle.MaximumFileBytes || (total += entry.Length) > WebPreviewBundle.MaximumTotalBytes ||
                files.ContainsKey(name)) throw new InvalidDataException("Invalid, duplicate or oversized archive entry.");
            using var stream = entry.Open();
            var content = new byte[checked((int)entry.Length)];
            stream.ReadExactly(content);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected archive length.");
            files.Add(name, new(content, name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ?
                "text/html" : "application/octet-stream"));
        }
        return new(files, StringComparer.Ordinal);
    }

    // GitHost hashes ordered path/length/content tuples, independent of ZIP metadata.
    internal static string Manifest(Dictionary<string, WebPreviewFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, file) in files.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"{path}\0{file.Content.Length}\0"));
            hash.AppendData(file.Content);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Git snapshots may encode different timestamps and entry order for the same commit.
    // Every resumed upload must send byte-for-byte identical chunks.
    internal static byte[] TransferArchive(Dictionary<string, WebPreviewFile> files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var (path, file) in files.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(path);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var output = entry.Open();
                output.Write(file.Content);
            }
        }
        return buffer.ToArray();
    }

    internal static SoftwareItem[] Inventory(ProjectDeclaration plan, Dictionary<string, WebPreviewFile> files) =>
        RepositoryPipelineRules.Inventory(plan, files.Keys, path => files.GetValueOrDefault(path)?.Content);

    public static async Task<bool> CanAccessAsync(CSweetDbContext db, Guid org, Guid project, Guid build, CancellationToken ct)
    {
        var attempt = await (from a in db.Set<ProjectBuildAttempt>().AsNoTracking()
            join r in db.Set<PipelineRun>() on a.RunId equals r.Id
            join p in db.Set<ProjectPipeline>() on r.PipelineId equals p.Id
            where a.Id == build && a.Status == "Succeeded" && a.CompletedAt != null &&
                r.BuildId == build && r.Status == "Succeeded" && p.WorkstreamId == project &&
                p.OrganizationId == org && p.Engine == ProjectPipelines.RepositoryEngine
            select a.Declaration).SingleOrDefaultAsync(ct);
        if (attempt == null) return false;
        var items = JsonSerializer.Deserialize<ProjectDeclaration>(attempt, Schema)!.Software;
        return await new SoftwareReviews(db, org, project, DateTimeOffset.UtcNow).CoveredAsync(build, items, ct);
    }

    public static async Task<RepositoryBuildReceipt?> ReleaseAsync(CSweetDbContext db, Guid org, Guid project,
        Guid execution, CancellationToken ct)
    {
        var record = await (from attempt in db.Set<ProjectBuildAttempt>().AsNoTracking()
            join run in db.Set<PipelineRun>() on attempt.RunId equals run.Id
            join pipeline in db.Set<ProjectPipeline>() on run.PipelineId equals pipeline.Id
            where pipeline.OrganizationId == org && pipeline.WorkstreamId == project && run.WorkstreamId == project &&
                pipeline.Status == "Active" && pipeline.ApprovedBy != null && pipeline.Engine == ProjectPipelines.RepositoryEngine &&
                run.RepositoryId == pipeline.RepositoryId && run.Trigger == "Release" && run.TriggerId == execution &&
                run.BuildId == attempt.Id && run.Status == "Succeeded" && attempt.Status == "Succeeded" &&
                attempt.CompletedAt != null && attempt.Retry == run.Retry
            select new { Pipeline = pipeline, attempt.Id, pipeline.RepositoryId, run.CommitSha, pipeline.Revision, attempt.SourceDigest,
                attempt.Receipts, attempt.Declaration }).SingleOrDefaultAsync(ct);
        if (record == null || await PipelineAuthority.ActiveGapAsync(db, record.Pipeline, DateTimeOffset.UtcNow, ct) != null ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, record.RepositoryId, ct))
            return null;
        var declaration = JsonSerializer.Deserialize<ProjectDeclaration>(record.Declaration, Schema)!;
        if (!await new SoftwareReviews(db, org, project, DateTimeOffset.UtcNow).CoveredAsync(record.Id, declaration.Software, ct))
            return null;
        using var receipt = JsonDocument.Parse(record.Receipts);
        var ids = receipt.RootElement.GetProperty("downloads").EnumerateArray()
            .ToDictionary(x => x.GetProperty("key").GetGuid(), x => x.GetProperty("sha").GetString()!);
        if (receipt.RootElement.TryGetProperty("siteDigest", out var site) && site.ValueKind == JsonValueKind.String)
            ids.Add(record.Id, site.GetString()!);
        if (ids.Count == 0 || ids.Count != declaration.Outputs.Length) return null;
        var keys = ids.Keys.ToArray();
        var outputs = await db.Set<PipelineSite>().AsNoTracking().Where(s => keys.Contains(s.BuildId)).ToArrayAsync(ct);
        if (outputs.Length != keys.Length || outputs.Any(o => o.Sha256 != ids[o.BuildId] ||
            Convert.ToHexStringLower(SHA256.HashData(o.Content)) != o.Sha256)) return null;
        return new(record.Id, record.RepositoryId, execution, record.CommitSha, record.Revision,
            record.SourceDigest, ids.Values.ToArray());
    }

    public static async Task AdvanceAsync(CSweetDbContext db, ITrustedSourceControlHostClient host,
        ProjectPipeline p, PipelineRun run, DateTimeOffset now, CancellationToken ct, ComputeBroker? compute = null)
    {
        var binding = ProjectPipelines.Definition(p).Execution ?? throw new InvalidOperationException();
        ValidateBinding(binding);
        if (p.RepositoryId != run.RepositoryId || p.WorkstreamId != run.WorkstreamId || p.Id != run.PipelineId ||
            p.Status != "Active" || p.ApprovedBy == null) throw new UnauthorizedAccessException("Pipeline binding changed.");
        var repository = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection)
            .SingleAsync(r => r.Id == p.RepositoryId && r.OrganizationId == p.OrganizationId, ct);
        var attempt = await db.Set<ProjectBuildAttempt>().AsTracking().SingleOrDefaultAsync(x => x.RunId == run.Id && x.Retry == run.Retry, ct);
        // An Office reconnect can precede an actual free slot. Recheck the retained
        // requirements before fetching source again, including after a missed wake.
        if (run.Diagnostic is PipelineBuildDispatch.LegacyOfficeWait or PipelineAuthority.WaitingForOffice &&
            attempt is { CompletedAt: null, Receipts: "[]", Declaration.Length: > 0 } && attempt.Id == run.BuildId &&
            binding.EnvironmentId == null &&
            JsonSerializer.Deserialize<ProjectDeclaration>(attempt.Declaration, Schema)?.Environment is { TemplateId: { } template } requested &&
            OfficeComputePlacement.IsOfficeTemplate(template) &&
            await db.ComputeTemplates.AnyAsync(t => t.OrganizationId == p.OrganizationId && t.TemplateId == template && t.Enabled, ct) &&
            await OfficeComputePlacement.FindAsync(db, p.OrganizationId, now, ct, template, requested:
                new(requested.Resources.CpuCount, requested.Resources.MemoryMiB, requested.Resources.DiskMiB)) == null)
        {
            PipelineBuildDispatch.WaitForOffice(run, now);
            return;
        }
        var id = attempt?.Id ?? Guid.CreateVersion7();
        var source = await ToolchainTrustedSource.PrepareAsync(host, repository, p.OrganizationId, p.RepositoryId,
            id, run.CommitSha, WebPreviewBundle.MaximumTotalBytes, ct);
        var files = Files(source.Archive);
        var digest = Manifest(files);
        if (digest != source.Sha256 || attempt != null && attempt.SourceDigest != digest)
            throw new InvalidDataException("The immutable input digest changed.");
        if (attempt == null)
        {
            attempt = new ProjectBuildAttempt { Id = id, RunId = run.Id, Retry = run.Retry, CreatedAt = now, SourceDigest = digest };
            db.Add(attempt);
        }
        run.BuildId = id;
        attempt.Revision++;
        try
        {
            if (!files.TryGetValue(binding.Path, out var declaration))
                throw new InvalidDataException(MissingDeclaration(binding.Path));
            var plan = Parse(declaration.Content);
            if (plan.ManagedBuild != null)
            {
                var guests = await RepositoryPipelineReview.GuestsAsync(db, p, ct);
                // A replacement may be queued before the first Office heartbeat after restart.
                if (run.Retry > 0 && plan.ManagedBuild == RepositoryPipelineRules.OfficeNodeStatic &&
                    !guests.Any(g => g.ManagedBuild == plan.ManagedBuild && g.Environment?.TemplateId == plan.Environment?.TemplateId) &&
                    await db.Set<ProjectBuildAttempt>().AnyAsync(a => a.RunId == run.Id && a.Retry == run.Retry - 1 &&
                        a.SourceDigest == digest && a.Diagnostic == ProjectPackageAccess.ApprovalRequired, ct))
                {
                    attempt.Status = "Building";
                    PipelineBuildDispatch.WaitForOffice(run, now);
                    return;
                }
                var check = RepositoryPipelineReview.Validate(files, binding.Path, p.WebRoot!, guests);
                if (!check.Succeeded) throw new InvalidDataException(check.DiagnosticExcerpt);
            }
            var inventory = Inventory(plan, files);
            attempt.Declaration = JsonSerializer.Serialize(plan with { Software = inventory }, Schema);
            var review = new SoftwareReviews(db, p.OrganizationId, p.WorkstreamId, now);
            if (await review.RequireAsync(p.InstallationId, id, inventory, ct) is string reason)
            {
                run.Status = attempt.Status = "WaitingApproval";
                run.Diagnostic = reason[..Math.Min(512, reason.Length)];
                return;
            }
            if (plan.Steps.Length != 0 || plan.ManagedBuild != null)
            {
                run.DueAt = now.AddSeconds(5);
                var output = await RepositoryGuest.ExecuteAsync(db, compute, p, run, attempt, binding, plan, TransferArchive(files), ct);
                if (output == null)
                {
                    if (attempt.Status == "Blocked") attempt.CompletedAt = now;
                    return;
                }
                files = Files(output);
            }
            var site = plan.Outputs.SingleOrDefault(o => o.Kind == "static-site");
            if (p.WebRoot is not (null or ".") && site == null || p.WebRoot == null && site != null)
                throw new InvalidDataException("Review the pipeline binding for web output.");
            if (site != null && p.WebRoot != "." && p.WebRoot != site.Path)
                throw new InvalidDataException("The site directory differs from the reviewed binding.");
            if (await PipelineAuthority.ActiveGapAsync(db, p, DateTimeOffset.UtcNow, ct) != null ||
                !await db.Set<ProjectPipeline>().AnyAsync(x => x.Id == p.Id && x.Status == "Active" && x.ApprovedBy == p.ApprovedBy, ct))
                throw new UnauthorizedAccessException("The pipeline is no longer active.");
            var downloads = new List<object>();
            long downloadSize = 0;
            foreach (var output in plan.Outputs.Where(o => o.Kind == "file"))
            {
                if (!files.TryGetValue(output.Path, out var file)) throw new InvalidDataException("Missing output " + output.Path);
                if ((downloadSize += file.Content.Length) > 67108864) throw new InvalidDataException("Downloads exceed 64 MiB.");
                var key = Guid.CreateVersion7();
                var sha = Convert.ToHexStringLower(SHA256.HashData(file.Content));
                downloads.Add(new { id = output.Id, key, sha, length = file.Content.Length });
                db.Add(new PipelineSite { BuildId = key, Content = file.Content, Sha256 = sha });
            }
            string? siteDigest = null;
            if (site != null)
            {
                var bytes = ProjectPipelines.Package(new WebPreviewBundle(files), site.Path);
                siteDigest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                db.Add(new PipelineSite { BuildId = id, Content = bytes, Sha256 = siteDigest });
                if (run.DeployDevelopment)
                {
                    var env = await db.Set<ProjectEnvironments>().AsTracking().SingleAsync(e =>
                        e.WorkstreamId == p.WorkstreamId && e.OrganizationId == p.OrganizationId, ct);
                    var prior = await db.Set<PipelineRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == env.DevelopmentRunId, ct);
                    if (prior == null || prior.CreatedAt < run.CreatedAt || prior.CreatedAt == run.CreatedAt && prior.Id.CompareTo(run.Id) < 0)
                    { env.DevelopmentRunId = run.Id; env.DevelopmentGeneration++; env.Revision++; }
                }
            }
            if (!await review.CoveredAsync(id, inventory, ct))
                throw new UnauthorizedAccessException("Software permission changed during the build.");
            attempt.Receipts = JsonSerializer.Serialize(new { downloads, siteDigest, guest = attempt.Receipts });
            run.Status = attempt.Status = "Succeeded";
            run.Diagnostic = null;
            attempt.CompletedAt = now;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or JsonException or EndOfStreamException)
        {
            foreach (var file in db.ChangeTracker.Entries<PipelineSite>().Where(e => e.State == EntityState.Added).ToArray())
                file.State = EntityState.Detached;
            run.Status = attempt.Status = "Failed";
            run.Diagnostic = attempt.Diagnostic = error.Message[..Math.Min(512, error.Message.Length)];
            attempt.CompletedAt = now;
        }
    }
}
