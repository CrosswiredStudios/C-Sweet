using System.Net;
using System.Security.Cryptography;
using System.Text;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Api.Core;

internal static class OperatorEndpoints
{
    internal static void MapOperatorEndpoints(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
            // Skip the browser cookie fallback. The handler requires its own observer grant.
            app.MapGet("/api/operator/v1/projects", ListProjectsAsync).AllowAnonymous();
    }

    // This grant is only valid here. Never issue an application principal or cookie.
    internal static async Task<IResult> ListProjectsAsync(HttpContext http, IConfiguration configuration,
        CSweetDbContext db, CancellationToken token, Guid? after = null, int limit = 20)
    {
        http.Response.Headers.CacheControl = "no-store";
        var config = configuration.GetSection("CSweet:Operator");
        var now = DateTimeOffset.UtcNow;
        if (!http.Request.IsHttps || http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)
            || !Guid.TryParse(config["OrganizationId"], out var org) || org == Guid.Empty
            || !Guid.TryParse(config["MemberId"], out var member) || member == Guid.Empty
            || !DateTimeOffset.TryParseExact(config["ExpiresAt"], "O", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var expiry) || expiry <= now
            || config["TokenSha256"] is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
            return Results.NotFound();

        var header = http.Request.Headers.Authorization.ToString();
        if (header.Length != 71 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),
                SHA256.HashData(Encoding.UTF8.GetBytes(header[7..]))))
            return Results.Unauthorized();

        if (limit is < 1 or > 50) return Results.BadRequest();
        var actor = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == member && x.OrganizationId == org && x.IsActive && x.ArchivedAt == null &&
            x.EmployeeType == EmployeeType.Human && x.ApplicationUserId != null, token);
        if (actor is null) return Results.StatusCode(StatusCodes.Status403Forbidden);

        var query = ArtifactDocumentService.AccessibleProjects(db, actor).AsNoTracking();
        if (after is { } cursor) query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        var rows = await query.OrderBy(x => x.Id).Take(limit + 1).Select(x => new
        {
            x.Id, x.Name, Status = x.Status.ToString(), x.Revision, x.UpdatedAt,
            PendingDecisions = db.WorkstreamDecisions.Count(d => d.OrganizationId == org &&
                d.WorkstreamId == x.Id && d.Status == W.DecisionStatuses.Pending)
        }).ToListAsync(token);
        return Results.Ok(new
        {
            OrganizationId = org, ObservedAt = now, Projects = rows.Take(limit),
            NextCursor = rows.Count > limit ? rows[limit - 1].Id : (Guid?)null
        });
    }
}
