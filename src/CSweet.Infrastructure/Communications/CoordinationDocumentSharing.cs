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
        if (submission?.Payload.ValueKind != JsonValueKind.Object ||
            !submission.Payload.TryGetProperty("documentReferences", out var references)) return;
        if (references.ValueKind != JsonValueKind.Array || references.GetArrayLength() > 8)
            throw new ArgumentException("Coordination document references must contain at most eight exact revisions.");
        CollaborationDocumentReference[] documents;
        try
        {
            documents = references.Deserialize<CollaborationDocumentReference[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new ArgumentException("Document references are required.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Document references must identify exact revisions.", ex);
        }
        if (documents.Any(x => x is null || x.DocumentId == Guid.Empty || x.RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.ContentSha256)))
            throw new ArgumentException("Document references must identify exact revisions.");
        var now = DateTimeOffset.UtcNow;
        var validated = new HashSet<Guid>();
        foreach (var reference in documents)
        {
            var documentId = reference.DocumentId;
            var revisionId = reference.RevisionId;
            var digest = reference.ContentSha256;
            var document = await db.CoreArtifacts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == documentId && x.OrganizationId == organizationId && x.ArchivedAt == null, token);
            // Each refusal names its reason so a stopped handoff is diagnosable from the recorded failure.
            if (document is null)
                throw new UnauthorizedAccessException($"Shared document {documentId} is not an active document of this organization.");
            if (document.CreatedByOrganizationUserId != authorId && document.StewardOrganizationUserId != authorId)
                throw new UnauthorizedAccessException($"Only the creator or steward of document {documentId} can share it in coordination.");
            if (!await db.ScopedActionGrants.AnyAsync(x => x.OrganizationId == organizationId &&
                    x.SubjectKind == GrantSubjectKind.AgentInstallation && x.SubjectId == authorInstallationId &&
                    x.ScopeKind == GrantScopeKind.Artifact && x.ScopeId == documentId && x.Action == ArtifactActions.Read &&
                    x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now), token))
                throw new UnauthorizedAccessException($"The sharing installation has no current read access to document {documentId}.");
            if (!await db.ArtifactRevisions.AnyAsync(x => x.OrganizationId == organizationId && x.ArtifactId == documentId &&
                x.Id == revisionId && x.ContentSha256 == digest, token))
                throw new ArgumentException("A shared document reference must identify its exact revision and hash.");
            validated.Add(documentId);
        }
        foreach (var documentId in validated)
        {
            if (await db.ScopedActionGrants.AnyAsync(x => x.OrganizationId == organizationId &&
                x.SubjectKind == GrantSubjectKind.AgentInstallation && x.SubjectId == recipientInstallationId &&
                x.ScopeKind == GrantScopeKind.Artifact && x.ScopeId == documentId && x.Action == ArtifactActions.Read &&
                x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now), token)) continue;
            db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = organizationId,
                SubjectKind = GrantSubjectKind.AgentInstallation, SubjectId = recipientInstallationId,
                ScopeKind = GrantScopeKind.Artifact, ScopeId = documentId, Action = ArtifactActions.Read,
                GrantedBySubjectKind = GrantSubjectKind.AgentInstallation, GrantedBySubjectId = authorInstallationId, GrantedAt = now });
        }
    }
}
