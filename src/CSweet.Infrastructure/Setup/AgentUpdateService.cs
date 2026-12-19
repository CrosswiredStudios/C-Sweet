using System.Text;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CSweet.Infrastructure.Setup;

public sealed class AgentUpdateService : IAgentUpdateService
{
    private readonly CSweetDbContext _dbContext;
    private readonly IAgentImportPreviewService _previewService;
    private readonly ILogger<AgentUpdateService> _logger;
    private readonly IGitHubAgentRepositoryClient? _repositoryClient;

    public AgentUpdateService(
        CSweetDbContext dbContext,
        IAgentImportPreviewService previewService,
        ILogger<AgentUpdateService> logger,
        IGitHubAgentRepositoryClient? repositoryClient = null)
    {
        _dbContext = dbContext;
        _previewService = previewService;
        _logger = logger;
        _repositoryClient = repositoryClient;
    }

    public async Task<IReadOnlyList<AgentUpdateAvailabilityResponse>> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var installations = await _dbContext.AgentInstallations
            .AsNoTracking()
            .Include(x => x.PackageVersion)!
                .ThenInclude(x => x!.PackageSource)
            .OrderBy(x => x.PackageVersion!.AgentName)
            .ThenBy(x => x.BusinessId)
            .ToListAsync(cancellationToken);
        var previews = new Dictionary<Guid, AgentImportPreviewResponse>();
        var errors = new Dictionary<Guid, string>();

        foreach (var source in installations
                     .Select(x => x.PackageVersion!.PackageSource!)
                     .DistinctBy(x => x.Id))
        {
            try
            {
                previews[source.Id] = await _previewService.PreviewAsync(
                    new PreviewAgentImportRequest(source.RepositoryUrl),
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Could not check agent source {RepositoryUrl} for updates.", source.RepositoryUrl);
                errors[source.Id] = exception.Message;
            }
        }

        var checkedAt = DateTimeOffset.UtcNow;
        return installations.Select(installation =>
        {
            var current = installation.PackageVersion!;
            var sourceId = current.PackageSourceId;
            if (!previews.TryGetValue(sourceId, out var preview))
            {
                return ToResponse(installation, checkedAt, null, errors.GetValueOrDefault(sourceId));
            }

            var updateAvailable = string.Equals(preview.AgentId, current.AgentId, StringComparison.Ordinal) &&
                SemanticVersionComparer.Compare(preview.AgentVersion, current.Version) > 0;
            return ToResponse(installation, checkedAt, updateAvailable ? preview : null, null);
        }).ToList();
    }

