using CSweet.Api.Auth;
using CSweet.Application.Core;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Finance;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Core;

public static class FinanceEndpoints
{
    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/organizations/{organizationId:guid}/finance").RequireAuthorization();
        var portal = routes.MapGroup("/api/finance/reviewer").RequireAuthorization();
        portal.MapPost("/pair", (HttpContext http, BankFeedService banks, CancellationToken ct) =>
            Verified(http, async user => Results.Ok(await banks.CreatePairingAsync(user,ct))));
        portal.MapGet("/reports", (HttpContext http, BankFeedService banks, CancellationToken ct) =>
            Verified(http, async user => Results.Ok(await banks.ExternalReviewsAsync(user,ct))));
        group.MapGet("/alerts", (Guid organizationId, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.FinanceAlertsAsync(organizationId,actor,ct)),ct));
        group.MapGet("/directory", (Guid organizationId, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, _) => Results.Ok(await banks.DirectoryAsync(organizationId, actor, ct)), ct));
        // POST searches keep merchant names and notes out of URLs and request logs.
        group.MapPost("/{scope}/activity", (Guid organizationId, string scope, FinanceQuery query, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, _) => Results.Ok(await banks.WorkspaceAsync(organizationId, actor, Personal(scope), query, ct)), ct));
        group.MapPost("/{scope}/export", (Guid organizationId, string scope, FinanceQuery query, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, _) => Results.Ok(await banks.WorkspaceCsvAsync(organizationId, actor, Personal(scope), query, ct)), ct));
        group.MapPut("/{scope}/budget", (Guid organizationId, string scope, FinanceBudget budget, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, _) =>
            {
                await banks.UpdateBudgetAsync(organizationId, actor, Personal(scope), budget, ct);
                return Results.NoContent();
            }, ct));
        group.MapPut("/{scope}/review", (Guid organizationId, string scope, FinanceChange change, HttpContext http, CSweetDbContext db, BankFeedService banks,
            IArtifactDocumentService documents, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, user) =>
            {
                var personal = Personal(scope);
                if (change.Review?.DocumentId is Guid document)
                {
                    if (personal) throw new UnauthorizedAccessException();
                    var detail = await documents.GetAsync(organizationId, new(user), document, ct);
                    if (detail == null || detail.Document.ArchivedAt != null ||
                        !detail.Revisions.Any(x => x.Id == change.Review.DocumentRevisionId))
                        throw new ArgumentException("Choose an accessible document revision.");
                }
                await banks.UpdatePostingAsync(organizationId, actor, personal, change, ct);
                return Results.NoContent();
            }, ct)).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(6000000));
        group.MapGet("/{scope}/receipts/{revision:guid}/{reference}", (Guid organizationId, string scope, Guid revision, string reference, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId, http, db, async (actor, _) =>
            {
                var file = await banks.ReceiptAsync(organizationId, actor, Personal(scope), reference, revision, ct);
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(file.Content, "application/octet-stream", "receipt." + file.Type.Split('/')[1]);
            }, ct));
        var books = group.MapGroup("/{scope}/books/{currency}");
        books.MapPost("/provider-report", (Guid organizationId, string scope, string currency, ProviderPeriod period,
            HttpContext http, CSweetDbContext db, BankFeedService banks, FinanceProviderClient provider, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.ProviderReportAsync(
                organizationId,actor,Personal(scope),currency,period,provider,ct)),ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        books.MapPost("/provider-match", (Guid organizationId, string scope, string currency, ProviderMatchRequest request,
            HttpContext http, CSweetDbContext db, BankFeedService banks, FinanceProviderClient provider, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.MatchProviderAsync(
                organizationId,actor,Personal(scope),currency,request,provider,ct)),ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        group.MapGet("/portfolio/{currency}/{year:int}", (Guid organizationId, string currency, int year, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.CompanyFiguresAsync(organizationId,actor,currency,year,ct)),ct));
        group.MapGet("/members", (Guid organizationId, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.BookMembersAsync(organizationId,ct)),ct));
        group.MapGet("/shared", (Guid organizationId, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.SharedAsync(organizationId,actor,ct)),ct));
        books.MapGet("", (Guid organizationId, string scope, string currency, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.ReadBookAsync(organizationId,actor,Personal(scope),currency,ct)),ct));
        books.MapPost("", (Guid organizationId, string scope, string currency, BookChange change, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.ChangeBookAsync(organizationId,actor,Personal(scope),currency,change,ct)),ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(6000000));
        books.MapPost("/trades/preview", (Guid organizationId, string scope, string currency, BookChange change, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.PreviewTradesAsync(organizationId,actor,Personal(scope),currency,change,ct)),ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(6000000));
        books.MapPost("/review-packet", (Guid organizationId, string scope, string currency,
            FinanceReviewRequest request, HttpContext http, CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) =>
            {
                var personal=Personal(scope);
                var view=await banks.ReadBookAsync(organizationId,actor,personal,currency,ct);
                return Results.Ok(FinanceHandoffs.Prepare(view,personal,request));
            },ct)).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64000));
        books.MapGet("/backup", (Guid organizationId, string scope, string currency, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.BackupAsync(organizationId,actor,Personal(scope),currency,ct)),ct));
        books.MapPost("/restore", (Guid organizationId, string scope, string currency, BookBackup backup, HttpContext http,
            CSweetDbContext db, BankFeedService banks, CancellationToken ct) =>
            Execute(organizationId,http,db,async (actor,_) => Results.Ok(await banks.RestoreBookAsync(organizationId,actor,Personal(scope),currency,backup,ct)),ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(35000000));
        return routes;
    }

    private static async Task<IResult> Verified(HttpContext http, Func<Guid, Task<IResult>> operation)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.GetApplicationUserId() is not Guid user) return Results.Unauthorized();
        try { return await operation(user); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
    }

    private static bool Personal(string scope) => scope switch
    {
        "business" => false,
        "personal" => true,
        _ => throw new KeyNotFoundException()
    };

    private static async Task<IResult> Execute(Guid org, HttpContext http, CSweetDbContext db, Func<Guid, Guid, Task<IResult>> action, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.GetApplicationUserId() is not Guid user) return Results.Unauthorized();
        var member = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == org && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (member is not Guid actor) return Results.Forbid();
        try { return await action(actor, user); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException ex) { return Results.BadRequest(new { message = ex.Message }); }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
        {
            return Results.Conflict(new { message = "Records changed. Refresh Finance and check before retrying." });
        }
    }
}
