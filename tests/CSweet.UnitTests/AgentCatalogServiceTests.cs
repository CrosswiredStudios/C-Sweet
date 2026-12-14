using System.Text.Json;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using CSweet.Agent.SDK;
using CSweet.Application.Agents;
using CSweet.Application.Setup;
using CSweet.Domain.Setup;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Agents;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Marketplace;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed class AgentCatalogServiceTests
{
    [Fact]
    public async Task FiredEmployeeDoesNotShadowFreshCatalogHire_AndOldReferenceRemainsDisabled()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Example" };
        var installation = Installation(organization.Id, "Evelyn Brooks");
        var employee = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organization.Id,
            AgentInstallationId = installation.Id, DisplayName = "Evelyn", EmployeeType = EmployeeType.Agent };
        db.AddRange(organization, installation, employee);
        await db.SaveChangesAsync();
        var fresh = Agent("first-party:evelyn", AgentCatalogSource.FirstPartyCatalog) with
        {
            AgentId = installation.PackageVersion!.AgentId,
            RepositoryUrl = installation.PackageVersion.PackageSource!.RepositoryUrl, Name = "Evelyn Brooks"
        };
        var service = new AgentCatalogService([new InstalledAgentCatalogProvider(db), new StubProvider(fresh.Source, fresh)],
            NullLogger<AgentCatalogService>.Instance);
        var before = Assert.Single((await service.GetAvailableAgentsAsync(organization.Id, new())).Agents);
        Assert.Equal(AgentCatalogSource.Installed, before.Source);
        Assert.Equal(AgentAvailabilityState.InstalledEnabled, before.Availability);

        Assert.True((await new OrganizationUserService(db, new TestAuditEventWriter()).DeleteAsync(employee.Id)).Succeeded);

        var after = Assert.Single((await service.GetAvailableAgentsAsync(organization.Id, new())).Agents);
        Assert.Equal(fresh.AgentReference, after.AgentReference);
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, after.Source);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, after.Availability);
        Assert.Null(after.InstallationId);
        var old = Assert.IsType<AvailableAgent>(await service.ResolveAsync(organization.Id, before.AgentReference));
        Assert.Equal(before.AgentReference, old.AgentReference);
        Assert.Equal(AgentAvailabilityState.InstalledDisabled, old.Availability);
        Assert.False(installation.IsEnabled);
        Assert.False(employee.IsActive);
        Assert.Single(await db.AgentInstallations.ToListAsync());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task DisabledInstalledDiscoveryRequiresAnActiveEmployee(bool activeEmployee, bool expectedVisible)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid();
        var installation = Installation(organizationId, "Paused agent");
        installation.IsEnabled = false;
        db.AddRange(installation, new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = organizationId,
            AgentInstallationId = installation.Id, DisplayName = "Paused employee", EmployeeType = EmployeeType.Agent,
            IsActive = activeEmployee, ArchivedAt = activeEmployee ? null : DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var provider = new InstalledAgentCatalogProvider(db);

        var result = await provider.SearchAsync(organizationId, new());

        Assert.Equal(expectedVisible ? 1 : 0, result.Agents.Count);
        if (expectedVisible) Assert.Equal(AgentAvailabilityState.InstalledDisabled, Assert.Single(result.Agents).Availability);
        Assert.NotNull(await provider.ResolveAsync(organizationId, $"installed:{installation.Id:N}"));
        Assert.Null(await provider.ResolveAsync(Guid.NewGuid(), $"installed:{installation.Id:N}"));
    }

    [Fact]
    public async Task CurrentFirstPartyAgentsHaveZeroCostInDiscoveryAndInstalledResolution()
    {
        var listings = ReadCurrentFirstPartyAgents();
        Assert.NotEmpty(listings);
        var provider = new FirstPartyAgentCatalogProvider(Options.Create(new MarketplaceOptions
        {
            FirstPartyAgents = listings
        }));
        var installed = listings.Select(x => Agent($"installed:{x.Id:N}", AgentCatalogSource.Installed) with
        {
            AgentId = x.AgentId, RepositoryUrl = x.RepositoryUrl, Price = null, Capabilities = []
        }).ToArray();
        var service = new AgentCatalogService(
            [provider, new StubProvider(AgentCatalogSource.Installed, installed)],
            NullLogger<AgentCatalogService>.Instance);

        var discovery = await provider.SearchAsync(null, new());
        Assert.Equal(listings.Count, discovery.Agents.Count);
        foreach (var listing in listings)
        {
            var candidate = Assert.Single(discovery.Agents, x => x.AgentId == listing.AgentId);
            Assert.Equal(0m, candidate.Price);
            Assert.Equal("USD", candidate.Currency);
            var catalogAgent = await provider.ResolveAsync(null, candidate.AgentReference);
            Assert.NotNull(catalogAgent);
            Assert.Equal(listing.AgentId, catalogAgent.AgentId);
            Assert.Equal(0m, catalogAgent.Price);
            Assert.Equal("USD", catalogAgent.Currency);
            var resolved = await service.ResolveAsync(null, $"installed:{listing.Id:N}");
            Assert.NotNull(resolved);
            Assert.Equal(0m, resolved.Price);
            Assert.Equal("USD", resolved.Currency);
            Assert.Empty(resolved.Capabilities);
        }
        var available = await service.GetAvailableAgentsAsync(null, new(Limit: 100));
        Assert.Equal(listings.Count, available.Agents.Count);
        Assert.All(available.Agents, candidate => Assert.Equal(0m, candidate.Price));
    }

    private static List<FirstPartyMarketplaceAgentOptions> ReadCurrentFirstPartyAgents([CallerFilePath] string sourceFile = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!,
            "..", "..", "src", "CSweet.Api", "first-party-agents.json"));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents").Deserialize<List<FirstPartyMarketplaceAgentOptions>>()!;
    }

    [Theory]
    [InlineData("game-engineer", null)]
    [InlineData("Game Engineer", null)]
    [InlineData(null, "software-developer")]
    public async Task MarketplaceDiscovery_DoesNotPrefilterBySpecializedRole(string? role, string? category)
    {
        var marketplace = new RecordingMarketplace();
        var provider = new MarketplaceAgentCatalogProvider(marketplace);
        await provider.SearchAsync(null, new(Role: role, RoleCategoryKey: category));
        Assert.Null(marketplace.Query!.Search);
        await provider.SearchAsync(null, new(Role: role, RoleCategoryKey: category, SearchString: "explicit search"));
        Assert.Equal("explicit search", marketplace.Query!.Search);
    }

    private sealed class RecordingMarketplace : CSweet.Application.Marketplace.IMarketplaceDiscoveryService
    {
        public CSweet.Contracts.Marketplace.MarketplaceDiscoveryQuery? Query { get; private set; }
        public Task<CSweet.Contracts.Marketplace.MarketplaceDiscoveryResponse> SearchAsync(
            CSweet.Contracts.Marketplace.MarketplaceDiscoveryQuery query, CancellationToken cancellationToken = default)
        {
            Query = query;
            return Task.FromResult(new CSweet.Contracts.Marketplace.MarketplaceDiscoveryResponse([], 0, [], [], true, null));
        }
    }
    [Theory]
    [InlineData("game-engineer")]
    [InlineData("Game Engineer")]
    [InlineData("Gameplay Engineer")]
    [InlineData("software-developer")]
    public async Task LegacyRoleSearch_IncludesBothCoreFamilyMembers(string role)
    {
        var specialist = Agent("first-party:game", AgentCatalogSource.FirstPartyCatalog) with
        {
            AgentId = "com.example.game", Name = "Adrian Silva", RoleKey = "game-engineer",
            RoleName = "Game Engineer", RoleAliases = ["Gameplay Engineer"],
            RoleCategoryKeys = ["game-engineer", "software-developer"], SpecializationKeys = ["video-game-development"]
        };
        var general = specialist with
        {
            AgentReference = "first-party:general", AgentId = "com.example.general", Name = "Daniel Kim",
            RoleKey = "software-developer", RoleName = "Software Developer", RoleAliases = [],
            RoleCategoryKeys = ["software-developer"], SpecializationKeys = []
        };
        var unrelated = general with { AgentId = "com.example.qa", RoleKey = "software-qa", RoleCategoryKeys = ["software-qa"] };
        var service = new AgentCatalogService(
            [new StubProvider(AgentCatalogSource.FirstPartyCatalog, general, specialist, unrelated),
             new StubProvider(AgentCatalogSource.LocalDirectory, specialist)], NullLogger<AgentCatalogService>.Instance);
        var result = await service.GetAvailableAgentsAsync(null, new(Role: role));
        Assert.Equal(2, result.Agents.Count);
        Assert.Contains(result.Agents, x => x.AgentId == general.AgentId);
        Assert.Contains(result.Agents, x => x.AgentId == specialist.AgentId);
        Assert.Single((await service.GetAvailableAgentsAsync(null, new(Role: role, SearchString: "Daniel"))).Agents);
        Assert.Empty((await service.GetAvailableAgentsAsync(null, new(Role: role, Category: "unrelated"))).Agents);
        Assert.Empty((await service.GetAvailableAgentsAsync(null, new(Role: role, RequiredCapabilities: ["missing.capability"]))).Agents);
    }

    [Fact]
    public async Task LegacyRoleSearch_ResolvesArbitrarySharedFamilyAndKeepsAmbiguousTextMatching()
    {
        var specialist = Agent("first-party:one", AgentCatalogSource.FirstPartyCatalog) with
        {
            AgentId = "one", RoleKey = "custom-specialist", RoleName = "Custom Specialist",
            RoleAliases = ["Shared title"], RoleCategoryKeys = ["custom-family"]
        };
        var general = specialist with { AgentId = "two", RoleKey = "custom-general", RoleName = "Custom General", RoleAliases = [] };
        var other = specialist with { AgentId = "three", RoleKey = "other-role", RoleCategoryKeys = ["other-family"] };
        var service = new AgentCatalogService([new StubProvider(AgentCatalogSource.FirstPartyCatalog, specialist, general, other)],
            NullLogger<AgentCatalogService>.Instance);
        Assert.Equal(2, (await service.GetAvailableAgentsAsync(null, new(Role: "custom-specialist"))).Agents.Count);
        var ambiguous = await service.GetAvailableAgentsAsync(null, new(Role: "Shared title"));
        Assert.Equal(2, ambiguous.Agents.Count);
        Assert.DoesNotContain(ambiguous.Agents, x => x.AgentId == "two");
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileReadsRemoteDeclarationsWithoutImportingOrGrantingAccess(bool connectorConsumer)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var agent = Agent("first-party:profile", AgentCatalogSource.FirstPartyCatalog);
        var catalog = new AgentCatalogService([new StubProvider(agent.Source, agent)], NullLogger<AgentCatalogService>.Instance);
        var manifest = JsonSerializer.Deserialize<CSweet.Contracts.Plugins.PluginManifest>(Manifest(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        manifest = manifest with
        {
            Requires = [new() { Name = "platform.organization.snapshot.read.v1", Scope = "organization", Purpose = "Inspect reporting lines" }],
            Events = new() { Subscribes = ["com.csweet.workforce.changed.v1"] },
            WebAccess = new() { Mode = CSweet.Contracts.Plugins.PluginWebAccessMode.AllPublic, Purpose = "Research" }
        };
        if (connectorConsumer) manifest = manifest with
        {
            Protocol = new() { MinimumVersion = "2.4", MaximumVersion = "2.x" },
            WebAccess = new() { Mode = CSweet.Contracts.Plugins.PluginWebAccessMode.None },
            Dependencies = [new() { Id = "workspace", PluginId = "com.example.workspace", PublisherId = "com.example", MinimumVersion = "1.0.0", MaximumVersionExclusive = "2.0.0" }],
            Requires = manifest.Requires.Append(new() { Name = "example.workspace.read.v1", Dependency = "workspace", Scope = "organization", Purpose = "Read the separately authorized workspace" }).ToArray()
        };
        var repository = new ProfileRepository(JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var local = new LocalDirectoryAgentCatalogProvider(new TestEnvironment(Path.GetTempPath()), Options.Create(new AgentCatalogOptions()), new PluginManifestReader());
        var service = new AgentCatalogProfileService(catalog, db, local, repository, new PluginManifestReader());

        var profile = Assert.IsType<CSweet.Contracts.Agents.AgentCatalogProfileResponse>(await service.GetAsync(null, agent.AgentReference));
        Assert.Equal(connectorConsumer ? 2 : 1, profile.RequestedGrants.Count);
        Assert.Equal("Inspect reporting lines", profile.RequestedGrants[0].Purpose);
        if (connectorConsumer) Assert.Equal("workspace", profile.RequestedGrants[1].Dependency);
        Assert.Equal("organization", profile.RequestedGrants[0].Scope);
        Assert.Equal("Create product strategy", profile.Capabilities[0].Description);
        Assert.Single(profile.Subscriptions);
        Assert.Equal(connectorConsumer ? CSweet.Contracts.Plugins.PluginWebAccessMode.None : CSweet.Contracts.Plugins.PluginWebAccessMode.AllPublic, profile.WebAccess.Mode);
        Assert.Equal(new string('a', 40), repository.ReadCommit);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.AgentPackageVersions.ToListAsync());
        Assert.Empty(await db.AgentInstallations.ToListAsync());
    }

    [Fact]
    public async Task InstalledProfileUsesPinnedPackageAndDoesNotExposeAnotherBusiness()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var businessId = Guid.NewGuid();
        var installation = Installation(businessId, "Pinned agent");
        db.AgentInstallations.Add(installation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var catalog = new AgentCatalogService([new InstalledAgentCatalogProvider(db)], NullLogger<AgentCatalogService>.Instance);
        var local = new LocalDirectoryAgentCatalogProvider(new TestEnvironment(Path.GetTempPath()), Options.Create(new AgentCatalogOptions()), new PluginManifestReader());
        var repository = new ProfileRepository([]);
        var service = new AgentCatalogProfileService(catalog, db, local, repository, new PluginManifestReader());
        var reference = $"installed:{installation.Id:N}";

        Assert.Null(await service.GetAsync(null, reference));
        Assert.Null(await service.GetAsync(Guid.NewGuid(), reference));
        var profile = Assert.IsType<CSweet.Contracts.Agents.AgentCatalogProfileResponse>(await service.GetAsync(businessId, reference));
        Assert.Equal("1.0.0", profile.Version);
        Assert.Equal(2, profile.Capabilities.Count);
        Assert.Null(repository.ReadCommit);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ProfileRejectsMismatchedRepositoryIdentity()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var agent = Agent("first-party:profile", AgentCatalogSource.FirstPartyCatalog) with { AgentId = "com.example.different" };
        var catalog = new AgentCatalogService([new StubProvider(agent.Source, agent)], NullLogger<AgentCatalogService>.Instance);
        var local = new LocalDirectoryAgentCatalogProvider(new TestEnvironment(Path.GetTempPath()), Options.Create(new AgentCatalogOptions()), new PluginManifestReader());
        var service = new AgentCatalogProfileService(catalog, db, local, new ProfileRepository(System.Text.Encoding.UTF8.GetBytes(Manifest())), new PluginManifestReader());
        await Assert.ThrowsAsync<AgentImportPreviewException>(() => service.GetAsync(null, agent.AgentReference));
        Assert.Empty(db.ChangeTracker.Entries());
    }
    [Fact]
    public async Task InstalledResolutionAttachesCuratedCostAndProvenanceWithoutExpandingGrants()
    {
        var installed = Agent("installed:1", AgentCatalogSource.Installed) with { Price = null, Capabilities = [] };
        var curated = Agent("first-party:1", AgentCatalogSource.FirstPartyCatalog) with { Price = 0 };
        var service = new AgentCatalogService([new StubProvider(installed.Source, installed), new StubProvider(curated.Source, curated)],
            NullLogger<AgentCatalogService>.Instance);
        var resolved = await service.ResolveAsync(null, installed.AgentReference);
        Assert.NotNull(resolved);
        Assert.Contains(AgentCatalogSource.FirstPartyCatalog, resolved.AlternateSources);
        Assert.Equal(0, resolved.Price);
        Assert.Empty(resolved.Capabilities);
    }

    [Fact]
    public async Task SameManifestIdFromDifferentRepositoryDoesNotInheritFirstPartyProvenance()
    {
        var curated = Agent("first-party:1", AgentCatalogSource.FirstPartyCatalog);
        var impostor = Agent("installed:impostor", AgentCatalogSource.Installed) with
        {
            RepositoryUrl = "https://github.com/third-party/impostor",
            Publisher = "C-Sweet",
            Capabilities = []
        };
        var service = new AgentCatalogService(
            [new StubProvider(curated.Source, curated), new StubProvider(impostor.Source, impostor)],
            NullLogger<AgentCatalogService>.Instance);
        var result = await service.GetAvailableAgentsAsync(null, new());
        Assert.Equal(2, result.Agents.Count);
        var installed = Assert.Single(result.Agents, x => x.Source == AgentCatalogSource.Installed);
        Assert.DoesNotContain(AgentCatalogSource.FirstPartyCatalog, installed.AlternateSources);
        Assert.Empty(installed.Capabilities);
    }

    [Fact]
    public async Task Aggregate_DeduplicatesByAgentIdAndPrefersFirstPartyRepositorySource()
    {
        var firstParty = Agent("first-party:1", AgentCatalogSource.FirstPartyCatalog) with { AccentColor = "#224466", ImageUrl = "https://example.com/portrait.webp" };
        var local = Agent("local:1", AgentCatalogSource.LocalDirectory) with
        {
            RoleKey = null,
            RoleName = null,
            LicenseSpdxId = null,
            IconUrls = [],
            LongDescription = "A richer local description.",
            CompanyLogoUrl = "https://example.com/logo.svg"
        };
        var service = new AgentCatalogService(
            [
                new StubProvider(AgentCatalogSource.FirstPartyCatalog, firstParty),
                new StubProvider(AgentCatalogSource.LocalDirectory, local)
            ],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(
            null,
            new("Product Manager", RequiredCapabilities: ["product.strategy"]));

        var agent = Assert.Single(result.Agents);
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, agent.Source);
        Assert.Contains(AgentCatalogSource.LocalDirectory, agent.AlternateSources);
        Assert.Equal("https://github.com/example/product-manager", agent.RepositoryUrl);
        Assert.Equal("com.csweet.product-manager", agent.AgentId);
        Assert.Equal("#224466", agent.AccentColor);
        Assert.Equal("https://example.com/portrait.webp", agent.ImageUrl);
        Assert.Equal("https://example.com/logo.svg", agent.CompanyLogoUrl);
        Assert.Equal("A richer local description.", agent.LongDescription);
        Assert.Equal("product-manager", agent.RoleKey);
        Assert.Equal("Product Manager", agent.RoleName);
    }

    [Theory]
    [InlineData(AgentCatalogSource.FirstPartyCatalog)]
    [InlineData(AgentCatalogSource.Marketplace)]
    [InlineData(AgentCatalogSource.LocalDirectory)]
    public async Task InstalledListing_UsesCatalogNameAndKeepsInstalledStateWhenSearching(AgentCatalogSource source)
    {
        var installationId = Guid.NewGuid();
        var installed = Agent("installed:1", AgentCatalogSource.Installed) with
        {
            Name = "My custom assistant",
            InstallationId = installationId,
            Availability = AgentAvailabilityState.InstalledEnabled
        };
        var catalog = Agent("catalog:1", source) with { Name = "Evelyn Brooks" };
        var service = new AgentCatalogService(
            [new StubProvider(AgentCatalogSource.Installed, installed), new StubProvider(source, catalog)],
            NullLogger<AgentCatalogService>.Instance);

        foreach (var search in new string?[] { null, "Evelyn Brooks" })
        {
            var result = await service.GetAvailableAgentsAsync(null, new(SearchString: search));
            var agent = Assert.Single(result.Agents);
            Assert.Equal("Evelyn Brooks", agent.Name);
            Assert.Equal(AgentCatalogSource.Installed, agent.Source);
            Assert.Equal(AgentAvailabilityState.InstalledEnabled, agent.Availability);
            Assert.Equal(installationId, agent.InstallationId);
            Assert.Equal(installed.AgentReference, agent.AgentReference);
        }
        Assert.Empty((await service.GetAvailableAgentsAsync(null, new(SearchString: "My custom assistant"))).Agents);
        Assert.Equal("My custom assistant", installed.Name);
    }

    [Fact]
    public async Task CanonicalRole_MatchesAgentWithSpecificDisplayName()
    {
        var candidate = Agent("first-party:1", AgentCatalogSource.FirstPartyCatalog) with
        {
            Name = "Software PM",
            RoleKey = "product-manager",
            RoleName = "Product Manager",
            RoleAliases = ["Software Product Manager", "Software PM"]
        };
        var service = new AgentCatalogService(
            [new StubProvider(AgentCatalogSource.FirstPartyCatalog, candidate)],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(null, new(Role: "Product Manager"));

        var agent = Assert.Single(result.Agents);
        Assert.Equal("Software PM", agent.Name);
        Assert.Equal("product-manager", agent.RoleKey);
        Assert.Equal("Product Manager", agent.RoleName);
    }

    [Fact]
    public async Task RoleCategory_IsRequiredWhileSpecializationOnlyImprovesRanking()
    {
        var gameSpecialist = Agent("first-party:game", AgentCatalogSource.FirstPartyCatalog) with
        {
            Name = "Software Architect with game experience",
            AgentId = "com.example.game-architect",
            RoleCategoryKeys = ["software-architect"],
            SpecializationKeys = ["game-development"]
        };
        var generalArchitect = Agent("first-party:general", AgentCatalogSource.FirstPartyCatalog) with
        {
            Name = "Software Architect",
            AgentId = "com.example.general-architect",
            RoleCategoryKeys = ["software-architect"],
            SpecializationKeys = ["distributed-systems"]
        };
        var gameDeveloper = Agent("first-party:developer", AgentCatalogSource.FirstPartyCatalog) with
        {
            Name = "Game Developer",
            AgentId = "com.example.game-developer",
            RoleCategoryKeys = ["software-developer"],
            SpecializationKeys = ["game-development"]
        };
        var service = new AgentCatalogService(
            [new StubProvider(AgentCatalogSource.FirstPartyCatalog, generalArchitect, gameDeveloper, gameSpecialist)],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(null, new(
            RoleCategoryKey: "software-architect",
            PreferredSpecializationKeys: ["game-development"]));

        Assert.Equal(2, result.Agents.Count);
        Assert.Equal(gameSpecialist.Name, result.Agents[0].Name);
        Assert.Contains(result.Agents, x => x.Name == generalArchitect.Name);
        Assert.DoesNotContain(result.Agents, x => x.Name == gameDeveloper.Name);
    }

    [Fact]
    public async Task GameEngineerSearchIncludesGeneralSoftwareDeveloperAndPrefersGameExperience()
    {
        var specialist = Agent("first-party:game", AgentCatalogSource.FirstPartyCatalog) with
        {
            AgentId = "com.example.game-engineer", Name = "Game Engineer",
            RoleCategoryKeys = ["game-engineer"], SpecializationKeys = ["game-development"]
        };
        var general = Agent("first-party:general", AgentCatalogSource.FirstPartyCatalog) with
        {
            AgentId = "com.example.software-developer", Name = "Software Developer",
            RoleCategoryKeys = ["software-developer"], SpecializationKeys = []
        };
        var service = new AgentCatalogService(
            [new StubProvider(AgentCatalogSource.FirstPartyCatalog, general, specialist)],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(null, new(
            RoleCategoryKey: "game-engineer", PreferredSpecializationKeys: ["game-development"]));

        Assert.Equal(2, result.Agents.Count);
        Assert.Equal(specialist.AgentId, result.Agents[0].AgentId);
        Assert.Equal(general.AgentId, result.Agents[1].AgentId);
    }

    private sealed class LocalCatalogFactAttribute : FactAttribute
    {
        public LocalCatalogFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TEST_LOCAL_CATALOG")))
                Skip = "Set CSWEET_TEST_LOCAL_CATALOG to the API content root after adding local agents.";
        }
    }

    [LocalCatalogFact]
    public async Task LocalDirectory_DiscoversEveryFirstPartyAgentOnceAndArchivesFinanceSources()
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_TEST_LOCAL_CATALOG")!;
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "first-party-agents.json")));
        var configured = config.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .Deserialize<MarketplaceOptions>()!.FirstPartyAgents;
        Assert.NotEmpty(configured);
        var provider = new LocalDirectoryAgentCatalogProvider(
            new TestEnvironment(root), Options.Create(new AgentCatalogOptions { LocalDirectoryEnabled = true }), new PluginManifestReader());
        var result = await provider.SearchAsync(null, new(Limit: 100));
        Assert.True(result.Health.Available);
        Assert.Null(result.Health.Message);
        var profiles = Path.GetFullPath(Path.Combine(root, "..", "..", "agents", "FinanceSpecialists", "profiles"));
        var hashes = new HashSet<string>();
        foreach (var folder in Directory.EnumerateDirectories(profiles))
        {
            var specialist = Assert.Single(result.Agents, a => a.AgentId == "com.csweet.finance." + Path.GetFileName(folder));
            Assert.Contains("assistant.converse.v1", specialist.Capabilities);
            var file = $"finance-{Path.GetFileName(folder)}-v1.jpg";
            var listing = Assert.Single(configured, entry => entry.AgentId == specialist.AgentId);
            Assert.Equal("_content/CSweet.UI/images/agents/" + file, listing.ImageUrl);
            var repository = new Uri(listing.RepositoryUrl).AbsolutePath;
            Assert.Equal($"https://raw.githubusercontent.com{repository}/main/assets/branding/portrait-v1.jpg", specialist.ImageUrl);
            Assert.True(AgentCatalogBranding.IsAccentColor(specialist.AccentColor));
            var source = await provider.CreateArchiveAsync(specialist.AgentReference);
            using var zip = new ZipArchive(new MemoryStream(source.Content), ZipArchiveMode.Read);
            await using var portrait = zip.GetEntry("assets/branding/portrait-v1.jpg")!.Open();
            var hash = await System.Security.Cryptography.SHA256.HashDataAsync(portrait);
            Assert.True(hashes.Add(Convert.ToHexString(hash)));
            var asset = Path.Combine(root, "..", "CSweet.UI", "wwwroot", "images", "agents", file);
            Assert.Equal(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(asset)), hash);
        }
        foreach (var listing in configured)
        {
            var agent = Assert.Single(result.Agents, a => a.AgentId == listing.AgentId);
            Assert.StartsWith($"local:{listing.AgentId}:", agent.AgentReference);
            Assert.False(string.IsNullOrWhiteSpace(agent.RoleKey));
            Assert.False(string.IsNullOrWhiteSpace(agent.LicenseSpdxId));
            if (listing.AgentId is not ("com.csweet.chief-financial-officer" or "com.csweet.finance.tax-prep"))
                continue;

            var snapshot = await provider.CreateArchiveAsync(agent.AgentReference);
            using var archive = new ZipArchive(new MemoryStream(snapshot.Content), ZipArchiveMode.Read);
            using var manifestStream = archive.GetEntry("csweet-plugin.json")!.Open();
            using var manifest = await JsonDocument.ParseAsync(manifestStream);
            Assert.Equal(listing.AgentId, manifest.RootElement.GetProperty("id").GetString());
            var project = manifest.RootElement.GetProperty("runtime").GetProperty("projectPath").GetString()!;
            Assert.NotNull(archive.GetEntry(project.Replace('\\', '/')));
            Assert.Contains(archive.Entries, e => e.FullName.EndsWith(".cs", StringComparison.Ordinal));
        }
    }

    private sealed class CreatorCatalogFactAttribute : FactAttribute
    {
        public CreatorCatalogFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_TEST_CREATOR_CATALOG")))
                Skip = "Set CSWEET_TEST_CREATOR_CATALOG to the development API content root with the three creator checkouts.";
        }
    }

    [CreatorCatalogFact]
    public async Task LocalDirectory_archives_creator_sources_and_preserves_distinct_first_party_origins()
    {
        var root = Environment.GetEnvironmentVariable("CSWEET_TEST_CREATOR_CATALOG")!;
        var local = new LocalDirectoryAgentCatalogProvider(new TestEnvironment(root),
            Options.Create(new AgentCatalogOptions { LocalDirectoryEnabled = true }), new PluginManifestReader());
        var options = Options.Create(new MarketplaceOptions { FirstPartyAgents = ReadCurrentFirstPartyAgents() });
        var firstParty = new FirstPartyAgentCatalogProvider(options);
        var combined = new AgentCatalogService([firstParty, local], NullLogger<AgentCatalogService>.Instance, options);
        foreach (var slug in new[] { "series-producer", "editorial-reviewer", "generative-artist" })
        {
            var agents = (await combined.GetAvailableAgentsAsync(Guid.NewGuid(), new(Limit: 100))).Agents
                .Where(a => a.AgentId == "com.csweet." + slug).ToArray();
            var official = Assert.Single(agents, a => a.Source == AgentCatalogSource.FirstPartyCatalog);
            var checkout = Assert.Single(agents, a => a.Source == AgentCatalogSource.LocalDirectory);
            Assert.NotEqual(official.AgentReference, checkout.AgentReference);
            Assert.Null(checkout.RepositoryUrl);
            Assert.Equal(official.Name, checkout.Name);
            Assert.Equal(official.RoleKey, checkout.RoleKey);
            Assert.Equal(official.Capabilities.Order(), checkout.Capabilities.Order());
            var source = await local.CreateArchiveAsync(checkout.AgentReference);
            using var archive = new ZipArchive(new MemoryStream(source.Content), ZipArchiveMode.Read);
            using var manifest = JsonDocument.Parse(archive.GetEntry("csweet-plugin.json")!.Open());
            Assert.Equal(official.AgentId, manifest.RootElement.GetProperty("id").GetString());
            Assert.NotNull(archive.GetEntry(manifest.RootElement.GetProperty("runtime").GetProperty("projectPath").GetString()!));
            Assert.DoesNotContain(archive.Entries, x => x.FullName.StartsWith(".git/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LocalDirectory_DiscoversManifestWithoutExposingPathOrExecutingSource()
    {
        var root = Path.Combine(Path.GetTempPath(), $"csweet-agent-catalog-{Guid.NewGuid():N}");
        var folder = Path.Combine(root, "ProductManager");
        var serviceFolder = Path.Combine(root, "CommunicationService");
        Directory.CreateDirectory(Path.Combine(folder, "src", "ProductManager"));
        Directory.CreateDirectory(serviceFolder);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "csweet-plugin.json"), Manifest());
            await File.WriteAllTextAsync(
                Path.Combine(serviceFolder, "csweet-plugin.json"),
                Manifest("Communication Service").Replace("\"kind\": \"agent\"", "\"kind\": \"service\"", StringComparison.Ordinal));
            await File.WriteAllTextAsync(Path.Combine(folder, "src", "ProductManager", "ProductManager.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "SECRET=do-not-copy");
            Directory.CreateDirectory(Path.Combine(folder, "bin"));
            await File.WriteAllTextAsync(Path.Combine(folder, "bin", "compiled.dll"), "not-source");
            var provider = new LocalDirectoryAgentCatalogProvider(
                new TestEnvironment(root),
                Options.Create(new AgentCatalogOptions { LocalDirectoryPath = ".", LocalDirectoryEnabled = true }),
                new PluginManifestReader());

            var result = await provider.SearchAsync(null, new(Role: "Product Manager"));

            var agent = Assert.Single(result.Agents);
            Assert.True(result.Health.Available);
            Assert.Null(result.Health.Message);
            Assert.Equal(AgentCatalogSource.LocalDirectory, agent.Source);
            Assert.Equal("https://example.com/portrait.webp", agent.ImageUrl);
            Assert.Equal("https://example.com/logo.svg", agent.CompanyLogoUrl);
            Assert.Equal("#224466", agent.AccentColor);
            Assert.Equal("Delivers discovery, requirements, and roadmap planning.", agent.LongDescription);
            Assert.StartsWith("local:com.csweet.product-manager:", agent.AgentReference);
            // Even a valid local reference from an earlier session cannot bypass the default.
            var disabled = new LocalDirectoryAgentCatalogProvider(new TestEnvironment(root),
                Options.Create(new AgentCatalogOptions { LocalDirectoryPath = "." }), new PluginManifestReader());
            var registered = agent with { Source = AgentCatalogSource.FirstPartyCatalog, AgentReference = "first-party:product",
                RepositoryUrl = "https://github.com/example/product" };
            var catalog = new AgentCatalogService([disabled, new StubProvider(registered.Source, registered)],
                NullLogger<AgentCatalogService>.Instance);
            var listing = Assert.Single((await catalog.GetAvailableAgentsAsync(null, new())).Agents);
            Assert.Equal(registered.AgentReference, listing.AgentReference);
            Assert.Null(await catalog.ResolveAsync(null, agent.AgentReference));
            Assert.Null(await disabled.ReadProfileManifestAsync(agent.AgentReference, CancellationToken.None));
            await Assert.ThrowsAsync<AgentImportPreviewException>(() => disabled.CreateArchiveAsync(agent.AgentReference));
            Assert.DoesNotContain(root, JsonSerializer.Serialize(agent), StringComparison.OrdinalIgnoreCase);
            Assert.Null(agent.RepositoryUrl);
            Assert.Equal(["product.strategy", "product.discovery"], agent.Capabilities);
            Assert.Equal("product-manager", agent.RoleKey);
            Assert.Equal("Product Manager", agent.RoleName);
            Assert.Equal("MIT", agent.LicenseSpdxId);
            Assert.Contains("https://example.com/product-manager.png", agent.IconUrls!);

            var profileManifest = Assert.IsType<CSweet.Contracts.Plugins.PluginManifest>(
                await provider.ReadProfileManifestAsync(agent.AgentReference, CancellationToken.None));
            Assert.Equal("Create product strategy", profileManifest.Provides[0].Description);

            var snapshot = await provider.CreateArchiveAsync(agent.AgentReference);
            using var stream = new MemoryStream(snapshot.Content);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            Assert.Contains(archive.Entries, x => x.FullName == "csweet-plugin.json");
            Assert.DoesNotContain(archive.Entries, x => x.FullName.Contains(".env", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(archive.Entries, x => x.FullName.StartsWith("bin/", StringComparison.OrdinalIgnoreCase));
            await File.WriteAllTextAsync(Path.Combine(folder, "csweet-plugin.json"), Manifest("Changed Agent"));
            Assert.Null(await provider.ReadProfileManifestAsync(agent.AgentReference, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstalledProvider_IsOrganizationScoped()
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var organizationId = Guid.NewGuid();
        var otherOrganizationId = Guid.NewGuid();
        var visible = Installation(organizationId, "Visible Agent");
        visible.PackageVersion!.AgentName = "Custom installed name";
        db.AgentInstallations.AddRange(
            visible,
            Installation(otherOrganizationId, "Hidden Agent"));
        await db.SaveChangesAsync();
        var provider = new InstalledAgentCatalogProvider(db);

        var result = await provider.SearchAsync(organizationId, new());

        var agent = Assert.Single(result.Agents);
        Assert.Equal("Visible Agent", agent.Name);
        Assert.Equal("Custom installed name", visible.PackageVersion.AgentName);
        Assert.Equal("https://example.com/portrait.webp", agent.ImageUrl);
        Assert.Equal("https://example.com/logo.svg", agent.CompanyLogoUrl);
        Assert.Equal("#224466", agent.AccentColor);
        Assert.Equal("Delivers discovery, requirements, and roadmap planning.", agent.LongDescription);
        Assert.Equal(AgentAvailabilityState.InstalledEnabled, agent.Availability);
    }

    [Fact]
    public async Task Hiring_discovery_includes_eligible_profiles_beyond_the_browse_limit()
    {
        var profiles = Enumerable.Range(0, 125).Select(n => Agent($"catalog:{n}", AgentCatalogSource.FirstPartyCatalog)
            with { AgentId = $"org.employee.{n}", RepositoryUrl = $"https://github.com/example/employee-{n}" }).ToArray();
        var catalog = new AgentCatalogService([new StubProvider(AgentCatalogSource.FirstPartyCatalog, profiles)],
            NullLogger<AgentCatalogService>.Instance);
        var query = new AvailableAgentSearchQuery(Limit: 100);
        Assert.Equal(100, (await catalog.GetAvailableAgentsAsync(Guid.NewGuid(), query)).Agents.Count);
        Assert.Equal(125, (await catalog.GetHiringCandidatesAsync(Guid.NewGuid(), query, default)).Agents.Count);
    }

    private static AvailableAgent Agent(string reference, AgentCatalogSource source) => new(
        reference,
        "com.csweet.product-manager",
        source,
        [],
        AgentAvailabilityState.AvailableToInstall,
        null,
        "Product Manager",
        "Owns product strategy.",
        "C-Sweet",
        "Product",
        ["Product Manager"],
        ["product"],
        ["product.strategy"],
        null,
        "USD",
        null,
        0,
        null,
        "https://github.com/example/product-manager",
        0.8m,
        "Test",
        "product-manager",
        "Product Manager",
        "MIT",
        null,
        ["https://example.com/product-manager.png"]);

    private static AgentInstallation Installation(Guid organizationId, string name)
    {
        var source = new AgentPackageSource
        {
            Id = Guid.NewGuid(),
            RepositoryUrl = $"https://github.com/example/{name.Replace(" ", "-", StringComparison.Ordinal).ToLowerInvariant()}",
            RepositoryOwner = "example",
            RepositoryName = name,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var package = new AgentPackageVersion
        {
            Id = Guid.NewGuid(),
            PackageSourceId = source.Id,
            PackageSource = source,
            AgentId = $"com.example.{name.Replace(" ", "-", StringComparison.Ordinal).ToLowerInvariant()}",
            AgentName = name,
            Version = "1.0.0",
            PublisherId = "com.example",
            PublisherName = "Example",
            PluginKind = PluginKind.Agent,
            ManifestJson = Manifest(name),
            CommitSha = new('a', 40),
            ManifestDigest = new('b', 64),
            RuntimeType = "dotnet-project",
            ProjectPath = "src/ProductManager/ProductManager.csproj",
            ImportedAt = DateTimeOffset.UtcNow
        };
        var installationId = Guid.NewGuid();
        return new AgentInstallation
        {
            Id = installationId,
            PackageVersion = package,
            PackageVersionId = package.Id,
            BusinessId = organizationId.ToString("D"),
            IsEnabled = true,
            RevisionStatus = PluginRevisionStatus.Active,
            Grant = new AgentInstallationGrant
            {
                Id = Guid.NewGuid(),
                AgentInstallationId = installationId,
                ProvidedCapabilitiesJson = "[\"product.strategy\"]",
                ApprovedAt = DateTimeOffset.UtcNow
            }
        };
    }

    private static string Manifest(string name = "Product Manager") => $$"""
    {
      "manifestVersion": "2.0",
      "kind": "agent",
      "rolePolicy": { "profile": "manager.v1", "declaredRoleKeys": ["software-product-manager"], "specializationKeys": ["software-delivery"] },
      "id": "com.csweet.product-manager",
      "name": "{{name}}",
      "version": "1.0.0",
      "publisher": { "id": "com.csweet", "name": "C-Sweet" },
      "runtime": {
        "type": "dotnet-project",
        "projectPath": "src/ProductManager/ProductManager.csproj",
        "targetFramework": "net10.0",
        "defaultActivationMode": "OnDemand",
        "maximumConcurrentJobs": 1
      },
      "protocol": { "minimumVersion": "2.0", "maximumVersion": "2.x" },
      "provides": [
        { "name": "product.strategy", "description": "Create product strategy", "inputSchema": { "type": "object" }, "outputSchema": { "type": "object" }, "executionTimeoutSeconds": 120, "idempotency": "work-item" },
        { "name": "product.discovery", "description": "Run product discovery", "inputSchema": { "type": "object" }, "outputSchema": { "type": "object" }, "executionTimeoutSeconds": 120, "idempotency": "work-item" }
      ],
      "requires": [],
      "events": { "subscribes": [] },
      "catalog": {
        "summary": "Owns product outcomes.",
        "imageUrl": "https://example.com/portrait.webp",
        "companyLogoUrl": "https://example.com/logo.svg",
        "accentColor": "#224466",
        "longDescription": "Delivers discovery, requirements, and roadmap planning.",
        "category": "Product",
        "role": { "key": "product-manager", "name": "Product Manager" },
        "license": { "spdxId": "MIT" },
        "iconUrls": [ "https://example.com/product-manager.png" ],
        "roleAliases": [ "Product Manager" ],
        "keywords": [ "roadmap" ]
      }
    }
    """;

    private sealed class StubProvider(AgentCatalogSource source, params AvailableAgent[] agents)
        : IAgentCatalogProvider
    {
        public AgentCatalogSource Source => source;

        public Task<AgentCatalogProviderResult> SearchAsync(
            Guid? organizationId,
            AvailableAgentSearchQuery query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentCatalogProviderResult(agents, new(source, true)));

        public Task<AvailableAgent?> ResolveAsync(
            Guid? organizationId,
            string agentReference,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(agents.FirstOrDefault(x => x.AgentReference == agentReference));
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ProfileRepository(byte[] manifest) : IGitHubAgentRepositoryClient
    {
        public string? ReadCommit { get; private set; }
        public Task<string> GetDefaultBranchAsync(string owner, string name, CancellationToken token) => Task.FromResult("main");
        public Task<string> ResolveCommitShaAsync(string owner, string name, string reference, CancellationToken token) => Task.FromResult(new string('a', 40));
        public Task<byte[]> GetRootManifestAsync(string owner, string name, string commit, CancellationToken token)
        {
            ReadCommit = commit;
            return Task.FromResult(manifest);
        }
    }
}
