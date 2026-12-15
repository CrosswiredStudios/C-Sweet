using System.Text.Json;
using CSweet.Api.Auth;
using CSweet.Compute.Contracts;
using CSweet.Contracts.Compute;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Compute;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Api.Compute;

public static class ComputeDashboardEndpoints
{
    public static IEndpointRouteBuilder MapComputeDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapComputeNetworkGrantEndpoints();
        endpoints.MapComputeManagementEndpoints();
        endpoints.MapGet("/api/organizations/{organizationId:guid}/compute", async (Guid organizationId, bool? details,
            HttpContext http, CSweetDbContext db, IConfiguration configuration, IWebHostEnvironment environment,
            ComputeDownloadProgress downloads, CancellationToken token) =>
        {
            if (http.User.GetApplicationUserId() is not { } userId) return Results.Unauthorized();
            var root = configuration["CSweet:Compute:RepositoryRoot"] ?? Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", ".."));
            var result = await ReadAsync(db, organizationId, userId, root,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), token, downloads,
                ComputeLocalSetupWorker.InteractiveSetupEnabled(environment, configuration), details == true);
            return result is null ? Results.Forbid() : Results.Ok(result);
        }).RequireAuthorization();
        endpoints.MapPost("/api/organizations/{organizationId:guid}/compute/setup/update", async (Guid organizationId,
            HttpContext http, CSweetDbContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken token) =>
        {
            if (http.User.GetApplicationUserId() is not { } userId) return Results.Unauthorized();
            try
            {
                if (!ComputeLocalSetupWorker.InteractiveSetupEnabled(environment, configuration))
                {
                    await ComputeManagementEndpoints.RequireOwnerAsync(db, organizationId, userId, token);
                    return Results.Conflict(new { error = "Local compute installer updates are disabled on this Headquarters." });
                }
                await QueueRuntimeUpdateAsync(db, organizationId, userId, token);
                return Results.Accepted();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Compute must be ready with no outstanding operation before updating its service." }); }
        }).RequireAuthorization();
        endpoints.MapPost("/api/organizations/{organizationId:guid}/compute/setup/repair", async (Guid organizationId,
            HttpContext http, CSweetDbContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken token) =>
        {
            if (http.User.GetApplicationUserId() is not { } userId) return Results.Unauthorized();
            if (!await db.CoreOrganizationUsers.AnyAsync(x => x.OrganizationId == organizationId &&
                x.ApplicationUserId == userId && x.EmployeeType == EmployeeType.Human && x.IsActive &&
                x.ArchivedAt == null && x.PermissionLevel == OrganizationPermissionLevel.Owner, token))
                return Results.Forbid();
            if (!ComputeLocalSetupWorker.InteractiveSetupEnabled(environment, configuration))
                return Results.Conflict(new { error = "Local compute installer repairs are disabled on this Headquarters." });
            var setup = await db.Set<ComputeLocalSetup>().SingleOrDefaultAsync(x => x.OrganizationId == organizationId, token);
            if (setup is null) return Results.NotFound();
            var setupDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CSweet", "ComputeSetup", setup.Id.ToString("N"));
            if (!IsRepairable(setup, setupDirectory, DateTimeOffset.UtcNow))
                return Results.Conflict(new { error = "Compute preparation is not failed or stalled." });
            setup.State = "Pending";
            setup.ErrorCode = null;
            setup.HandoffHash = null;
            setup.HandoffExpiresAt = null;
            setup.Revision++;
            setup.UpdatedAt = DateTimeOffset.UtcNow;
            ComputeManagementEndpoints.QueueOwnerAudit(db, organizationId, userId, setup.Id, "compute.workspace.preparation-retried.v1");
            await db.SaveChangesAsync(token);
            return Results.Accepted();
        }).RequireAuthorization();
        return endpoints;
    }

    internal static async Task QueueRuntimeUpdateAsync(CSweetDbContext db, Guid business, Guid user, CancellationToken token)
    {
        await ComputeManagementEndpoints.RequireOwnerAsync(db, business, user, token);
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token) : null;
        await new CSweet.Infrastructure.Core.ProjectWorkPolicy(db, TimeProvider.System).LockAsync(business, token);
        var setup = await db.Set<ComputeLocalSetup>().SingleOrDefaultAsync(x => x.OrganizationId == business, token);
        if (setup is null || setup.State != "Ready" || await db.ComputeOperations.AnyAsync(x => x.OrganizationId == business &&
            (x.Status == "Pending" || x.Status == "Dispatching" || x.Status == "Reconciling" || x.Status == "Blocked"), token))
            throw new InvalidOperationException("Compute is not ready for a runtime update.");
        setup.State = "Pending"; setup.ErrorCode = null; setup.HandoffHash = null; setup.HandoffExpiresAt = null;
        setup.Revision++; setup.UpdatedAt = DateTimeOffset.UtcNow;
        ComputeManagementEndpoints.QueueOwnerAudit(db, business, user, setup.Id, "compute.workspace.runtime-update-requested.v1");
        await db.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
    }

    internal static bool IsRepairable(ComputeLocalSetup setup, string setupDirectory, DateTimeOffset now)
    {
        var observation = ComputeSetupObservation.Read(setup, setupDirectory);
        if (observation.InstallerRunning == true) return false;
        if (setup.State == "Failed") return true;
        if (setup.State != "Running") return false;
        return observation.FailureCode is not null;
    }

    internal static async Task<ComputeDashboard?> ReadAsync(CSweetDbContext db, Guid organizationId, Guid userId,
        string repositoryRoot, string localData, CancellationToken token, ComputeDownloadProgress? downloads = null,
        bool legacyLocalSetupEnabled = false, bool details = false)
    {
        var member = await db.CoreOrganizationUsers.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId &&
            x.ApplicationUserId == userId && x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null, token);
        if (member is null) return null;
        var canManage = member.PermissionLevel == OrganizationPermissionLevel.Owner;
        var environments = await db.ComputeEnvironments.AsNoTracking().Where(x => x.OrganizationId == organizationId)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Take(101).ToListAsync(token);
        var installations = environments.Select(x => x.InstallationId).ToArray();
        var workstreams = environments.Select(x => x.WorkstreamId).ToArray();
        var agents = await db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            x.AgentInstallationId != null && installations.Contains(x.AgentInstallationId.Value)).ToListAsync(token);
        var installedAgents = await db.AgentInstallations.AsNoTracking().Include(x => x.Grant).Include(x => x.PackageVersion)
            .Where(x => installations.Contains(x.Id) && x.BusinessId == organizationId.ToString("D")).ToDictionaryAsync(x => x.Id, token);
        var projects = await db.Workstreams.AsNoTracking().Where(x => x.OrganizationId == organizationId && workstreams.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, token);
        var environmentIds = environments.Take(100).Select(x => x.Id).ToArray();
        // Overview and its badge use the summary. Only owners need the current restore
        // candidates there. Leave the rest of the compute history and Office details out.
        var candidates = db.ComputeOperations.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            environmentIds.Contains(x.EnvironmentId));
        if (!details)
            candidates = candidates.Where(o => o.Action == InfrastructureActions.Execute &&
                (o.Status == "Blocked" || o.Status == "Completed" && o.ResultJson != null) &&
                db.ComputeEnvironments.Any(e => e.Id == o.EnvironmentId && e.Generation == o.Generation &&
                    e.InstallationId == o.InstallationId && e.DesiredState == ComputeDesiredState.Running &&
                    e.TeardownConfirmedAt == null && e.LeaseExpiresAt > DateTimeOffset.UtcNow));
        var operations = (details || canManage) && environmentIds.Length > 0
            ? await candidates
                .GroupBy(x => x.EnvironmentId).Select(group => group.OrderByDescending(x => x.Generation)
                    .ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).First())
                .ToDictionaryAsync(x => x.EnvironmentId, token)
            : [];
        var networkGrants = await db.ScopedActionGrants.AsNoTracking().Where(x => x.OrganizationId == organizationId &&
            (x.Action == "network.inbound.v1" || x.Action == "network.publish-port.v1") && x.RevokedAt == null &&
            x.GrantedAt <= DateTimeOffset.UtcNow && x.ExpiresAt > DateTimeOffset.UtcNow).ToListAsync(token);
        networkGrants.RemoveAll(x => ComputeLocalLinkGrants.IsHiringGrant(x) &&
            (!installedAgents.TryGetValue(x.SubjectId, out var installation) || !ComputeLocalLinkGrants.IsApproved(installation)));
        var restoreGrants = canManage && (details || operations.Count > 0) ? await db.ScopedActionGrants.AsNoTracking().Where(g =>
            g.OrganizationId == organizationId && g.Action == InfrastructureActions.Outbound && installations.Contains(g.SubjectId) &&
            g.ScopeId.HasValue && workstreams.Contains(g.ScopeId.Value) && g.RevokedAt == null && g.ExpiresAt > DateTimeOffset.UtcNow)
            .Select(g => new { g.Id, g.ConstraintsJson }).ToListAsync(token) : [];
        var restoreByWorkspace = restoreGrants.Select(g => (g.Id, Scope: JsonSerializer.Deserialize<CSweet.Application.Compute.ComputeGrantConstraints>(g.ConstraintsJson, CSweet.Compute.Contracts.ComputeProtocol.Json)))
            .Where(g => g.Scope is { IsRestoreScope: true }).ToLookup(g => g.Scope!.EnvironmentId, g => (Guid?)g.Id);
        var approvals = details && canManage ? await db.ComputeProjectPackages.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.PinsJson != "[]").OrderBy(p => p.WorkstreamId)
            .ToListAsync(token) : [];
        var approvedPins = approvals.ToDictionary(p => p.WorkstreamId, p =>
            JsonSerializer.Deserialize<ComputeNodePackage[]>(p.PinsJson, ComputeProtocol.Json)!.ToHashSet());
        var resources = environments.Take(100).Select(x =>
        {
            ComputeSpecification? spec = null;
            try { spec = JsonSerializer.Deserialize<ComputeSpecification>(x.SpecificationJson, CSweet.Compute.Contracts.ComputeProtocol.Json); }
            catch (JsonException) { }
            var employee = agents.FirstOrDefault(a => a.AgentInstallationId == x.InstallationId);
            var installation = installedAgents.GetValueOrDefault(x.InstallationId);
            var approved = JsonSerializer.Deserialize<string[]>(installation?.Grant?.RequiredCapabilitiesJson ?? "[]") ?? [];
            var operation = operations.GetValueOrDefault(x.Id);
            var fingerprint = canManage && operation?.Generation == x.Generation && x.DesiredState == ComputeDesiredState.Running
                ? ComputeNetworkGrantEndpoints.RecoverableRestore(operation)?.NodeDependencies?.LockfileSha256 : null;
            if (!details && fingerprint is null) operation = null;
            return new ComputeResourceStatus(x.Id, employee?.DisplayName ?? "Former agent",
                projects.GetValueOrDefault(x.WorkstreamId, "Application testing"), x.State.ToString(), x.DesiredState.ToString(),
                spec?.OperatingSystem ?? "Unknown", spec?.Resources?.CpuCount ?? 0, spec?.Resources?.MemoryMiB ?? 0,
                spec?.Resources?.DiskMiB ?? 0, x.UpdatedAt, x.LeaseExpiresAt, x.LastFailureCode,
                ComputeNetworkGrantEndpoints.Actions.All(a => networkGrants.Any(g => g.Id == ComputeNetworkGrantEndpoints.GrantId(x.Id, a))))
            {
                Generation = x.Generation,
                ActiveRestoreGrantId = restoreByWorkspace[x.Id].FirstOrDefault(),
                RecoverableLockfileSha256 = fingerprint,
                Packages = details && fingerprint != null
                    ? ComputeNetworkGrantEndpoints.RecoverableRestore(operation!)!.NodeDependencies!.Packages
                        .Select(p => new ApprovedPackage(p.Url, p.Integrity, approvedPins.GetValueOrDefault(x.WorkstreamId)?.Contains(p) == true))
                        .OrderBy(p => p.PreviouslyApproved).ThenBy(p => p.Url).ToArray() : [],
                CanPowerOn = x.State == ComputeLifecycleState.Stopped && x.DesiredState == ComputeDesiredState.Stopped &&
                    approved.Contains(InfrastructureActions.Start) && x.LeaseExpiresAt > DateTimeOffset.UtcNow,
                CanPowerOff = x.State == ComputeLifecycleState.Ready && x.DesiredState == ComputeDesiredState.Running && approved.Contains(InfrastructureActions.Stop),
                EmployeeId = employee?.Id,
                Name = x.DesiredEnvironmentKey,
                LatestOperation = operation == null ? null : new(operation.Id, operation.Action, operation.Status, operation.Attempts,
                    operation.CompletedAt ?? operation.CreatedAt, operation.FailureCode,
                    canManage && ComputeManagementEndpoints.CanRecheckProvisioning(x, operation, DateTimeOffset.UtcNow)),
                LocalLinkRequested = installation is { IsEnabled: true } && employee is { IsActive: true, ArchivedAt: null } &&
                    ComputeLocalLinkGrants.Actions.All(approved.Contains)
            };
        }).ToArray();
        var now = DateTimeOffset.UtcNow;
        IReadOnlyList<ProjectPackageApproval> packageApprovals = [];
        IReadOnlyList<ComputeRequestStatus> requests = [];
        if (details && canManage)
        {
            var names = await db.Workstreams.AsNoTracking().Where(x => x.OrganizationId == organizationId)
                .ToDictionaryAsync(x => x.Id, x => x.Name, token);
            packageApprovals = approvals.Select(p => new ProjectPackageApproval(p.WorkstreamId,
                names.GetValueOrDefault(p.WorkstreamId, "Archived project"), p.Revision,
                approvedPins[p.WorkstreamId].Select(pin => new ApprovedPackage(pin.Url, pin.Integrity)).ToArray())).ToArray();
            requests = await OverviewIssueReader.ReadComputeRequestsAsync(db, new(db, new ScopedActionAuthorizationService(db), TimeProvider.System),
                organizationId, member.Id, names, legacyLocalSetupEnabled, now, token);
        }
        if (!legacyLocalSetupEnabled)
        {
            var capacity = await ReadOfficeCapacityAsync(db, organizationId, now, token);
            var offices = details ? await ReadOfficesAsync(db, organizationId, canManage ? userId : null, now, token) : [];
            return new(now, capacity, resources, environments.Count > 100, canManage) { Offices = offices, Requests = requests, PackageApprovals = packageApprovals };
        }
        var setup = await db.Set<ComputeLocalSetup>().AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId, token);
        string? downloadFile = null;
        var progress = setup is null ? null : ReadProgress(setup, repositoryRoot, localData, file => downloadFile = file);
        if (setup is not null && progress is not null && downloads is not null)
            progress = await downloads.EnrichAsync(setup.Id, setup.UpdatedAt, downloadFile, progress, token);
        return new(now, progress, resources, environments.Count > 100, canManage, LegacyLocalSetupEnabled: true) { Requests = requests, PackageApprovals = packageApprovals };
    }

    private static async Task<IReadOnlyList<ComputeOfficeStatus>> ReadOfficesAsync(CSweetDbContext db, Guid business,
        Guid? setupUser, DateTimeOffset now, CancellationToken token)
    {
        var registrations = db.ComputeNodes.AsNoTracking().Where(n => n.OrganizationId == business &&
            (n.ProviderId == OfficeComputePlacement.ProviderId || n.ProviderId == OfficeComputePlacement.AppleProviderId));
        var reservations = db.LocalOfficeSetupSessions.AsNoTracking().Where(s => s.ExecutionNodeId != null &&
            s.ComputeReservationBusinessId == business && s.ComputeReservationImageDigest != null);
        var orphaned = db.LocalOfficeSetupSessions.AsNoTracking().Where(s => setupUser.HasValue && s.CreatedByUserId == setupUser &&
            s.ExecutionNodeId != null && s.ComputeReservationBusinessId != null && s.ComputeReservationImageDigest != null &&
            !db.CoreOrganizations.Any(o => o.Id == s.ComputeReservationBusinessId) &&
            !db.SystemConfigurations.Any(c => c.FirstOfficeBusinessId == s.ComputeReservationBusinessId));
        var nodes = await (from node in db.ExecutionNodes.AsNoTracking()
                           join pool in db.ExecutionPools.AsNoTracking() on node.ExecutionPoolId equals pool.Id
                           where registrations.Any(r => r.Id == node.Id) || reservations.Any(s => s.ExecutionNodeId == node.Id) ||
                               orphaned.Any(s => s.ExecutionNodeId == node.Id)
                           select new { Node = node, Pool = pool }).ToListAsync(token);
        var offices = new List<ComputeOfficeStatus>();
        foreach (var row in nodes)
        {
            var node = row.Node;
            var registered = await registrations.AnyAsync(r => r.Id == node.Id, token);
            var reserved = await reservations.AnyAsync(r => r.ExecutionNodeId == node.Id, token);
            var reassigning = !registered && await db.LocalOfficeSetupSessions.AnyAsync(s => s.UpgradeOfficeId == node.Id &&
                s.RecoveryAction == "repair" && s.ComputeReservationBusinessId == business &&
                (s.Status == LocalOfficeSetupSessionStatus.Created || s.Status == LocalOfficeSetupSessionStatus.Redeemed ||
                 s.Status == LocalOfficeSetupSessionStatus.Connected), token);
            if (!OfficeComputePlacement.Allows(row.Pool, business) ||
                !registered && await db.ComputeNodes.AnyAsync(n => n.Id == node.Id, token)) continue;
            var definition = !registered || node.ComputeTemplateId == null ? null : await db.ComputeTemplates.AsNoTracking()
                .Where(t => t.OrganizationId == business && t.TemplateId == node.ComputeTemplateId && t.Enabled)
                .Select(t => t.TemplateJson).SingleOrDefaultAsync(token);
            var template = definition is null ? null : JsonSerializer.Deserialize<ComputeTemplate>(definition, ComputeProtocol.Json);
            var eligible = template is { } && await OfficeComputePlacement.FindAsync(db, business, now, token, template.Id, node.Id) != null;
            var capacity = !registered ? null : await OfficeComputePlacement.ReadWorkspaceCapacityAsync(db, node.Id,
                node.ComputeCapacityJson, node.WorkspaceBudgetJson, token);
            var state = node.RevokedAt != null ? "Revoked" : reassigning ? "Reassignment in progress" :
                !registered && !reserved ? "Reassignment needed" :
                node.LastHeartbeatAt is null || now - node.LastHeartbeatAt > OfficeComputePlacement.MaximumHeartbeatAge ? "Offline" :
                !registered ? "Awaiting registration" :
                node.DrainingAt != null || node.WorkPauseReason != null ? "Paused" :
                eligible ? "Online" : "Compute unavailable";
            offices.Add(new(node.Id, node.Name, state, node.LastHeartbeatAt, template?.Id,
                template?.Features.Order(StringComparer.Ordinal).ToArray() ?? [], capacity?.Total, eligible ? capacity?.Free : null,
                MayReassign: !registered && !reserved && !reassigning && node.RevokedAt == null && node.ApprovedAt != null &&
                    node.OperatingSystem == "windows"));
        }
        return offices.OrderBy(o => o.Name).ToArray();
    }

    internal static async Task<ComputeSetupStatus> ReadOfficeCapacityAsync(CSweetDbContext db, Guid business,
        DateTimeOffset now, CancellationToken token)
    {
        var businessId = business.ToString("D");
        var waiting = from request in db.Set<OfficeComputeCapacityRequest>()
                      join employee in db.CoreOrganizationUsers on (Guid?)request.InstallationId equals employee.AgentInstallationId
                      join install in db.AgentInstallations on request.InstallationId equals install.Id
                      where request.OrganizationId == business && employee.OrganizationId == business && install.BusinessId == businessId &&
                          install.IsEnabled && install.RevisionStatus == PluginRevisionStatus.Active && install.SetupState == PluginSetupState.Ready &&
                          employee.EmployeeType == EmployeeType.Agent && employee.IsActive && employee.ArchivedAt == null &&
                          request.ProjectId != Guid.Empty
                      orderby request.RequestedAt, request.InstallationId
                      select new { request.InstallationId, employee.DisplayName, request.RequestedAt };
        var first = await waiting.Select(w => new { w.DisplayName, w.RequestedAt, Total = waiting.Select(x => x.InstallationId).Distinct().Count() })
            .FirstOrDefaultAsync(token);
        var count = first?.Total ?? 0;
        var available = await OfficeComputePlacement.FindAsync(db, business, now, token) is not null;
        var reserved = !available && await db.LocalOfficeSetupSessions.AnyAsync(s => s.ComputeReservationBusinessId == business &&
            s.ComputeReservationImageDigest != null &&
            (s.Status == LocalOfficeSetupSessionStatus.Connected || s.Status == LocalOfficeSetupSessionStatus.Ready) &&
            s.ExecutionNode != null && s.ExecutionNode.ApprovedAt != null && s.ExecutionNode.RevokedAt == null &&
            !db.ComputeNodes.Any(n => n.Id == s.ExecutionNodeId), token);
        var registered = available || await db.ComputeNodes.AnyAsync(n => n.OrganizationId == business &&
            (n.ProviderId == OfficeComputePlacement.ProviderId || n.ProviderId == OfficeComputePlacement.AppleProviderId) && n.Enabled, token);
        var capacity = new OfficeComputeCapacityStatus(registered, count, first?.DisplayName, first?.RequestedAt);
        if (reserved && !registered)
        {
            return new("Pending", "Waiting for Office compute registration", null, null, null)
            {
                Health = ComputeSetupStatus.AwaitingOfficeRegistration,
                Phase = "office-capacity",
                OfficeCapacity = capacity
            };
        }
        var state = available ? "Ready" : count > 0 ? "Pending" : "Unavailable";
        return new(state, available ? "Office compute available" : "Office compute unavailable", null, null,
            state == "Pending" ? OfficeComputeCapacityRequest.WaitingReason : null)
        {
            Health = available ? "Ready" : "WaitingForOffice",
            Phase = "office-capacity",
            OfficeCapacity = capacity
        };
    }

    internal static ComputeSetupStatus ReadProgress(ComputeLocalSetup setup, string repositoryRoot, string localData, Action<string>? observeFile = null)
    {
        if (setup.State == "Pending" && setup.ErrorCode == ComputeLocalSetupWorker.WaitingForOffice)
            return new("Pending", "Waiting for an Office with compute capacity", setup.UpdatedAt, null, setup.ErrorCode)
                { Phase = "office-capacity", Health = "WaitingForOffice" };
        var stage = setup.State switch { "Pending" => "Waiting to prepare Linux", "Running" => "Preparing Linux",
            "Ready" => "Ready for compute requests", "Failed" => "Preparation failed", _ => "Checking preparation" };
        DateTimeOffset? progressAt = setup.UpdatedAt;
        long? downloaded = null;
        var step = 0;
        var directory = Path.Combine(localData, "CSweet", "ComputeSetup", setup.Id.ToString("N"));
        var observation = ComputeSetupObservation.Read(setup, directory);
        if (setup.PreparationAttemptId is not null)
        {
            var structured = ComputePreparationProgress.Read(setup, directory) ?? new(setup.State, stage, null, null, setup.ErrorCode);
            if (setup.State == "Running" && structured.Phase == "download-ubuntu" && observation.FailureCode is null)
            {
                try
                {
                    var cache = DownloadCache(directory, repositoryRoot, setup.PreparationAttemptId.Value);
                    var image = cache.Exists ? cache.EnumerateFiles("ubuntu-*-live-server-amd64.iso")
                        .Where(file => file.LastWriteTimeUtc >= structured.StartedAt?.UtcDateTime)
                        .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault() : null;
                    if (image is not null)
                    {
                        image.Refresh();
                        structured = structured with { DownloadedBytes = image.Length };
                        observeFile?.Invoke(image.Name);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            }
            return ComputePreparationProgress.Observe(structured, setup, observation, DateTimeOffset.UtcNow);
        }
        if (setup.State == "Running")
        {
            try
            {
                var setupDirectory = Path.Combine(localData, "CSweet", "ComputeSetup", setup.Id.ToString("N"));
                var progress = new FileInfo(Path.Combine(setupDirectory, "progress.json"));
                if (progress.Exists && progress.Length <= 16384 && progress.LastWriteTimeUtc >= setup.UpdatedAt.UtcDateTime)
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(progress.FullName));
                    if (json.RootElement.TryGetProperty("message", out var message) && message.GetString() is { Length: > 0 and <= 512 } text) stage = text;
                    progressAt = progress.LastWriteTimeUtc;
                }
                else
                {
                    // Compatibility for an installer already running when stage reporting was added.
                    // Return only recognized stage labels, never transcript content or filesystem paths.
                    var log = new FileInfo(Path.Combine(setupDirectory, "installation.log"));
                    if (log.Exists && log.Length <= 1_048_576 && log.LastWriteTimeUtc >= setup.UpdatedAt.UtcDateTime)
                    {
                        using var stream = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(stream);
                        var transcript = reader.ReadToEnd();
                        var building = transcript.LastIndexOf("Ubuntu is installing in a Secure Boot VM.", StringComparison.Ordinal);
                        var installed = transcript.LastIndexOf("Linux image created:", StringComparison.Ordinal);
                        if (installed >= 0 && installed > building) { stage = "Installing the compute service."; progressAt = log.LastWriteTimeUtc; }
                        else if (building >= 0) { stage = "Ubuntu is installing in a Secure Boot VM."; progressAt = log.LastWriteTimeUtc; }
                    }
                }
                if (stage.StartsWith("Linux image created:", StringComparison.Ordinal)) stage = "Linux image prepared.";
                step = stage.StartsWith("Ubuntu is installing", StringComparison.Ordinal) ? 2 :
                    stage is "Checking the compute service." or "Installing the compute service." or "Linux image prepared." ? 3 : 0;
                // Also observes installers started before structured progress reporting was available.
                var cache = Path.GetFullPath(Path.Combine(repositoryRoot, "..", "CSweet.Isolation", "artifacts", "linux-images", "cache"));
                if (Directory.Exists(cache))
                {
                    var images = new DirectoryInfo(cache).EnumerateFiles("ubuntu-*-live-server-amd64.iso").ToArray();
                    // Directory enumeration can retain stale metadata for an open download on Windows.
                    foreach (var candidate in images) candidate.Refresh();
                    var image = images
                        .Where(x => x.LastWriteTimeUtc >= setup.UpdatedAt.UtcDateTime && x.LastWriteTimeUtc > progressAt?.UtcDateTime)
                        .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                    if (image is not null && step < 2) { stage = "Downloading the Linux installation image"; step = 1; progressAt = image.LastWriteTimeUtc; downloaded = image.Length; observeFile?.Invoke(image.Name); }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return ComputePreparationProgress.Observe(new(setup.State, stage, progressAt, downloaded, setup.ErrorCode, PreparationStep: step)
        {
            Milestone = step switch { 1 => 2, 2 => 3, 3 => 5, _ => 0 }
        }, setup, observation, DateTimeOffset.UtcNow);
    }

    internal static DirectoryInfo DownloadCache(string directory, string repository, Guid attempt)
    {
        var selection = new FileInfo(Path.Combine(directory, "storage.json"));
        if (selection.Exists && selection.Length <= 1024)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(selection.FullName));
            if (json.RootElement.TryGetProperty("attemptId", out var id) && id.TryGetGuid(out var stored) && stored == attempt &&
                json.RootElement.TryGetProperty("drive", out var letter) && letter.GetString() is { Length: 1 } drive && char.IsAsciiLetter(drive[0]))
                return new(Path.Combine(CSweet.Compute.Runtime.ComputeVolumeStorage.Root(drive[0]), "build", "cache"));
        }
        return new(Path.GetFullPath(Path.Combine(repository, "..", "CSweet.Isolation", "artifacts", "linux-images", "cache")));
    }
}
