using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PlatformCapabilities = CSweet.Agent.SDK.PlatformCapabilities;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

public sealed partial class AgentImportPreviewService : IPluginImportService
{
    private static readonly HashSet<string> SafeSetupKinds = new(StringComparer.Ordinal)
    {
        "permission-summary", "oauth-connect", "form", "account-selector", "health-check",
        "confirmation", "permission-request", "disconnect"
    };
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly CSweetDbContext _dbContext;
    private readonly IGitHubAgentRepositoryClient _repositoryClient;
    private readonly IAuditEventWriter _auditWriter;
    private readonly IPluginManifestReader _manifestReader;

    public AgentImportPreviewService(
        CSweetDbContext dbContext,
        IGitHubAgentRepositoryClient repositoryClient,
        IAuditEventWriter auditWriter,
        IPluginManifestReader? manifestReader = null)
    {
        _dbContext = dbContext;
        _repositoryClient = repositoryClient;
        _auditWriter = auditWriter;
        _manifestReader = manifestReader ?? new PluginManifestReader();
    }

    public async Task<AgentImportPreviewResponse> PreviewAsync(
        PreviewAgentImportRequest request,
        CancellationToken cancellationToken = default)
    {
        var repository = GitHubRepositoryUrlNormalizer.Normalize(request.RepositoryUrl);
        if (request.Ref?.Length > 255)
        {
            throw new AgentImportPreviewException("Git reference cannot exceed 255 characters.");
        }

        var defaultBranch = await _repositoryClient.GetDefaultBranchAsync(
            repository.Owner,
            repository.Name,
            cancellationToken);
        var reference = string.IsNullOrWhiteSpace(request.Ref) ? defaultBranch : request.Ref.Trim();
        var commitSha = await _repositoryClient.ResolveCommitShaAsync(
            repository.Owner,
            repository.Name,
            reference,
            cancellationToken);
        var manifestSource = await _repositoryClient.GetRootPluginManifestAsync(
            repository.Owner,
            repository.Name,
            commitSha,
            cancellationToken);
        var manifestBytes = manifestSource.Content;

        PluginManifestEnvelope pluginEnvelope;
        try { pluginEnvelope = _manifestReader.Read(manifestBytes, manifestSource.FileName); }
        catch (JsonException exception)
        {
            throw new AgentImportPreviewException($"Plugin manifest is not valid: {exception.Message}", exception);
        }

        PluginManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<PluginManifest>(manifestBytes, SerializerOptions)
                ?? throw new AgentImportPreviewException("Plugin manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new AgentImportPreviewException(
                $"Plugin manifest is not valid JSON: {exception.Message}",
                exception);
        }

        ValidateManifest(manifest);
        var profileDefinitions = await LoadWorkstreamProfileDefinitionsAsync(
            manifest, repository.Owner, repository.Name, commitSha, cancellationToken);
        var toolchainDefinitions = await LoadToolchainAdapterDefinitionsAsync(
            manifest, repository.Owner, repository.Name, commitSha, cancellationToken);
        var warnings = CreateWarnings(manifest);
        var digest = Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        var source = await _dbContext.AgentPackageSources
            .SingleOrDefaultAsync(x => x.RepositoryUrl == repository.RepositoryUrl, cancellationToken);
        if (source is null)
        {
            source = new AgentPackageSource
            {
                Id = Guid.NewGuid(),
                RepositoryUrl = repository.RepositoryUrl,
                Host = "github.com",
                RepositoryOwner = repository.Owner,
                RepositoryName = repository.Name,
                DefaultBranch = defaultBranch,
                CreatedAt = now,
                UpdatedAt = now
            };
            _dbContext.AgentPackageSources.Add(source);
        }
        else
        {
            source.DefaultBranch = defaultBranch;
            source.UpdatedAt = now;
        }

        var version = await _dbContext.AgentPackageVersions
            .SingleOrDefaultAsync(
                x => x.PackageSourceId == source.Id &&
                     x.CommitSha == commitSha &&
                     x.ManifestDigest == digest,
                cancellationToken);
        var isNewVersion = version is null;
        if (version is null)
        {
            version = new AgentPackageVersion
            {
                Id = Guid.NewGuid(),
                PackageSourceId = source.Id,
                CommitSha = commitSha,
                ManifestDigest = digest,
                CapabilityDescriptorsDigest = CapabilityDescriptorsDigest(manifest),
                ManifestJson = Encoding.UTF8.GetString(manifestBytes),
                PluginKind = ParsePluginKind(pluginEnvelope.Kind),
                ManifestFileName = pluginEnvelope.ManifestFileName,
                AgentId = manifest.Id,
                AgentName = manifest.Name,
                Version = manifest.Version,
                PublisherId = manifest.Publisher.Id,
                PublisherName = manifest.Publisher.Name,
                RuntimeType = manifest.Runtime.Type,
                ProjectPath = manifest.Runtime.ProjectPath,
                TargetFramework = manifest.Runtime.TargetFramework,
                DefaultActivationMode = manifest.Runtime.DefaultActivationMode,
                WarningsJson = JsonSerializer.Serialize(warnings, SerializerOptions),
                Status = AgentPackageVersionStatus.Previewed,
                ImportedAt = now
            };
            _dbContext.AgentPackageVersions.Add(version);
        }

        await PersistWorkstreamProfileDefinitionsAsync(manifest, profileDefinitions, now, cancellationToken);
        await PersistToolchainAdapterDefinitionsAsync(manifest, toolchainDefinitions, now, cancellationToken);

        // Look for the published release of exactly this manifest version before the repository's latest
        // release, so a bundle is found even when another release is marked latest.
        var prebuilt = await ResolvePrebuiltReleaseAsync(
            repository.Owner, repository.Name, request.Ref?.Trim(), $"v{manifest.Version}", cancellationToken);
        if (prebuilt is not null &&
            PrebuiltBundleAssets.ParseVersionFromTag(prebuilt.Release.TagName) is { } releaseVersion &&
            SemanticVersionComparer.Compare(releaseVersion, version.Version) == 0)
        {
            version.ReleaseTag = prebuilt.Release.TagName;
            version.ReleaseAssetName = prebuilt.Bundle.Name;
            version.ReleaseAssetUrl = PrebuiltBundleAssets.DownloadUrl(prebuilt.Bundle);
        }
        else if (prebuilt is not null)
        {
            // The latest tagged release does not match the previewed manifest
            // version (for example an uncommitted version bump at HEAD). Stamping
            // its bundle onto this row would install the wrong payload under the
            // wrong version, so leave the row without prebuilt provenance and let
            // the update fall back to a source build.
            version.ReleaseTag = null;
            version.ReleaseAssetName = null;
            version.ReleaseAssetUrl = null;
            version.ReleaseBundleDigest = null;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (isNewVersion)
        {
            await _auditWriter.WriteAsync(
                "agent-import.previewed",
                nameof(AgentPackageVersion),
                version.Id,
                $"Previewed {manifest.Id} {manifest.Version} from {repository.RepositoryUrl}.",
                null,
                cancellationToken);
        }

        return ToResponse(version, source, manifest, warnings);
    }

