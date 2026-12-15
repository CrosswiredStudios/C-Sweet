using CSweet.Application.SourceControl;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.Setup;

public static class ToolchainTrustedSource
{
    // Internal Git has no clone endpoint. The Office descriptor carries only an opaque,
    // non-routable HTTPS identity. Actual bytes always come from the authenticated GitHost.
    public static string RepositoryIdentity(SourceControlRepository repository)
    {
        if (repository.Connection?.Provider == SourceControlProvider.InternalGit)
        {
            if (!repository.IsPrivate || repository.Id == Guid.Empty ||
                repository.Connection.OrganizationId != repository.OrganizationId)
                throw new InvalidOperationException("An internal build needs a private repository in this organization.");
            return $"https://internal-git.csweet.invalid/{repository.Id:N}.git";
        }
        if (!Uri.TryCreate(repository.CloneUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.Host == "internal-git.csweet.invalid")
            throw new ArgumentException("Build repositories require a credential-free HTTPS clone URL.");
        return repository.CloneUrl;
    }

    // The released guest only accepts BUILD_SOURCE_URL and emits a GitHub-shaped build.fetch
    // message. This reserved owner is not a valid GitHub login. The broker consumes this
    // build-specific alias locally and must reject it if a trusted snapshot is unavailable.
    internal static string GuestRepository(Guid build) => $"https://github.com/__csweet_internal__/{build:N}.git";
    internal static string GuestFetch(Guid build, string commit) =>
        $"https://codeload.github.com/__csweet_internal__/{build:N}/zip/{commit}";

    internal static string ArchiveUri(Guid buildId, string revision) => $"csweet-source://build/{buildId:N}/{revision}";

    internal static async Task<ToolchainSourceArchive> PrepareAsync(ITrustedSourceControlHostClient host,
        SourceControlRepository repository, DeliveryBuildRecord build, long maximumBytes, CancellationToken ct)
    {
        var connection = repository.Connection;
        if (repository.Id != build.RepositoryId || repository.OrganizationId != build.OrganizationId ||
            connection is null || connection.OrganizationId != build.OrganizationId ||
            connection.Status != SourceControlConnectionStatus.Connected ||
            repository.Status != SourceControlRepositoryStatus.Ready || repository.ArchivedAt is not null ||
            !repository.IsPrivate || maximumBytes <= 0 || build.SourceRevision.Length != 40 || !build.SourceRevision.All(Uri.IsHexDigit))
            throw new InvalidOperationException("The exact private build source is unavailable.");
        var branch = $"build/{build.Id:N}";
        var key = $"delivery-build-source:{build.Id:N}:{build.SourceRevision}";
        TrustedWorkspaceSnapshot snapshot;
        if (connection.Provider == SourceControlProvider.InternalGit)
            snapshot = await host.PrepareInternalWorkspaceAsync(new(build.OrganizationId, repository.Id, build.Id,
                repository.DefaultBranch, branch, build.SourceRevision, key), ct);
        else if (connection.Provider == SourceControlProvider.GitHub && connection.SourceAccessInstallationId is > 0 &&
            long.TryParse(repository.ExternalRepositoryId, out var externalId) && externalId > 0)
            snapshot = await host.PrepareWorkspaceAsync(new(connection.SourceAccessInstallationId.Value, externalId,
                repository.Owner, repository.Name, repository.DefaultBranch, build.Id, branch, build.SourceRevision, key), ct);
        else throw new InvalidOperationException("The private build source provider is unavailable.");
        if (!string.Equals(snapshot.BaseCommitSha, build.SourceRevision, StringComparison.OrdinalIgnoreCase) ||
            snapshot.Archive.LongLength > maximumBytes || snapshot.TotalBytes < 0 || snapshot.TotalBytes > maximumBytes ||
            snapshot.ArtifactSha256.Length != 64 || snapshot.ArtifactSha256.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("GitHost did not return the exact bounded source revision requested by the build.");
        return new(snapshot.Archive, snapshot.ArtifactSha256.ToLowerInvariant());
    }
}
