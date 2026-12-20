using System.Security.Cryptography;
using CSweet.Application.Core;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Core;

public sealed partial class ArtifactDocumentService
{
    private const string IconKey = "project-icon:";

    public static IQueryable<Workstream> AccessibleProjects(CSweetDbContext db, OrganizationUser member)
    {
        var projects = db.Workstreams.BusinessProjects().Where(x => x.OrganizationId == member.OrganizationId);
        if (member.PermissionLevel >= OrganizationPermissionLevel.Manager) return projects;
        return projects.Where(x => x.AccountableManagerOrganizationUserId == member.Id ||
            db.WorkstreamSupervisionAssignments.Any(s => s.OrganizationId == member.OrganizationId &&
                s.WorkstreamId == x.Id && s.SupervisorOrganizationUserId == member.Id && s.EndsAt == null) ||
            db.WorkstreamTeamAssignments.Any(a => a.OrganizationId == member.OrganizationId &&
                a.WorkstreamId == x.Id && a.EndsAt == null && db.TeamMemberships.Any(m =>
                    m.OrganizationId == member.OrganizationId && m.TeamId == a.TeamId &&
                    m.OrganizationUserId == member.Id && m.EndedAt == null)));
    }

    public async Task<Guid?> GetProjectImageAsync(Guid organizationId, ArtifactHumanActor actor, Guid artifactId, CancellationToken token)
    {
        var member = await RequireMemberAsync(organizationId, actor.ApplicationUserId, token);
        var image = await (from a in db.CoreArtifacts.AsNoTracking()
                           join m in db.MediaAssets on a.Id equals m.ArtifactId
                           where a.Id == artifactId && a.OrganizationId == organizationId && m.OrganizationId == organizationId &&
                               a.WorkstreamId != null && a.WorkstreamId == m.WorkstreamId &&
                               a.DocumentType == ArtifactDocumentTypes.ProjectIcon && m.GenAiJobId == null
                           select new { m.Id, m.ContentType, a.WorkstreamId, a.ArchivedAt }).SingleOrDefaultAsync(token);
        if (image is null || !SetProjectIconRequest.Supports(image.ContentType)) return null;
        if (image.ArchivedAt is null && await AccessibleProjects(db, member)
                .AnyAsync(x => x.Id == image.WorkstreamId && x.IconArtifactId == artifactId, token))
            return image.Id;
        return await CanAsync(organizationId, member, artifactId, ArtifactActions.Read, token) ? image.Id : null;
    }

    public async Task<Guid?> SetProjectIconAsync(Guid organizationId, ArtifactHumanActor actor, Guid projectId,
        SetProjectIconRequest request, CancellationToken token)
    {
        var member = await RequireMemberAsync(organizationId, actor.ApplicationUserId, token);
        var project = await db.Workstreams.BusinessProjects().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.Id == projectId, token) ?? throw NotFound();
        if (member.ArchivedAt != null || (!IsHumanAdmin(member) && project.AccountableManagerOrganizationUserId != member.Id))
            throw new UnauthorizedAccessException("Only project managers and organization administrators can change this icon.");

        if (request.RestoreDefault)
        {
            if (request.Image != null) throw new ArgumentException("Restoring the default does not accept an upload.");
            if (project.IconArtifactId == null) return null;
            if (project.IconArtifactId != request.ExpectedArtifactId) throw new DbUpdateConcurrencyException("Project icon changed.");
            project.IconArtifactId = null;
            await db.SaveChangesAsync(token);
            await AuditAsync("artifact.project-icon.removed", "Completed", organizationId, request.ExpectedArtifactId,
                member, new { projectId }, token);
            return null;
        }

        if (request.Image is not { Length: > 0 and <= SetProjectIconRequest.MaximumBytes } bytes ||
            request.UploadId == Guid.Empty || !SetProjectIconRequest.Supports(request.ContentType) ||
            string.IsNullOrWhiteSpace(request.FileName) || request.FileName.Length > 200 || request.FileName.Any(char.IsControl))
            throw new ArgumentException("Choose a PNG, JPEG or WebP image up to 4 MB.");
        var filename = Path.GetFileName(request.FileName.Replace((char)92, '/')).Trim();
        if (filename.Length == 0) throw new ArgumentException("A file name is required.");
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        filename += request.ContentType switch
        {
            "image/jpeg" when extension is not (".jpg" or ".jpeg") => ".jpg",
            "image/png" when extension != ".png" => ".png",
            "image/webp" when extension != ".webp" => ".webp",
            _ => ""
        };
        var key = $"{IconKey}{projectId:N}:{member.Id:N}:{request.UploadId:N}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var existing = await (from r in db.ArtifactRevisions
                              join a in db.CoreArtifacts on r.ArtifactId equals a.Id
                              join m in db.MediaAssets on a.Id equals m.ArtifactId
                              where r.OrganizationId == organizationId && r.IdempotencyKey == key &&
                                  a.OrganizationId == organizationId && a.WorkstreamId == projectId &&
                                  a.DocumentType == ArtifactDocumentTypes.ProjectIcon && m.OrganizationId == organizationId
                              select new { a.Id, m.Sha256, m.ContentType, m.FileName }).SingleOrDefaultAsync(token);
        if (existing != null)
        {
            if (!string.Equals(existing.Sha256, hash, StringComparison.OrdinalIgnoreCase) ||
                existing.ContentType != request.ContentType || existing.FileName != filename)
                throw new InvalidOperationException("This upload ID was already used for another image.");
            return existing.Id;
        }
        if (project.IconArtifactId != request.ExpectedArtifactId) throw new DbUpdateConcurrencyException("Project icon changed.");
        if (media == null) throw new InvalidOperationException("Media storage is unavailable.");
        using var stream = new MemoryStream(bytes, writable: false);
        try { await GenAi.MediaAssetService.ValidateSignatureAsync(stream, request.ContentType!, token); }
        catch (InvalidOperationException exception) { throw new ArgumentException(exception.Message, exception); }
        var name = project.Name.Length > 100 ? project.Name[..100] : project.Name;
        var (artifact, revision) = StageDocument(organizationId, member, new(
            $"{name} · {filename}", $"Project icon ({request.ContentType}) — SHA-256 {hash}",
            ArtifactDocumentTypes.ProjectIcon, key) { WorkstreamId = projectId });
        revision.Status = ArtifactRevisionStatus.Retained;
        artifact.DocumentStatus = ArtifactDocumentStatus.Retained;
        project.IconArtifactId = artifact.Id;
        // The media service commits the tracked document, grants, icon pointer and outbox in one save.
        await media.SaveAsync(organizationId, filename, request.ContentType!, stream, projectId, artifact.Id, token);
        await AuditContentAsync("artifact.created", organizationId, artifact, revision, member, token);
        return artifact.Id;
    }
}
