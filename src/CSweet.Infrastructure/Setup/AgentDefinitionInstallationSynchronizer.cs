using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Core;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

/// <summary>
/// Converges every hired installation on the built package selected by its global agent definition.
/// The installation id remains stable so employee, communication, grant, and Office routing records
/// do not need to be rewritten. Revoking the old MCP sessions makes the package switch immediate at
/// the broker boundary; runtime reconciliation then stops the workload on whichever Office hosts it.
/// </summary>
internal sealed class AgentDefinitionInstallationSynchronizer(
    CSweetDbContext db,
    IAuditEventWriter auditWriter)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly AgentRuntimeStatus[] ActiveRuntimeStatuses =
    [
        AgentRuntimeStatus.Queued,
        AgentRuntimeStatus.Starting,
        AgentRuntimeStatus.WaitingForMcpSession,
        AgentRuntimeStatus.Running,
        AgentRuntimeStatus.CompletionReported,
        AgentRuntimeStatus.Stopping
    ];

    public async Task<int> SynchronizeAsync(
        Guid? definitionId = null,
        CancellationToken cancellationToken = default)
    {
        var profileChanges = await AgentWorkstreamProfileActivation.ReconcileAsync(db, cancellationToken);
        if (profileChanges > 0)
            await db.SaveChangesAsync(cancellationToken);
        var driftQuery = db.AgentInstallations.AsNoTracking()
            .Where(x => x.AgentDefinition != null &&
                        x.PackageVersionId != x.AgentDefinition.PackageVersionId &&
                        x.AgentDefinition.Status == AgentDefinitionStatus.Available &&
                        x.AgentDefinition.IsAvailableForHire &&
                        x.AgentDefinition.PackageVersion != null &&
                        x.AgentDefinition.PackageVersion.Status == AgentPackageVersionStatus.Built &&
                        x.AgentDefinition.PackageVersion.PackageDigest != null &&
                        x.AgentDefinition.PackageVersion.PackageDigest != "" &&
                        x.AgentDefinition.PackageVersion.ArtifactSignature != null &&
                        x.AgentDefinition.PackageVersion.ArtifactSignature != "");
        if (definitionId.HasValue)
            driftQuery = driftQuery.Where(x => x.AgentDefinitionId == definitionId.Value);
        var driftDefinitionIds = await driftQuery
            .Select(x => x.AgentDefinitionId!.Value)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (driftDefinitionIds.Length == 0)
        {
            var teamGrantChanges = await ReconcileApprovedTeamGrantsAsync(cancellationToken);
            var artifactGrantChanges = await ReconcileApprovedArtifactCreateGrantsAsync(cancellationToken);
            if (artifactGrantChanges > 0)
                await db.SaveChangesAsync(cancellationToken);
            return profileChanges + teamGrantChanges + artifactGrantChanges + await new AgentCapabilityBindingReconciler(db, auditWriter)
                .ReconcileAsync(cancellationToken: cancellationToken);
        }

        var definitions = await db.AgentDefinitions
            .Include(x => x.PackageVersion)
            .Include(x => x.Configuration)
            .Include(x => x.Installations).ThenInclude(x => x.Grant)
            .Include(x => x.Installations).ThenInclude(x => x.Schedule)
            .Include(x => x.Installations).ThenInclude(x => x.Configuration)
            .Include(x => x.Installations).ThenInclude(x => x.RuntimeInstances
                .Where(runtime => ActiveRuntimeStatuses.Contains(runtime.Status)))
            .AsSplitQuery()
            .Where(x => driftDefinitionIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        var deployments = definitions
            .SelectMany(definition => definition.Installations
                .Where(installation => installation.PackageVersionId != definition.PackageVersionId)
                .Select(installation => (Definition: definition, Installation: installation)))
            .ToList();
        // Keep the previous installation and sessions until this business can use the new views.
        foreach (var deployment in deployments.ToArray())
        {
            var manifest = AgentConfigurationRules.DeserializeManifest(deployment.Definition.PackageVersion!.ManifestJson);
            if (await DocumentToolCatalog.MissingAsync(db, manifest, deployment.Installation.BusinessId, cancellationToken) is not null)
                deployments.Remove(deployment);
        }
        if (deployments.Count == 0)
        {
            var teamGrantChanges = await ReconcileApprovedTeamGrantsAsync(cancellationToken);
            var artifactGrantChanges = await ReconcileApprovedArtifactCreateGrantsAsync(cancellationToken);
            if (artifactGrantChanges > 0)
                await db.SaveChangesAsync(cancellationToken);
            return profileChanges + teamGrantChanges + artifactGrantChanges + await new AgentCapabilityBindingReconciler(db, auditWriter)
                .ReconcileAsync(cancellationToken: cancellationToken);
        }

        var installationIds = deployments.Select(x => x.Installation.Id).ToArray();
        var sessions = await db.McpAgentSessions
            .Where(x => installationIds.Contains(x.AgentInstallationId) && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        var bindings = await db.AgentCapabilityBindings
            .Include(x => x.RequesterInstallation)!.ThenInclude(x => x!.Grant)
            .Include(x => x.ProviderInstallation)!.ThenInclude(x => x!.PackageVersion)
            .Where(x => (installationIds.Contains(x.RequesterInstallationId) ||
                         installationIds.Contains(x.ProviderInstallationId)) &&
                        x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var auditEntries = new List<(Guid InstallationId, string AgentId, string FromVersion, string ToVersion, string BusinessId)>();

        foreach (var deployment in deployments)
        {
            var definition = deployment.Definition;
            var installation = deployment.Installation;
            var previousVersion = await db.AgentPackageVersions.AsNoTracking()
                .Where(x => x.Id == installation.PackageVersionId)
                .Select(x => x.Version)
                .SingleAsync(cancellationToken);
            var activeRuntime = installation.RuntimeInstances.Any(x => ActiveRuntimeStatuses.Contains(x.Status));

            var nextManifest = AgentConfigurationRules.DeserializeManifest(definition.PackageVersion!.ManifestJson);
            await AgentWorkstreamProfileActivation.ActivateAsync(db, nextManifest, cancellationToken);
            installation.PackageVersionId = definition.PackageVersionId;
            AgentStartupRecovery.ConfigurationChanged(installation);
            installation.RevisionNumber++;
            installation.DesiredConfigurationRevision++;
            installation.ConfigurationSyncStatus = activeRuntime
                ? AgentConfigurationSyncStatus.Restarting
                : AgentConfigurationSyncStatus.PendingNextStart;
            installation.ConfigurationSyncLastAttemptAt = activeRuntime ? now : null;
            installation.ConfigurationSyncLastError = null;
            installation.UpdatedAt = now;

            var grant = installation.Grant ??= new AgentInstallationGrant
            {
                Id = Guid.NewGuid(),
                AgentInstallationId = installation.Id
            };
            grant.NetworkAccessJson = definition.DefaultNetworkAccessJson;
            grant.ProvidedCapabilitiesJson = definition.DefaultProvidedCapabilitiesJson;
            var previousPermissions = DeserializeGrant(grant.RequiredCapabilitiesJson);
            var requestedExecutionPermissions = nextManifest.Requires
                .Where(x => CSweet.Agent.SDK.RuntimePermissions.IsExecutionPermission(x.Name) || x.Name == CSweet.Contracts.Compute.ComputePermissions.LocalTestLinks)
                .Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            grant.RequiredCapabilitiesJson = JsonSerializer.Serialize(
                DeserializeGrant(definition.DefaultRequiredCapabilitiesJson)
                    .Where(x => !CSweet.Agent.SDK.RuntimePermissions.IsExecutionPermission(x) && x != CSweet.Contracts.Compute.ComputePermissions.LocalTestLinks)
                    .Concat(previousPermissions.Where(requestedExecutionPermissions.Contains)), JsonOptions);
            grant.EventSubscriptionsJson = definition.DefaultEventSubscriptionsJson;
            grant.ResourceLimitsJson = JsonSerializer.Serialize(new
            {
                MaxRuntimeSeconds = definition.DefaultMaxRuntimeSeconds,
                MemoryMb = definition.DefaultMemoryMb,
                CpuPercent = definition.DefaultCpuPercent
            }, JsonOptions);
            grant.GrantRevision++;
            grant.MaxRuntimeSeconds = definition.DefaultMaxRuntimeSeconds;
            grant.MemoryMb = definition.DefaultMemoryMb;
            grant.CpuPercent = definition.DefaultCpuPercent;
            grant.ApprovedAt = now;

            if (installation.Schedule is not null)
                installation.Schedule.MaxRuntimeSeconds = definition.DefaultMaxRuntimeSeconds;

            if (installation.Configuration is not null)
            {
                var configurationKeys = AgentTokenBudget.Fields(AgentConfigurationRules
                    .DeserializeManifest(definition.PackageVersion!.ManifestJson))
                    .Where(x => !x.Secret)
                    .Select(x => x.Key)
                    .ToHashSet(StringComparer.Ordinal);
                var compatibleOverrides = DeserializeSettings(installation.Configuration.SettingsJson)
                    .Where(x => configurationKeys.Contains(x.Key))
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
                installation.Configuration.SchemaVersion = definition.Configuration?.SchemaVersion ?? "1";
                installation.Configuration.SettingsJson = JsonSerializer.Serialize(compatibleOverrides, JsonOptions);
                installation.Configuration.Revision++;
                installation.Configuration.UpdatedAt = now;
            }

            foreach (var session in sessions.Where(x => x.AgentInstallationId == installation.Id))
            {
                session.RevokedAt = now;
                session.RevocationReason = "The global agent definition selected a new package version.";
            }

            auditEntries.Add((installation.Id, definition.AgentId, previousVersion,
                definition.PackageVersion!.Version, installation.BusinessId));
        }

        var deploymentByInstallation = deployments.ToDictionary(x => x.Installation.Id);
        var affectedRequesters = deployments.Select(x => x.Installation)
            .Concat(bindings
                .Where(x => installationIds.Contains(x.ProviderInstallationId))
                .Select(x => x.RequesterInstallation)
                .Where(x => x is not null)
                .Select(x => x!))
            .DistinctBy(x => x.Id)
            .ToList();
        foreach (var requester in affectedRequesters)
        {
            var requiredCapabilities = DeserializeGrant(
                requester.Grant?.RequiredCapabilitiesJson ?? "[]");
            var requesterBindings = bindings
                .Where(x => x.RequesterInstallationId == requester.Id && x.RevokedAt == null)
                .ToList();
            var resolvedCapabilities = new HashSet<string>(StringComparer.Ordinal);
            foreach (var capability in requiredCapabilities)
            {
                var exact = requesterBindings.FirstOrDefault(x =>
                    string.Equals(x.Capability, capability, StringComparison.Ordinal));
                if (exact is not null)
                {
                    exact.GrantRevision = requester.Grant!.GrantRevision;
                    resolvedCapabilities.Add(capability);
                    continue;
                }

                var predecessor = requesterBindings.FirstOrDefault(x =>
                    string.Equals(CapabilityFamily(x.Capability), CapabilityFamily(capability),
                        StringComparison.Ordinal) &&
                    ProviderOffers(x.ProviderInstallationId, capability));
                if (predecessor is null)
                    continue;
                db.AgentCapabilityBindings.Add(new AgentCapabilityBinding
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = predecessor.OrganizationId,
                    RequesterInstallationId = requester.Id,
                    Capability = capability,
                    ProviderInstallationId = predecessor.ProviderInstallationId,
                    GrantRevision = requester.Grant!.GrantRevision,
                    Origin = AgentCapabilityBindingOrigins.VersionMigration,
                    ApprovedAt = now
                });
                resolvedCapabilities.Add(capability);
            }

            foreach (var binding in requesterBindings.Where(x =>
                         !requiredCapabilities.Contains(x.Capability)))
            {
                var successor = requiredCapabilities.FirstOrDefault(x =>
                    string.Equals(CapabilityFamily(x), CapabilityFamily(binding.Capability),
                        StringComparison.Ordinal));
                if (successor is not null && !resolvedCapabilities.Contains(successor))
                {
                    // Keep the prior version as an inert migration hint when the requester is
                    // upgraded before its provider. It is no longer in the requester's grant and
                    // cannot be invoked. A later provider upgrade replaces and revokes it.
                    binding.GrantRevision = requester.Grant!.GrantRevision;
                    continue;
                }

                binding.RevokedAt = now;
            }
        }

        var artifactGrantChangesAfterDeployment =
            await ReconcileApprovedArtifactCreateGrantsAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var teamGrantChangesAfterDeployment = await ReconcileApprovedTeamGrantsAsync(cancellationToken);
        foreach (var entry in auditEntries)
        {
            await auditWriter.WriteAsync(
                "agent-definition.installation-deployed",
                nameof(AgentInstallation),
                entry.InstallationId,
                $"Deployed {entry.AgentId} {entry.ToVersion} over {entry.FromVersion} for business {entry.BusinessId}; active runtime sessions were revoked for cross-Office restart.",
                cancellationToken: cancellationToken);
        }

        var repairedBindings = await new AgentCapabilityBindingReconciler(db, auditWriter)
            .ReconcileAsync(cancellationToken: cancellationToken);
        return profileChanges + deployments.Count + artifactGrantChangesAfterDeployment + teamGrantChangesAfterDeployment + repairedBindings;

        bool ProviderOffers(Guid providerInstallationId, string capability)
        {
            string? manifestJson;
            if (deploymentByInstallation.TryGetValue(providerInstallationId, out var deployment))
                manifestJson = deployment.Definition.PackageVersion?.ManifestJson;
            else
                manifestJson = bindings.FirstOrDefault(x =>
                    x.ProviderInstallationId == providerInstallationId)?.ProviderInstallation?.PackageVersion?.ManifestJson;
            return manifestJson is not null && AgentConfigurationRules
                .DeserializeManifest(manifestJson)
                .Provides.Any(x => string.Equals(x.Name, capability, StringComparison.Ordinal));
        }
    }

    internal async Task<int> ReconcileApprovedTeamGrantsAsync(CancellationToken token)
    {
        var members = await (from member in db.TeamMemberships.AsNoTracking()
            join employee in db.CoreOrganizationUsers.AsNoTracking() on member.OrganizationUserId equals employee.Id
            join team in db.OrganizationTeams.AsNoTracking() on member.TeamId equals team.Id
            where member.EndedAt == null && employee.IsActive && employee.ArchivedAt == null &&
                employee.AgentInstallationId != null && team.ArchivedAt == null &&
                member.OrganizationId == team.OrganizationId && employee.OrganizationId == team.OrganizationId
            select new { team.OrganizationId, TeamId = team.Id, InstallationId = employee.AgentInstallationId!.Value,
                team.LeadOrganizationUserId }).Distinct().ToListAsync(token);
        var changes = 0;
        foreach (var member in members)
        {
            changes += (await TeamAgentGrantProvisioner.EnsureAsync(db, member.OrganizationId, member.InstallationId,
                member.TeamId, member.LeadOrganizationUserId, DateTimeOffset.UtcNow, token, preserveRevocations: true)).Count;
            changes += await ApprovedRepositoryGrantReconciler.EnsureAsync(db, member.OrganizationId,
                member.InstallationId, member.LeadOrganizationUserId, token);
        }
        if (changes > 0) await db.SaveChangesAsync(token);
        return changes;
    }

    private async Task<int> ReconcileApprovedArtifactCreateGrantsAsync(
        CancellationToken cancellationToken)
    {
        var employees = await db.CoreOrganizationUsers
            .Include(x => x.AgentInstallation)!
                .ThenInclude(x => x!.Grant)
            .Where(x => x.IsActive &&
                        x.EmployeeType == EmployeeType.Agent &&
                        x.AgentInstallationId.HasValue &&
                        x.AgentInstallation != null &&
                        x.AgentInstallation.IsEnabled &&
                        x.AgentInstallation.RevisionStatus == PluginRevisionStatus.Active)
            .ToListAsync(cancellationToken);
        if (employees.Count == 0)
            return 0;

        var installationIds = employees.Select(x => x.AgentInstallationId!.Value).ToArray();
        var grants = await db.ScopedActionGrants
            .Where(x => installationIds.Contains(x.SubjectId) &&
                        x.SubjectKind == GrantSubjectKind.AgentInstallation &&
                        x.ScopeKind == GrantScopeKind.Organization &&
                        x.Action == ArtifactActions.Create)
            .ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var changes = 0;

        foreach (var employee in employees)
        {
            var installationId = employee.AgentInstallationId!.Value;
            var activeGrants = grants.Where(x => x.SubjectId == installationId && x.RevokedAt == null).ToList();
            var approved = employee.AgentInstallation!.Grant is { ApprovedAt: var approvedAt } grant &&
                           approvedAt != default &&
                           DeserializeGrant(grant.RequiredCapabilitiesJson)
                               .Contains(ArtifactPlatformCapabilities.Create);
            if (approved)
            {
                if (activeGrants.Count > 0 || !employee.ReportsToOrganizationUserId.HasValue)
                    continue;
                db.ScopedActionGrants.Add(new ScopedActionGrant
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = employee.OrganizationId,
                    SubjectKind = GrantSubjectKind.AgentInstallation,
                    SubjectId = installationId,
                    Action = ArtifactActions.Create,
                    ScopeKind = GrantScopeKind.Organization,
                    GrantedBySubjectKind = GrantSubjectKind.OrganizationUser,
                    GrantedBySubjectId = employee.ReportsToOrganizationUserId,
                    GrantedAt = now
                });
                changes++;
                continue;
            }

            foreach (var activeGrant in activeGrants)
            {
                activeGrant.RevokedAt = now;
                activeGrant.Revision++;
                changes++;
            }
        }

        return changes;
    }

    private static Dictionary<string, JsonElement> DeserializeSettings(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)
        ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private static HashSet<string> DeserializeGrant(string json) =>
        (JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? [])
        .ToHashSet(StringComparer.Ordinal);

    private static string CapabilityFamily(string capability)
    {
        var marker = capability.LastIndexOf(".v", StringComparison.Ordinal);
        return marker > 0 && int.TryParse(capability[(marker + 2)..], out _)
            ? capability[..marker]
            : capability;
    }
}
