using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Application.SourceControl;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class RepositoryPipelineReview
{
    // Offer only registered software from this organization's image, never a ticket's claimed inventory.
    // Bounded discovery cannot grant access. Admission, software reviews and guest checks still run.
    internal static async Task<PipelineGuest[]> GuestsAsync(CSweetDbContext db, ProjectPipeline pipeline, CancellationToken ct)
    {
        var binding = ProjectPipelines.Definition(pipeline).Execution!;
        var org = pipeline.OrganizationId;
        var bound = binding.EnvironmentId.HasValue;
        var templates = bound
            ? await db.ComputeOperations.AsNoTracking().Where(o => o.OrganizationId == org &&
                o.InstallationId == pipeline.InstallationId && o.EnvironmentId == binding.EnvironmentId &&
                o.Action == InfrastructureActions.Provision && o.Status == "Completed")
                .OrderByDescending(o => o.Generation).Select(o => o.TemplateJson).Take(1).ToArrayAsync(ct)
            : await db.ComputeTemplates.AsNoTracking().Where(t => t.OrganizationId == org && t.Enabled)
                .OrderBy(t => t.TemplateId).Select(t => t.TemplateJson).Take(8).ToArrayAsync(ct);
        var guests = new List<PipelineGuest>();
        foreach (var json in templates)
        {
            if (json == null || JsonSerializer.Deserialize<ComputeTemplate>(json, ComputeProtocol.Json) is not
                { Enabled: true, OperatingSystem: "linux" } template) continue;
            if (!bound && await OfficeComputePlacement.OffersNodeBuildAsync(db, org, template, ct))
                guests.Add(new(new ProjectEnvironment("linux", template.Architecture, new(2, 2048, 20480))
                    { TemplateId = template.Id }, []) { ManagedBuild = RepositoryPipelineRules.OfficeNodeStatic });
            var inventory = await ComputeSoftware.InventoryAsync(db, org, template.ImageDigest, ct);
            if (inventory == null) continue;
            var environment = bound ? null : new ProjectEnvironment("linux", template.Architecture, new(1, 1024, 4096))
                { TemplateId = template.Id };
            guests.Add(new(environment, inventory.Where(i => i.Source.StartsWith("guest:/", StringComparison.Ordinal))
                .OrderByDescending(i => i.Kind == "tool").Take(32).ToArray()));
        }
        return guests.ToArray();
    }

    // Use the same trusted immutable snapshot as preflight. Include unchanged files, and
    // make truncation explicit so a missing excerpt cannot be mistaken for missing code.
    public static async Task<string> SourceContextAsync(ITrustedSourceControlHostClient host,
        CSweet.Domain.Setup.SourceControlRepository repository, CSweet.Domain.Setup.SourceControlPublication publication,
        CancellationToken ct)
    {
        var source = await ToolchainTrustedSource.PrepareAsync(host, repository, publication.OrganizationId, repository.Id,
            publication.Id, publication.CommitSha, WebPreviewBundle.MaximumTotalBytes, ct);
        var files = RepositoryBuild.Files(source.Archive);
        if (RepositoryBuild.Manifest(files) != source.Sha256) throw new InvalidDataException("Candidate source changed.");
        return SourceContext(files, publication, source.Sha256);
    }

    internal static string SourceContext(IReadOnlyDictionary<string, WebPreviewFile> files,
        CSweet.Domain.Setup.SourceControlPublication publication, string sha256)
    {
        var changed = JsonSerializer.Deserialize<string[]>(publication.ChangedFilesJson)!.ToHashSet(StringComparer.Ordinal);
        // Generated measurements also appear in the patch. Keep them from exhausting
        // the excerpt before the reviewer can see dependencies and changed source.
        var marker = System.Text.Encoding.UTF8.GetBytes(BrowserScenarios.RecordBegin);
        var budget = 64000;
        var documents = new List<object>();
        foreach (var (path, file) in files.OrderBy(f => f.Key.EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
                     f.Value.Content.AsSpan().IndexOf(marker) >= 0)
                 .ThenBy(f => changed.Contains(f.Key)).ThenBy(f => f.Key, StringComparer.Ordinal))
        {
            if (documents.Count == 256) break;
            if (path.Split('/').Any(part => part.StartsWith('.')) || file.Content.Contains((byte)0)) continue;
            var length = Math.Min(budget, file.Content.Length);
            var text = System.Text.Encoding.UTF8.GetString(file.Content, 0, length);
            documents.Add(new { path, changed = changed.Contains(path), text, truncated = length < file.Content.Length });
            budget -= length;
        }
        return JsonSerializer.Serialize(new { publication.CommitSha, Sha256 = sha256, fileCount = files.Count, documents });
    }

    // Reopen the immutable publication on initial and final review, independently of the author's receipts.
    public static async Task<GitValidationResult?> CheckAsync(CSweetDbContext db, ITrustedSourceControlHostClient host,
        Guid org, Guid project, Guid repositoryId, Guid publication, string commit, string? planningJson, CancellationToken ct)
    {
        var planning = JsonSerializer.Deserialize<WorkItemPlanningSpecification>(planningJson ?? "null", JsonSerializerOptions.Web);
        if (!ProjectPipelines.BrowserReview(planning) || ProjectPipelines.IndependentTask(planning) ||
            WorkItemVerifications.VerificationGap(planning) != null) return null;
        var pipeline = await db.Set<ProjectPipeline>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.OrganizationId == org && p.WorkstreamId == project && p.RepositoryId == repositoryId &&
            p.Engine == ProjectPipelines.RepositoryEngine && p.Status == "Active" && p.ApprovedBy != null && p.WebRoot != null, ct);
        if (pipeline == null) return null;
        if (!await ProjectPipelines.RepositoryAllowedAsync(db, org, project, repositoryId, ct))
            throw new UnauthorizedAccessException("The repository binding changed during review.");
        var repository = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection)
            .SingleAsync(r => r.Id == repositoryId && r.OrganizationId == org, ct);
        var source = await ToolchainTrustedSource.PrepareAsync(host, repository, org, repositoryId, publication, commit,
            WebPreviewBundle.MaximumTotalBytes, ct);
        var files = RepositoryBuild.Files(source.Archive);
        if (RepositoryBuild.Manifest(files) != source.Sha256)
            throw new InvalidDataException("The immutable review input digest changed.");
        var binding = ProjectPipelines.Definition(pipeline).Execution!;
        return Validate(files, binding.Path, pipeline.WebRoot!, await GuestsAsync(db, pipeline, ct));
    }

    internal static GitValidationResult Validate(Dictionary<string, WebPreviewFile> files, string declaration,
        string webRoot, PipelineGuest[] guests)
    {
        var gap = files.TryGetValue(declaration, out var file)
            ? RepositoryPipelinePreflight.Check(file.Content, webRoot, files.Keys,
                path => files.GetValueOrDefault(path)?.Content, guests)
            : RepositoryBuild.MissingDeclaration(declaration);
        return new(RepositoryPipelinePreflight.Receipt, gap == null, gap == null ? 0 : -1, gap);
    }
}