    private static PluginKind ParsePluginKind(string value) => value.ToLowerInvariant() switch
    {
        "agent" => PluginKind.Agent,
        "service" => PluginKind.Service,
        "connector" or "remote-mcp" => PluginKind.Connector,
        _ => throw new AgentImportPreviewException($"Unsupported plugin kind '{value}'.")
    };

    public static void ValidateManifest(PluginManifest manifest)
    {
        if (manifest.Kind == "remote-mcp") PluginManifestReader.ValidateConnectorContracts(manifest);
        var errors = new List<string>();
        AddRequiredIdentifierError(manifest.Id, "id", errors);
        AddRequiredError(manifest.Name, "name", errors);

        if (string.IsNullOrWhiteSpace(manifest.Version) || !SemanticVersionRegex().IsMatch(manifest.Version))
        {
            errors.Add("Plugin manifest version must be a semantic version such as 1.2.3.");
        }

        if (manifest.Publisher is null)
        {
            errors.Add("Agent manifest publisher is required.");
        }
        else
        {
            AddRequiredIdentifierError(manifest.Publisher.Id, "publisher.id", errors);
            AddRequiredError(manifest.Publisher.Name, "publisher.name", errors);
        }

        if (manifest.Runtime is null)
        {
            errors.Add("Agent manifest runtime is required.");
        }
        else if (manifest.Kind != "remote-mcp")
        {
            if (!string.Equals(manifest.Runtime.Type, "dotnet-project", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Imported GitHub plugins must use runtime.type 'dotnet-project'.");
            }

            ValidateProjectPath(manifest.Runtime.ProjectPath, errors);

            if (string.IsNullOrWhiteSpace(manifest.Runtime.TargetFramework) ||
                !TargetFrameworkRegex().IsMatch(manifest.Runtime.TargetFramework))
            {
                errors.Add("runtime.targetFramework must be a .NET target framework such as net10.0.");
            }

            if (manifest.Runtime.DefaultActivationMode is not null &&
                manifest.Runtime.DefaultActivationMode is not ("AlwaysOn" or "OnDemand" or "Scheduled"))
            {
                errors.Add("runtime.defaultActivationMode must be AlwaysOn, OnDemand, or Scheduled.");
            }

            if (manifest.Runtime.MaximumConcurrentJobs < 1)
            {
                errors.Add("runtime.maximumConcurrentJobs must be at least one.");
            }
            if (manifest.Runtime.DefaultTickFrequencySeconds is { } frequency &&
                frequency is < 60 or > 86_400)
            {
                errors.Add("runtime.defaultTickFrequencySeconds must be between 60 and 86400.");
            }

            if (manifest.Runtime.EnvironmentProfile is not null &&
                !System.Text.RegularExpressions.Regex.IsMatch(
                    manifest.Runtime.EnvironmentProfile,
                    "^[a-z0-9][a-z0-9.-]{0,127}$"))
            {
                errors.Add("runtime.environmentProfile is invalid.");
            }

            if (manifest.Runtime.WorkspaceAccess is not ("None" or "ReadOnly" or "ReadWrite"))
            {
                errors.Add("runtime.workspaceAccess must be None, ReadOnly, or ReadWrite.");
            }
        }

        if (!string.Equals(manifest.ManifestVersion, "2.0", StringComparison.Ordinal))
            errors.Add("Executable plugins must use manifestVersion 2.0.");
        if (manifest.RolePolicy is { } rolePolicy)
        {
            if (!CSweet.Agent.SDK.AgentRolePolicyProfiles.All.Contains(rolePolicy.Profile))
                errors.Add("rolePolicy.profile must name a supported platform policy profile.");
            if (rolePolicy.BaseType is { } baseType && baseType != CSweet.Agent.SDK.AgentBaseTypes.FromPolicyProfile(rolePolicy.Profile))
                errors.Add("rolePolicy.baseType must match the behavioral family of rolePolicy.profile.");
            if (rolePolicy.DeclaredRoleKeys.Count == 0 ||
                rolePolicy.DeclaredRoleKeys.Any(x => !CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(x)) ||
                rolePolicy.DeclaredRoleKeys.Distinct(StringComparer.Ordinal).Count() != rolePolicy.DeclaredRoleKeys.Count)
                errors.Add("rolePolicy.declaredRoleKeys must contain unique lowercase kebab-case role categories.");
            if (rolePolicy.SpecializationKeys.Count > 32 ||
                rolePolicy.SpecializationKeys.Any(x => !CSweet.Agent.SDK.RoleTaxonomy.IsCanonicalKey(x)) ||
                rolePolicy.SpecializationKeys.Distinct(StringComparer.Ordinal).Count() != rolePolicy.SpecializationKeys.Count)
                errors.Add("rolePolicy.specializationKeys must contain up to 32 unique lowercase kebab-case keys.");
        }
        if (manifest.WorkItemTypes.Requires.Count > 64 ||
            manifest.WorkItemTypes.Requires.Distinct(StringComparer.Ordinal).Count() !=
            manifest.WorkItemTypes.Requires.Count)
            errors.Add("workItemTypes.requires must contain up to 64 unique type keys.");
        var availableWorkTypes = PlatformWorkTypeCatalog.Read().Types
            .Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var typeKey in manifest.WorkItemTypes.Requires)
            if (!availableWorkTypes.Contains(typeKey))
                errors.Add($"Required work item type '{typeKey}' has no available provider.");
        ValidateWorkstreamProfileManifest(manifest.WorkstreamProfiles, errors);
        ValidateToolchainAdapterManifest(manifest.ToolchainAdapters, errors);
        if (!DocumentToolCatalog.ValidDependencies(manifest.DocumentTools))
            errors.Add("Document tool requirements must be distinct versioned capabilities. Only data-only .csdt files provide document views.");
        if (manifest.Protocol is null ||
            string.IsNullOrWhiteSpace(manifest.Protocol.MinimumVersion) ||
            string.IsNullOrWhiteSpace(manifest.Protocol.MaximumVersion))
        {
            errors.Add("Agent manifest protocol minimumVersion and maximumVersion are required.");
        }
        else if (manifest.Protocol.MinimumVersion is not ("2.0" or "2.1" or "2.2" or "2.3" or "2.4" or "2.5" or "2.6") ||
                 !manifest.Protocol.MaximumVersion.StartsWith("2.", StringComparison.Ordinal))
        {
            errors.Add("Executable plugins must require MCP runtime protocol 2.0 through 2.x.");
        }

        AddListError(manifest.Provides.Select(x => x.Name).ToArray(), "provides", errors);
        foreach (var capability in manifest.Provides)
        {
            if (string.IsNullOrWhiteSpace(capability.Description))
                errors.Add($"provides capability '{capability.Name}' requires a description.");
            if (capability.InputSchema.ValueKind != JsonValueKind.Object ||
                capability.OutputSchema.ValueKind != JsonValueKind.Object)
                errors.Add($"provides capability '{capability.Name}' requires object inputSchema and outputSchema values.");
            if (capability.ExecutionTimeoutSeconds is < 1 or > PluginCapabilityDeclaration.MaximumExecutionTimeoutSeconds)
                errors.Add(
                    $"provides capability '{capability.Name}' executionTimeoutSeconds must be between 1 and {PluginCapabilityDeclaration.MaximumExecutionTimeoutSeconds}.");
            if (capability.Idempotency is not ("work-item" or "caller-key" or "none"))
                errors.Add($"provides capability '{capability.Name}' idempotency is unsupported.");
            var descriptorHash = DescriptorHash(capability);
            if (!string.IsNullOrWhiteSpace(capability.DescriptorHash) &&
                !string.Equals(capability.DescriptorHash, descriptorHash, StringComparison.OrdinalIgnoreCase))
                errors.Add($"provides capability '{capability.Name}' descriptorHash does not match its canonical descriptor.");
        }
        AddListError(manifest.Requires.Select(x => x.Name).ToArray(), "requires", errors);
        AddListError(manifest.Events.Subscribes, "events.subscribes", errors);
        if (manifest.Events.Publishes.Count > 0)
            errors.Add("events.publishes is not supported in protocol v2; use explicit capabilities or work progress.");
        ValidateConfigurationContract(manifest, errors);
        ValidateConnectionsAndSetup(manifest, errors);
        ValidateExternalProviders(manifest, errors);
        ValidateWebAccess(manifest, errors);

        if (errors.Count > 0)
        {
            throw new AgentImportPreviewException(string.Join(" ", errors));
        }
    }

