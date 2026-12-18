using CSweet.Api.Auth;
using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using CSweet.WorkManagement.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

internal static class SoftwareEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/software", PendingAsync);
        group.MapGet("/{workstreamId:guid}/pipeline/software", ReviewAsync);
        group.MapPost("/{workstreamId:guid}/pipeline/software/{action}", ReviewAsync);
    }

    private static Task<Guid?> OwnerAsync(CSweetDbContext db, Guid org, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.GetApplicationUserId() is not Guid user) return Task.FromResult<Guid?>(null);
        return db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null &&
            x.PermissionLevel == OrganizationPermissionLevel.Owner).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
    }

    private static async Task<IResult> PendingAsync(Guid organizationId, HttpContext http, CSweetDbContext db, CancellationToken ct)
    {
        if (await OwnerAsync(db, organizationId, http, ct) == null) return Results.Forbid();
        return Results.Ok(await db.Workstreams.BusinessProjects().Where(w => w.OrganizationId == organizationId &&
            db.Set<ProjectSoftware>().Any(x => x.WorkstreamId == w.Id && x.OrganizationId == organizationId && x.State == "Pending"))
            .Select(w => new { w.Id, w.Name }).ToListAsync(ct));
    }

    private static async Task<IResult> ReviewAsync(Guid organizationId, Guid workstreamId, HttpContext http,
        CSweetDbContext db, TimeProvider clock, CancellationToken ct, string? action = null, Guid? after = null)
    {
        var post = HttpMethods.IsPost(http.Request.Method);
        try
        {
            await using var tx = post && db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
            if (await OwnerAsync(db, organizationId, http, ct) is not Guid owner) return Results.Forbid();
            if (!await db.Workstreams.BusinessProjects().AnyAsync(w => w.OrganizationId == organizationId &&
                w.Id == workstreamId, ct)) return Results.NotFound();
            var reviews = new SoftwareReviews(db, organizationId, workstreamId, clock.GetUtcNow());
            if (!post) return Results.Ok(await reviews.ReadAsync(after, ct));
            if (action == "policy")
                await reviews.SetPolicyAsync(owner, await http.Request.ReadFromJsonAsync<SoftwareDelegation>(ct)
                    ?? throw new ArgumentException(), ct);
            else if (action == "decide")
                await reviews.DecideAsync(owner, null, await http.Request.ReadFromJsonAsync<SoftwareDecision>(ct)
                    ?? throw new ArgumentException(), ct);
            else return Results.BadRequest();
            if (tx != null) await tx.CommitAsync(ct);
            return Results.NoContent();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
        { return Results.BadRequest("Check approval scope and selected software."); }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        { return Results.Conflict("Refresh the current review before deciding."); }
    }
}
