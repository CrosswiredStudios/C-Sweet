using CSweet.Api.Auth;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Infrastructure.BusinessAffairs;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

public static class BusinessAffairsEndpoints
{
    public static IEndpointRouteBuilder MapBusinessAffairsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/administration/business-affairs/test", (HttpContext http, CancellationToken ct) =>
            Execute(http, async _ =>
            {
                try
                {
                    var storage = http.RequestServices.GetRequiredService<AffairsStorage>();
                    return Results.Ok(await storage.TestAsync(ct));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            }))
            .RequireAuthorization("HostAdministration");
        var group = endpoints.MapGroup("/api/organizations/{organizationId:guid}/business-affairs").RequireAuthorization();
        group.MapGet("", (Guid organizationId, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => Results.Ok(await service.ReadAsync(organizationId, user, ct))));
        group.MapPost("/california/search", (Guid organizationId, CaliforniaSearch input, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => await service.CaliforniaSearchAsync(organizationId, user, input, ct) is { } matches
                ? Results.Ok(matches) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable)));
        group.MapPost("/changes", (Guid organizationId, AffairsChange input, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user =>
            {
                await service.ChangeAsync(organizationId, user, input, ct);
                return Results.NoContent();
            }));
        group.MapPost("/protect", (Guid organizationId, long revision, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user =>
            {
                await service.ReprotectAsync(organizationId, user, revision, ct);
                return Results.NoContent();
            }));
        group.MapPost("/ein/reveal", (Guid organizationId, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => Results.Ok(await service.RevealAsync(organizationId, user, ct))));
        group.MapPost("/originals/{id:guid}", (Guid organizationId, Guid id, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => Results.Ok(await service.DownloadAsync(organizationId, user, id, ct))));
        group.MapPost("/originals/{id:guid}/review", (Guid organizationId, Guid id, IntakeRequest input, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => Results.Ok(await service.ReviewOriginalAsync(organizationId, user, id, input, ct))));
        group.MapPost("/packet", (Guid organizationId, PacketRequest input, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user => Results.Ok(await service.PacketAsync(organizationId, user, input, ct))));
        group.MapPost("/reminder", (Guid organizationId, AffairsReminder input, HttpContext http, AffairsService service, CancellationToken ct) =>
            Execute(http, async user =>
            {
                await service.SetReminderAsync(organizationId, user, input, ct);
                return Results.NoContent();
            }));
        return endpoints;
    }

    private static async Task<IResult> Execute(HttpContext http, Func<Guid, Task<IResult>> action)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
        try { return await action(user); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (AffairsStorageUnavailableException ex) { return Results.Json(new { message = ex.Message }, statusCode: 503); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return Results.Json(new { message = "Protected data is unavailable. Check the key rings and backups." }, statusCode: 503);
        }
        catch (ArgumentException ex) { return Results.BadRequest(new { message = ex.Message }); }
        catch (DbUpdateException) { return Results.Conflict(new { message = "The record changed. Refresh before saving." }); }
    }
}
