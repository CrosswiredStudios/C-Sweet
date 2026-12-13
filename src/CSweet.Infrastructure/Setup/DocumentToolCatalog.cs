using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

/// <summary>Resolves presentation capabilities only. Access to content still goes through the artifact service.</summary>
internal static class DocumentToolCatalog
{
    private const int Limit = 32 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8
    };

    private static bool Identifier(string? key) => key is { Length: > 0 and <= 96 } &&
        Regex.IsMatch(key, @"\A[a-z][a-z0-9-]*(?:\.[a-z0-9-]+)*\z", RegexOptions.NonBacktracking);
    private static bool Capability(string? key) => Identifier(key) && Regex.IsMatch(key!, @"\.v[1-9][0-9]*\z");
    private static bool Label(string? text) => text is { Length: > 0 and <= 64 } && text.Trim() == text &&
        !text.Any(c => char.IsControl(c) || c is '<' or '>' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    internal static bool IsTool(AgentPackageVersion package) =>
        package.PluginKind == PluginKind.Service && package.RuntimeType == PluginDocumentTools.Runtime;

    internal static bool ValidDependencies(PluginDocumentTools? tools)
    {
        if (tools is not { Requires.Count: <= 32, Optional.Count: <= 32, Provides.Count: 0 }) return false;
        var all = tools.Requires.Concat(tools.Optional).ToArray();
        return all.All(Capability) && all.Distinct(StringComparer.Ordinal).Count() == all.Length;
    }

    private static bool ValidViews(IReadOnlyList<DocumentViewDeclaration>? views) =>
        views is { Count: > 0 and <= 12 } && views.All(view => view is not null &&
            Capability(view.Capability) && Identifier(view.DocumentType) && Label(view.Title) &&
            Label(view.ItemLabel) && view.HeadingLevel is >= 1 and <= 6 && view.Layout is "cards" or "outline") &&
        views.DistinctBy(x => (x.Capability, x.DocumentType)).Count() == views.Count;

    internal static async Task<AgentImportPreviewResponse> PreviewAsync(CSweetDbContext db,
        IAuditEventWriter audit, Stream stream, CancellationToken token)
    {
        var buffer = new byte[Limit + 1];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: token);
        if (count > Limit) throw new AgentImportPreviewException("Document tools cannot exceed 32 KiB.");
        DocumentToolPackage? tool;
        try { tool = JsonSerializer.Deserialize<DocumentToolPackage>(buffer.AsSpan(0, count), Strict); }
        catch (JsonException e) { throw new AgentImportPreviewException("Invalid document tool file. Check the JSON and supported fields.", e); }
        if (tool is not { Format: PluginDocumentTools.Runtime, Publisher: not null } ||
            !Identifier(tool.Id) || !Identifier(tool.Publisher.Id) || !Label(tool.Name) || !Label(tool.Publisher.Name) ||
            tool.Version is not { Length: <= 32 } || !Version.TryParse(tool.Version, out var versionNumber) ||
            versionNumber.Build < 0 || versionNumber.Revision >= 0 || versionNumber.ToString() != tool.Version ||
            !ValidViews(tool.Views))
            throw new AgentImportPreviewException("Invalid tool identity, version or document views. Use versioned capabilities and supported layouts.");

        // Construct the internal manifest from this narrow schema. Never accept a user-supplied executable manifest here.
        var manifest = new PluginManifest
        {
            ManifestVersion = "2.0", Kind = "service", Id = tool.Id, Name = tool.Name,
            Version = tool.Version, Publisher = tool.Publisher, Runtime = new() { Type = PluginDocumentTools.Runtime },
            DocumentTools = new() { Provides = tool.Views }
        };
        var json = JsonSerializer.Serialize(manifest, Json);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var sourceUrl = $"upload://{digest}/document.csdt";
        var now = DateTimeOffset.UtcNow;
        var source = await db.AgentPackageSources.SingleOrDefaultAsync(x => x.RepositoryUrl == sourceUrl, token);
        if (source is null)
        {
            source = new AgentPackageSource
            {
                Id = Guid.NewGuid(), RepositoryUrl = sourceUrl, Host = "upload", RepositoryOwner = "local",
                RepositoryName = manifest.Id, DefaultBranch = "document", SourceType = "DocumentTool", CreatedAt = now, UpdatedAt = now
            };
            db.AgentPackageSources.Add(source);
        }
        var version = await db.AgentPackageVersions.SingleOrDefaultAsync(x => x.PackageSourceId == source.Id, token);
        if (version is null)
        {
            version = new AgentPackageVersion
            {
                Id = Guid.NewGuid(), PackageSourceId = source.Id, CommitSha = digest[..40],
                ManifestDigest = digest, CapabilityDescriptorsDigest = digest, ManifestJson = json,
                ManifestFileName = "document.csdt", PluginKind = PluginKind.Service, AgentId = manifest.Id,
                AgentName = manifest.Name, Version = manifest.Version, PublisherId = manifest.Publisher.Id,
                PublisherName = manifest.Publisher.Name, RuntimeType = PluginDocumentTools.Runtime,
                Status = AgentPackageVersionStatus.Built, PackageDigest = digest, BuiltAt = now, ImportedAt = now
            };
            db.AgentPackageVersions.Add(version);
            await db.SaveChangesAsync(token);
        }
        await audit.WriteAsync("plugin-import.document-tool.previewed", nameof(AgentPackageVersion), version.Id,
            $"Reviewed {tool.Id} {tool.Version} manifest SHA-256 {digest}.", cancellationToken: token);
        return AgentImportPreviewService.ToResponse(version, source, manifest, []) with
        { PackageSourceMode = "DocumentTool", BundleDigest = digest };
    }

    internal static async Task<IReadOnlyList<InstalledDocumentView>> ListAsync(
        CSweetDbContext db, Guid organizationId, CancellationToken token)
    {
        var business = organizationId.ToString("D");
        var providers = await db.AgentInstallations.AsNoTracking()
            .Where(i => i.BusinessId == business && i.Scope == PluginInstallationScope.Organization &&
                i.IsEnabled && i.RevisionStatus == PluginRevisionStatus.Active && i.SetupState == PluginSetupState.Ready &&
                i.Grant != null && i.PackageVersion!.PluginKind == PluginKind.Service &&
                i.PackageVersion.RuntimeType == PluginDocumentTools.Runtime &&
                i.PackageVersion.Status == AgentPackageVersionStatus.Built &&
                i.PackageVersion.PackageSource!.SourceType == "DocumentTool")
            .OrderBy(i => i.PackageVersion!.AgentId).ThenBy(i => i.Id)
            .Select(i => new { i.PackageVersion!.ManifestJson, i.PackageVersion.ManifestDigest }).ToListAsync(token);
        var result = new List<InstalledDocumentView>();
        foreach (var p in providers)
        {
            if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(p.ManifestJson))) != p.ManifestDigest) continue;
            try
            {
                var m = JsonSerializer.Deserialize<PluginManifest>(p.ManifestJson, Json);
                if (m?.DocumentTools is { } tools && ValidViews(tools.Provides))
                    result.AddRange(tools.Provides.Select(view => new InstalledDocumentView(m.Id, m.Name, view)));
            }
            catch (JsonException) { /* An unreadable extension must not block the standard document editor. */ }
        }
        return result.DistinctBy(x => (x.PluginId, x.View.Capability, x.View.DocumentType)).ToArray();
    }

    internal static async Task RequireAsync(CSweetDbContext db, PluginManifest manifest, string business, CancellationToken token)
    {
        if (await MissingAsync(db, manifest, business, token) is { } reason)
            throw new AgentInstallationException(reason);
    }

    internal static async Task<string?> MissingAsync(CSweetDbContext db, PluginManifest manifest, string business, CancellationToken token)
    {
        if (manifest.Runtime.Type == PluginDocumentTools.Runtime) return null;
        if (!ValidDependencies(manifest.DocumentTools)) return "Invalid document tool requirements.";
        if (manifest.DocumentTools.Requires.Count == 0) return null;
        if (!Guid.TryParse(business, out var id)) return "Document tools require a business.";
        var views = await ListAsync(db, id, token);
        var missing = manifest.DocumentTools.Requires.Except(views.Select(x => x.View.Capability)).ToArray();
        return missing.Length == 0 ? null :
            $"Install or enable these document tools in this business first: {string.Join(", ", missing)}.";
    }
}
