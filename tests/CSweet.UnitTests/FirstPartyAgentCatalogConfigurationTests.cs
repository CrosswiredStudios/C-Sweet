using CSweet.Application.Agents;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Infrastructure.Agents;
using CSweet.Infrastructure.Marketplace;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.UnitTests;

public sealed class FirstPartyAgentCatalogConfigurationTests
{
    [Theory]
    [InlineData("chief-business-affairs-officer", "ChiefBusinessAffairsOfficer", "assistant.converse.v1", "business-affairs-workspace-v1")]
    [InlineData("formation-coordinator", "BusinessAffairs.FormationCoordinator", "business-affairs.formation-checklist.v1", "formation-checklist")]
    [InlineData("filing-coordinator", "BusinessAffairs.FilingCoordinator", "business-affairs.filing-guide.v1", "filing-guide")]
    [InlineData("ip-records-specialist", "BusinessAffairs.IPRecordsSpecialist", "business-affairs.ip-inventory.v1", "ip-inventory")]
    [InlineData("public-research-specialist", "BusinessAffairs.PublicResearchSpecialist", "business-affairs.official-source.v1", "official-source")]
    [InlineData("records-coordinator", "BusinessAffairs.RecordsCoordinator", "business-affairs.record-checklist.v1", "record-checklist")]
    public async Task BusinessAffairsRolesResolveToTheirPublishedRepositories(
        string role, string repository, string capability, string specialization)
    {
        var config = new ConfigurationBuilder().AddJsonFile(
            Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))],
            NullLogger<AgentCatalogService>.Instance, Options.Create(options));
        var org = Guid.NewGuid();
        var id = role == "chief-business-affairs-officer" ? $"com.csweet.{role}" : $"com.csweet.business-affairs.{role}";
        var listing = Assert.Single(options.FirstPartyAgents, x => x.AgentId == id);
        var candidates = await catalog.GetHiringCandidatesAsync(org, new(Role: role, RequiredCapabilities: [capability]), CancellationToken.None);
        var candidate = Assert.Single(candidates.Agents);
        Assert.Equal(id, candidate.AgentId);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, candidate.Availability);
        Assert.Contains(specialization, candidate.SpecializationKeys!);
        Assert.Equal($"https://github.com/CrosswiredStudios/CSweet.Agent.{repository}", candidate.RepositoryUrl);
        Assert.Equal($"first-party:{listing.Id:N}", candidate.AgentReference);
        Assert.Equal(id, (await catalog.ResolveAsync(org, candidate.AgentReference))?.AgentId);
        var team = await catalog.GetAvailableAgentsAsync(org, new(SearchString: "Business Affairs", Limit: 100));
        Assert.Contains(team.Agents, x => x.AgentReference == candidate.AgentReference);
        if (role == "chief-business-affairs-officer")
        {
            Assert.Equal(id, Assert.Single((await catalog.GetAvailableAgentsAsync(org, new(Role: role))).Agents).AgentId);
            foreach (var term in new[] { "LLC", "EIN", "employer identification number" })
                Assert.Contains((await catalog.GetAvailableAgentsAsync(org, new(SearchString: term))).Agents, x => x.AgentId == id);
        }
    }

    [Theory]
    [InlineData("accounts-payable", "AccountsPayable")]
    [InlineData("accounts-receivable", "AccountsReceivable")]
    [InlineData("bookkeeper", "Bookkeeper")]
    [InlineData("document-reviewer", "DocumentReviewer")]
    [InlineData("financial-analyst", "FinancialAnalyst")]
    [InlineData("internal-auditor", "InternalAuditor")]
    [InlineData("payroll-specialist", "PayrollSpecialist")]
    [InlineData("personal-financial-planner", "PersonalFinancialPlanner")]
    [InlineData("property-manager", "PropertyManager")]
    public async Task FinanceSpecialistResolvesByRoleToItsOwnGitHubRepository(string slug, string repository)
    {
        var config = new ConfigurationBuilder().AddJsonFile(
            Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = Options.Create(config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!);
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(options)],
            NullLogger<AgentCatalogService>.Instance, options);
        var role = slug == "document-reviewer" ? "financial-document-reviewer" : slug;
        var organization = Guid.NewGuid();
        var result = await catalog.GetAvailableAgentsAsync(organization, new(Role: role, Category: "Finance"));
        var agent = Assert.Single(result.Agents, x => x.AgentId == $"com.csweet.finance.{slug}");
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, agent.Source);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, agent.Availability);
        Assert.Equal(role, agent.RoleKey);
        Assert.Equal(["assistant.converse.v1"], agent.Capabilities);
        Assert.Equal($"_content/CSweet.UI/images/agents/finance-{slug}-v1.jpg", agent.ImageUrl);
        var resolved = await catalog.ResolveAsync(organization, agent.AgentReference);
        Assert.Equal($"https://github.com/CrosswiredStudios/CSweet.Agent.Finance.{repository}", resolved?.RepositoryUrl);
        Assert.Equal(agent.AgentId, resolved?.AgentId);
    }

    [Fact]
    public async Task TaxPreparerResolvesToAnIndependentHireWithBundledPortrait()
    {
        var config = new ConfigurationBuilder().AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))], NullLogger<AgentCatalogService>.Instance);
        var result = await catalog.GetAvailableAgentsAsync(Guid.NewGuid(), new(Role: "tax-preparer"));
        var preparer = Assert.Single(result.Agents, x => x.AgentId == "com.csweet.finance.tax-prep");
        Assert.Equal("Elena Morales", preparer.Name);
        Assert.EndsWith("/finance-tax-prep-v1.png", preparer.ImageUrl);
        Assert.True(File.Exists(Path.Combine(RepositoryRoot(), "src", "CSweet.UI", "wwwroot", "images", "agents", "finance-tax-prep-v1.png")));
    }

    [Fact]
    public void GameEngineer_AdvertisesDeveloperCloneCapabilitiesAndKeepsHiringIdentity()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")));
        var engineer = document.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents").EnumerateArray().Single(agent =>
                agent.GetProperty("AgentId").GetString() == "com.csweet.video-game-engineer");

        Assert.Equal("Adrian Silva", engineer.GetProperty("Name").GetString());
        Assert.Equal("game-engineer", engineer.GetProperty("RoleKey").GetString());
        Assert.Equal("Available", engineer.GetProperty("Availability").GetString());
        Assert.Equal(
            ["work.execution.build-readiness.v1", "work.execution.run",
                "software-development.implement.v1", "agent.configuration.describe.v1",
                "agent.configuration.update.v1"],
            engineer.GetProperty("Capabilities").EnumerateArray().Select(capability => capability.GetString()!).ToArray());
        Assert.Contains(engineer.GetProperty("SpecializationKeys").EnumerateArray(),
            specialization => specialization.GetString() == "video-game-development");
    }

    [Theory]
    [InlineData("chief-marketing-officer", "CMO", "ChiefMarketingOfficer", "marketing.performance.v1")]
    [InlineData("social-media-manager", "Social Media Manager", "SocialMediaManager", "social.engagement.v1")]
    public async Task MarketingRolesAreDiscoverableAndResolveToIndependentHires(
        string role, string search, string repository, string capability)
    {
        var config = new ConfigurationBuilder().AddJsonFile(
            Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))],
            NullLogger<AgentCatalogService>.Instance, Options.Create(options));
        var org = Guid.NewGuid();
        var id = $"com.csweet.{role}";
        var results = await catalog.GetAvailableAgentsAsync(org, new(SearchString: search));
        var listing = Assert.Single(results.Agents, agent => agent.AgentId == id);
        var team = await catalog.GetAvailableAgentsAsync(org, new(SearchString: "marketing"));
        Assert.Contains(team.Agents, agent => agent.AgentReference == listing.AgentReference);

        var candidates = await catalog.GetHiringCandidatesAsync(org, new(Role: role, RequiredCapabilities: [capability]), CancellationToken.None);
        var candidate = Assert.Single(candidates.Agents);
        Assert.Equal(listing.AgentReference, candidate.AgentReference);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, candidate.Availability);
        var resolved = await catalog.ResolveAsync(org, candidate.AgentReference);
        Assert.NotNull(resolved);
        Assert.Equal(id, resolved.AgentId);
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, resolved.Source);
        Assert.Equal($"https://github.com/CrosswiredStudios/CSweet.Agent.Marketing.{repository}", resolved.RepositoryUrl);
    }

    [Theory]
    [InlineData("chief-financial-officer")]
    [InlineData("finance-lead")]
    [InlineData("financial-controller")]
    public async Task FinancialFocusRoleResolvesToPriyaAndHerBundledPortrait(string role)
    {
        var config = new ConfigurationBuilder().AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))], NullLogger<AgentCatalogService>.Instance);
        var result = await catalog.GetAvailableAgentsAsync(Guid.NewGuid(), new(Role: role));
        var cfo = Assert.Single(result.Agents, x => x.AgentId == "com.csweet.chief-financial-officer");
        Assert.Equal("Priya Raman", cfo.Name);
        Assert.EndsWith("/chief-financial-officer-v1.jpg", cfo.ImageUrl);
    }

    [Theory]
    [InlineData("game-engineer")]
    [InlineData("Video Game Engineer")]
    [InlineData("software-developer")]
    [InlineData("Software Developer")]
    public async Task ConfiguredCatalog_ShowsSoftwareEngineersIncludingManualPilotForLegacyRoleLinks(string role)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = configuration.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var service = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))],
            NullLogger<AgentCatalogService>.Instance);
        var result = await service.GetAvailableAgentsAsync(Guid.NewGuid(), new(Role: role));
        Assert.Equal(3, result.Agents.Count);
        Assert.Contains(result.Agents, agent => agent.AgentId == "com.csweet.software-developer");
        Assert.Contains(result.Agents, agent => agent.AgentId == "com.csweet.video-game-engineer");
        Assert.Contains(result.Agents, agent => agent.AgentId == "com.csweet.software-developer.openhands");
    }
    [Theory]
    [InlineData("Creative Director", false)]
    [InlineData("creative-director", false)]
    [InlineData("Game Director", false)]
    [InlineData("Creative Director", true)]
    public async Task ConfiguredCatalog_FindsSuggestedCreativeDirectorRole(string search, bool freeText)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json"))
            .Build();
        var options = configuration.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var service = new AgentCatalogService(
            [new FirstPartyAgentCatalogProvider(Options.Create(options))],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(
            Guid.NewGuid(), new(Role: freeText ? null : search, SearchString: freeText ? search : null));

        Assert.Contains(result.Agents, agent => agent.AgentId == (search == "Game Director"
            ? "com.csweet.video-game-director" : "com.csweet.video-game-creative-director"));
        if (!freeText) Assert.Single(result.Agents);
    }

    [Fact]
    public void VideoGameCreativeDirector_IsCanonicalCreativeDirectorWithGameSpecializations()
    {
        var path = Path.Combine(
            RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var creativeDirector = document.RootElement
            .GetProperty("CSweet")
            .GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents")
            .EnumerateArray()
            .Single(x => x.GetProperty("AgentId").GetString() ==
                         "com.csweet.video-game-creative-director");

        Assert.Equal("Available", creativeDirector.GetProperty("Availability").GetString());
        Assert.Equal("creative-director", creativeDirector.GetProperty("RoleKey").GetString());
        Assert.Equal("Creative Director", creativeDirector.GetProperty("RoleName").GetString());
        Assert.Equal(
            ["video-game-development", "game-creative-direction"],
            creativeDirector.GetProperty("SpecializationKeys").EnumerateArray()
                .Select(x => x.GetString()!).ToArray());
        Assert.Contains(
            creativeDirector.GetProperty("Keywords").EnumerateArray(),
            keyword => keyword.GetString() == "video games");
        Assert.Equal(
            "https://github.com/CrosswiredStudios/CSweet.Agent.CreativeDirector.VideoGame",
            creativeDirector.GetProperty("RepositoryUrl").GetString());
    }

    [Fact]
    public async Task FirstPartyProvider_MapsCreativeDirectorRoleAndVideoGameSpecializations()
    {
        var provider = new FirstPartyAgentCatalogProvider(Options.Create(new MarketplaceOptions
        {
            FirstPartyAgents = [new FirstPartyMarketplaceAgentOptions
            {
                Id = Guid.NewGuid(),
                AgentId = "com.csweet.video-game-creative-director",
                ListingSlug = "video-game-creative-director",
                Name = "Video Game Creative Director",
                Summary = "Leads video-game vision.",
                Category = "Creative",
                RoleKey = "creative-director",
                RoleName = "Creative Director",
                SpecializationKeys = ["video-game-development", "game-creative-direction"],
                Keywords = ["video games"],
                RepositoryUrl = "https://github.com/CrosswiredStudios/CSweet.Agent.CreativeDirector.VideoGame"
            }]
        }));

        var result = await provider.SearchAsync(null, new AvailableAgentSearchQuery(
            RoleCategoryKey: "creative-director",
            PreferredSpecializationKeys: ["video-game-development"]));

        var agent = Assert.Single(result.Agents);
        Assert.Equal(["creative-director"], agent.RoleCategoryKeys);
        Assert.Equal(["video-game-development", "game-creative-direction"], agent.SpecializationKeys);
    }

    [Fact]
    public void SoftwareProductManager_IsAvailableFromItsStandaloneRepository()
    {
        var path = Path.Combine(
            RepositoryRoot(),
            "src",
            "CSweet.Api",
            "first-party-agents.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var productManager = document.RootElement
            .GetProperty("CSweet")
            .GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents")
            .EnumerateArray()
            .Single(x => x.GetProperty("AgentId").GetString() ==
                         "com.csweet.product-manager");

        Assert.Equal("Available", productManager.GetProperty("Availability").GetString());
        Assert.Equal(
            "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareProductManager",
            productManager.GetProperty("RepositoryUrl").GetString());
    }

    [Fact]
    public void SoftwareDeveloper_IsConnectionIndependentAndInstallable()
    {
        var path = Path.Combine(
            RepositoryRoot(),
            "src",
            "CSweet.Api",
            "first-party-agents.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var agents = document.RootElement
            .GetProperty("CSweet")
            .GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents");
        var developer = agents.EnumerateArray().Single(x =>
            x.GetProperty("AgentId").GetString() ==
            "com.csweet.software-developer");

        Assert.Equal(
            "Available",
            developer.GetProperty("Availability").GetString());
        Assert.Equal(
            "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareDeveloper",
            developer.GetProperty("RepositoryUrl").GetString());
    }

    [Fact]
    public void SoftwareArchitect_IsAvailableFromItsStandaloneRepository()
    {
        var path = Path.Combine(
            RepositoryRoot(),
            "src",
            "CSweet.Api",
            "first-party-agents.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var agents = document.RootElement
            .GetProperty("CSweet")
            .GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents");
        var architect = agents.EnumerateArray().Single(x =>
            x.GetProperty("AgentId").GetString() ==
            "com.csweet.software-architect");

        Assert.Equal(
            "Available",
            architect.GetProperty("Availability").GetString());
        Assert.Equal(
            "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareArchitect",
            architect.GetProperty("RepositoryUrl").GetString());
        Assert.Contains(
            architect.GetProperty("Capabilities").EnumerateArray(),
            capability => capability.GetString() == "engineering.architecture");
    }

    [Fact]
    public void SoftwareQa_IsAvailableFromItsStandaloneRepository()
    {
        var path = Path.Combine(
            RepositoryRoot(),
            "src",
            "CSweet.Api",
            "first-party-agents.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var qa = document.RootElement
            .GetProperty("CSweet")
            .GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents")
            .EnumerateArray()
            .Single(x => x.GetProperty("AgentId").GetString() ==
                         "com.csweet.software-qa");

        Assert.Equal("Available", qa.GetProperty("Availability").GetString());
        Assert.Equal(
            "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareQA",
            qa.GetProperty("RepositoryUrl").GetString());
        Assert.Contains(
            qa.GetProperty("Capabilities").EnumerateArray(),
            capability => capability.GetString() == "engineering.quality");
    }

    [Theory]
    [InlineData("com.csweet.infrastructure-engineer.namecheap", "https://github.com/CrosswiredStudios/CSweet.Agent.InfrastructureEngineer.Namecheap")]
    [InlineData("com.csweet.chief-of-staff", "https://github.com/CrosswiredStudios/CSweet.Agent.ChiefOfStaff")]
    [InlineData("com.csweet.product-manager", "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareProductManager")]
    [InlineData("com.csweet.video-game-creative-director", "https://github.com/CrosswiredStudios/CSweet.Agent.CreativeDirector.VideoGame")]
    [InlineData("com.csweet.video-game-producer", "https://github.com/CrosswiredStudios/CSweet.Agent.Producer.VideoGame")]
    [InlineData("com.csweet.software-developer", "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareDeveloper")]
    [InlineData("com.csweet.software-architect", "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareArchitect")]
    [InlineData("com.csweet.software-qa", "https://github.com/CrosswiredStudios/CSweet.Agent.SoftwareQA")]
    [InlineData("com.csweet.video-game-art-director", "https://github.com/CrosswiredStudios/CSweet.Agent.ArtDirector.VideoGame")]
    [InlineData("com.csweet.video-game-artist", "https://github.com/CrosswiredStudios/CSweet.Agent.Artist.VideoGame")]
    [InlineData("com.csweet.series-producer", "https://github.com/CrosswiredStudios/CSweet.Agent.Content.SeriesProducer")]
    [InlineData("com.csweet.editorial-reviewer", "https://github.com/CrosswiredStudios/CSweet.Agent.Content.EditorialReviewer")]
    [InlineData("com.csweet.generative-artist", "https://github.com/CrosswiredStudios/CSweet.Agent.GenerativeArtist.ComfyUI")]
    [InlineData("com.csweet.video-game-audio-designer", "https://github.com/CrosswiredStudios/CSweet.Agent.AudioDesigner.VideoGame")]
    [InlineData("com.csweet.video-game-build-release-engineer", "https://github.com/CrosswiredStudios/CSweet.Agent.BuildReleaseEngineer.VideoGame")]
    [InlineData("com.csweet.video-game-engineer", "https://github.com/CrosswiredStudios/CSweet.Agent.Engineer.VideoGame")]
    [InlineData("com.csweet.video-game-designer", "https://github.com/CrosswiredStudios/CSweet.Agent.GameDesigner")]
    [InlineData("com.csweet.video-game-level-designer", "https://github.com/CrosswiredStudios/CSweet.Agent.LevelDesigner.VideoGame")]
    [InlineData("com.csweet.video-game-narrative-designer", "https://github.com/CrosswiredStudios/CSweet.Agent.NarrativeDesigner.VideoGame")]
    [InlineData("com.csweet.video-game-playtest-researcher", "https://github.com/CrosswiredStudios/CSweet.Agent.PlaytestResearcher.VideoGame")]
    [InlineData("com.csweet.video-game-qa", "https://github.com/CrosswiredStudios/CSweet.Agent.QA.VideoGame")]
    [InlineData("com.csweet.video-game-technical-artist", "https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalArtist.VideoGame")]
    [InlineData("com.csweet.video-game-technical-director", "https://github.com/CrosswiredStudios/CSweet.Agent.TechnicalDirector.VideoGame")]
    [InlineData("com.csweet.video-game-ui-ux-accessibility-designer", "https://github.com/CrosswiredStudios/CSweet.Agent.UiUxAccessibilityDesigner.VideoGame")]
    [InlineData("com.csweet.agent.platform.youtube", "https://github.com/CrosswiredStudios/CSweet.Agent.Platform.YouTube")]
    public async Task FirstPartyAgent_ResolvesHostedRepository(string agentId, string repositoryUrl)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")));
        var options = document.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .Deserialize<MarketplaceOptions>()!;
        Assert.Equal(options.FirstPartyAgents.Count, options.FirstPartyAgents.Select(x => x.Id).Distinct().Count());
        Assert.Equal(options.FirstPartyAgents.Count, options.FirstPartyAgents.Select(x => x.AgentId).Distinct().Count());
        Assert.Equal(options.FirstPartyAgents.Count, options.FirstPartyAgents.Select(x => x.ListingSlug).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var provider = new FirstPartyAgentCatalogProvider(Options.Create(options));
        var result = await provider.SearchAsync(null, new AvailableAgentSearchQuery());
        var agent = Assert.Single(result.Agents, x => x.AgentId == agentId);
        Assert.Equal(repositoryUrl, agent.RepositoryUrl);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, agent.Availability);
        Assert.False(string.IsNullOrWhiteSpace(agent.RoleKey));
        var resolved = await provider.ResolveAsync(null, agent.AgentReference);
        Assert.NotNull(resolved);
        Assert.Equal(repositoryUrl, resolved.RepositoryUrl);
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, resolved.Source);
    }
    [Theory]
    [InlineData("game-artist", true)]
    [InlineData("Video Game Artist", true)]
    [InlineData("artist", false)]
    [InlineData("Generative Artist", false)]
    [InlineData("Generative Artist — ComfyUI Specialist", false)]
    public async Task ArtistFamily_GameArtistAndGenerativeArtistFillEachOthersSeats(string role, bool gameArtistFirst)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = configuration.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var service = new AgentCatalogService([new FirstPartyAgentCatalogProvider(Options.Create(options))],
            NullLogger<AgentCatalogService>.Instance);

        var result = await service.GetAvailableAgentsAsync(Guid.NewGuid(), new(Role: role));

        Assert.Equal(["com.csweet.generative-artist", "com.csweet.video-game-artist"],
            result.Agents.Select(agent => agent.AgentId!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(gameArtistFirst ? "com.csweet.video-game-artist" : "com.csweet.generative-artist",
            result.Agents[0].AgentId);
    }

    [Fact]
    public void GenerativeArtist_DeclaresCoreArtistRoleAndGenerativeSpecializations()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")));
        var artist = document.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .GetProperty("FirstPartyAgents").EnumerateArray().Single(agent =>
                agent.GetProperty("AgentId").GetString() == "com.csweet.generative-artist");

        Assert.Equal("Kai Nakoa", artist.GetProperty("Name").GetString());
        Assert.Equal("artist", artist.GetProperty("RoleKey").GetString());
        Assert.Equal("_content/CSweet.UI/images/agents/generative-artist-v1.jpg", artist.GetProperty("ImageUrl").GetString());
        Assert.Equal("Generative Artist — ComfyUI Specialist", artist.GetProperty("RoleName").GetString());
        Assert.Equal("Available", artist.GetProperty("Availability").GetString());
        Assert.True(RoleTaxonomy.SatisfiesRole(["artist"], "game-artist"));
        Assert.Equal(["generative-media", "image-generation", "video-generation", "comfyui"],
            artist.GetProperty("SpecializationKeys").EnumerateArray().Select(x => x.GetString()!).ToArray());
    }

    [Theory]
    [InlineData("series-producer", "Tess Okafor", "series-producer", "assistant.converse.v1")]
    [InlineData("editorial-reviewer", "Julian Costa", "editorial-reviewer", "assistant.converse.v1")]
    [InlineData("generative-artist", "Kai Nakoa", "artist", "generative-art.storyboard.v1")]
    public async Task Creator_roles_can_be_found_without_a_local_checkout(
        string slug, string name, string role, string capability)
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = Options.Create(config.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!);
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(options)],
            NullLogger<AgentCatalogService>.Instance, options);
        var result = await catalog.GetAvailableAgentsAsync(Guid.NewGuid(),
            new(Role: role, RequiredCapabilities: [capability]));
        var agent = Assert.Single(result.Agents, x => x.AgentId == "com.csweet." + slug);
        Assert.Equal(AgentCatalogSource.FirstPartyCatalog, agent.Source);
        Assert.Equal(name, agent.Name);
        Assert.Equal(role, agent.RoleKey);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, agent.Availability);
        Assert.Contains(capability, agent.Capabilities);
    }

    [Fact]
    public async Task ConfiguredPortraits_AreUniqueBundledAssetsAndSurviveCatalogMapping()
    {
        var root = RepositoryRoot();
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root, "src", "CSweet.Api", "first-party-agents.json")));
        var options = document.RootElement.GetProperty("CSweet").GetProperty("Marketplace")
            .Deserialize<MarketplaceOptions>()!;
        var provider = new FirstPartyAgentCatalogProvider(Options.Create(options));
        var result = await provider.SearchAsync(null, new AvailableAgentSearchQuery());
        var hashes = new HashSet<string>();
        Assert.NotEmpty(options.FirstPartyAgents);
        foreach (var entry in options.FirstPartyAgents)
        {
            if (entry.AgentId == "com.csweet.software-developer.openhands")
            {
                Assert.True(entry.ManualSelectionOnly);
                Assert.Null(entry.ImageUrl); // The opt-in pilot intentionally uses the default portrait.
                continue;
            }
            var extension = Path.GetExtension(entry.ImageUrl);
            Assert.Contains(extension, new[] { ".jpg", ".png" });
            var expected = $"_content/CSweet.UI/images/agents/{entry.ListingSlug}-v1{extension}";
            Assert.Equal(expected, entry.ImageUrl);
            Assert.Equal(CSweet.UI.Services.MarketplaceAgentPresentation.CSweetCompanyLogoUrl, entry.CompanyLogoUrl);
            Assert.NotEqual(entry.RoleName, entry.Name);
            Assert.True(CSweet.UI.Services.MarketplaceAgentPresentation.IsAgentImageUrl(entry.ImageUrl));
            Assert.True(AgentCatalogBranding.IsAccentColor(entry.AccentColor));
            var path = Path.Combine(root, "src", "CSweet.UI", "wwwroot", "images", "agents", $"{entry.ListingSlug}-v1{extension}");
            Assert.True(File.Exists(path), $"Missing portrait: {path}");
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 1000);
            Assert.True(hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))),
                $"Duplicate portrait: {entry.ListingSlug}");
            var mapped = Assert.Single(result.Agents, x => x.AgentId == entry.AgentId);
            Assert.Equal(entry.ImageUrl, mapped.ImageUrl);
            Assert.Equal(entry.AccentColor, mapped.AccentColor);
            Assert.Equal(entry.CompanyLogoUrl, mapped.CompanyLogoUrl);
            Assert.Equal(entry.Name, mapped.Name);
        }
    }

    [Fact]
    public async Task YouTubePreviewIsDiscoverableWithCurrentContractsButNeverAutomaticallySelected()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src", "CSweet.Api", "first-party-agents.json")).Build();
        var options = configuration.GetSection(MarketplaceOptions.SectionName).Get<MarketplaceOptions>()!;
        var provider = new FirstPartyAgentCatalogProvider(Options.Create(options));
        var service = new AgentCatalogService([provider], NullLogger<AgentCatalogService>.Instance, Options.Create(options));
        var result = await service.GetAvailableAgentsAsync(Guid.NewGuid(), new(SearchString: "YouTube"));
        var agent = Assert.Single(result.Agents, x => x.AgentId == "com.csweet.agent.platform.youtube");
        Assert.Equal("https://github.com/CrosswiredStudios/CSweet.Agent.Platform.YouTube", agent.RepositoryUrl);
        Assert.Equal("YouTube Manager", agent.RoleName);
        Assert.Equal("general-specialist", agent.RoleKey);
        Assert.Equal(AgentAvailabilityState.AvailableToInstall, agent.Availability);
        Assert.Equal(new[] { "agent.configuration.describe.v1", "agent.configuration.update.v1", "assistant.converse.v1" }, agent.Capabilities);
        Assert.Contains("Preview", agent.Summary);
        Assert.Contains("YouTube Connection plugin", agent.Summary);
        Assert.False(service.IsAutomaticSelectionAllowed(agent));
        Assert.NotNull(await service.ResolveAsync(Guid.NewGuid(), agent.AgentReference));
        Assert.DoesNotContain(options.FirstPartyAgents, x => x.AgentId == "com.csweet.youtube-account-manager");
        Assert.Null(await provider.ResolveAsync(null, "first-party:f46d3cab7d8542abbf88d794cb9208ec"));
        var connector = Assert.Single(CSweet.UI.Services.PluginCatalog.Entries, x => x.Id == "com.csweet.connector.youtube");
        Assert.Equal("https://github.com/CrosswiredStudios/CSweet.Plugins.Platform.YouTube", connector.RepositoryUrl);
        Assert.DoesNotContain(options.FirstPartyAgents, x => x.AgentId == connector.Id);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "CSweet.slnx")))
            directory = directory.Parent;
        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
