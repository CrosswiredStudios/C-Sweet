using System.Security.Cryptography;
using System.Text.Json;
using CSweet.Compute.Contracts;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.ExecutionGateway;

internal static class OfficeComputeAccessEndpoints
{
    public static void MapOfficeComputeAccess(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/offices/compute/dispatch-access", CheckAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(49152));
    }

    internal static async Task<IResult> CheckAsync(HttpContext http, ExecutionAssignmentSigner signer,
        CSweetDbContext db, ComputePublicationAccess publication, ComputeDependencyAccess dependencies, CancellationToken token)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps || http.Request.ContentLength is not (> 0 and <= 49152))
            return Results.BadRequest();
        try
        {
            var envelope = await http.Request.ReadFromJsonAsync<SignedComputeDispatch>(ComputeProtocol.Json, token);
            if (envelope?.KeyId != signer.KeyId || envelope.PayloadJson is not { Length: > 0 and <= 32768 } ||
                envelope.SignatureBase64 is not { Length: > 0 and <= 512 }) return Results.Unauthorized();
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(signer.ExportPublicKeyBase64()), out _);
            if (!key.VerifyData(ComputeProtocol.DispatchPayload(envelope.PayloadJson),
                    Convert.FromBase64String(envelope.SignatureBase64), HashAlgorithmName.SHA256)) return Results.Unauthorized();
            var claim = JsonSerializer.Deserialize<ComputeDispatchAuthorization>(envelope.PayloadJson, ComputeProtocol.Json);
            if (claim is not { Mode: ComputeDispatchMode.Execute } || !OfficeComputePlacement.IsOfficeProvider(claim.ProviderId) ||
                claim.Action is not (InfrastructureActions.PublishPort or InfrastructureActions.Execute)) return Results.Unauthorized();

            // This receipt can ask only whether its own operation still has access. It never dispatches work.
            var pool = await (from office in db.ExecutionNodes.AsNoTracking()
                              join p in db.ExecutionPools on office.ExecutionPoolId equals p.Id
                              where office.Id == claim.NodeId && office.ApprovedAt != null && office.RevokedAt == null &&
                                  office.CertificateExpiresAt > DateTimeOffset.UtcNow && db.ComputeNodes.Any(n =>
                                      n.Id == office.Id && n.OrganizationId == claim.OrganizationId && n.ProviderId == claim.ProviderId && n.Enabled)
                              select p).SingleOrDefaultAsync(token);
            if (pool == null || !OfficeComputePlacement.Allows(pool, claim.OrganizationId)) return Results.Unauthorized();
            var result = claim.Action == InfrastructureActions.PublishPort
                ? await publication.CheckCurrentAsync(claim.OperationId, claim.OrganizationId, claim.NodeId, claim.ProviderId, token)
                : await dependencies.CheckCurrentAsync(claim.OperationId, claim.OrganizationId, claim.NodeId, claim.ProviderId, token);
            return result.Allowed ? Results.NoContent() : Results.StatusCode(403);
        }
        catch (Exception error) when (error is FormatException or JsonException or CryptographicException)
        { return Results.BadRequest(); }
    }
}
