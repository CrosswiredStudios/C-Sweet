using CSweet.Compute.Contracts;
using System.Data;
using System.Text.Json;
using CSweet.Application.Compute;
using CSweet.Application.Setup;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Compute;

/// <summary>Records authorized desired state. It never executes workload code or hypervisor commands.</summary>
public sealed partial class ComputeBroker(CSweetDbContext db, IComputeTemplateCatalog templates, TimeProvider clock, IAuditEventWriter audit) : IComputeBroker
{
    internal static readonly JsonSerializerOptions Json = ComputeProtocol.Json;

    public async Task<ComputeEnvironmentView> RequestAsync(Guid organizationId, Guid installationId,
        RequestComputeEnvironment request, CancellationToken token) =>
        await RequestAuditedAsync(organizationId, installationId, request, null, token)
            ?? throw new OfficeCapacityUnavailableException();

    internal Task<ComputeEnvironmentView?> RequestProjectGuestAsync(Guid org, Guid installation,
        RequestComputeEnvironment request, Action<DateTimeOffset> onCapacityWait, CancellationToken token) =>
        RequestAuditedAsync(org, installation, request, onCapacityWait, token);

    private async Task<ComputeEnvironmentView?> RequestAuditedAsync(Guid organizationId, Guid installationId,
        RequestComputeEnvironment request, Action<DateTimeOffset>? onCapacityWait, CancellationToken token)
    {
        var projectGuest = onCapacityWait != null;
        try
        {
            if (projectGuest != (request.DesiredEnvironmentKey?.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal) == true) ||
                projectGuest != (request.IdempotencyKey?.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal) == true))
                throw new UnauthorizedAccessException("Reserved project guest key.");
            return await RequestCoreAsync(organizationId, installationId, request, onCapacityWait, token);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // RequestCore disposes its transaction before recording the rejected attempt.
            // Never store caller keys, specifications or exception text in the ledger.
            await audit.AppendAsync(new AuditEventWriteRequest("compute.admission.rejected.v1",
                Category: "Infrastructure", Outcome: "Rejected", OrganizationId: organizationId,
                EntityType: "ComputeEnvironment", Actor: new("Agent", IdentityVerified: false, InstallationId: installationId),
                ErrorCode: error is UnauthorizedAccessException ? "authority_denied" : "request_rejected",
                OccurredAt: clock.GetUtcNow(), UseAmbientOrganization: false), token);
            throw;
        }
    }

    private async Task<ComputeEnvironmentView?> RequestCoreAsync(Guid organizationId, Guid installationId,
        RequestComputeEnvironment request, Action<DateTimeOffset>? onCapacityWait, CancellationToken token)
    {
        if (request.WorkstreamId == Guid.Empty || !Key(request.DesiredEnvironmentKey) || !Key(request.IdempotencyKey) ||
            request.Specification is not { IsValid: true }) throw new ArgumentException("A bounded compute specification and stable keys are required.");
        // Normalize equivalent network requests before binding both idempotency and logical identity.
        var spec = request.Specification with { Network = request.Specification.NetworkPolicy with
            { PublishedPorts = request.Specification.NetworkPolicy.Ports.Order().ToArray() } };
        var specJson = JsonSerializer.Serialize(spec, Json);
        var digest = Digest(JsonSerializer.Serialize(new { request.WorkstreamId, request.DesiredEnvironmentKey, specification = spec }, Json));
        // Callers retry the same key after concurrency/serialization failure; never manufacture a new key.
        try
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
            await RequireActorAsync(organizationId, installationId, request.WorkstreamId, InfrastructureActions.Provision, token);
            var currentGrants = await GrantsAsync(organizationId, installationId, request.WorkstreamId, token);
            RequireAction(currentGrants, InfrastructureActions.Provision, clock.GetUtcNow());
            var admission = await db.ComputeAdmissions.SingleOrDefaultAsync(x => x.InstallationId == installationId, token);
            if (admission is null) db.ComputeAdmissions.Add(admission = new() { OrganizationId = organizationId, InstallationId = installationId });
            if (admission.OrganizationId != organizationId) throw new UnauthorizedAccessException("The compute admission scope is unavailable.");
            admission.Revision++;
            var receipt = await db.ComputeRequestReceipts.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                x.InstallationId == installationId && x.IdempotencyKey == request.IdempotencyKey, token);
            if (receipt is not null)
            {
                if (receipt.RequestDigest != digest) throw new InvalidOperationException("This request key already has different terms.");
                var prior = await db.ComputeEnvironments.SingleAsync(x => x.Id == receipt.EnvironmentId &&
                    x.OrganizationId == organizationId && x.InstallationId == installationId, token);
                // A replay can reconcile newly reviewed link access without another reservation.
                db.Entry(admission).State = EntityState.Unchanged;
                if (await EnsureLocalLinksAsync(prior, token)) await db.SaveChangesAsync(token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return View(prior);
            }
            var existing = await db.ComputeEnvironments.SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
                x.InstallationId == installationId && x.DesiredEnvironmentKey == request.DesiredEnvironmentKey, token);
            if (existing is not null)
            {
                if (existing.RequestDigest != digest) throw new InvalidOperationException("The desired environment already has different terms.");
                AddReceipt(existing, request.IdempotencyKey, digest);
                await EnsureLocalLinksAsync(existing, token);
                QueueAudit(existing, "Reused", currentGrants.Where(x => x.Action == InfrastructureActions.Provision)
                    .Select(x => new ComputeActionAuthorization(x.Id, x.Revision, x.Action, x.ExpiresAt!.Value)).ToArray());
                await db.SaveChangesAsync(token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return View(existing);
            }
            var active = await RunningReservations(db, organizationId, installationId).CountAsync(token);
            var now = await db.LeaseTimeAsync(clock, token);
            var authority = new List<ComputeActionAuthorization>();
            // Every contributing action must independently accept the complete requested boundary.
            // Never merge an OS allowlist from one grant with resource limits from another.
            foreach (var action in ComputePolicy.RequiredProvisionActions(spec))
            {
                ScopedActionGrant? selected = null;
                foreach (var grant in currentGrants.Where(x => x.Action == action && x.Id != Guid.Empty && x.Revision > 0 && x.ExpiresAt >= spec.ExpiresAt(now)))
                {
                    ComputeGrantConstraints? constraints;
                    try { constraints = JsonSerializer.Deserialize<ComputeGrantConstraints>(grant.ConstraintsJson, Json); }
                    catch (Exception error) when (error is JsonException or NotSupportedException) { continue; }
                    if (constraints?.Allows(spec, active) == true) { selected = grant; break; }
                }
                if (selected is null) throw new UnauthorizedAccessException("Current infrastructure grants do not cover this request.");
                authority.Add(new(selected.Id, selected.Revision, action, selected.ExpiresAt!.Value));
                // Installation capabilities are a separate ceiling for each composed permission.
                await RequireActorAsync(organizationId, installationId, request.WorkstreamId, action, token);
            }
            var registered = await templates.ResolveAsync(organizationId, spec, token);
            if (registered is null && OfficeComputePlacement.IsOfficeTemplate(spec.TemplateId))
            {
                var definition = await db.ComputeTemplates.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
                    x.Enabled && x.TemplateId == spec.TemplateId).Select(x => x.TemplateJson).SingleOrDefaultAsync(token);
                if (definition != null && JsonSerializer.Deserialize<ComputeTemplate>(definition, Json) is { Enabled: true } approved && approved.Matches(spec))
                {
                    // Commit the caller's wait and the Office demand together. No provision
                    // receipt exists yet, so the same request key can resume on availability.
                    onCapacityWait?.Invoke(now);
                    await WaitForOfficeCapacityAsync(organizationId, installationId, request.WorkstreamId, transaction, token);
                    return null;
                }
            }
            if (registered is null) throw new InvalidOperationException("No approved compute template is available.");
            if (!ComputeSpecification.Identifier(registered.ProviderId) || registered.NodeId == Guid.Empty)
                throw new InvalidOperationException("The compute template has no registered provider placement.");
            if (!registered.Template.Matches(spec)) throw new InvalidOperationException("The approved template does not match the requested operating system and architecture.");
            var environment = new ComputeEnvironment
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, InstallationId = installationId,
                WorkstreamId = request.WorkstreamId, DesiredEnvironmentKey = request.DesiredEnvironmentKey,
                IdempotencyKey = request.IdempotencyKey, RequestDigest = digest, SpecificationJson = specJson,
                Persistence = spec.Persistence, ProviderId = registered.ProviderId, ProviderNodeId = registered.NodeId,
                CreatedAt = now, UpdatedAt = now, LeaseExpiresAt = spec.ExpiresAt(now), NextAttemptAt = now
            };
            db.ComputeEnvironments.Add(environment);
            await OfficeComputePlacement.ClearDemandAsync(db, installationId, request.WorkstreamId, token);
            await EnsureLocalLinksAsync(environment, token);
            var provision = new ComputeOperation
            {
                Id = Guid.NewGuid(), OrganizationId = organizationId, InstallationId = installationId,
                EnvironmentId = environment.Id, Generation = environment.Generation, Action = InfrastructureActions.Provision,
                AuthorityJson = JsonSerializer.Serialize(authority, Json), TemplateJson = JsonSerializer.Serialize(registered.Template, Json),
                CreatedAt = now, NextAttemptAt = now
            };
            db.ComputeOperations.Add(provision);
            if (!environment.DesiredEnvironmentKey.StartsWith(RepositoryGuest.Prefix, StringComparison.Ordinal))
                await ComputeSoftware.HoldAsync(db, environment, provision, now, token);
            AddReceipt(environment, request.IdempotencyKey, digest);
            QueueAudit(environment, provision.Status == "Blocked" ? "Blocked" : "Accepted", authority);
            // SaveChanges captures the semantic wake in this same transaction.
            await db.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
            return View(environment);
        }
        catch { db.ChangeTracker.Clear(); throw; }
    }

    internal static IQueryable<ComputeEnvironment> RunningReservations(CSweetDbContext database, Guid business, Guid installation) =>
        database.ComputeEnvironments.Where(e => e.OrganizationId == business && e.InstallationId == installation &&
            e.TeardownConfirmedAt == null && (e.State != ComputeLifecycleState.Stopped || e.DesiredState == ComputeDesiredState.Running ||
                !OfficeComputePlacement.OfficeProviders.Contains(e.ProviderId!)));

    private async Task WaitForOfficeCapacityAsync(Guid organizationId, Guid installationId, Guid projectId,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction, CancellationToken token)
    {
        await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, clock).LockAsync(organizationId, token);
        await OfficeComputePlacement.TrackDemandAsync(db, organizationId, installationId, projectId, clock.GetUtcNow(), token);
        await db.SaveChangesAsync(token);
        if (transaction != null) await transaction.CommitAsync(token);
    }

    internal Task RequireActorAsync(Guid organizationId, Guid installationId, Guid workstreamId, string action, CancellationToken token, Guid? environmentId = null) =>
        RequireActorActionsAsync(organizationId, installationId, workstreamId, [action], token, environmentId);

    // One fresh actor and project check per request. All capabilities must belong to that same installation.
    internal async Task RequireActorActionsAsync(Guid organizationId, Guid installationId, Guid workstreamId,
        IReadOnlyList<string> actions, CancellationToken token, Guid? environmentId)
    {
        if (actions.Count == 0) throw new UnauthorizedAccessException("A compute capability is required.");
        var requiresProject = actions.Any(action => action is not
            (InfrastructureActions.Read or InfrastructureActions.List or InfrastructureActions.Stop or InfrastructureActions.Destroy));
        if (requiresProject)
        {
            // Admissions hold a shared business-row lock until their transaction
            // commits. Persisting deletion intent waits for earlier admissions, and
            // later requests cannot create more resources behind the cleanup pass.
            var organization = db.Database.IsNpgsql()
                ? await db.CoreOrganizations.FromSqlInterpolated(
                    $"SELECT * FROM \"CoreOrganizations\" WHERE \"Id\" = {organizationId} FOR SHARE")
                    .AsNoTracking().SingleOrDefaultAsync(token)
                : await db.CoreOrganizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == organizationId, token);
            if (organization?.Status is OrganizationStatus.Deleting or OrganizationStatus.DeletionFailed)
                throw new InvalidOperationException("The business is being deleted; new compute activity is unavailable.");
        }
        var installation = await db.AgentInstallations.AsNoTracking().Where(x => x.Id == installationId &&
                x.IsEnabled && x.RevisionStatus == PluginRevisionStatus.Active && x.SetupState == PluginSetupState.Ready)
            .Select(x => new { x.BusinessId, x.Grant!.RequiredCapabilitiesJson }).SingleOrDefaultAsync(token);
        if (installation is null || !Guid.TryParse(installation.BusinessId, out var business) || business != organizationId ||
            JsonSerializer.Deserialize<string[]>(installation.RequiredCapabilitiesJson ?? "[]") is not { } capabilities ||
            !actions.All(action => capabilities.Contains(action, StringComparer.Ordinal)))
            throw new UnauthorizedAccessException("The installation does not have this compute capability.");
        var actor = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
                x.AgentInstallationId == installationId && x.IsActive && x.ArchivedAt == null && x.EmployeeType == EmployeeType.Agent)
            .Select(x => new { x.Id, Legacy = environmentId.HasValue && db.LegacyProjectComputeAuthorizations.Any(a =>
                a.OrganizationId == organizationId && a.InstallationId == installationId && a.EnvironmentId == environmentId) })
            .SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("A current agent employee is required.");
        var workstream = await db.Workstreams.AsNoTracking().Where(x => x.Id == workstreamId && x.OrganizationId == organizationId)
            .Select(x => new {
                Allowed = x.AccountableManagerOrganizationUserId == actor.Id ||
                    db.WorkstreamSupervisionAssignments.Any(s => s.WorkstreamId == x.Id &&
                        s.SupervisorOrganizationUserId == actor.Id && s.EndsAt == null) ||
                    db.WorkstreamTeamAssignments.Any(t => t.WorkstreamId == x.Id && t.EndsAt == null &&
                        db.TeamMemberships.Any(m => m.TeamId == t.TeamId && m.OrganizationUserId == actor.Id && m.EndedAt == null))
            }).SingleOrDefaultAsync(token)
            ?? throw new UnauthorizedAccessException("The Workstream is unavailable.");
        var projectPolicy = new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, clock);
        var legacyEnvironment = actor.Legacy &&
            await db.CoreWorkTasks.AnyAsync(t => t.OrganizationId == organizationId && t.AssignedAgentInstallationId == installationId && t.ArchivedAt == null &&
                t.Status != CSweet.Domain.Core.WorkTaskStatus.Completed && t.Status != CSweet.Domain.Core.WorkTaskStatus.Cancelled &&
                db.LegacyDevelopmentAuthorizations.Any(a => a.WorkItemId == t.Id && a.OrganizationId == organizationId), token);
        if (requiresProject && !legacyEnvironment && await projectPolicy.RequiresProjectAsync(organizationId, installationId, token))
        {
            var board = await db.WorkBoards.Where(x => x.OrganizationId == organizationId && x.WorkstreamId == workstreamId && x.ArchivedAt == null).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token);
            if (board is null) throw new InvalidOperationException("project.required: Select an active project before provisioning or executing compute.");
            await projectPolicy.RequireAsync(organizationId, actor.Id, board.Value, token);
        }
        if (!workstream.Allowed)
            throw new UnauthorizedAccessException("The Workstream is outside the employee scope.");
    }

    internal async Task<List<ScopedActionGrant>> GrantsAsync(Guid organizationId, Guid installationId, Guid workstreamId, CancellationToken token)
    {
        var now = await db.LeaseTimeAsync(clock, token);
        // Delegated infrastructure authority is unavailable until ancestor constraints can be verified.
        var grants = await db.ScopedActionGrants.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            x.SubjectKind == GrantSubjectKind.AgentInstallation && x.SubjectId == installationId && x.ParentGrantId == null &&
            x.RevokedAt == null && x.GrantedAt <= now && x.ExpiresAt > now &&
            (x.ScopeKind == GrantScopeKind.Organization || x.ScopeKind == GrantScopeKind.Workstream && x.ScopeId == workstreamId))
            .OrderBy(x => x.Id).ToListAsync(token);
        if (grants.Any(ComputeLocalLinkGrants.IsHiringGrant))
        {
            var installation = await db.AgentInstallations.AsNoTracking().Include(x => x.Grant).Include(x => x.PackageVersion)
                .SingleOrDefaultAsync(x => x.Id == installationId, token);
            if (installation is null || !ComputeLocalLinkGrants.IsApproved(installation))
                grants.RemoveAll(ComputeLocalLinkGrants.IsHiringGrant);
        }
        return grants;
    }

    private static void RequireAction(IEnumerable<ScopedActionGrant> grants, string action, DateTimeOffset now)
    {
        if (!grants.Any(x => x.Action == action && x.Id != Guid.Empty && x.Revision > 0 && x.ExpiresAt > now))
            throw new UnauthorizedAccessException("A current scoped infrastructure action grant is required.");
    }

    private void QueueAudit(ComputeEnvironment environment, string outcome, IReadOnlyList<ComputeActionAuthorization> authority,
        string action = InfrastructureActions.Provision, bool businessDeletion = false)
    {
        var id = Guid.NewGuid();
        var request = new AuditEventWriteRequest(action == InfrastructureActions.Provision ? "compute.admission.v1" : "compute.lifecycle.v1", Category: "Infrastructure", Outcome: outcome,
            OrganizationId: environment.OrganizationId, EntityType: "ComputeEnvironment", EntityId: environment.Id,
            Actor: businessDeletion ? new("Platform") : new("Agent", InstallationId: environment.InstallationId), OccurredAt: clock.GetUtcNow(),
            MetadataJson: JsonSerializer.Serialize(new { action,
                workstreamId = environment.WorkstreamId, environment.Generation, environment.RequestDigest, grants = authority,
                authoritySource = businessDeletion ? "business-deletion" : "agent-grants" }),
            UseAmbientOrganization: false, EventId: id);
        db.AuditOutbox.Add(new() { Id = id, CreatedAt = clock.GetUtcNow(), RequestJson = JsonSerializer.Serialize(request) });
    }

    private void AddReceipt(ComputeEnvironment environment, string key, string digest) => db.ComputeRequestReceipts.Add(new()
    {
        Id = Guid.NewGuid(), OrganizationId = environment.OrganizationId, InstallationId = environment.InstallationId,
        EnvironmentId = environment.Id, IdempotencyKey = key, RequestDigest = digest, CreatedAt = clock.GetUtcNow()
    });

    internal static string Digest(string text) => ComputeProtocol.Digest(text);
    internal static ComputeEnvironmentView View(ComputeEnvironment environment) => new(environment.Id, environment.Revision,
        environment.Generation, environment.DesiredState, environment.State, environment.Persistence,
        environment.CreatedAt, environment.LeaseExpiresAt, environment.LastFailureCode, environment.DesiredEnvironmentKey);
    private static bool Key(string? value) => value is { Length: > 0 and <= 160 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
}
