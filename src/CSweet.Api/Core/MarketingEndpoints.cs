using System.Net;
using System.Threading.RateLimiting;
using CSweet.Api.Auth;
using CSweet.Application.GenAi;
using CSweet.Contracts.Marketing;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Marketing;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace CSweet.Api.Core;

public static class MarketingEndpoints
{
    public static void AddMarketing(this IServiceCollection services)
    {
        services.AddHostedService<CampaignReviewWorker>();
        services.AddRateLimiter(options => options.AddPolicy("campaign-traffic", ctx =>
            RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 90 })));
    }

    public static void MapMarketingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/core/organizations/{org:guid}/marketing").RequireAuthorization();
        group.AddEndpointFilter(async (context,next) =>
        {
            if (!context.HttpContext.User.GetApplicationUserId().HasValue) return Results.Forbid();
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            try { return await next(context); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DbUpdateException) { return Results.Conflict("The campaign changed. Reload before trying again."); }
            catch (ArgumentException e) { return Results.BadRequest(e.Message); }
        });
        group.MapGet("",(Guid org,HttpContext http,CampaignStudioService studio,CancellationToken ct) =>
            studio.GetAsync(org,http.User.GetApplicationUserId()!.Value,ct));
        group.MapGet("/overview",(Guid org,HttpContext http,CampaignStudioService studio,CancellationToken ct) =>
            studio.Overview(org,http.User.GetApplicationUserId()!.Value,ct));
        group.MapPost("",async (Guid org,HttpContext http,MarketingAction action,CampaignStudioService studio,CancellationToken ct) =>
        {
            var user = http.User.GetApplicationUserId()!.Value;
            await studio.ChangeAsync(org,user,action,ct);
            return await studio.GetAsync(org,user,ct);
        });
        group.MapPost("/links/{id:guid}/rotate",async (Guid org,Guid id,HttpContext http,CampaignStudioService studio,CancellationToken ct) =>
            Results.Ok(new { secret = await studio.Rotate(org,http.User.GetApplicationUserId()!.Value,id,ct) }));

        var landing = app.MapGroup("/campaigns").AllowAnonymous().RequireRateLimiting("campaign-traffic");
        landing.AddEndpointFilter(async (context,next) =>
        {
            var headers = context.HttpContext.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            try { return await next(context); }
            catch (ArgumentException) { return Results.BadRequest("Check the submitted details."); }
            catch (DbUpdateException) { return Results.Conflict("Already recorded or unavailable."); }
        });
        landing.MapGet("/visit/{id:guid}", async (Guid id,CampaignStudioService service,CancellationToken ct) =>
            await service.Visit(id,"view",null,null,ct) is { } page ? Html(id,page) : Results.NotFound());
        landing.MapGet("/visit/{id:guid}/offer",async (Guid id,CampaignStudioService service,CancellationToken ct) =>
        {
            var page = await service.Visit(id,"click",null,null,ct);
            if (string.IsNullOrEmpty(page?.Destination)) return Results.NotFound();
            return Results.Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(page.Destination,
                new Dictionary<string,string?> { ["utm_source"]=page.Source,["utm_campaign"]=id.ToString("N"),["utm_content"]=page.Variant }));
        });
        landing.MapPost("/visit/{id:guid}",async (Guid id,HttpRequest request,CampaignStudioService service,CancellationToken ct) =>
        {
            if (request.ContentType?.Split(';')[0] != "application/x-www-form-urlencoded" || request.ContentLength is null or > 2048)
                return Results.BadRequest();
            var form = await request.ReadFormAsync(ct);
            if (form["permission"] != "yes" || !string.IsNullOrWhiteSpace(form["company"])) return Results.BadRequest();
            return await service.Visit(id,"lead",form["email"],null,ct) is { } page ? Html(id,page,true) : Results.NotFound();
        });
        landing.MapPost("/orders/{id:guid}",async (Guid id,HttpRequest request,Conversion order,CampaignStudioService service,CancellationToken ct) =>
            await service.Visit(id,"order",request.Headers["X-Campaign-Key"],order,ct) == null ? Results.NotFound() : Results.NoContent());
        landing.MapGet("/qr/{id:guid}", async (Guid id,CSweetDbContext db,CampaignStudioService service,CancellationToken ct) =>
        {
            if (service.PublicOrigin == null || !await db.Set<CampaignLink>().AnyAsync(x => x.Id == id && x.Active,ct)) return Results.NotFound();
            using var data = QRCodeGenerator.GenerateQrCode($"{service.PublicOrigin}/campaigns/visit/{id:N}",QRCodeGenerator.ECCLevel.Q);
            using var png = new PngByteQRCode(data);
            return Results.File(png.GetGraphic(10),"image/png","campaign-qr.png");
        });
        landing.MapGet("/media/{org:guid}/{post:guid}/{claim:guid}.{ext}",async (Guid org, Guid post,Guid claim,string ext,
            CampaignStudioService service,IMediaAssetService media,CancellationToken ct) =>
        {
            if (ext is not ("mp4" or "jpg" or "png") || await service.ResolveAsset(org,post,claim,ct) is not Guid asset ||
                await media.OpenReadAsync(asset,org,ct) is not { } file) return Results.NotFound();
            return Results.Stream(file.Content,file.Asset.ContentType,enableRangeProcessing:true);
        });
    }

    private static IResult Html(Guid id,TrackingPage page,bool thanks=false)
    {
        static string Encode(string? value) => WebUtility.HtmlEncode(value ?? "");
        var offer = string.IsNullOrEmpty(page.Destination) ? "" :
            $"<a href=\"{id:N}/offer\">Continue to {Encode(new Uri(page.Destination).Host)} →</a>";
        var promo = string.IsNullOrEmpty(page.Promo) ? "" : $"<p>Use code <strong>{Encode(page.Promo)}</strong></p>";
        var form = thanks ? "<p>Thank you. Your request was received.</p>" : !page.CollectLeads ? "" : """
            <form method="post"><label>Email address<input type="email" name="email" required maxlength="254"></label>
            <input hidden name="company" autocomplete="off"><label><input type="checkbox" name="permission" value="yes" required> Contact me about this offer.</label>
            <button>Request information</button></form>
            """;
        return Results.Content($$"""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>{{Encode(page.Title)}}</title><style>
            body{max-width:38rem;margin:10vh auto;padding:1rem;font:18px/1.55 system-ui;color:#173045;overflow-wrap:anywhere}
            h1{font-size:clamp(2rem,6vw,3.5rem);line-height:1.1}p{white-space:pre-wrap}
            a,button{background:#116054;color:white;display:inline-block;border:none;border-radius:.5rem;font:inherit;padding:.7rem 1.2rem}
            form{margin-top:2rem}label{display:block;margin:1rem 0}input[type=email]{display:block;font:inherit;padding:.6rem;width:90%}
            </style><main><h1>{{Encode(page.Title)}}</h1><p>{{Encode(page.Copy)}}</p>{{promo}}{{offer}}{{form}}</main></html>
            ""","text/html; charset=utf-8");
    }
}

internal sealed class CampaignReviewWorker(IServiceScopeFactory factory,TimeProvider clock,ILogger<CampaignReviewWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30),clock);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
                var now = clock.GetUtcNow();
                var due = await db.Set<CampaignWorkspace>().Where(x => x.NextReview <= now)
                    .OrderBy(x => x.NextReview).Select(x => x.OrganizationId).Take(50).ToListAsync(ct);
                foreach (var org in due)
                {
                    await using var item = factory.CreateAsyncScope();
                    try { await item.ServiceProvider.GetRequiredService<CampaignStudioService>().Review(org,ct); }
                    catch (DbUpdateConcurrencyException) { }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning(ex,"Campaign follow-up failed for {Organization}",org); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning(ex,"Campaign follow-up check failed."); }
        }
    }
}
