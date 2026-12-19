using CSweet.Api.Auth;
using CSweet.Application.SourceControl;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

internal static class ProjectPipelineEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        SoftwareEndpoints.Map(group);
        group.MapGet("/{workstreamId:guid}/pipeline", ReadAsync);
        group.MapGet("/{workstreamId:guid}/pipeline/{revision:long}/review", ReviewAsync);
        group.MapPost("/{workstreamId:guid}/pipeline/{revision:long}/review", ReviewAsync);
        group.MapGet("/{workstreamId:guid}/pipeline/packages", PackagesAsync);
        group.MapPost("/{workstreamId:guid}/pipeline/packages", PackagesAsync);
        group.MapPost("/{workstreamId:guid}/pipeline/{revision:long}/{action}", ControlAsync);
    }

    private static async Task<IResult> ReviewAsync(Guid organizationId, Guid workstreamId, long revision,
        HttpContext http, CSweetDbContext db, ITrustedSourceControlHostClient host, CancellationToken ct)
    {
        if (http.User.GetApplicationUserId() is not { } user) return Results.Forbid();
        http.Response.Headers.CacheControl = "private, no-store";
        var post = HttpMethods.IsPost(http.Request.Method);
        try
        {
            if (post && !http.Request.HasJsonContentType()) return Results.BadRequest();
            var decision = post ? await http.Request.ReadFromJsonAsync<PipelineReviewDecision>(ct) : null;
            if (post && decision == null) return Results.BadRequest();
            await using var tx = post && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
            var review = await PipelineReviews.ReviewAsync(db, host, organizationId, workstreamId, revision, user, decision, ct);
            if (review == null) return Results.Conflict();
            if (tx != null) await tx.CommitAsync(ct);
            return post ? Results.NoContent() : Results.Ok(review);
        }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException) { return Results.BadRequest(); }
        catch (Exception e) when (e is DbUpdateException or System.Data.Common.DbException) { return Results.Conflict(); }
    }

    private static async Task<IResult> PackagesAsync(Guid organizationId, Guid workstreamId,
        HttpContext http, CSweetDbContext db, ITrustedSourceControlHostClient host, CancellationToken ct)
    {
        if (http.User.GetApplicationUserId() is not { } user) return Results.Forbid();
        http.Response.Headers.CacheControl = "private, no-store";
        var post = HttpMethods.IsPost(http.Request.Method);
        var digest = post ? http.Request.Query["digest"].ToString() : null;
        if (post && digest?.Length != 64) return Results.BadRequest();
        try
        {
            await using var tx = post && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
            var review = await PipelinePackageReview.ReviewAsync(db, host, organizationId, workstreamId, user, digest, ct);
            if (review == null) return post ? Results.Conflict() : Results.NoContent();
            if (tx != null) await tx.CommitAsync(ct);
            return post ? Results.NoContent() : Results.Ok(review);
        }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or InvalidDataException or
            System.Text.Json.JsonException or KeyNotFoundException or DbUpdateException or HttpRequestException or System.Data.Common.DbException)
        { return Results.Conflict("Refresh the pending builds and verify that the lockfile uses supported integrity-pinned packages."); }
    }

    private static async Task<IResult> ReadAsync(Guid organizationId, Guid workstreamId,
        HttpContext http, CSweetDbContext db, CancellationToken ct)
    {
        if (http.User.GetApplicationUserId() is not { } user) return Results.Forbid();
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.ApplicationUserId == user && x.IsActive, ct);
        if (actor == null) return Results.Forbid();
        var project = await db.Workstreams.BusinessProjects().AsNoTracking().SingleOrDefaultAsync(x =>
            x.OrganizationId == organizationId && x.Id == workstreamId, ct);
        if (project == null) return Results.NotFound();
        if (actor.PermissionLevel < OrganizationPermissionLevel.Manager && project.AccountableManagerOrganizationUserId != actor.Id &&
            !await db.WorkstreamSupervisionAssignments.AnyAsync(x => x.OrganizationId == organizationId &&
                x.WorkstreamId == workstreamId && x.SupervisorOrganizationUserId == actor.Id && x.EndsAt == null, ct) &&
            !await db.WorkstreamTeamAssignments.AnyAsync(x => x.OrganizationId == organizationId && x.WorkstreamId == workstreamId &&
                x.EndsAt == null && db.TeamMemberships.Any(m => m.OrganizationId == organizationId && m.TeamId == x.TeamId &&
                m.OrganizationUserId == actor.Id && m.EndedAt == null), ct)) return Results.Forbid();
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(await ProjectPipelines.ReadAsync(db, organizationId, workstreamId, ct));
    }

    private static async Task<IResult> ControlAsync(Guid organizationId, Guid workstreamId, long revision, string action,
        HttpContext http, CSweetDbContext db, CancellationToken ct)
    {
        if (http.User.GetApplicationUserId() is not { } user) return Results.Forbid();
        var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.ApplicationUserId == user && x.IsActive && x.EmployeeType == EmployeeType.Human && x.ArchivedAt == null && x.PermissionLevel == OrganizationPermissionLevel.Owner, ct);
        if (owner == null) return Results.Forbid();
        if (action is "source-only" or "reassess")
        {
            var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
                e.OrganizationId == organizationId && e.WorkstreamId == workstreamId, ct);
            if (env?.AssessmentRepositoryId == null || env.Revision != revision ||
                await db.Set<ProjectPipeline>().AnyAsync(d => d.WorkstreamId == workstreamId, ct))
                return Results.Conflict();
            env.ReadinessStatus = action == "source-only" ? "SourceOnly" : "Pending";
            env.ReadinessAction = action == "source-only"
                ? "Owner selected independent source verification. All acceptance evidence remains required."
                : "Waiting for the assigned builder to reassess.";
            env.ResolverId = owner.Id;
            env.AssessmentFingerprint = null;
            env.AssessmentId = null;
            env.AssessmentWorkId = null;
            env.Revision++;
            await PipelineAssessment.NotifyManagerAsync(db, env, DateTimeOffset.UtcNow, ct);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            return Results.NoContent();
        }
        var p = await db.Set<ProjectPipeline>().AsTracking().SingleOrDefaultAsync(x =>
            x.WorkstreamId == workstreamId && x.OrganizationId == organizationId && x.Revision == revision, ct);
        if (p == null) return Results.NotFound();
        if (action == "activate" && p.Status == "Paused")
        {
            if (!await ProjectPipelines.RepositoryAllowedAsync(db, organizationId, workstreamId, p.RepositoryId, ct) ||
                await db.Set<ProjectPipeline>().AnyAsync(x => x.WorkstreamId == workstreamId && x.Status == "Active", ct))
                return Results.Conflict("Check repository access and pause the active pipeline first.");
            p.Status = "Active";
            p.ApprovedBy = owner.Id;
        }
        else if (action == "pause" && p.Status == "Active")
        {
            if (await db.Set<QualityReservation>().AnyAsync(q => q.WorkstreamId == workstreamId && q.Status == "Reviewing", ct))
                return Results.Conflict("Finish or cancel the current QA review first.");
            foreach (var queued in await db.Set<QualityReservation>().AsTracking().Where(q =>
                q.WorkstreamId == workstreamId && q.Status == "Queued").ToListAsync(ct)) queued.Status = "Released";
            p.Status = "Paused";
        }
        else if (action == "retry" && p.Status == "Active" && Guid.TryParse(http.Request.Query["run"], out var runId))
        {
            var run = await db.Set<PipelineRun>().AsTracking().SingleOrDefaultAsync(x => x.Id == runId && x.PipelineId == p.Id, ct);
            if (run?.Status is not ("Blocked" or "Failed")) return Results.Conflict();
            run.Status = "Queued"; run.Diagnostic = null; run.Failures = 0; run.Revision++;
            run.DueAt = DateTimeOffset.UtcNow;
            // Replay an interrupted submission with its original key. Only terminal builds need a fresh key.
            if (p.Engine == ProjectPipelines.RepositoryEngine && run.BuildId != null &&
                await db.Set<ProjectBuildAttempt>().AnyAsync(x => x.Id == run.BuildId && x.RunId == run.Id && x.CompletedAt != null, ct))
            {
                run.Retry++;
                run.BuildId = null;
            }
            if (run.BuildId != null && await db.DeliveryBuilds.AnyAsync(b => b.Id == run.BuildId &&
                b.Status != "Queued" && b.Status != "Claimed" && b.Status != "Running", ct))
            {
                run.BuildId = null;
                run.Retry++;
            }
        }
        else return Results.Conflict();
        if (action == "retry")
            await PipelineAssessment.InvalidateAsync(db, organizationId, workstreamId, null,
                new { projectId = workstreamId, change = "pipeline.run" }, DateTimeOffset.UtcNow, ct);
        if (action is "activate" or "pause")
        {
            var env = await db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e =>
                e.WorkstreamId == workstreamId && e.OrganizationId == organizationId, ct);
            if (env == null)
            {
                env = new() { WorkstreamId = workstreamId, OrganizationId = organizationId };
                db.Add(env);
            }
            env.ReadinessStatus = p.Status;
            env.ReadinessAction = $"Owner set the pipeline to {p.Status}.";
            env.ResolverId = owner.Id;
            env.Revision++;
            await PipelineAssessment.NotifyManagerAsync(db, env, DateTimeOffset.UtcNow, ct);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        return Results.NoContent();
    }
}
