using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.ExecutionArtifacts;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed class PublishedAffairsFactAttribute : FactAttribute
{
    public PublishedAffairsFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_AFFAIRS_RELEASES") != "1")
            Skip = "Opt in to read six GitHub releases with repository read access.";
    }
}

public sealed class BusinessAffairsPublishedTests
{
    private sealed class CatalogCredentials : IGitHubCatalogCredentialProvider
    {
        public ValueTask<string?> GetTokenAsync(CancellationToken ct) =>
            ValueTask.FromResult(Environment.GetEnvironmentVariable("CSWEET_TEST_AFFAIRS_TOKEN"));
        public void Invalidate() { }
    }

    private sealed class NoSourceBuild : IAgentBuildService
    {
        public Task<Guid> QueueAsync(Guid packageVersionId, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<bool> ProcessNextAsync(CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> RecoverInterruptedAsync(CancellationToken ct = default) => throw new InvalidOperationException();
    }

    [PublishedAffairsFact, Trait("Category", "LiveRelease")]
    public async Task PublishedTeamImportsVerifiesAndInstallsThroughCatalogServices()
    {
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var org = Guid.NewGuid();
        await using (var db = new CSweetDbContext(options))
        {
            db.CoreOrganizations.Add(new Organization { Id = org, Name = "Synthetic company" });
            db.AgentRuntimeGlobalSettings.Add(new AgentRuntimeGlobalSettings { Id = Guid.NewGuid(),
                EnableImportedAgents = true, MinimumTickFrequencySeconds = 300, DefaultMaxRuntimeSeconds = 600,
                MaximumWorkloadMemoryMb = 2048, MaximumWorkloadCpuPercent = 200, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var credentials = new CatalogCredentials();
        using var cache = new RepositoryMetadataCache();
        using var repository = new HttpClient(new GitHubCatalogAuthenticationHandler(credentials)
        {
            InnerHandler = new RepositoryMetadataCacheHandler(cache, TimeProvider.System) { InnerHandler = new HttpClientHandler() }
        }) { BaseAddress = new Uri("https://api.github.com/") };
        using var assets = new HttpClient(new GitHubReleaseAssetAuthenticationHandler(credentials)
            { InnerHandler = new HttpClientHandler() });
        repository.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Agent-Importer/1.0");
        assets.DefaultRequestHeaders.UserAgent.ParseAdd("CSweet-Agent-Importer/1.0");
        var github = new GitHubAgentRepositoryClient(repository);
        var audit = new TestAuditEventWriter();
        var temp = Directory.CreateTempSubdirectory("csweet-release-");
        try
        {
            var store = new FileSystemAgentArtifactStore(new() { RootPath = temp.FullName },
                new DataProtectionAgentArtifactSigner(new EphemeralDataProtectionProvider()));
            var bindings = new Dictionary<string, Guid>();
            var manager = Guid.Empty;
            foreach (var suffix in new[] { "BusinessAffairs.FormationCoordinator", "BusinessAffairs.IPRecordsSpecialist",
                "BusinessAffairs.RecordsCoordinator", "BusinessAffairs.PublicResearchSpecialist",
                "BusinessAffairs.FilingCoordinator", "ChiefBusinessAffairsOfficer" })
            {
                await using var db = new CSweetDbContext(options);
                AgentImportPreviewResponse preview;
                try
                {
                    preview = await new AgentImportPreviewService(db, github, audit).PreviewAsync(
                        new PreviewAgentImportRequest("https://github.com/CrosswiredStudios/CSweet.Agent." + suffix));
                }
                catch (AgentImportPreviewException error)
                {
                    throw new InvalidOperationException($"Preview failed for {suffix}. {error.Message}", error);
                }
                Assert.Equal("PrebuiltRelease", preview.PackageSourceMode);
                Assert.Equal("v" + preview.AgentVersion, preview.ReleaseTag);
                var request = new InstallAgentRequest(org.ToString(), "OnDemand", 3600, "Skip", preview.Capabilities,
                    preview.RequestedSubscriptions, [], [], preview.RequestedNetworkAccess, 600, 1024, 50)
                {
                    GrantedRequestedCapabilities = preview.RequestedCapabilities,
                    CapabilityBindings = bindings.Where(x => preview.RequestedCapabilities.Contains(x.Key))
                        .ToDictionary(x => x.Key, x => x.Value)
                };
                var prebuilt = new PrebuiltBundleInstallService(db, assets, store, github, audit,
                    NullLogger<PrebuiltBundleInstallService>.Instance);
                var definitions = new AgentDefinitionService(db, audit, new NoSourceBuild(), prebuiltInstallService: prebuilt);
                var definition = await definitions.ImportAsync(preview.ImportId, request);
                Assert.Equal("Available", definition.Status);
                Assert.Equal("PrebuiltRelease", definition.Build?.SourceMode);
                var package = await db.AgentPackageVersions.SingleAsync(x => x.Id == preview.ImportId);
                Assert.Equal("sha256:" + package.PackageDigest, package.ReleaseBundleDigest);
                Assert.True(await store.ExistsAsync(package.ReleaseBundleDigest!));
                var installer = (IAgentInstallationService)AgentInstallationServiceTests.CreatePluginInstallerForAcceptance(db);
                var installed = await installer.InstallAsync(preview.ImportId, request);
                Assert.True(installed.IsEnabled);
                Assert.Equal(preview.CommitSha, installed.CommitSha);
                if (suffix == "ChiefBusinessAffairsOfficer") manager = installed.Id;
                else bindings.Add(Assert.Single(preview.Capabilities), installed.Id);
            }
            await using var fresh = new CSweetDbContext(options);
            Assert.Equal(6, await fresh.AgentPackageVersions.CountAsync(p => p.Status == AgentPackageVersionStatus.Built));
            Assert.Equal(6, await fresh.Set<AgentInstallation>().CountAsync(i => i.BusinessId == org.ToString() && i.IsEnabled));
            var active = await fresh.Set<AgentCapabilityBinding>().Where(b => b.OrganizationId == org.ToString()
                && b.RevokedAt == null && b.Capability.StartsWith("business-affairs.")).ToListAsync();
            Assert.Equal(5, active.Count);
            foreach (var (capability, provider) in bindings)
            {
                var link = Assert.Single(active, b => b.Capability == capability);
                Assert.Equal(manager, link.RequesterInstallationId);
                Assert.Equal(provider, link.ProviderInstallationId);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
