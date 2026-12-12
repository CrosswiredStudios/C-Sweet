using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Api.Auth;
using CSweet.Application.Setup;
using CSweet.Contracts.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;

namespace CSweet.Api.Core;

public static class ModelInspectionEndpoints
{
    public static void MapModelInspection(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/core/organizations/{organizationId:guid}/model-inspection").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store, no-transform";
            if (!http.User.GetApplicationUserId().HasValue) return Results.Unauthorized();
            try { return await next(context); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (CryptographicException) { return Results.Conflict(); }
            catch (JsonException) { return Results.Conflict(); }
            catch (InvalidDataException) { return Results.Conflict(); }
            catch (HttpRequestException) { return Results.StatusCode(503); }
        });
        group.MapGet("/runs", (Guid organizationId, Guid employeeId, Guid? attemptId, Guid? workItemId,
            HttpContext http, ModelInspectionAuthorization access, CancellationToken ct) =>
            access.DiscoverAsync(organizationId, http.User.GetApplicationUserId()!.Value, employeeId, attemptId, workItemId, ct));
        group.MapGet("/{runId:guid}", async (Guid organizationId, Guid runId, HttpContext http,
            ModelInspectionAuthorization access, IAuditEventWriter audit, CancellationToken ct) =>
        {
            var user = http.User.GetApplicationUserId()!.Value;
            var run = await access.RequireAsync(organizationId, user, runId, ct);
            await RecordAsync(audit, organizationId, user, runId, "read", ct);
            if (run.MemoryErasedAt != null) return Results.StatusCode(410);
            if (run.CompletedAt == null) return Results.StatusCode(202);
            if (run.EvidenceDigest == null) return Results.NoContent();
            return Results.Ok(await access.ReadAsync(run, ct));
        });
        group.MapGet("/{runId:guid}/stream", SubscribeAsync);
    }

    // A separate entity type avoids treating access records as source evidence during erasure.
    private static Task RecordAsync(IAuditEventWriter audit, Guid org, Guid user, Guid run, string kind, CancellationToken ct) =>
        audit.AppendAsync(new("security.model-inspection." + kind, "SecurityAccess", OrganizationId: org,
            EntityType: "ModelInspection", EntityId: null, CorrelationId: run.ToString("D"),
            Actor: new AuditActor("Human", ApplicationUserId: user)), ct);

    internal static async Task<IResult> SubscribeAsync(Guid organizationId, Guid runId, HttpContext http,
        ModelInspectionAuthorization access, IAuditEventWriter audit, IDataProtectionProvider protection,
        IHttpClientFactory clients, CancellationToken ct)
    {
        var user = http.User.GetApplicationUserId()!.Value;
        var run = await access.RequireAsync(organizationId, user, runId, ct);
        if (run.MemoryErasedAt != null) return Results.StatusCode(410);
        if (run.CompletedAt != null) return Results.NoContent();
        var grant = new ModelStreamGrant(ModelStreamKey.From(run), Guid.NewGuid());
        using var client = clients.CreateClient(nameof(AgentHostBrokerOperationHandler));
        using var request = new HttpRequestMessage(HttpMethod.Get, "internal/model-stream");
        request.Headers.Add("X-Inspection", protection.CreateProtector(ModelStreamKey.Purpose, "grant")
            .ToTimeLimitedDataProtector().Protect(JsonSerializer.Serialize(grant), TimeSpan.FromSeconds(15)));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
        await RecordAsync(audit, organizationId, user, runId, "subscribe", ct);
        var channel = protection.CreateProtector(ModelStreamKey.Purpose, "response", grant.SessionId.ToString("N"));
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        async Task Send(ModelStreamEvent frame)
        {
            await http.Response.WriteAsync($"id: {frame.Sequence}\ndata: {JsonSerializer.Serialize(frame)}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
        var checkAt = DateTimeOffset.MinValue;
        var pending = reader.ReadLineAsync(ct).AsTask();
        using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var tick = heartbeat.WaitForNextTickAsync(ct).AsTask();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.WhenAny(pending, tick);
                if (DateTimeOffset.UtcNow >= checkAt || tick.IsCompleted)
                {
                    var current = await access.RequireAsync(organizationId, user, runId, ct);
                    if (ModelStreamKey.From(current) != grant.Key) throw new UnauthorizedAccessException();
                    if (current.MemoryErasedAt != null)
                    {
                        await Send(new(runId, long.MaxValue, "Erased", null, [], true));
                        break;
                    }
                    checkAt = DateTimeOffset.UtcNow.AddSeconds(2);
                    if (tick.IsCompleted)
                    {
                        if (!await tick) break;
                        tick = heartbeat.WaitForNextTickAsync(ct).AsTask();
                        await http.Response.WriteAsync(": heartbeat\n\n", ct);
                        await http.Response.Body.FlushAsync(ct);
                    }
                }
                if (!pending.IsCompleted) continue;
                if (await pending is not { } line) break;
                var frame = JsonSerializer.Deserialize<ModelStreamEvent>(channel.Unprotect(line));
                if (frame == null || frame.RunId != runId) throw new CryptographicException();
                await Send(frame);
                if (frame.Terminal) break;
                pending = reader.ReadLineAsync(ct).AsTask();
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or KeyNotFoundException or CryptographicException or JsonException)
        {
            await Send(new(runId, long.MaxValue, "Revoked", null, [], true));
        }
        return Results.Empty;
    }
}
