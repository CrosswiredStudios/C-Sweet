using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Marketplace;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CSweet.Infrastructure.Setup;

// Only the embedded catalog can establish first-party identity. A GitHub organization,
// manifest publisher, local archive or self-reported catalog label cannot.
public sealed class AgentCatalogImportPolicy(CSweetDbContext db, IOptions<MarketplaceOptions> catalog,
    IGitHubAgentRepositoryClient repositories)
{
    public async Task<bool> IsFirstPartyRevisionAsync(Guid importId, CancellationToken token)
    {
        var package = await db.AgentPackageVersions.AsNoTracking().Include(p => p.PackageSource)
            .SingleOrDefaultAsync(p => p.Id == importId && p.PluginKind == PluginKind.Agent, token);
        if (package?.PackageSource is not { } source || string.IsNullOrWhiteSpace(package.AgentId)) return false;
        var repository = GitHubRepositoryUrlNormalizer.Normalize(source.RepositoryUrl);
        if (!catalog.Value.FirstPartyAgents.Any(entry => entry.Id != Guid.Empty &&
            !string.IsNullOrWhiteSpace(entry.Name) && entry.AgentId == package.AgentId &&
            string.Equals(entry.Availability, "Available", StringComparison.OrdinalIgnoreCase) &&
            MatchesRepository(entry.RepositoryUrl, repository.RepositoryUrl))) return false;

        // GitHub can resolve arbitrary commit IDs, including work from unmerged forks.
        // Re-resolve an authoritative ref at approval instead of trusting the supplied ref.
        var branch = await repositories.GetDefaultBranchAsync(repository.Owner, repository.Name, token);
        if (await MatchesCommit(branch)) return true;
        return package.ReleaseTag == $"v{package.Version}" && package.ReleaseAssetName is not null &&
            await MatchesCommit(package.ReleaseTag);

        async Task<bool> MatchesCommit(string reference) =>
            string.Equals(package.CommitSha, await repositories.ResolveCommitShaAsync(
                repository.Owner, repository.Name, reference, token), StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesRepository(string url, string expected)
    {
        try { return GitHubRepositoryUrlNormalizer.Normalize(url).RepositoryUrl.Equals(expected, StringComparison.OrdinalIgnoreCase); }
        catch (AgentImportPreviewException) { return false; }
    }
}
