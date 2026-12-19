using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.AI.Providers;
using CSweet.Contracts.Agents;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.Setup;

public sealed class AgentDefinitionService(
    CSweetDbContext db,
    IAuditEventWriter auditWriter,
    IAgentBuildService buildService,
    IModelCatalogClient? modelCatalog = null,
    ILogger<AgentDefinitionService>? logger = null,
    IAgentInstallationService? installationService = null,
    PrebuiltBundleInstallService? prebuiltInstallService = null,
    IAgentImportPreviewService? previewService = null) : IAgentDefinitionService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AgentDefinitionResponse> ImportAsync(
        Guid importId,
        InstallAgentRequest request,
        CancellationToken cancellationToken = default)
    {
        var package = await db.AgentPackageVersions.Include(x => x.BuildJobs)
            .SingleOrDefaultAsync(x => x.Id == importId, cancellationToken)
            ?? throw new AgentInstallationException("The import preview was not found.");
        if (package.PluginKind != PluginKind.Agent)
            throw new AgentInstallationException("System service plugins must be installed through the plugin API.");
        if (package.Status is not (AgentPackageVersionStatus.Previewed or AgentPackageVersionStatus.Approved or AgentPackageVersionStatus.Built))
            throw new AgentInstallationException("The imported package version cannot be approved.");

        var manifest = AgentConfigurationRules.DeserializeManifest(package.ManifestJson);
        ValidateSubset("provided capabilities", request.GrantedCapabilities, manifest.Provides.Select(x => x.Name));
        ValidateSubset("required capabilities", request.GrantedRequestedCapabilities,
            AgentImportPreviewService.GrantRequiredCapabilities(manifest));
        ValidateSubset("event subscriptions", request.GrantedSubscriptions, manifest.Events.Subscribes);
        ValidateSubset("network access", request.GrantedNetworkAccess, AgentImportPreviewService.WebGrantTokens(manifest));
        if (request.GrantedPublications.Count > 0 || request.GrantedPermissions.Count > 0)
            throw new AgentInstallationException("Legacy generic publication and permission grants are not supported.");

        var activationMode = ParseEnum<ActivationMode>(request.ActivationMode, "activation mode");
        var overlapPolicy = ParseEnum<OverlapPolicy>(request.OverlapPolicy, "overlap policy");
        if (request.TickFrequencySeconds is <= 0 or > 86_400 || request.MaxRuntimeSeconds <= 0 ||
            request.MemoryMb <= 0 || request.CpuPercent is <= 0 or > 100)
            throw new AgentInstallationException("Schedule and resource defaults must be positive and CPU cannot exceed 100 percent.");

        var definition = await db.AgentDefinitions.Include(x => x.Configuration)
            .SingleOrDefaultAsync(x => x.PackageSourceId == package.PackageSourceId && x.AgentId == package.AgentId,
                cancellationToken);
        if (definition is not null && request.ReuseExistingDefinition)
        {
            if (definition.PackageVersionId != package.Id)
                throw new AgentInstallationException(
                    "This hiring review uses a different package from the approved agent definition. Open a fresh hiring review to use the installed package, or update the agent in Installed Agents first.");
            return ToResponse(definition, package);
        }
        var now = DateTimeOffset.UtcNow;
        if (definition is null)
        {
            definition = new AgentDefinition
            {
                Id = Guid.NewGuid(),
                PackageSourceId = package.PackageSourceId,
                AgentId = package.AgentId,
                CreatedAt = now
            };
            db.AgentDefinitions.Add(definition);
        }

        var settings = AgentConfigurationRules.GetManifestDefaults(manifest);
        if (definition.Configuration is not null)
        {
            var old = DeserializeSettings(definition.Configuration.SettingsJson);
            var compatibleKeys = AgentTokenBudget.Fields(manifest).Where(x => !x.Secret).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var pair in old.Where(x => compatibleKeys.Contains(x.Key)))
                settings[pair.Key] = pair.Value.Clone();
        }
        foreach (var pair in request.ConfigurationSettings)
            settings[pair.Key] = pair.Value.Clone();
        await AgentConfigurationRules.ValidateAsync(db, manifest, settings, requireRequired: false,
            cancellationToken, modelCatalog, validateSupportedModels: true);

        definition.PackageVersionId = package.Id;
        definition.DefaultActivationMode = activationMode;
        definition.DefaultTickFrequencySeconds = request.TickFrequencySeconds;
        definition.DefaultOverlapPolicy = overlapPolicy;
        definition.DefaultMaxRuntimeSeconds = request.MaxRuntimeSeconds;
        definition.DefaultMemoryMb = request.MemoryMb;
        definition.DefaultCpuPercent = request.CpuPercent;
        definition.DefaultProvidedCapabilitiesJson = Serialize(request.GrantedCapabilities);
        definition.DefaultRequiredCapabilitiesJson = Serialize(request.GrantedRequestedCapabilities);
        definition.DefaultEventSubscriptionsJson = Serialize(request.GrantedSubscriptions);
        definition.DefaultNetworkAccessJson = Serialize(request.GrantedNetworkAccess);
        definition.DefaultCapabilityBindingsJson = JsonSerializer.Serialize(request.CapabilityBindings, JsonOptions);
        definition.UpdatedAt = now;

        if (definition.Configuration is null)
        {
            definition.Configuration = new AgentDefinitionConfiguration
            {
                Id = Guid.NewGuid(), AgentDefinitionId = definition.Id, CreatedAt = now, Revision = 1
            };
        }
        else
        {
            definition.Configuration.Revision++;
        }
        definition.Configuration.SchemaVersion = NormalizeSchemaVersion(request.ConfigurationSchemaVersion);
        definition.Configuration.SettingsJson = JsonSerializer.Serialize(settings, JsonOptions);
        definition.Configuration.UpdatedAt = now;

        var configurationComplete = AgentConfigurationRules.HasAllRequired(manifest, settings);
        var builtAndSigned = package.Status == AgentPackageVersionStatus.Built &&
                             !string.IsNullOrWhiteSpace(package.PackageDigest) &&
                             !string.IsNullOrWhiteSpace(package.ArtifactSignature);
        definition.IsAvailableForHire = builtAndSigned && configurationComplete;
        definition.Status = builtAndSigned
            ? configurationComplete ? AgentDefinitionStatus.Available : AgentDefinitionStatus.NeedsConfiguration
            : AgentDefinitionStatus.Building;

        if (package.Status != AgentPackageVersionStatus.Built)
        {
            package.Status = AgentPackageVersionStatus.Approved;
            if (package.BuildJobs.Count == 0)
            {
                if (await TryInstallPrebuiltReleaseAsync(package, cancellationToken))
                {
                    // The prebuilt install marked the package Built and signed;
                    // refresh the tracked entity and recompute availability.
                    await db.Entry(package).ReloadAsync(cancellationToken);
                    builtAndSigned = package.Status == AgentPackageVersionStatus.Built &&
                                     !string.IsNullOrWhiteSpace(package.PackageDigest) &&
                                     !string.IsNullOrWhiteSpace(package.ArtifactSignature);
                    definition.IsAvailableForHire = builtAndSigned && configurationComplete;
                    definition.Status = builtAndSigned
                        ? configurationComplete ? AgentDefinitionStatus.Available : AgentDefinitionStatus.NeedsConfiguration
                        : AgentDefinitionStatus.Building;
                }
                else
                {
                    // The prebuilt attempt (if any) recorded a failed job row;
                    // number the source-build attempt after it.
                    var attempt = await db.AgentBuildJobs
                        .Where(x => x.PackageVersionId == package.Id)
                        .Select(x => (int?)x.Attempt)
                        .MaxAsync(cancellationToken) is { } max
                        ? max + 1
                        : 1;
                    var job = new AgentBuildJob
                    {
                        Id = Guid.NewGuid(), PackageVersionId = package.Id, Attempt = attempt, QueuedAt = now
                    };
                    job.StepsJson = AgentBuildStepStore.CreateInitialJson(now);
                    db.AgentBuildJobs.Add(job);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "agent-definition.imported",
            nameof(AgentDefinition),
            definition.Id,
            $"Imported {package.AgentId} {package.Version} as a global definition; no runtime installation was created.",
            cancellationToken: cancellationToken);
        return ToResponse(definition, package);
    }

    // The release may have been published after this commit was imported (its workflow was still running).
    // Look again for the bundle of this exact commit and version before falling back to a source build.
    private async Task RefreshReleaseProvenanceAsync(AgentPackageVersion package, CancellationToken cancellationToken)
    {
        if (previewService is null || package.ReleaseAssetUrl is not null) return;
        var source = await db.AgentPackageSources.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == package.PackageSourceId, cancellationToken);
        if (source is null || source.SourceType == "PluginBundle") return;
        try
        {
            var preview = await previewService.PreviewAsync(
                new PreviewAgentImportRequest(source.RepositoryUrl, $"v{package.Version}"), cancellationToken);
            // Only a release whose tag is this package's commit can supply its bundle.
            if (preview.ImportId == package.Id) await db.Entry(package).ReloadAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger?.LogInformation(exception, "No published release bundle was found for {AgentId} {Version}; building from source.",
                package.AgentId, package.Version);
        }
    }

    private async Task<bool> TryInstallPrebuiltReleaseAsync(
        AgentPackageVersion package,
        CancellationToken cancellationToken)
    {
        if (prebuiltInstallService is null ||
            package.ReleaseTag is null ||
            package.ReleaseAssetUrl is null ||
            package.ReleaseAssetName is null)
        {
            return false;
        }

        try
        {
            await prebuiltInstallService.InstallAsync(package.Id, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Fall back to the fleet source build; the prebuilt job row records the failure.
            logger?.LogWarning(exception,
                "Prebuilt release install failed for package {PackageVersionId}; falling back to source build.",
                package.Id);
            return false;
        }
    }

    public async Task<IReadOnlyList<AgentDefinitionResponse>> ListAsync(CancellationToken cancellationToken = default)
    {
        var definitions = await Query().OrderBy(x => x.PackageVersion!.AgentName).ToListAsync(cancellationToken);
        return definitions.Select(x => ToResponse(x, x.PackageVersion!)).ToArray();
    }

    public async Task<AgentDefinitionResponse?> GetAsync(Guid definitionId, CancellationToken cancellationToken = default)
    {
        var definition = await Query().SingleOrDefaultAsync(x => x.Id == definitionId, cancellationToken);
        return definition is null ? null : ToResponse(definition, definition.PackageVersion!);
    }

    public async Task<AgentDefinitionResponse> UpdateAsync(
        Guid definitionId,
        UpdateAgentDefinitionRequest request,
        CancellationToken cancellationToken = default)
    {
        var definition = await db.AgentDefinitions
            .Include(x => x.Configuration)
            .Include(x => x.PackageVersion)
            .SingleOrDefaultAsync(x => x.Id == definitionId, cancellationToken)
            ?? throw new AgentInstallationException("The agent definition was not found.");
        var currentPackage = definition.PackageVersion
            ?? throw new AgentInstallationException("The agent definition package was not found.");
        var nextPackage = await db.AgentPackageVersions
            .Include(x => x.BuildJobs)
            .SingleOrDefaultAsync(x => x.Id == request.PackageVersionId, cancellationToken)
            ?? throw new AgentInstallationException("The selected agent update is no longer available.");

        if (nextPackage.PackageSourceId != definition.PackageSourceId ||
            !string.Equals(nextPackage.AgentId, definition.AgentId, StringComparison.Ordinal))
        {
            throw new AgentInstallationException("The selected package is not an update for this agent definition.");
        }

        // The same version may replace one whose build failed: a repair from its published release bundle or a
        // newer commit of that version. A version that built is only replaced by a newer one.
        var versionComparison = SemanticVersionComparer.Compare(nextPackage.Version, currentPackage.Version);
        if (versionComparison < 0 || versionComparison == 0 && currentPackage.Status != AgentPackageVersionStatus.Failed)
            throw new AgentInstallationException("The selected package version is not newer than the installed definition.");

        if (nextPackage.Status is not (
                AgentPackageVersionStatus.Previewed or
                AgentPackageVersionStatus.Approved or
                AgentPackageVersionStatus.Built or
                AgentPackageVersionStatus.Failed))
        {
            throw new AgentInstallationException("The selected agent update is not available for installation.");
        }

        var manifest = AgentConfigurationRules.DeserializeManifest(nextPackage.ManifestJson);
        var settings = AgentConfigurationRules.GetManifestDefaults(manifest);
        var compatibleKeys = AgentTokenBudget.Fields(manifest)
            .Where(x => !x.Secret)
            .Select(x => x.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var pair in DeserializeSettings(definition.Configuration?.SettingsJson ?? "{}")
                     .Where(x => compatibleKeys.Contains(x.Key)))
        {
            settings[pair.Key] = pair.Value.Clone();
        }
        // An upgrade does not select a new inference provider/model. Retain the
        // saved values and flag incompatible settings for review without contacting
        // that provider or blocking installation of the verified package.
        var configurationComplete = await AgentConfigurationRules.IsLocallyReadyAsync(
            db, manifest, settings, cancellationToken);

        var provided = manifest.Provides.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var required = AgentImportPreviewService.GrantRequiredCapabilities(manifest).ToHashSet(StringComparer.Ordinal);
        var previouslyReviewed = JsonSerializer.Deserialize<string[]>(definition.DefaultRequiredCapabilitiesJson, JsonOptions) ?? [];
        required.RemoveWhere(x => (CSweet.Agent.SDK.RuntimePermissions.IsExecutionPermission(x) || x == CSweet.Contracts.Compute.ComputePermissions.LocalTestLinks) &&
            !previouslyReviewed.Contains(x));
        var subscriptions = manifest.Events.Subscribes.ToHashSet(StringComparer.Ordinal);
        var networkAccess = AgentImportPreviewService.WebGrantTokens(manifest).ToHashSet(StringComparer.Ordinal);

        if (nextPackage.Status != AgentPackageVersionStatus.Built)
        {
            nextPackage.Status = AgentPackageVersionStatus.Approved;
            await db.SaveChangesAsync(cancellationToken);
            await RefreshReleaseProvenanceAsync(nextPackage, cancellationToken);
            if (!await TryInstallPrebuiltReleaseAsync(nextPackage, cancellationToken))
                await buildService.QueueAsync(nextPackage.Id, cancellationToken);
        }

        var now = DateTimeOffset.UtcNow;
        definition.PackageVersionId = nextPackage.Id;
        definition.PackageVersion = nextPackage;
        definition.UpdatedAt = now;
        // Selecting a new global agent definition is the approval boundary for that version's
        // declared capability and subscription contract. Existing scope and network policy remain
        // bounded separately; keeping only the old intersection would activate code whose required
        // contract can never run (for example a newly declared sprint-read capability).
        // Execution and local-test-link permissions require their own install/access review;
        // package selection alone cannot add that network authority.
        definition.DefaultProvidedCapabilitiesJson = Serialize(provided);
        definition.DefaultRequiredCapabilitiesJson = Serialize(required);
        definition.DefaultEventSubscriptionsJson = Serialize(subscriptions);
        definition.DefaultNetworkAccessJson = KeepGranted(definition.DefaultNetworkAccessJson, networkAccess);
        definition.DefaultCapabilityBindingsJson = MigrateBindings(
            definition.DefaultCapabilityBindingsJson, required);
        if (definition.Configuration is null)
        {
            definition.Configuration = new AgentDefinitionConfiguration
            {
                Id = Guid.NewGuid(), AgentDefinitionId = definition.Id, SchemaVersion = "1",
                Revision = 1, CreatedAt = now
            };
        }
        else
        {
            definition.Configuration.Revision++;
        }
        definition.Configuration.SettingsJson = JsonSerializer.Serialize(settings, JsonOptions);
        definition.Configuration.UpdatedAt = now;

        var builtAndSigned = nextPackage.Status == AgentPackageVersionStatus.Built &&
                             !string.IsNullOrWhiteSpace(nextPackage.PackageDigest) &&
                             !string.IsNullOrWhiteSpace(nextPackage.ArtifactSignature);
        definition.IsAvailableForHire = builtAndSigned && configurationComplete;
        definition.Status = builtAndSigned
            ? configurationComplete ? AgentDefinitionStatus.Available : AgentDefinitionStatus.NeedsConfiguration
            : AgentDefinitionStatus.Building;

        await db.SaveChangesAsync(cancellationToken);
        if (definition.Status == AgentDefinitionStatus.Available && definition.IsAvailableForHire)
        {
            try
            {
                await new AgentDefinitionInstallationSynchronizer(db, auditWriter)
                    .SynchronizeAsync(definition.Id, cancellationToken);
            }
            catch (Exception exception)
            {
                // The definition is the durable desired state. Runtime reconciliation retries every
                // hired installation, including those hosted by an Office that is currently offline.
                logger?.LogError(exception,
                    "Global definition {AgentDefinitionId} was updated, but existing hire deployment will be retried by runtime reconciliation.",
                    definition.Id);
            }
        }
        await auditWriter.WriteAsync(
            "agent-definition.update-requested",
            nameof(AgentDefinition),
            definition.Id,
            $"Updated global definition {definition.AgentId} from {currentPackage.Version} to {nextPackage.Version}; existing hires converge through durable deployment reconciliation.",
            cancellationToken: cancellationToken);
        return ToResponse(definition, nextPackage);
    }

    public async Task<RemoveAgentDefinitionResponse> RemoveAsync(
        Guid definitionId,
        CancellationToken cancellationToken = default)
    {
        var definition = await db.AgentDefinitions
            .Include(x => x.Configuration)
            .Include(x => x.PackageVersion)!.ThenInclude(x => x!.BuildJobs)
            .SingleOrDefaultAsync(x => x.Id == definitionId, cancellationToken)
            ?? throw new AgentInstallationException("The agent definition was not found.");
        var package = definition.PackageVersion
            ?? throw new AgentInstallationException("The agent definition package was not found.");
        var assignedEmployees = await db.CoreOrganizationUsers
            .AsNoTracking()
            .Where(x => x.AgentInstallation != null && x.AgentInstallation.AgentDefinitionId == definition.Id)
            .OrderBy(x => x.DisplayName)
            .Select(x => x.DisplayName)
            .ToListAsync(cancellationToken);
        if (assignedEmployees.Count > 0)
        {
            var names = string.Join(", ", assignedEmployees.Take(3));
            var remainder = assignedEmployees.Count > 3 ? $" and {assignedEmployees.Count - 3} more" : string.Empty;
            throw new AgentInstallationException(
                $"This agent definition is used by {assignedEmployees.Count} employee(s): {names}{remainder}. " +
                "Remove those employees from the Employees page before removing the agent definition.");
        }

        if (package.BuildJobs.Any(x => x.Status is AgentBuildStatus.Cloning or AgentBuildStatus.Building))
            throw new AgentInstallationException("The agent is currently building. Wait for the build to finish before removing it.");

        var hireOperations = await db.AgentHireOperations
            .Where(x => x.AgentDefinitionId == definition.Id)
            .ToListAsync(cancellationToken);
        var activeHire = hireOperations.FirstOrDefault(x => x.Status is
            AgentHireOperationStatus.Starting or
            AgentHireOperationStatus.Queued or
            AgentHireOperationStatus.Building or
            AgentHireOperationStatus.CompletingHire or
            AgentHireOperationStatus.AwaitingConfirmation);
        if (activeHire is not null)
        {
            throw new AgentInstallationException(
                "This agent definition still has an active hire operation. Wait for the hire to finish or cancel its pending review before removing the definition.");
        }

        var installationIds = await db.AgentInstallations
            .Where(x => x.AgentDefinitionId == definition.Id)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        if (installationIds.Count > 0 && installationService is null)
        {
            throw new AgentInstallationException(
                "This agent definition is still used by an installation. Remove the related agent employee before removing the definition.");
        }
        foreach (var installationId in installationIds)
            await installationService!.RemoveAsync(installationId, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        foreach (var completedHire in hireOperations)
        {
            // Terminal hire operations are durable history, not live usages of the definition.
            // Once no employee remains assigned, detach them so the definition can be removed
            // and imported cleanly while preserving the operation record.
            completedHire.AgentDefinitionId = null;
            completedHire.DismissedAt ??= now;
            completedHire.UpdatedAt = now;
        }

        var removePackage = !await db.AgentInstallations.AnyAsync(
                                x => x.PackageVersionId == package.Id, cancellationToken) &&
                            !await db.AgentDefinitions.AnyAsync(
                                x => x.Id != definition.Id && x.PackageVersionId == package.Id, cancellationToken);
        var sourceId = package.PackageSourceId;
        var removeSource = removePackage && !await db.AgentPackageVersions.AnyAsync(
            x => x.PackageSourceId == sourceId && x.Id != package.Id, cancellationToken);

        foreach (var queuedJob in package.BuildJobs.Where(x => x.Status == AgentBuildStatus.Queued))
            queuedJob.TransitionTo(AgentBuildStatus.Cancelled, DateTimeOffset.UtcNow);

        db.AgentDefinitions.Remove(definition);
        if (removePackage)
            db.AgentPackageVersions.Remove(package);
        if (removeSource)
        {
            var source = await db.AgentPackageSources.SingleOrDefaultAsync(x => x.Id == sourceId, cancellationToken);
            if (source is not null)
                db.AgentPackageSources.Remove(source);
        }
        await db.SaveChangesAsync(cancellationToken);

        const int cleanupWarnings = 0;
        await auditWriter.WriteAsync(
            "agent-definition.removed",
            nameof(AgentDefinition),
            definition.Id,
            $"Removed global definition {package.AgentId} {package.Version}. Package removed: {removePackage}; source removed: {removeSource}.",
            cancellationToken: cancellationToken);
        return new RemoveAgentDefinitionResponse(definition.Id, removePackage, removeSource, cleanupWarnings);
    }

    public async Task<AgentDefinitionResponse> RetryBuildAsync(
        Guid definitionId,
        CancellationToken cancellationToken = default)
    {
        var definition = await db.AgentDefinitions
            .Include(x => x.Configuration)
            .Include(x => x.PackageVersion).ThenInclude(x => x!.BuildJobs)
            .SingleOrDefaultAsync(x => x.Id == definitionId, cancellationToken)
            ?? throw new AgentInstallationException("The agent definition was not found.");
        var package = definition.PackageVersion
            ?? throw new AgentInstallationException("The agent definition package was not found.");
        await RefreshReleaseProvenanceAsync(package, cancellationToken);
        if (await TryInstallPrebuiltReleaseAsync(package, cancellationToken))
        {
            // The prebuilt install marked the package Built and signed; refresh the
            // tracked entity and recompute availability instead of queueing a build.
            await db.Entry(package).ReloadAsync(cancellationToken);
            var manifest = AgentConfigurationRules.DeserializeManifest(package.ManifestJson);
            var settings = DeserializeSettings(definition.Configuration?.SettingsJson ?? "{}");
            var configurationComplete = await AgentConfigurationRules.IsLocallyReadyAsync(
                db, manifest, settings, cancellationToken);
            var builtAndSigned = package.Status == AgentPackageVersionStatus.Built &&
                                 !string.IsNullOrWhiteSpace(package.PackageDigest) &&
                                 !string.IsNullOrWhiteSpace(package.ArtifactSignature);
            definition.IsAvailableForHire = builtAndSigned && configurationComplete;
            definition.Status = builtAndSigned
                ? configurationComplete ? AgentDefinitionStatus.Available : AgentDefinitionStatus.NeedsConfiguration
                : AgentDefinitionStatus.Building;
            definition.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await auditWriter.WriteAsync(
                "agent-definition.build-retry-requested",
                nameof(AgentDefinition),
                definition.Id,
                $"Reinstalled prebuilt release for global definition {package.AgentId} {package.Version}.",
                cancellationToken: cancellationToken);
            return ToResponse(definition, package);
        }
        await buildService.QueueAsync(package.Id, cancellationToken);
        definition.Status = AgentDefinitionStatus.Building;
        definition.IsAvailableForHire = false;
        definition.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await auditWriter.WriteAsync(
            "agent-definition.build-retry-requested",
            nameof(AgentDefinition),
            definition.Id,
            $"Queued another build for global definition {package.AgentId} {package.Version}.",
            cancellationToken: cancellationToken);
        return ToResponse(definition, package);
    }

    private IQueryable<AgentDefinition> Query() => db.AgentDefinitions.AsNoTracking()
        .Include(x => x.Configuration)
        .Include(x => x.PackageVersion).ThenInclude(x => x!.BuildJobs).ThenInclude(x => x.ExecutionAssignments);

    private static AgentDefinitionResponse ToResponse(AgentDefinition definition, AgentPackageVersion package)
    {
        var build = package.BuildJobs.OrderByDescending(x => x.Attempt).FirstOrDefault();
        var manifest = AgentConfigurationRules.DeserializeManifest(package.ManifestJson);
        var catalog = manifest.Catalog;
        var response = new AgentDefinitionResponse(
            definition.Id, package.Id, package.AgentId, package.AgentName, package.Version, package.PublisherName,
            package.CommitSha, definition.Status.ToString(), definition.IsAvailableForHire,
            definition.DefaultActivationMode.ToString(), definition.DefaultTickFrequencySeconds,
            definition.DefaultOverlapPolicy.ToString(), definition.DefaultMaxRuntimeSeconds,
            definition.DefaultMemoryMb, definition.DefaultCpuPercent, definition.Configuration?.Revision ?? 0,
            definition.CreatedAt, definition.UpdatedAt,
            AgentBuildSummaryMapper.Create(build, package))
        {
            ImageUrl = catalog.ImageUrl,
            AccentColor = catalog.AccentColor,
            RoleName = catalog.Role?.Name,
            Summary = catalog.Summary,
            DefaultProvidedCapabilities = JsonSerializer.Deserialize<string[]>(definition.DefaultProvidedCapabilitiesJson, JsonOptions) ?? [],
            DefaultRequiredCapabilities = JsonSerializer.Deserialize<string[]>(definition.DefaultRequiredCapabilitiesJson, JsonOptions) ?? [],
            DefaultEventSubscriptions = JsonSerializer.Deserialize<string[]>(definition.DefaultEventSubscriptionsJson, JsonOptions) ?? [],
            DefaultNetworkAccess = JsonSerializer.Deserialize<string[]>(definition.DefaultNetworkAccessJson, JsonOptions) ?? []
        };
        return response with
        {
            AccessRisk = Agents.AgentAccessPolicy.Summary(Agents.AgentAccessPolicy.Assess(manifest,
                response.DefaultRequiredCapabilities, response.DefaultEventSubscriptions, response.DefaultNetworkAccess))
        };
    }

    private static void ValidateSubset(string name, IEnumerable<string> values, IEnumerable<string> permitted)
    {
        var allowed = permitted.ToHashSet(StringComparer.Ordinal);
        var invalid = values.FirstOrDefault(x => string.IsNullOrWhiteSpace(x) || !allowed.Contains(x));
        if (invalid is not null)
            throw new AgentInstallationException($"The {name} grant contains '{invalid}', which was not requested by the signed manifest.");
    }

    private static T ParseEnum<T>(string value, string label) where T : struct, Enum =>
        Enum.TryParse<T>(value, false, out var parsed) && Enum.IsDefined(parsed)
            ? parsed : throw new AgentInstallationException($"The {label} is invalid.");

    private static Dictionary<string, JsonElement> DeserializeSettings(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)
        ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    private static string Serialize(IEnumerable<string> values) =>
        JsonSerializer.Serialize(values.Distinct(StringComparer.Ordinal).ToArray(), JsonOptions);

    private static string KeepGranted(string json, IReadOnlySet<string> allowed) =>
        Serialize((JsonSerializer.Deserialize<string[]>(json, JsonOptions) ?? []).Where(allowed.Contains));

    private static string MigrateBindings(string json, IReadOnlySet<string> allowed)
    {
        var bindings = JsonSerializer.Deserialize<Dictionary<string, Guid>>(json, JsonOptions)
                       ?? new Dictionary<string, Guid>(StringComparer.Ordinal);
        var migrated = bindings
            .Where(x => allowed.Contains(x.Key))
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        foreach (var capability in allowed.Where(x => !migrated.ContainsKey(x)))
        {
            var predecessor = bindings.FirstOrDefault(x =>
                string.Equals(CapabilityFamily(x.Key), CapabilityFamily(capability), StringComparison.Ordinal));
            if (!predecessor.Equals(default(KeyValuePair<string, Guid>)))
                migrated[capability] = predecessor.Value;
        }
        return JsonSerializer.Serialize(migrated, JsonOptions);
    }

    private static string CapabilityFamily(string capability)
    {
        var marker = capability.LastIndexOf(".v", StringComparison.Ordinal);
        return marker > 0 && int.TryParse(capability[(marker + 2)..], out _)
            ? capability[..marker]
            : capability;
    }

    private static string NormalizeSchemaVersion(string value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 64
            ? throw new AgentInstallationException("Configuration schema version is required and cannot exceed 64 characters.")
            : value.Trim();
}