    public async Task<IReadOnlyList<AgentDefinitionUpdateAvailabilityResponse>> CheckDefinitionsAsync(
        CancellationToken cancellationToken = default, Guid? definitionId = null)
    {
        var definitions = await _dbContext.AgentDefinitions
            .AsNoTracking()
            .Where(x => definitionId == null || x.Id == definitionId)
            .Include(x => x.PackageVersion)!
                .ThenInclude(x => x!.PackageSource)
            .OrderBy(x => x.PackageVersion!.AgentName)
            .ToListAsync(cancellationToken);
        var previews = new Dictionary<Guid, AgentImportPreviewResponse>();
        var errors = new Dictionary<Guid, string>();

        foreach (var source in definitions
                     .Select(x => x.PackageVersion!.PackageSource!)
                     .DistinctBy(x => x.Id))
        {
            try
            {
                previews[source.Id] = await _previewService.PreviewAsync(
                    new PreviewAgentImportRequest(source.RepositoryUrl),
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Could not check agent definition source {RepositoryUrl} for updates.", source.RepositoryUrl);
                errors[source.Id] = exception.Message;
            }
        }

        var checkedAt = DateTimeOffset.UtcNow;
        var results = definitions.Select(definition =>
        {
            var current = definition.PackageVersion!;
            var sourceId = current.PackageSourceId;
            if (!previews.TryGetValue(sourceId, out var preview))
            {
                return ToDefinitionResponse(definition, checkedAt, null, errors.GetValueOrDefault(sourceId));
            }

            var updateAvailable = string.Equals(preview.AgentId, current.AgentId, StringComparison.Ordinal) &&
                SemanticVersionComparer.Compare(preview.AgentVersion, current.Version) > 0;
            return ToDefinitionResponse(definition, checkedAt, updateAvailable ? preview : null, null);
        }).ToList();
        for (var index = 0; index < results.Count; index++)
        {
            var current = definitions[index].PackageVersion!;
            if (results[index].UpdateAvailable || results[index].Error is not null || current.Status != AgentPackageVersionStatus.Failed)
                continue;
            var repair = await FindRepairAsync(current, previews.GetValueOrDefault(current.PackageSourceId), cancellationToken);
            if (repair is not null)
                results[index] = ToDefinitionResponse(definitions[index], checkedAt, repair, null) with { IsRepair = true };
        }
        var notesByPackage = new Dictionary<Guid, (string? Text, string? Error)>();
        for (var index = 0; index < results.Count; index++)
        {
            var result = results[index];
            if (!result.UpdateAvailable || result.AvailablePackageVersionId is not Guid packageId)
                continue;

            var path = $"releases/{result.AvailableVersion}.md";
            if (!notesByPackage.TryGetValue(packageId, out var notes))
            {
                var source = definitions[index].PackageVersion!.PackageSource!;
                try
                {
                    var bytes = _repositoryClient is null ? null : await _repositoryClient.GetRepositoryFileAsync(
                        source.RepositoryOwner, source.RepositoryName, result.AvailableCommitSha!, path,
                        64 * 1024, cancellationToken);
                    notes = (bytes is null ? null : new UTF8Encoding(false, true).GetString(bytes), null);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning(exception, "Could not read release notes for {AgentId} {Version}.", result.AgentId, result.AvailableVersion);
                    notes = (null, "Release notes could not be loaded. You can still update this agent.");
                }
                notesByPackage[packageId] = notes;
            }
            results[index] = result with { ReleaseNotes = notes.Text, ReleaseNotesPath = path, ReleaseNotesError = notes.Error };
        }
        return results;
    }

    // A failed build of this exact version can be replaced by the same version from its published release bundle
    // (installed without building) or, failing that, from a newer commit of that version on the default branch.
    // A version that built is never replaced by the same version.
    private async Task<AgentImportPreviewResponse?> FindRepairAsync(
        AgentPackageVersion current, AgentImportPreviewResponse? head, CancellationToken cancellationToken)
    {
        var source = current.PackageSource!;
        try
        {
            var tagged = await _previewService.PreviewAsync(
                new PreviewAgentImportRequest(source.RepositoryUrl, $"v{current.Version}"), cancellationToken);
            if (SameVersion(tagged, current) && tagged.PackageSourceMode == "PrebuiltRelease")
                return tagged;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogInformation(exception, "No published release was found for {AgentId} {Version}.", current.AgentId, current.Version);
        }
        return head is not null && SameVersion(head, current) && head.ImportId != current.Id ? head : null;
    }

    private static bool SameVersion(AgentImportPreviewResponse preview, AgentPackageVersion current) =>
        string.Equals(preview.AgentId, current.AgentId, StringComparison.Ordinal) &&
        SemanticVersionComparer.Compare(preview.AgentVersion, current.Version) == 0;

    private static AgentUpdateAvailabilityResponse ToResponse(
        AgentInstallation installation,
        DateTimeOffset checkedAt,
        AgentImportPreviewResponse? update,
        string? error)
    {
        var current = installation.PackageVersion!;
        return new AgentUpdateAvailabilityResponse(
            installation.Id,
            current.AgentId,
            current.AgentName,
            installation.BusinessId,
            current.Version,
            current.CommitSha,
            update is not null,
            update?.ImportId,
            update?.AgentVersion,
            update?.CommitSha,
            checkedAt,
            error)
        {
            ToolchainRelease = update is { PluginKind: "Service", Accounts: null, PackageSourceMode: "PrebuiltRelease",
                ToolchainAdapters.Provides.Count: > 0 } && update.PublisherId == current.PublisherId &&
                installation.RevisionStatus == PluginRevisionStatus.Active ? update : null
        };
    }

    private static AgentDefinitionUpdateAvailabilityResponse ToDefinitionResponse(
        AgentDefinition definition,
        DateTimeOffset checkedAt,
        AgentImportPreviewResponse? update,
        string? error)
    {
        var current = definition.PackageVersion!;
        return new AgentDefinitionUpdateAvailabilityResponse(
            definition.Id,
            current.AgentId,
            current.AgentName,
            current.Version,
            current.CommitSha,
            update is not null,
            update?.ImportId,
            update?.AgentVersion,
            update?.CommitSha,
            checkedAt,
            error)
        {
            RequestedRisk = update?.RequestedRisk,
            UpdateApproach = update?.PackageSourceMode ?? "SourceBuild"
        };
    }
}
