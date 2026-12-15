using System.Text.Json;
using CSweet.Api.Auth;
using CSweet.Application.Compute;
using CSweet.Compute.Contracts;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Compute;

public static class ComputeNetworkGrantEndpoints
{
    public sealed record LocalLinkRequest(bool Enabled);
    internal static readonly string[] Actions = ComputeLocalLinkGrants.Actions;
    internal static Guid GrantId(Guid environment, string action) => ComputeLocalLinkGrants.GrantId(environment, action);

    public static IEndpointRouteBuilder MapComputeNetworkGrantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/organizations/{organizationId:guid}/compute/{environmentId:guid}/release", async
            (Guid organizationId, Guid environmentId, HttpContext http, CSweetDbContext db, IComputeBroker broker, CancellationToken ct) =>
        {
            if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
            try { await ReleaseAsync(db, broker, organizationId, user, environmentId, ct); return Results.NoContent(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "The resource changed. Refresh Compute before releasing it." }); }
        }).RequireAuthorization();
        endpoints.MapPost("/api/organizations/{organizationId:guid}/compute/{environmentId:guid}/power/{action}", async
            (Guid organizationId, Guid environmentId, string action, long generation, HttpContext http, CSweetDbContext db, IComputeBroker broker, CancellationToken ct) =>
        {
            if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
            if (generation < 1 || action is not ("start" or "stop")) return Results.BadRequest();
            try
            {
                await OwnerLifecycleAsync(db, broker, organizationId, user, environmentId,
                    action == "start" ? InfrastructureActions.Start : InfrastructureActions.Stop, generation, ct);
                return Results.NoContent();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Check the instance state and available Office capacity." }); }
        }).RequireAuthorization();
        endpoints.MapPut("/api/organizations/{organizationId:guid}/compute/{environmentId:guid}/local-link", async
            (Guid organizationId, Guid environmentId, LocalLinkRequest request, HttpContext http, CSweetDbContext db,
                ComputeGrantAdministration grants, CancellationToken ct) =>
        {
            if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
            try { await SetLocalLinkAsync(db, grants, organizationId, user, environmentId, request.Enabled, ct); return Results.NoContent(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "The resource or its permissions changed. Refresh Compute." }); }
        }).RequireAuthorization();
        endpoints.MapPut("/api/organizations/{organizationId:guid}/compute/{environmentId:guid}/restore-grants/{operationId:guid}", async
            (Guid organizationId, Guid environmentId, Guid operationId, bool enabled, bool? project, HttpContext http, CSweetDbContext db,
                ComputeGrantAdministration grants, CancellationToken ct) =>
        {
            if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
            try { await SetRestoreAsync(db, grants, organizationId, user, environmentId, operationId, enabled, ct, project == true); return Results.NoContent(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Refresh the workspace and check its current restore." }); }
        }).RequireAuthorization();
        endpoints.MapDelete("/api/organizations/{organizationId:guid}/compute/package-approvals/{projectId:guid}", async
            (Guid organizationId, Guid projectId, long revision, HttpContext http, CSweetDbContext db, CancellationToken ct) =>
        {
            if (http.User.GetApplicationUserId() is not { } user) return Results.Unauthorized();
            try { await RevokeProjectAsync(db, organizationId, projectId, user, revision, ct); return Results.NoContent(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        }).RequireAuthorization();
        return endpoints;
    }

    internal static ComputeWorkload? RecoverableRestore(ComputeOperation? operation)
    {
        if (operation is not { Action: InfrastructureActions.Execute, WorkloadJson: { } json }) return null;
        if (!ComputeBroker.WasDeniedBeforeDispatch(operation) &&
            !(operation is { Status: "Completed", ResultJson: { } result } &&
              JsonSerializer.Deserialize<ComputeWorkloadResult>(result, ComputeProtocol.Json) is { ErrorCode: "outcome-unknown" or "dependency-authority-denied" or "dependency-fetch-failed" or "guest-unavailable" })) return null;
        return JsonSerializer.Deserialize<ComputeWorkload>(json, ComputeProtocol.Json) is { NodeDependencies: not null, Command: not null } workload
            ? workload.Validate("linux") : null;
    }

    internal static async Task SetRestoreAsync(CSweetDbContext db, ComputeGrantAdministration grants, Guid business,
        Guid user, Guid environmentId, Guid operationId, bool enabled, CancellationToken ct, bool project = false)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == business && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.PermissionLevel == OrganizationPermissionLevel.Owner && x.IsActive && x.ArchivedAt == null, ct))
            throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
        var environment = await db.ComputeEnvironments.AsNoTracking().SingleAsync(e => e.Id == environmentId && e.OrganizationId == business &&
            e.DesiredState == ComputeDesiredState.Running && e.TeardownConfirmedAt == null && e.LeaseExpiresAt > DateTimeOffset.UtcNow, ct);
        var prior = await db.ScopedActionGrants.AsNoTracking().SingleOrDefaultAsync(g => g.Id == operationId, ct);
        var recorded = prior is null ? null : JsonSerializer.Deserialize<ComputeGrantConstraints>(prior.ConstraintsJson, ComputeProtocol.Json);
        if (prior is not null && (prior.OrganizationId != business || prior.SubjectId != environment.InstallationId ||
            prior.ScopeId != environment.WorkstreamId || prior.Action != InfrastructureActions.Outbound ||
            recorded is not { IsRestoreScope: true } || recorded.EnvironmentId != environment.Id))
            throw new UnauthorizedAccessException();
        if (!enabled)
        {
            if (prior is { RevokedAt: null } && recorded is not null)
                await grants.PutAsync(business, prior.Id, new(prior.Revision, environment.InstallationId, environment.WorkstreamId,
                    InfrastructureActions.Outbound, recorded, environment.LeaseExpiresAt, false), ct);
            if (tx != null) await tx.CommitAsync(ct);
            return;
        }
        var operation = await db.ComputeOperations.AsNoTracking().SingleAsync(o => o.Id == operationId && o.EnvironmentId == environment.Id &&
            o.Generation == environment.Generation && o.InstallationId == environment.InstallationId && o.OrganizationId == business, ct);
        var restore = RecoverableRestore(operation) ?? throw new InvalidOperationException("The current operation has no recoverable restore.");
        var spec = JsonSerializer.Deserialize<ComputeSpecification>(environment.SpecificationJson, ComputeProtocol.Json)!;
        var scope = ComputeGrantConstraints.ForRestore(spec, environment.Id, restore) with { FromProjectPackages = project };
        if (project)
        {
            var approver = await db.CoreOrganizationUsers.SingleAsync(m => m.OrganizationId == business &&
                m.ApplicationUserId == user && m.IsActive && m.ArchivedAt == null, ct);
            var policy = await db.ComputeProjectPackages.SingleOrDefaultAsync(p =>
                p.OrganizationId == business && p.WorkstreamId == environment.WorkstreamId, ct);
            if (policy == null) db.ComputeProjectPackages.Add(policy = new()
                { OrganizationId = business, WorkstreamId = environment.WorkstreamId });
            var pins = JsonSerializer.Deserialize<ComputeNodePackage[]>(policy.PinsJson, ComputeProtocol.Json)!;
            var merged = pins.Union(restore.NodeDependencies!.Packages).ToArray();
            if (merged.Length > 2048) throw new InvalidOperationException("Review the project's package approvals.");
            if (merged.Length != pins.Length)
            {
                policy.PinsJson = JsonSerializer.Serialize(merged, ComputeProtocol.Json);
                policy.ApprovedBy = approver.Id;
                policy.UpdatedAt = DateTimeOffset.UtcNow;
                policy.Revision++;
            }
        }
        if (!scope.Allows(spec, 0)) throw new InvalidOperationException("The workspace must be offline.");
        if (prior is null)
            await grants.PutAsync(business, operation.Id, new(0, environment.InstallationId, environment.WorkstreamId,
                InfrastructureActions.Outbound, scope, environment.LeaseExpiresAt), ct);
        else if (prior.RevokedAt is not null || recorded?.DependencyManifestDigest != scope.DependencyManifestDigest)
            throw new InvalidOperationException("This restore authorization is closed or has changed.");
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }

    internal static async Task RevokeProjectAsync(CSweetDbContext db, Guid org, Guid project, Guid user, long revision, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
        var owner = await db.CoreOrganizationUsers.SingleOrDefaultAsync(x => x.OrganizationId == org && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null && x.PermissionLevel == OrganizationPermissionLevel.Owner, ct)
            ?? throw new UnauthorizedAccessException();
        var policy = await db.ComputeProjectPackages.SingleAsync(x => x.OrganizationId == org && x.WorkstreamId == project, ct);
        if (policy.Revision != revision) throw new InvalidOperationException();
        policy.PinsJson = "[]";
        policy.UpdatedAt = DateTimeOffset.UtcNow;
        policy.ApprovedBy = owner.Id;
        policy.Revision++;
        var grants = await db.ScopedActionGrants.Where(g => g.OrganizationId == org && g.ScopeId == project &&
            g.Action == InfrastructureActions.Outbound && g.RevokedAt == null).ToListAsync(ct);
        foreach (var grant in grants)
            if (JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, ComputeProtocol.Json) is { FromProjectPackages: true })
            {
                grant.RevokedAt = policy.UpdatedAt;
                grant.Revision++;
            }
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }

    internal static Task ReleaseAsync(CSweetDbContext db, IComputeBroker broker, Guid business, Guid user, Guid environmentId, CancellationToken ct) =>
        OwnerLifecycleAsync(db, broker, business, user, environmentId, InfrastructureActions.Destroy, null, ct);

    internal static async Task OwnerLifecycleAsync(CSweetDbContext db, IComputeBroker broker, Guid business, Guid user,
        Guid environmentId, string action, long? generation, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == business && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.PermissionLevel == OrganizationPermissionLevel.Owner && x.IsActive && x.ArchivedAt == null, ct))
            throw new UnauthorizedAccessException();
        var environment = await db.ComputeEnvironments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == environmentId && x.OrganizationId == business, ct)
            ?? throw new UnauthorizedAccessException();
        if (environment.DesiredState == ComputeDesiredState.Destroyed || environment.TeardownConfirmedAt is not null) return;
        await broker.ChangeLifecycleAsync(business, environment.InstallationId,
            new(environment.Id, generation ?? environment.Generation, action, action == InfrastructureActions.Destroy
                ? $"owner-release:{environment.Id:N}:{environment.Generation}" : $"owner-power:{action}:{environment.Id:N}:{generation}"), ct);
    }

    internal static async Task SetLocalLinkAsync(CSweetDbContext db, ComputeGrantAdministration grants, Guid business,
        Guid user, Guid environmentId, bool enabled, CancellationToken ct)
    {
        if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == business && x.ApplicationUserId == user &&
            x.EmployeeType == EmployeeType.Human && x.PermissionLevel == OrganizationPermissionLevel.Owner && x.IsActive && x.ArchivedAt == null, ct))
            throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var environment = await db.ComputeEnvironments.SingleOrDefaultAsync(x => x.Id == environmentId && x.OrganizationId == business, ct)
            ?? throw new UnauthorizedAccessException();
        if (environment.LeaseExpiresAt <= DateTimeOffset.UtcNow || environment.TeardownConfirmedAt is not null ||
            environment.DesiredState == ComputeDesiredState.Destroyed || environment.State is ComputeLifecycleState.Destroyed or ComputeLifecycleState.Destroying)
            throw new InvalidOperationException();
        var installation = await db.AgentInstallations.Include(x => x.Grant).SingleAsync(x => x.Id == environment.InstallationId, ct);
        var approved = JsonSerializer.Deserialize<HashSet<string>>(installation.Grant?.RequiredCapabilitiesJson ?? "[]") ?? [];
        if (enabled && (!installation.IsEnabled || !Actions.All(approved.Contains))) throw new InvalidOperationException();
        var spec = JsonSerializer.Deserialize<ComputeSpecification>(environment.SpecificationJson, ComputeProtocol.Json)!;
        // Local publishing is confined to guest port 8080 and this environment's lease. It
        // conveys neither an outbound path nor a public listener, and cannot provision another VM.
        var constraints = new ComputeGrantConstraints(1, spec.Resources, 1, spec.LifetimeSeconds,
            [spec.OperatingSystem], [spec.Architecture], [spec.TemplateId], AllowOutbound: spec.NetworkPolicy.AllowOutbound,
            AllowedPublishedPorts: [8080], EnvironmentId: environment.Id);
        foreach (var action in Actions)
        {
            var id = GrantId(environment.Id, action);
            var prior = await db.ScopedActionGrants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            await grants.PutAsync(business, id, new(prior?.Revision ?? 0, environment.InstallationId, environment.WorkstreamId,
                action, constraints, environment.LeaseExpiresAt, enabled), ct);
        }
        var wakeId = Guid.NewGuid();
        db.AgentPlatformEventOutbox.Add(new() { Id = wakeId, OrganizationId = business, TargetInstallationId = environment.InstallationId,
            EventType = "com.csweet.compute.changed.v1", DataJson = JsonSerializer.Serialize(new { environmentId, revision = environment.Revision }),
            IdempotencyKey = $"network-grant:{wakeId:N}", Status = AgentPlatformEventOutboxStatus.Pending,
            OccurredAt = DateTimeOffset.UtcNow, NextAttemptAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }
}