    private static void ValidateProjectPath(string? projectPath, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            errors.Add("runtime.projectPath is required for dotnet-project agents.");
            return;
        }

        var segments = projectPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(projectPath) ||
            projectPath.StartsWith('/') ||
            projectPath.StartsWith('\\') ||
            segments.Contains("..", StringComparer.Ordinal) ||
            !projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("runtime.projectPath must be a relative .csproj path without parent traversal.");
        }
    }

    internal static IReadOnlyList<AgentManifestWarningResponse> CreateWarnings(PluginManifest manifest)
    {
        var warnings = new List<AgentManifestWarningResponse>();
        foreach (var key in manifest.DocumentTools.Requires)
            warnings.Add(new("document_tool_required", $"Requires an installed document tool providing {key} in each hiring business."));
        foreach (var key in manifest.DocumentTools.Optional)
            warnings.Add(new("document_tool_optional", $"Optional document tool: {key}."));
        if (manifest.Requires.Any(x => x.Name == CSweet.Contracts.Compute.ComputePermissions.LocalTestLinks))
            warnings.Add(new("local_test_links_requested", "Share local test links lets this agent open browser previews on this computer, on port 8080, for the lifetime of its test instance."));
        if (manifest.Requires.Any(x => x.Name == CSweet.Agent.SDK.RuntimePermissions.PublicInternet))
            warnings.Add(new("runtime_internet_requested", "Public internet access allows this agent and its tools to connect to public internet services."));
        if (manifest.WebAccess.Mode != PluginWebAccessMode.None)
        {
            warnings.Add(new AgentManifestWarningResponse(
                "network_access_requested",
                manifest.WebAccess.Mode == PluginWebAccessMode.AllPublic
                    ? "This plugin requests broker-proxied access to the entire public web and requires a separate high-risk acknowledgement."
                    : "This plugin requests broker-proxied access to specific external destinations."));
        }

        if (manifest.Requires.Count > 0)
        {
            warnings.Add(new AgentManifestWarningResponse(
                "capabilities_requested",
                "Required capabilities are declarations only and must be approved during installation."));
        }

        if (manifest.Runtime.DefaultActivationMode == "AlwaysOn")
        {
            warnings.Add(new AgentManifestWarningResponse(
                "always_on_requested",
                "Always-on activation for community plugins is subject to global policy."));
        }

        return warnings;
    }

    internal static AgentImportPreviewResponse ToResponse(
        AgentPackageVersion version,
        AgentPackageSource source,
        PluginManifest manifest,
        IReadOnlyList<AgentManifestWarningResponse> warnings)
    {
        var prebuilt = version.ReleaseTag is not null && version.ReleaseAssetName is not null;
        // The stored row version is authoritative: it is the manifest version at the
        // previewed commit. A tagged release may be ahead of the manifest at HEAD
        // (uncommitted version bump), but installing that bundle under a higher
        // version number would mislabel the package and break update comparisons.
        // The effective version is therefore the row version; the release tag is
        // carried as provenance for the bundle download only.
        var effectiveVersion = version.Version;
        return new AgentImportPreviewResponse(
            version.Id,
            source.RepositoryUrl,
            version.CommitSha,
            version.ManifestDigest,
            manifest.Id,
            manifest.Name,
            effectiveVersion,
            manifest.Publisher.Id,
            manifest.Publisher.Name,
            manifest.Runtime.Type,
            manifest.Runtime.ProjectPath,
            manifest.Runtime.TargetFramework,
            manifest.Runtime.DefaultActivationMode,
            manifest.Provides.Select(x => x.Name).ToArray(),
            manifest.Events.Subscribes,
            manifest.Events.Publishes,
            [],
            WebGrantTokens(manifest),
            warnings,
            version.Status.ToString())
        {
            PluginKind = version.PluginKind.ToString(),
            ManifestFileName = version.ManifestFileName,
            RequestedRisk = Agents.AgentAccessPolicy.Summary(Agents.AgentAccessPolicy.Requested(manifest)),
            RequestedCapabilities = GrantRequiredCapabilities(manifest),
            WebAccess = manifest.WebAccess,
            ConfigurationFields = AgentTokenBudget.WithReasoning(manifest),
            CredentialBindings = manifest.Credentials,
            Connections = manifest.Connections,
            Setup = manifest.Setup,
            Accounts = manifest.Accounts,
            ToolchainAdapters = manifest.ToolchainAdapters,
            DocumentTools = manifest.DocumentTools,
            RemoteMcpEndpoint = manifest.Kind == "remote-mcp" ? manifest.ReviewedRemoteMcp?.Endpoint : null,
            DefaultTickFrequencySeconds = manifest.Runtime.DefaultTickFrequencySeconds,
            PackageSourceMode = source.SourceType == "PluginBundle" ? "PluginBundle" : prebuilt ? "PrebuiltRelease" : "SourceBuild",
            ReleaseTag = version.ReleaseTag,
            ReleaseAssetName = version.ReleaseAssetName,
            ReleaseAssetUrl = version.ReleaseAssetUrl
        };
    }

    private async Task<PrebuiltReleaseSelection?> ResolvePrebuiltReleaseAsync(
        string repositoryOwner,
        string repositoryName,
        string? explicitReference,
        string versionTag,
        CancellationToken cancellationToken)
    {
        GitHubReleaseInfo? release;
        try
        {
            release = string.IsNullOrWhiteSpace(explicitReference) ? null :
                await _repositoryClient.GetReleaseByTagAsync(repositoryOwner, repositoryName, explicitReference, cancellationToken);
            if (release is null && !string.Equals(versionTag, explicitReference, StringComparison.Ordinal))
            {
                // A prerelease still needs an explicit reference; only a published stable release is taken here.
                var exact = await _repositoryClient.GetReleaseByTagAsync(repositoryOwner, repositoryName, versionTag, cancellationToken);
                if (exact is { Draft: false, Prerelease: false }) release = exact;
            }
            release ??= await _repositoryClient.GetLatestReleaseAsync(repositoryOwner, repositoryName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A release lookup failure must not block source-based preview.
            return null;
        }

        if (release is null || release.Draft || release.Prerelease &&
            !string.Equals(release.TagName, explicitReference, StringComparison.Ordinal))
            return null;
        var bundle = PrebuiltBundleAssets.SelectBundle(release);
        return bundle is null ? null : new PrebuiltReleaseSelection(release, bundle);
    }

    private sealed record PrebuiltReleaseSelection(
        GitHubReleaseInfo Release,
        GitHubReleaseAssetInfo Bundle);

    public static IReadOnlyList<string> WebGrantTokens(PluginManifest manifest) => manifest.WebAccess.Mode switch
    {
        PluginWebAccessMode.None => [],
        PluginWebAccessMode.AllPublic => ["all-public"],
        _ => manifest.WebAccess.Rules.Select(WebGrantToken).ToArray()
    };

    public static IReadOnlyList<string> GrantRequiredCapabilities(PluginManifest manifest) =>
        manifest.Requires.Select(x => x.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    internal static string CapabilityDescriptorsDigest(PluginManifest manifest)
    {
        var canonical = string.Join(
            "\n",
            manifest.Provides
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .Select(DescriptorHash));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    private static void ValidateWorkstreamProfileManifest(
        PluginWorkstreamProfiles declaration,
        ICollection<string> errors)
    {
        if (declaration.Provides.Count > 16 || declaration.Requires.Count > 32 ||
            declaration.Provides.Select(x => $"{x.Key}@{x.Version}").Distinct(StringComparer.Ordinal).Count() != declaration.Provides.Count ||
            declaration.Requires.Distinct(StringComparer.Ordinal).Count() != declaration.Requires.Count)
        {
            errors.Add("workstreamProfiles must contain up to 16 unique providers and 32 unique requirements.");
            return;
        }
        foreach (var contribution in declaration.Provides)
        {
            var path = contribution.DefinitionResource ?? string.Empty;
            var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (string.IsNullOrWhiteSpace(contribution.Key) || contribution.Key.Length > 200 ||
                contribution.Version < 1 || string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
                path.StartsWith('/') || path.StartsWith('\\') || segments.Contains("..", StringComparer.Ordinal) ||
                !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                errors.Add("workstreamProfiles.provides entries require a stable key, positive version, and relative JSON definitionResource.");
        }
    }

    private static void ValidateToolchainAdapterManifest(PluginToolchainAdapters declaration, ICollection<string> errors)
    {
        if (declaration.Provides.Count > 16 || declaration.Requires.Count > 32 ||
            declaration.Provides.Select(x => $"{x.Key}@{x.Version}").Distinct(StringComparer.Ordinal).Count() != declaration.Provides.Count ||
            declaration.Requires.Distinct(StringComparer.Ordinal).Count() != declaration.Requires.Count)
        {
            errors.Add("toolchainAdapters must contain up to 16 unique providers and 32 unique requirements.");
            return;
        }
        foreach (var contribution in declaration.Provides)
        {
            var path = contribution.DefinitionResource ?? string.Empty;
            var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (string.IsNullOrWhiteSpace(contribution.Key) || contribution.Key.Length > 200 || contribution.Version < 1 ||
                string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.StartsWith('/') || path.StartsWith('\\') ||
                segments.Contains("..", StringComparer.Ordinal) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                errors.Add("toolchainAdapters.provides entries require a stable key, positive version, and relative JSON definitionResource.");
        }
    }

    private async Task<IReadOnlyList<ValidatedWorkstreamProfileDefinition>> LoadWorkstreamProfileDefinitionsAsync(
        PluginManifest manifest,
        string owner,
        string repository,
        string commitSha,
        CancellationToken cancellationToken)
    {
        var definitions = new List<ValidatedWorkstreamProfileDefinition>();
        foreach (var contribution in manifest.WorkstreamProfiles.Provides)
        {
            var bytes = await _repositoryClient.GetRepositoryFileAsync(owner, repository, commitSha,
                contribution.DefinitionResource, WorkstreamProfileDefinitionValidator.MaximumDefinitionBytes,
                cancellationToken) ?? throw new AgentImportPreviewException(
                    $"Workstream profile resource '{contribution.DefinitionResource}' was not found.");
            try { definitions.Add(WorkstreamProfileDefinitionValidator.Validate(contribution, bytes)); }
            catch (ArgumentException exception)
            {
                throw new AgentImportPreviewException(
                    $"Workstream profile resource '{contribution.DefinitionResource}' is invalid: {exception.Message}", exception);
            }
        }
        return definitions;
    }

    private async Task PersistWorkstreamProfileDefinitionsAsync(
        PluginManifest manifest,
        IReadOnlyList<ValidatedWorkstreamProfileDefinition> definitions,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var definition in definitions)
        {
            var existing = await _dbContext.WorkstreamProfileDefinitions.SingleOrDefaultAsync(
                x => x.Key == definition.Key && x.Version == definition.Version, cancellationToken);
            if (existing is not null)
            {
                if (!string.Equals(existing.DefinitionDigest, definition.Digest, StringComparison.Ordinal))
                    throw new AgentImportPreviewException(
                        $"Workstream profile '{definition.Key}' version {definition.Version} is immutable and already has a different definition.");
                continue;
            }
            _dbContext.WorkstreamProfileDefinitions.Add(new CSweet.Domain.Core.WorkstreamProfileDefinitionRecord
            {
                Id = Guid.NewGuid(), Key = definition.Key, Version = definition.Version,
                DisplayName = definition.DisplayName, MetadataSchemaJson = definition.MetadataSchemaJson,
                LifecyclePolicyKey = definition.LifecyclePolicyKey,
                DefaultBoardProfileKey = definition.DefaultBoardProfileKey,
                AuthorityPolicyKey = definition.AuthorityPolicyKey, Status = "Previewed",
                ProviderPackageId = manifest.Id, ProviderPackageVersion = manifest.Version,
                DefinitionDigest = definition.Digest, DefinitionJson = definition.DefinitionJson, CreatedAt = now
            });
        }
    }

    private async Task<IReadOnlyList<ValidatedToolchainAdapterDefinition>> LoadToolchainAdapterDefinitionsAsync(
        PluginManifest manifest, string owner, string repository, string commitSha, CancellationToken cancellationToken)
    {
        var definitions = new List<ValidatedToolchainAdapterDefinition>();
        foreach (var contribution in manifest.ToolchainAdapters.Provides)
        {
            var bytes = await _repositoryClient.GetRepositoryFileAsync(owner, repository, commitSha,
                contribution.DefinitionResource, ToolchainAdapterDefinitionValidator.MaximumDefinitionBytes, cancellationToken)
                ?? throw new AgentImportPreviewException($"Toolchain adapter resource '{contribution.DefinitionResource}' was not found.");
            try { definitions.Add(ToolchainAdapterDefinitionValidator.Validate(contribution, bytes)); }
            catch (ArgumentException exception)
            {
                throw new AgentImportPreviewException($"Toolchain adapter resource '{contribution.DefinitionResource}' is invalid: {exception.Message}", exception);
            }
        }
        return definitions;
    }

    private async Task PersistToolchainAdapterDefinitionsAsync(
        PluginManifest manifest, IReadOnlyList<ValidatedToolchainAdapterDefinition> definitions,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var definition in definitions)
        {
            var existing = await _dbContext.ToolchainAdapterDefinitions.SingleOrDefaultAsync(x =>
                x.Key == definition.Key && x.Version == definition.Version && x.ProviderPackageId == manifest.Id &&
                x.ProviderPackageVersion == manifest.Version, cancellationToken);
            if (existing is not null)
            {
                if (existing.DefinitionDigest != definition.Digest)
                    throw new AgentImportPreviewException($"Toolchain adapter '{definition.Key}' v{definition.Version} is immutable for package {manifest.Id} {manifest.Version}.");
                continue;
            }
            _dbContext.ToolchainAdapterDefinitions.Add(new CSweet.Domain.Core.ToolchainAdapterDefinitionRecord
            {
                Id = Guid.NewGuid(), Key = definition.Key, Version = definition.Version, DisplayName = definition.DisplayName,
                ProviderPackageId = manifest.Id, ProviderPackageVersion = manifest.Version,
                DefinitionJson = definition.DefinitionJson, DefinitionDigest = definition.Digest, CreatedAt = now
            });
        }
    }

    internal async Task StageBundleContributionsAsync(PluginManifest manifest,
        Func<string, int, CancellationToken, Task<byte[]>> readResource, CancellationToken token)
    {
        var profiles = new List<ValidatedWorkstreamProfileDefinition>();
        var adapters = new List<ValidatedToolchainAdapterDefinition>();
        try
        {
            foreach (var contribution in manifest.WorkstreamProfiles.Provides)
                profiles.Add(WorkstreamProfileDefinitionValidator.Validate(contribution,
                    await readResource(contribution.DefinitionResource, WorkstreamProfileDefinitionValidator.MaximumDefinitionBytes, token)));
            foreach (var contribution in manifest.ToolchainAdapters.Provides)
                adapters.Add(ToolchainAdapterDefinitionValidator.Validate(contribution,
                    await readResource(contribution.DefinitionResource, ToolchainAdapterDefinitionValidator.MaximumDefinitionBytes, token)));
        }
        catch (ArgumentException exception)
        {
            throw new AgentImportPreviewException($"Bundle contribution is invalid: {exception.Message}", exception);
        }
        await PersistWorkstreamProfileDefinitionsAsync(manifest, profiles, DateTimeOffset.UtcNow, token);
        await PersistToolchainAdapterDefinitionsAsync(manifest, adapters, DateTimeOffset.UtcNow, token);
    }

    private static string DescriptorHash(PluginCapabilityDeclaration capability)
    {
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            capability.Name,
            capability.Description,
            inputSchema = capability.InputSchema,
            outputSchema = capability.OutputSchema,
            capability.ExecutionTimeoutSeconds,
            capability.Idempotency,
            capability.RiskClass
        }, SerializerOptions);
        return Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
    }

    public static string WebGrantToken(PluginWebAccessRule rule)
    {
        var port = rule.Port is null ? string.Empty : $":{rule.Port}";
        var methods = string.Join(',', rule.Methods.Select(x => x.ToUpperInvariant()).Order(StringComparer.Ordinal));
        return $"{rule.Protocol.ToLowerInvariant()}|{rule.Scheme.ToLowerInvariant()}://{rule.Host.ToLowerInvariant()}{port}{rule.PathPrefix}|{methods}|{rule.Credential ?? string.Empty}|{rule.Connection ?? string.Empty}|{(rule.Bootstrap ? "bootstrap" : "runtime")}";
    }

    private static void ValidateConfigurationContract(PluginManifest manifest, ICollection<string> errors)
    {
        var provided = manifest.Provides
            .Select(capability => capability.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (string.Equals(manifest.Kind, "agent", StringComparison.OrdinalIgnoreCase) &&
            manifest.Configuration.Count > 0)
        {
            if (!provided.Contains(AgentConfigurationCapabilities.Describe))
                errors.Add($"Configurable agents must provide '{AgentConfigurationCapabilities.Describe}'.");
            if (!provided.Contains(AgentConfigurationCapabilities.Update))
                errors.Add($"Configurable agents must provide '{AgentConfigurationCapabilities.Update}'.");
        }

        var fieldsByKey = manifest.Configuration
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);

        foreach (var duplicate in fieldsByKey.Where(x => x.Value.Length > 1))
            errors.Add($"Configuration field key '{duplicate.Key}' must be unique.");

        foreach (var field in manifest.Configuration)
        {
            if (string.IsNullOrWhiteSpace(field.Key))
            {
                errors.Add("Configuration fields require a non-empty key.");
                continue;
            }

            var normalizedType = field.Type.Trim().ToLowerInvariant();
            if (normalizedType is not ("string" or "text" or "textarea" or "number" or "integer" or
                "boolean" or "bool" or "select" or "provider" or "llmprovider" or "model" or
                "llmmodel" or "secret"))
                errors.Add($"Configuration field '{field.Key}' has unsupported type '{field.Type}'.");

            if (field.Minimum.HasValue && field.Maximum.HasValue && field.Minimum > field.Maximum)
                errors.Add($"Configuration field '{field.Key}' minimum cannot exceed its maximum.");

            if (!string.IsNullOrWhiteSpace(field.DependsOnFieldKey))
            {
                if (string.Equals(field.Key, field.DependsOnFieldKey, StringComparison.Ordinal))
                    errors.Add($"Configuration field '{field.Key}' cannot depend on itself.");
                else if (!fieldsByKey.ContainsKey(field.DependsOnFieldKey))
                    errors.Add($"Configuration field '{field.Key}' depends on unknown field '{field.DependsOnFieldKey}'.");
            }

            var hasVisibilityKey = !string.IsNullOrWhiteSpace(field.VisibleWhenFieldKey);
            var hasVisibilityValue = !string.IsNullOrWhiteSpace(field.VisibleWhenValue);
            if (hasVisibilityKey != hasVisibilityValue)
            {
                errors.Add($"Configuration field '{field.Key}' must declare visibleWhenFieldKey and visibleWhenValue together.");
            }
            else if (hasVisibilityKey)
            {
                if (string.Equals(field.Key, field.VisibleWhenFieldKey, StringComparison.Ordinal))
                {
                    errors.Add($"Configuration field '{field.Key}' cannot control its own visibility.");
                }
                else if (!fieldsByKey.TryGetValue(field.VisibleWhenFieldKey!, out var controllerGroup) ||
                         controllerGroup.Length != 1)
                {
                    errors.Add($"Configuration field '{field.Key}' references unknown visibility field '{field.VisibleWhenFieldKey}'.");
                }
                else
                {
                    var controller = controllerGroup[0];
                    var controllerType = controller.Type.Trim().ToLowerInvariant();
                    if (controllerType is not ("string" or "text" or "textarea" or "select" or
                        "provider" or "llmprovider" or "model" or "llmmodel"))
                    {
                        errors.Add($"Configuration field '{field.Key}' visibility controller '{controller.Key}' must contain text.");
                    }
                    else if (controllerType == "select" && controller.Options is { Count: > 0 } &&
                             !controller.Options.Any(option => string.Equals(
                                 option.Value, field.VisibleWhenValue, StringComparison.Ordinal)))
                    {
                        errors.Add($"Configuration field '{field.Key}' visibility value is not declared by '{controller.Key}'.");
                    }
                }
            }

            if (!field.Type.Equals(AgentConfigurationFieldTypes.Select, StringComparison.OrdinalIgnoreCase))
                continue;

            if (field.Options is null || field.Options.Count == 0)
            {
                errors.Add($"Select configuration field '{field.Key}' must declare at least one option.");
                continue;
            }

            if (field.Options.Any(option =>
                    string.IsNullOrWhiteSpace(option.Value) ||
                    string.IsNullOrWhiteSpace(option.Label)))
            {
                errors.Add($"Select configuration field '{field.Key}' options require non-empty values and labels.");
            }

            if (field.Options
                .GroupBy(option => option.Value, StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            {
                errors.Add($"Select configuration field '{field.Key}' option values must be unique.");
            }
        }

        foreach (var field in manifest.Configuration.Where(x => !string.IsNullOrWhiteSpace(x.Key)))
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { field.Key };
            var current = field;
            while (!string.IsNullOrWhiteSpace(current.DependsOnFieldKey) &&
                   fieldsByKey.TryGetValue(current.DependsOnFieldKey, out var dependencyGroup) &&
                   dependencyGroup.Length == 1)
            {
                if (!visited.Add(current.DependsOnFieldKey))
                {
                    errors.Add($"Configuration dependency cycle includes field '{field.Key}'.");
                    break;
                }
                current = dependencyGroup[0];
            }
        }

        foreach (var field in manifest.Configuration.Where(x => !string.IsNullOrWhiteSpace(x.Key)))
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { field.Key };
            var current = field;
            while (!string.IsNullOrWhiteSpace(current.VisibleWhenFieldKey) &&
                   fieldsByKey.TryGetValue(current.VisibleWhenFieldKey, out var controllerGroup) &&
                   controllerGroup.Length == 1)
            {
                if (!visited.Add(current.VisibleWhenFieldKey))
                {
                    errors.Add($"Configuration visibility cycle includes field '{field.Key}'.");
                    break;
                }
                current = controllerGroup[0];
            }
        }

        foreach (var contribution in manifest.Ui.Where(x => !string.IsNullOrWhiteSpace(x.Capability)))
        {
            if (!provided.Contains(contribution.Capability!))
                errors.Add($"UI contribution '{contribution.Id}' references capability '{contribution.Capability}' that is not declared in provides.");
        }
    }

    private static void ValidateWebAccess(PluginManifest manifest, List<string> errors)
    {
        if (manifest.WebAccess.Mode == PluginWebAccessMode.None && manifest.WebAccess.Rules.Count > 0)
            errors.Add("webAccess.rules must be empty when mode is None.");
        if (manifest.WebAccess.Mode == PluginWebAccessMode.Allowlist && manifest.WebAccess.Rules.Count == 0)
            errors.Add("webAccess.rules is required when mode is Allowlist.");
        if (manifest.WebAccess.Mode == PluginWebAccessMode.AllPublic && manifest.WebAccess.Rules.Count > 0)
            errors.Add("webAccess.rules must be empty when mode is AllPublic.");

        var credentials = manifest.Credentials
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        if (credentials.Count != manifest.Credentials.Count)
            errors.Add("credentials must have unique, non-empty names.");
        foreach (var rule in manifest.WebAccess.Rules)
        {
            if (rule.Protocol is not ("http" or "websocket")) errors.Add("webAccess rule protocol must be http or websocket.");
            if (rule.Scheme is not ("http" or "https" or "wss")) errors.Add("webAccess rule scheme must be http, https, or wss.");
            if (rule.Protocol == "http" && rule.Scheme is not ("http" or "https"))
                errors.Add("HTTP webAccess rules must use http or https.");
            if (rule.Protocol == "websocket" && (rule.Scheme != "wss" || rule.Methods.Count != 1 || rule.Methods[0] != "GET"))
                errors.Add("WebSocket webAccess rules must use wss and GET.");
            if (string.IsNullOrWhiteSpace(rule.Host) || Uri.CheckHostName(rule.Host) == UriHostNameType.Unknown)
                errors.Add("webAccess rule host must be a DNS hostname.");
            if (!rule.PathPrefix.StartsWith('/')) errors.Add("webAccess rule pathPrefix must start with '/'.");
            if (rule.PathPrefix.Contains("..", StringComparison.Ordinal)) errors.Add("webAccess rule pathPrefix cannot contain parent traversal.");
            if (string.IsNullOrWhiteSpace(rule.Purpose)) errors.Add("webAccess rule purpose is required.");
            if (rule.Methods.Count == 0 || rule.Methods.Any(x => x is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE")))
                errors.Add("webAccess rule methods contains an unsupported HTTP method.");
            if (rule.Credential is not null)
            {
                if (!credentials.TryGetValue(rule.Credential, out var credential))
                    errors.Add($"webAccess rule references unknown credential '{rule.Credential}'.");
                else
                {
                    var port = rule.Port is null ? string.Empty : $":{rule.Port}";
                    var origin = $"{rule.Scheme}://{rule.Host}{port}";
                    if (!credential.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
                        errors.Add($"Credential '{rule.Credential}' is not bound to webAccess origin '{origin}'.");
                }
            }
            if (rule.Connection is not null)
            {
                var connection = manifest.Connections.SingleOrDefault(x => x.Id == rule.Connection);
                if (connection is null)
                    errors.Add($"webAccess rule references unknown connection '{rule.Connection}'.");
                else
                {
                    var port = rule.Port is null ? string.Empty : $":{rule.Port}";
                    var origin = $"{rule.Scheme}://{rule.Host}{port}";
                    if (!connection.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
                        errors.Add($"Connection '{rule.Connection}' is not bound to webAccess origin '{origin}'.");
                }
            }
            if (rule.Credential is not null && rule.Connection is not null)
                errors.Add("A webAccess rule cannot use both credential and connection bindings.");
        }
    }

    private static void ValidateExternalProviders(PluginManifest manifest, ICollection<string> errors)
    {
        var connections = manifest.Connections.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var credentials = manifest.Credentials.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var capabilities = new List<string>();

        AddUniqueListError(manifest.McpServers.Select(x => x.Id).ToArray(), "mcpServers.id", errors);
        foreach (var server in manifest.McpServers)
        {
            if (!TryPublicHttpsEndpoint(server.Endpoint))
                errors.Add($"MCP server '{server.Id}' endpoint must be a public HTTPS URL without query or fragment.");
            if (server.Transport != "streamable-http")
                errors.Add($"MCP server '{server.Id}' transport must be 'streamable-http'.");
            if (string.IsNullOrWhiteSpace(server.Connection) || !connections.Contains(server.Connection))
                errors.Add($"MCP server '{server.Id}' references unknown OAuth connection '{server.Connection}'.");
            if (server.ProtocolVersions.Count == 0 || server.ProtocolVersions.Any(string.IsNullOrWhiteSpace) ||
                server.ProtocolVersions.Distinct(StringComparer.Ordinal).Count() != server.ProtocolVersions.Count)
                errors.Add($"MCP server '{server.Id}' must declare unique supported protocolVersions.");
            AddUniqueListError(server.Tools.Select(x => x.RemoteName).ToArray(),
                $"mcpServers.{server.Id}.tools.remoteName", errors);
            foreach (var tool in server.Tools)
            {
                capabilities.Add(tool.Capability);
                ValidateExternalOperation(tool.Capability, tool.Description, tool.InputSchema, tool.OutputSchema,
                    tool.DescriptorHash, tool.Effect, errors);
            }
        }

        foreach (var operation in manifest.ProviderOperations)
        {
            capabilities.Add(operation.Capability);
            if (operation.Http is not null) continue;
            if (string.IsNullOrWhiteSpace(operation.ProviderProfile) || !IdentifierRegex().IsMatch(operation.ProviderProfile))
                errors.Add($"Provider operation '{operation.Capability}' providerProfile is invalid.");
            if (string.IsNullOrWhiteSpace(operation.Command) || operation.Command.Length > 200)
                errors.Add($"Provider operation '{operation.Capability}' command is required and must be bounded.");
            if (!TryPublicHttpsEndpoint(operation.ProductionEndpoint))
                errors.Add($"Provider operation '{operation.Capability}' productionEndpoint must be a public HTTPS URL without query or fragment.");
            if (operation.SandboxEndpoint is not null && !TryPublicHttpsEndpoint(operation.SandboxEndpoint))
                errors.Add($"Provider operation '{operation.Capability}' sandboxEndpoint must be a public HTTPS URL without query or fragment.");
            if (!credentials.Contains(operation.Credential))
                errors.Add($"Provider operation '{operation.Capability}' references unknown credential '{operation.Credential}'.");
            if (operation.Idempotency is not ("caller-key" or "none"))
                errors.Add($"Provider operation '{operation.Capability}' idempotency must be caller-key or none.");
            ValidateExternalOperation(operation.Capability, operation.Command, operation.InputSchema,
                operation.OutputSchema, null, operation.Effect, errors);
        }

        AddUniqueListError(capabilities, "external provider capabilities", errors);
        AddUniqueListError(manifest.FileTransferTargets.Select(x => x.Id).ToArray(), "fileTransferTargets.id", errors);
        foreach (var target in manifest.FileTransferTargets)
        {
            if (target.Protocol != "sftp") errors.Add($"File-transfer target '{target.Id}' protocol must be 'sftp'.");
            if (!credentials.Contains(target.Credential))
                errors.Add($"File-transfer target '{target.Id}' references unknown credential '{target.Credential}'.");
            if (target.Port is < 1 or > 65535) errors.Add($"File-transfer target '{target.Id}' port is invalid.");
            if (target.AllowedHostSuffixes.Count == 0 || target.AllowedHostSuffixes.Any(x =>
                    string.IsNullOrWhiteSpace(x) || !x.StartsWith('.') || x.Contains('/') || x.Contains('\\')))
                errors.Add($"File-transfer target '{target.Id}' must declare DNS suffix allowlists beginning with '.'.");
            if (string.IsNullOrWhiteSpace(target.RootPath) || target.RootPath.StartsWith('/') ||
                target.RootPath.StartsWith('\\') || target.RootPath.Split(['/', '\\']).Contains("..", StringComparer.Ordinal))
                errors.Add($"File-transfer target '{target.Id}' rootPath must be a confined relative path.");
            if (target.Operations.Count == 0 || target.Operations.Any(x => x is not ("probe" or "list" or "stat" or "upload")) ||
                target.Operations.Distinct(StringComparer.Ordinal).Count() != target.Operations.Count)
                errors.Add($"File-transfer target '{target.Id}' operations may contain only probe, list, stat, and upload.");
        }
    }

    private static void ValidateExternalOperation(string capability, string description, JsonElement input,
        JsonElement output, string? descriptorHash, string effect, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(capability) || capability.Length > 200 || !IdentifierRegex().IsMatch(capability))
            errors.Add("External provider capability names must be stable identifiers of at most 200 characters.");
        if (string.IsNullOrWhiteSpace(description))
            errors.Add($"External provider capability '{capability}' requires a description or command.");
        if (input.ValueKind != JsonValueKind.Object || output.ValueKind != JsonValueKind.Object)
            errors.Add($"External provider capability '{capability}' requires object inputSchema and outputSchema values.");
        if (effect is not ("read" or "write" or "fiscal-write" or "security-sensitive-write"))
            errors.Add($"External provider capability '{capability}' effect is unsupported.");
        if (descriptorHash is not null && (descriptorHash.Length != 64 || descriptorHash.Any(x => !Uri.IsHexDigit(x))))
            errors.Add($"External MCP capability '{capability}' descriptorHash must be a SHA-256 hexadecimal digest.");
    }

    private static bool TryPublicHttpsEndpoint(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        !uri.IsLoopback && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    private static void ValidateConnectionsAndSetup(PluginManifest manifest, ICollection<string> errors)
    {
        var connectionIds = manifest.Connections.Select(x => x.Id).ToArray();
        AddUniqueListError(connectionIds, "connections.id", errors);
        foreach (var connection in manifest.Connections)
        {
            if (connection.Type != "oauth2")
                errors.Add($"Connection '{connection.Id}' type must be 'oauth2'.");
            if (string.IsNullOrWhiteSpace(connection.ProviderProfile) || !IdentifierRegex().IsMatch(connection.ProviderProfile))
                errors.Add($"Connection '{connection.Id}' providerProfile is invalid.");
            if (connection.AllowedOrigins.Count == 0)
                errors.Add($"Connection '{connection.Id}' must declare at least one allowed origin.");
            foreach (var origin in connection.AllowedOrigins)
                if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                    errors.Add($"Connection '{connection.Id}' allowed origin '{origin}' must be an HTTPS origin without path, query, or fragment.");
            if (connection.SecretResponseFields.Any(x => string.IsNullOrWhiteSpace(x) || !x.StartsWith('/') || x.Contains("..", StringComparison.Ordinal)) ||
                connection.SecretResponseFields.Distinct(StringComparer.Ordinal).Count() != connection.SecretResponseFields.Count)
                errors.Add($"Connection '{connection.Id}' secretResponseFields must be unique JSON pointers.");

            AddUniqueListError(connection.ScopeSets.Select(x => x.Id).ToArray(),
                $"connections.{connection.Id}.scopeSets.id", errors);
            foreach (var scopeSet in connection.ScopeSets)
            {
                if (string.IsNullOrWhiteSpace(scopeSet.Label) || string.IsNullOrWhiteSpace(scopeSet.Purpose))
                    errors.Add($"Connection '{connection.Id}' scope set '{scopeSet.Id}' requires label and purpose.");
                if (scopeSet.Scopes.Count == 0 || scopeSet.Scopes.Any(string.IsNullOrWhiteSpace) ||
                    scopeSet.Scopes.Distinct(StringComparer.Ordinal).Count() != scopeSet.Scopes.Count)
                    errors.Add($"Connection '{connection.Id}' scope set '{scopeSet.Id}' must contain unique, non-empty scopes.");
            }
        }

        if (manifest.Setup is null) return;
        var flowIds = manifest.Setup.Flows.Select(x => x.Id).ToArray();
        AddUniqueListError(flowIds, "setup.flows.id", errors);
        if (manifest.Setup.Required && manifest.Setup.Flows.Count == 0)
            errors.Add("Required setup must declare at least one flow.");
        if (!flowIds.Contains(manifest.Setup.EntryFlow, StringComparer.Ordinal))
            errors.Add("setup.entryFlow must reference a declared setup flow.");

        var provided = manifest.Provides.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var configuration = manifest.Configuration.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var flow in manifest.Setup.Flows)
        {
            if (string.IsNullOrWhiteSpace(flow.Title)) errors.Add($"Setup flow '{flow.Id}' requires a title.");
            AddUniqueListError(flow.Steps.Select(x => x.Id).ToArray(), $"setup.flows.{flow.Id}.steps.id", errors);
            if (flow.Steps.Count == 0) errors.Add($"Setup flow '{flow.Id}' must declare at least one step.");
            foreach (var step in flow.Steps)
            {
                if (!SafeSetupKinds.Contains(step.Kind))
                    errors.Add($"Setup step '{step.Id}' uses unsafe or unsupported kind '{step.Kind}'.");
                if (string.IsNullOrWhiteSpace(step.Title)) errors.Add($"Setup step '{step.Id}' requires a title.");
                if (step.Kind is "oauth-connect" or "permission-request")
                {
                    var connection = manifest.Connections.FirstOrDefault(x => x.Id == step.Connection);
                    if (connection is null)
                        errors.Add($"Setup step '{step.Id}' references undeclared connection '{step.Connection}'.");
                    else if (string.IsNullOrWhiteSpace(step.ScopeSet) || !connection.ScopeSets.Any(x => x.Id == step.ScopeSet))
                        errors.Add($"Setup step '{step.Id}' references undeclared scope set '{step.ScopeSet}'.");
                }
                if (!string.IsNullOrWhiteSpace(step.Capability) && !provided.Contains(step.Capability))
                    errors.Add($"Setup step '{step.Id}' references capability '{step.Capability}' that is not declared in provides.");
                foreach (var key in step.ConfigurationKeys)
                    if (!configuration.Contains(key))
                        errors.Add($"Setup step '{step.Id}' references undeclared configuration key '{key}'.");
            }
        }
        foreach (var contribution in manifest.Ui)
            if (!string.IsNullOrWhiteSpace(contribution.Flow) && !flowIds.Contains(contribution.Flow, StringComparer.Ordinal))
                errors.Add($"UI contribution '{contribution.Id}' references undeclared setup flow '{contribution.Flow}'.");
    }

    private static void AddUniqueListError(IReadOnlyList<string> values, string fieldName, ICollection<string> errors)
    {
        if (values.Any(string.IsNullOrWhiteSpace))
            errors.Add($"Plugin manifest {fieldName} must be an array of non-empty strings.");
        if (values.Distinct(StringComparer.Ordinal).Count() != values.Count)
            errors.Add($"Plugin manifest {fieldName} must not contain duplicates.");
    }

    private static void AddRequiredIdentifierError(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value) || !IdentifierRegex().IsMatch(value))
        {
            errors.Add($"Plugin manifest {fieldName} must contain letters, numbers, dots, underscores, or hyphens.");
        }
    }

    private static void AddRequiredError(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"Plugin manifest {fieldName} is required.");
        }
    }

    private static void AddListError(IReadOnlyList<string>? values, string fieldName, List<string> errors)
    {
        if (values is null || values.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add($"Plugin manifest {fieldName} must be an array of non-empty strings.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,198}[A-Za-z0-9])?$")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex("^\\d+\\.\\d+\\.\\d+(?:-[0-9A-Za-z.-]+)?(?:\\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemanticVersionRegex();

    [GeneratedRegex("^net\\d+\\.\\d+(?:-[A-Za-z0-9.-]+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TargetFrameworkRegex();
}
