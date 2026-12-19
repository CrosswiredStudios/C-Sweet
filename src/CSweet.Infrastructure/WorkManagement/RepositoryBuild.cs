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

public static class RepositoryBuild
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

    internal static ProjectDeclaration Parse(byte[] json)
    {
        if (json.Length is 0 or > 262144) throw new InvalidDataException("Pipeline declaration exceeds 256 KiB or is empty.");
        var plan = JsonSerializer.Deserialize<ProjectDeclaration>(json, Schema);
        if (plan is not { Version: 1, Steps.Length: <= 32, Outputs.Length: <= 16, Software.Length: <= 2048 } ||
            plan.Steps.Length + plan.Outputs.Length == 0)
            throw new InvalidDataException("Expected pipeline version 1 with steps and outputs arrays.");
        if (plan.Environment is { } env && (string.IsNullOrWhiteSpace(env.Os) || string.IsNullOrWhiteSpace(env.Architecture)
            || env.LifetimeSeconds is <= 0 or > 86400 || env.TemplateId != null && !CSweet.Domain.Compute.ComputeSpecification.Identifier(env.TemplateId)
            || env.Resources is not { CpuCount: > 0 and <= 256, MemoryMiB: > 0 and <= 1048576, DiskMiB: > 0 and <= 4194304 }))
            throw new InvalidDataException("Invalid environment description.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool ValidId(string? id) => id is { Length: > 0 and <= 64 } &&
            id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && ids.Add(id);
        foreach (var step in plan.Steps)
            if (step == null || !ValidId(step.Id) || step.Argv is not { Length: > 0 and <= 64 } ||
                step.Argv.Any(a => a == null || a.Length > 4096 || a.Contains((char)0)) ||
                string.IsNullOrWhiteSpace(step.Argv[0]) || step.TimeoutSeconds is <= 0 or > 30)
                throw new InvalidDataException("Invalid step id, argv or timeout.");
        foreach (var output in plan.Outputs)
            if (output == null || !ValidId(output.Id) || output.Kind is not ("static-site" or "file") ||
                !WebPreviewBundle.ValidPath(output.Path) && !(output.Kind == "static-site" && output.Path == "."))
                throw new InvalidDataException("Invalid output id, kind or path.");
        if (plan.Outputs.Count(o => o.Kind == "static-site") > 1)
            throw new InvalidDataException("Choose a single QA site.");
        foreach (var item in plan.Software) SoftwareReviews.Identity(item);
        return plan;
    }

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

    internal static SoftwareItem[] Inventory(ProjectDeclaration plan, Dictionary<string, WebPreviewFile> files)
    {
        var inventory = plan.Software.ToList();
        foreach (var item in plan.Software)
        {
            if (!item.Source.StartsWith("repo:", StringComparison.Ordinal)) continue;
            var path = item.Source[5..];
            if (!files.TryGetValue(path, out var input) ||
                !string.Equals(Convert.ToHexStringLower(SHA256.HashData(input.Content)), item.Integrity, StringComparison.Ordinal))
                throw new InvalidDataException("Repository software input missing or changed. Review " + path);
        }
        foreach (var step in plan.Steps)
        {
            var name = step.Argv[0];
            if (!plan.Software.Any(x => x.Kind == "tool" && (x.Name == name || x.Source == "guest:" + name)))
                throw new InvalidDataException($"Declare {name} with its exact software identity before running {step.Id}.");
        }
        foreach (var (path, file) in files.Where(x => x.Key == "package-lock.json" || x.Key.EndsWith("/package-lock.json", StringComparison.Ordinal)))
        {
            if (file.Content.Length > 4194304) throw new InvalidDataException("Lockfile exceeds 4 MiB.");
            using var doc = JsonDocument.Parse(file.Content, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (!doc.RootElement.TryGetProperty("packages", out var packages) || packages.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Resolve package versions and integrity before approval.");
            foreach (var entry in packages.EnumerateObject())
            {
                if (entry.Name == "" || !entry.Name.Contains("node_modules/", StringComparison.Ordinal)) continue;
                var package = entry.Value;
                if (!package.TryGetProperty("version", out var version) || !package.TryGetProperty("resolved", out var source)
                    || !package.TryGetProperty("integrity", out var integrity))
                    throw new InvalidDataException("Unresolved dependency in " + path);
                var name = entry.Name[(entry.Name.LastIndexOf("node_modules/", StringComparison.Ordinal) + 13)..];
                inventory.Add(new("library", name, version.GetString()!, source.GetString()!, integrity.GetString()!,
                    "Project build", path + " / " + entry.Name));
                if (inventory.Count > 2048) throw new InvalidDataException("Software inventory exceeds 2048 items.");
            }
        }
        return inventory.DistinctBy(SoftwareReviews.Identity).ToArray();
    }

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
            var inventory = Inventory(plan, files);
            attempt.Declaration = JsonSerializer.Serialize(plan with { Software = inventory }, Schema);
            var review = new SoftwareReviews(db, p.OrganizationId, p.WorkstreamId, now);
            if (await review.RequireAsync(p.InstallationId, id, inventory, ct) is string reason)
            {
                run.Status = attempt.Status = "WaitingApproval";
                run.Diagnostic = reason[..Math.Min(512, reason.Length)];
                return;
            }
            if (plan.Steps.Length != 0)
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
