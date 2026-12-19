using System.Text;
using System.Text.Json;
using CSweet.Application.SourceControl;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

public static class PipelineReviews
{
    public static async Task<PipelineReview?> ReviewAsync(CSweetDbContext db, ITrustedSourceControlHostClient host,
        Guid org, Guid project, long revision, Guid user, PipelineReviewDecision? decision, CancellationToken ct)
    {
        var owner = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u =>
            u.OrganizationId == org && u.ApplicationUserId == user && u.EmployeeType == EmployeeType.Human &&
            u.IsActive && u.ArchivedAt == null && u.PermissionLevel == OrganizationPermissionLevel.Owner, ct)
            ?? throw new UnauthorizedAccessException();
        var pipelines = db.Set<ProjectPipeline>().Where(x => x.OrganizationId == org && x.WorkstreamId == project);
        var p = await pipelines.AsTracking().SingleOrDefaultAsync(x => x.Revision == revision && x.Status == "Proposed" &&
            !pipelines.Any(other => other.Revision > revision) && db.Workstreams.Any(w => w.Id == project &&
                w.OrganizationId == org && (w.Status == WorkstreamStatus.Active || w.Status == WorkstreamStatus.Approved)), ct);
        if (p == null) return null;
        var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
            e.OrganizationId == org && e.WorkstreamId == project, ct);
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(u =>
            u.OrganizationId == org && u.Id == p.ActorId, ct);
        var repo = await db.SourceControlRepositories.AsNoTracking().Include(r => r.Connection)
            .SingleOrDefaultAsync(r => r.OrganizationId == org && r.Id == p.RepositoryId, ct);
        var definition = ProjectPipelines.Definition(p);
        string? hold = null;
        if (repo is not { ArchivedAt: null, Status: SourceControlRepositoryStatus.Ready,
                Connection.Status: SourceControlConnectionStatus.Connected } || repo.Connection.OrganizationId != org ||
            !await ProjectPipelines.RepositoryAllowedAsync(db, org, project, p.RepositoryId, ct))
            hold = "Restore access to the project repository before approving.";
        else if (actor is not { IsActive: true, ArchivedAt: null } || actor.AgentInstallationId != p.InstallationId ||
            !await ProjectPipelines.CanReadAsync(db, org, project, p.ActorId, ct) ||
            !await ProjectPipelines.GrantedAsync(db, p.InstallationId, org, ProjectPipelineCapabilities.Propose, ct) ||
            !await ProjectPipelines.GrantedAsync(db, p.InstallationId, org, DeliveryEvidenceCapabilityNames.BuildRequestV2, ct))
            hold = "Restore the builder’s project access and grants before approving.";
        else if (await pipelines.AnyAsync(x => x.Status == "Active", ct))
            hold = "Pause the active pipeline in Delivery before approving its replacement.";
        else if (definition.Execution != null && !repo.IsPrivate)
            hold = "Repository builds require private source.";

        var reason = env is { ReadinessStatus: "Proposed", ReadinessAction: { Length: > 0 } why }
            ? why : "This revision needs an owner decision.";
        var review = new PipelineReview("", definition,
            string.IsNullOrWhiteSpace(actor?.DisplayName) ? p.ActorId.ToString() : actor.DisplayName,
            string.IsNullOrWhiteSpace(repo?.CanonicalPath) ? repo?.Name is { Length: > 0 } name ? name : p.RepositoryId.ToString()
                : repo.CanonicalPath, repo?.DefaultBranch ?? "", reason, hold, null, null, null);
        if (definition.Execution != null && repo != null && hold == null)
            review = await PreviewAsync(host, repo, review, ct);
        review = review with { Digest = WorkDeliveryService.Digest(new { p.Id, p.InstallationId, p.ActorId, review }) };
        if (decision == null) return review;
        var note = decision.Note?.Trim();
        if (decision.Action is not ("approve" or "reject" or "request-changes") || decision.Note?.Length > 1000 ||
            decision.Action == "request-changes" && string.IsNullOrEmpty(note))
            throw new ArgumentException("Choose a decision and describe any requested changes.");
        if (decision.Digest != review.Digest || decision.Action == "approve" && hold != null) return null;

        var now = DateTimeOffset.UtcNow;
        p.ReviewedBy = owner.Id;
        p.ReviewedAt = now;
        p.ReviewNote = note;
        p.Status = decision.Action switch { "approve" => "Active", "reject" => "Rejected", _ => "ChangesRequested" };
        if (p.Status == "Active") p.ApprovedBy = owner.Id;
        if (env == null)
        {
            env = new() { OrganizationId = org, WorkstreamId = project };
            db.Add(env);
        }
        env.ReadinessStatus = p.Status;
        env.ReadinessAction = (p.Status switch
        {
            "Active" => $"Owner approved pipeline revision {revision}.",
            "Rejected" => $"Owner rejected pipeline revision {revision}. Propose a different configuration.",
            _ => $"Owner requested changes to pipeline revision {revision}. Revise and resubmit for review."
        }) + (string.IsNullOrEmpty(note) ? "" : " " + note);
        env.ResolverId = owner.Id;
        env.Revision++;
        await PipelineAssessment.NotifyManagerAsync(db, env, now, ct);
        var wake = new GenericResourceEvent(Guid.NewGuid(), now, new(org, project, null, null, null, null, null, project, null, null),
            "ProjectPipeline", p.Id, revision, "pipeline", "pipeline.review",
            JsonSerializer.SerializeToElement(new { projectId = project, revision, status = p.Status }));
        db.AgentPlatformEventOutbox.Add(new() { Id = Guid.NewGuid(), OrganizationId = org, TargetInstallationId = p.InstallationId,
            EventType = ProjectPipelineCapabilities.Changed, DataJson = WorkDeliveryService.Encode(wake),
            IdempotencyKey = $"pipeline-review:{p.Id:N}", OccurredAt = now, NextAttemptAt = now });
        await db.SaveChangesAsync(ct);
        return review;
    }

    // A preview describes the default branch today. The binding applies to future exact commits.
    private static async Task<PipelineReview> PreviewAsync(ITrustedSourceControlHostClient host,
        SourceControlRepository repo, PipelineReview review, CancellationToken ct)
    {
        var path = review.Definition.Execution!.Path;
        try
        {
            byte[]? content;
            if (repo.Connection!.Provider == SourceControlProvider.InternalGit)
            {
                var head = await host.ExecuteInternalAsync(new(repo.OrganizationId, repo.Id, "inspect",
                    Ref: "refs/heads/" + repo.DefaultBranch), ct);
                var sha = head.Commits.FirstOrDefault()?.Sha;
                review = review with { Commit = sha };
                if (sha == null || !head.Files.Contains(path, StringComparer.Ordinal))
                    return review with { PreviewWarning = "No declaration on the default branch yet. Commands, resources and outputs are unknown." };
                var file = await host.ExecuteInternalAsync(new(repo.OrganizationId, repo.Id, "inspect", Ref: sha, Path: path), ct);
                if (file.Commits.FirstOrDefault()?.Sha != sha || file.Content == null) throw new InvalidDataException();
                content = Encoding.UTF8.GetBytes(file.Content);
            }
            else if (repo.Connection.Provider == SourceControlProvider.GitHub &&
                repo.Connection.SourceAccessInstallationId is > 0 && long.TryParse(repo.ExternalRepositoryId, out var external))
            {
                var id = Guid.NewGuid();
                var snapshot = await host.PrepareWorkspaceAsync(new(repo.Connection.SourceAccessInstallationId.Value,
                    external, repo.Owner, repo.Name, repo.DefaultBranch, id, repo.DefaultBranch, null, $"pipeline-review:{id:N}"), ct);
                review = review with { Commit = snapshot.BaseCommitSha };
                content = RepositoryBuild.Files(snapshot.Archive).GetValueOrDefault(path)?.Content;
                if (content == null)
                    return review with { PreviewWarning = "No declaration on the default branch yet. Commands, resources and outputs are unknown." };
            }
            else throw new NotSupportedException();
            var declaration = RepositoryBuild.Parse(content);
            var site = declaration.Outputs.SingleOrDefault(o => o.Kind == "static-site");
            var root = review.Definition.WebRoot;
            return review with { Declaration = declaration, PreviewWarning =
                (root == null) != (site == null) || root is not (null or ".") && site?.Path != root
                    ? "The current site output does not match this proposal. The team must correct it before a build can succeed." : null };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or InvalidDataException or InvalidOperationException
            or ArgumentException or JsonException or HttpRequestException or KeyNotFoundException or NotSupportedException
            or OperationCanceledException or UnauthorizedAccessException)
        {
            return review with { PreviewWarning = "The declaration could not be read or validated. Commands, resources and outputs are unverified." };
        }
    }
}
