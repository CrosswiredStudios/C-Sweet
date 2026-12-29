using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Domain.Security;
using CSweet.Contracts.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Communications;

/// <summary>Explicit document references share read access with the other authenticated session participant.</summary>
public static class CoordinationDocumentSharing
{
    public static async Task ShareAsync(CSweetDbContext db, Guid organizationId, Guid authorId,
        Guid authorInstallationId, Guid recipientInstallationId, AgentCoordinationArtifactSubmission? submission,
        CancellationToken token)
    {
        if (submission?.Payload.ValueKind != JsonValueKind.Object) return;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var now = DateTimeOffset.UtcNow;
        var pins = new List<CollaborationDocumentReference>();
        if (submission.Payload.TryGetProperty("documentReferences", out var references))
        {
            if (references.ValueKind != JsonValueKind.Array || references.GetArrayLength() > 8)
                throw new ArgumentException("Use a document collection for more than eight direct revisions.");
            pins.AddRange(references.Deserialize<CollaborationDocumentReference[]>(options)!);
        }
        if (submission.Payload.TryGetProperty(DocumentCollection.Field, out var field))
        {
            var root = field.Deserialize<CollaborationDocumentReference>(options)
                ?? throw new ArgumentException("Missing document collection reference.");
            var sourceGrants = ReadGrants(authorInstallationId);
            var content = await (from d in db.CoreArtifacts.AsNoTracking()
                                 join r in db.ArtifactRevisions.AsNoTracking() on d.Id equals r.ArtifactId
                                 where d.OrganizationId == organizationId && r.OrganizationId == organizationId &&
                                     d.Id == root.DocumentId && d.DocumentType == DocumentCollection.IndexType &&
                                     d.ArchivedAt == null && r.Id == root.RevisionId && r.ContentSha256 == root.ContentSha256 &&
                                     (d.CreatedByOrganizationUserId == authorId || d.StewardOrganizationUserId == authorId) &&
                                     sourceGrants.Contains(d.Id)
                                 select r.Content).SingleOrDefaultAsync(token);
            if (content == null) throw new UnauthorizedAccessException("The sender cannot share this collection revision.");
            pins.Add(root);
            pins.AddRange(DocumentCollection.Parse(content).Sections.SelectMany(s => s.Pages));
        }
        if (pins.Count == 0) return;
        if (pins.Any(x => x is null || x.DocumentId == Guid.Empty || x.RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.ContentSha256)))
            throw new ArgumentException("Shared documents require an exact revision and content hash.");
        var documents = pins.Select(x => x.DocumentId).Distinct().ToArray();
        var revisions = pins.Select(x => x.RevisionId).Distinct().ToArray();
        var owned = await db.CoreArtifacts.AsNoTracking().Where(d => d.OrganizationId == organizationId &&
            documents.Contains(d.Id) && d.ArchivedAt == null &&
            (d.CreatedByOrganizationUserId == authorId || d.StewardOrganizationUserId == authorId))
            .Select(d => d.Id).ToListAsync(token);
        var readable = await ReadGrants(authorInstallationId).Where(id => documents.Contains(id)).Distinct().ToListAsync(token);
        foreach (var id in documents)
        {
            if (!owned.Contains(id)) throw new UnauthorizedAccessException($"Only the creator or steward can share active document {id}.");
            if (!readable.Contains(id)) throw new UnauthorizedAccessException($"The sharing installation has no current read access to document {id}.");
        }
        var exact = await db.ArtifactRevisions.AsNoTracking().Where(r => r.OrganizationId == organizationId &&
            revisions.Contains(r.Id)).Select(r => new { r.ArtifactId, r.Id, r.ContentSha256 }).ToListAsync(token);
        if (pins.Any(pin => !exact.Any(r => r.ArtifactId == pin.DocumentId && r.Id == pin.RevisionId &&
            r.ContentSha256 == pin.ContentSha256)))
            throw new ArgumentException("A shared document reference must identify its exact revision and hash.");
        // Validate the entire collection before staging any grant in the caller's transaction.
        var existing = await ReadGrants(recipientInstallationId).Where(id => documents.Contains(id)).ToListAsync(token);
        foreach (var documentId in documents.Except(existing))
        {
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = organizationId,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = recipientInstallationId,
                ScopeKind = GrantScopeKind.Artifact, ScopeId = documentId, Action = ArtifactActions.Read,
                GrantedBySubjectKind = GrantSubjectKind.AgentInstallation, GrantedBySubjectId = authorInstallationId, GrantedAt = now });
        }

        IQueryable<Guid> ReadGrants(Guid installation) => db.ScopedActionGrants.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.SubjectKind == GrantSubjectKind.AgentInstallation &&
                x.SubjectId == installation && x.ScopeKind == GrantScopeKind.Artifact &&
                x.Action == ArtifactActions.Read && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now))
            .Where(x => x.ScopeId.HasValue).Select(x => x.ScopeId!.Value);
    }
}
