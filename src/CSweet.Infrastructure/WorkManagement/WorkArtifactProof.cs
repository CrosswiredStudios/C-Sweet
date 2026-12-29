using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

internal static class WorkArtifactProof
{
    // Validate the author's exact candidate before making a review assignment or granting a reader.
    internal static async Task<string?> ValidateAsync(CSweetDbContext db, Guid organizationId, Guid boardId,
        WorkStageExecution stage, JsonElement output, CancellationToken token)
    {
        if (!WorkArtifactDelivery.TryRead(output, out var reference))
            return "proof.reference at output. Deliver an exact document revision and digest for independent review.";
        var revision = await db.ArtifactRevisions.AsNoTracking().Include(x => x.Artifact)
            .SingleOrDefaultAsync(x => x.Id == reference.RevisionId && x.ArtifactId == reference.ArtifactId &&
                x.OrganizationId == organizationId, token);
        if (stage.OrganizationUserId == null || revision?.Artifact is not { ArchivedAt: null } document ||
            document.OrganizationId != organizationId || document.OriginWorkItemId != stage.ItemExecution!.WorkItemId ||
            document.DocumentStatus == ArtifactDocumentStatus.Archived ||
            document.LatestRevisionId.HasValue && document.LatestRevisionId != revision.Id ||
            revision.Status is ArtifactRevisionStatus.Rejected or ArtifactRevisionStatus.Superseded ||
            revision.CreatedByOrganizationUserId != stage.OrganizationUserId ||
            revision.CreatedByAgentInstallationId != stage.AgentInstallationId ||
            string.IsNullOrWhiteSpace(revision.Content) || revision.ContentSha256 != reference.Sha256 ||
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(revision.Content))) != reference.Sha256 ||
            !await db.WorkBoards.AsNoTracking().AnyAsync(b => b.Id == boardId && b.OrganizationId == organizationId &&
                b.WorkstreamId == document.WorkstreamId && b.TeamId == document.TeamId, token))
            return "proof.unavailable at output. Check the current task, author, document revision and digest.";
        return null;
    }
}
