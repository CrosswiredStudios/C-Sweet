extern alias Chief;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using Chief::CSweet.Agents.ChiefOfStaff.Agent;
using Chief::CSweet.Agents.ChiefOfStaff.Contracts;
using Chief::CSweet.Agents.ChiefOfStaff.Orchestration;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Wire = CSweet.WorkManagement.Contracts;
using CSweet.UnitTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using CSweet.Application.Setup;
using CSweet.Infrastructure.Agents;
using CSweet.ExecutionArtifacts;
using CSweet.Infrastructure.Llm;
using Microsoft.AspNetCore.DataProtection;
using CSweet.Infrastructure.Marketplace;
using CSweet.Infrastructure.Setup;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSweet.GameRoleWorkflow.Tests;

internal sealed partial class FreshTeamSprintPlatform
{
    // The capture contains the published source at the verified remote tag, the release assets
    // and their untouched checksum sidecars. Preview, installation and authorization are production services.
    private sealed class PublishedSource(string folder) : HttpMessageHandler, IGitHubAgentRepositoryClient
    {
        private readonly JsonElement release = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(folder, "release.json")));
        private string Field(string name) => release.GetProperty(name).GetString()!;
        private void Match(string owner, string name)
        {
            Assert.Equal(Field("owner"), owner, true);
            Assert.Equal(Field("repository"), name, true);
        }
        public Task<string> GetDefaultBranchAsync(string owner, string name, CancellationToken ct)
        {
            Match(owner, name);
            return Task.FromResult(Field("branch"));
        }
        public Task<string> ResolveCommitShaAsync(string owner, string name, string reference, CancellationToken ct)
        {
            Match(owner, name);
            Assert.Contains(reference, new[] { Field("branch"), Field("tag") });
            return Task.FromResult(Field("commit"));
        }
        public async Task<byte[]> GetRootManifestAsync(string owner, string name, string sha, CancellationToken ct) =>
            await GetRepositoryFileAsync(owner, name, sha, "csweet-plugin.json", 4_194_304, ct) ?? throw new InvalidDataException("Missing manifest");
        public async Task<byte[]?> GetRepositoryFileAsync(string owner, string name, string sha, string path, int limit, CancellationToken ct)
        {
            Match(owner, name);
            Assert.Equal(Field("commit"), sha);
            using var source = System.IO.Compression.ZipFile.OpenRead(Path.Combine(folder, "source.zip"));
            if (source.GetEntry(path) is not { } entry) return null;
            Assert.InRange(entry.Length, 0, limit);
            await using var input = entry.Open();
            using var bytes = new MemoryStream();
            await input.CopyToAsync(bytes, ct);
            return bytes.ToArray();
        }

        private string Url(string file) => $"https://github.com/{Field("owner")}/{Field("repository")}/releases/download/{Field("tag")}/{Uri.EscapeDataString(file)}";
        private IEnumerable<string> Files => release.GetProperty("assets").EnumerateArray().Select(x => x.GetString()!);
        private string AssetPath(string name)
        {
            Assert.Equal(Path.GetFileName(name), name);
            return Path.Combine(folder, name);
        }
        public Task<GitHubReleaseInfo?> GetReleaseByTagAsync(string owner, string name, string tag, CancellationToken ct)
        {
            Match(owner, name);
            Assert.Equal(Field("tag"), tag);
            return Task.FromResult<GitHubReleaseInfo?>(new(tag, false, false, Files.Select(file =>
                new GitHubReleaseAssetInfo(file, Url(file), new FileInfo(AssetPath(file)).Length)).ToArray()));
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var file = Files.Single(f => Url(f) == request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StreamContent(File.OpenRead(AssetPath(file))) });
        }
    }

    internal async Task<AgentCoordinationParticipant[]> ContinueApprovedHiringAsync(string path, Guid approved)
    {
        var db = Db;
        var json = JsonSerializerOptions.Web;
        var snapshot = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path));
        RestoreTables(snapshot);
        // A saved provider can run locally while its original listener is offline. Only
        // bind the new in-memory test transport when the recorded address also matches.
        if (Environment.GetEnvironmentVariable("CSWEET_CAPTURED_PROVIDER_URL") is { Length: > 0 } recorded)
        {
            Assert.True(db.Database.IsInMemory());
            var endpoint = new Uri(Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_URL")!);
            Assert.True(endpoint.IsLoopback && endpoint.Scheme is "http" or "https" &&
                endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0);
            foreach (var entry in db.ChangeTracker.Entries<CSweet.Domain.Setup.LlmProviderProfile>()
                         .Where(e => e.State == EntityState.Added))
            {
                Assert.Equal(recorded.TrimEnd('/'), entry.Entity.BaseUrl.TrimEnd('/'));
                entry.Entity.BaseUrl = endpoint.AbsoluteUri;
            }
            Console.WriteLine($"Local model transport {endpoint} for captured provider {recorded}");
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var policy = await db.ChiefHiringPolicies.SingleAsync(p => p.OrganizationId == Organization);
        var installation = policy.InstallationId;
        var grant = await db.AgentInstallationGrants.SingleAsync(g => g.AgentInstallationId == installation);
        var chief = await db.CoreOrganizationUsers.AsNoTracking().SingleAsync(u => u.AgentInstallationId == installation && u.IsActive);
        var message = await db.AgentPlatformEventOutbox.AsNoTracking().SingleAsync(o => o.EventType == ManagementEvents.ResourceChangeDecided);
        Assert.True(message.TargetInstallationId == null || message.TargetInstallationId == installation);
        Assert.Contains(message.EventType, JsonSerializer.Deserialize<string[]>(grant.EventSubscriptionsJson)!);
        var permissions = new HashSet<string>(JsonSerializer.Deserialize<string[]>(grant.RequiredCapabilitiesJson)!);
        var audit = new TestAuditEventWriter();
        var options = Options.Create(JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "first-party-agents.json")))
            .GetProperty("CSweet").GetProperty("Marketplace").Deserialize<MarketplaceOptions>(json)!);
        var catalog = new AgentCatalogService([new FirstPartyAgentCatalogProvider(options)], NullLogger<AgentCatalogService>.Instance, options);
        var resources = new ResourceChangeService(db, audit);
        var allowed = Environment.GetEnvironmentVariable("CSWEET_NEON_CHECKPOINT_URL");
        Assert.False(string.IsNullOrWhiteSpace(allowed));
        Assert.All(await db.LlmProviderProfiles.AsNoTracking().ToListAsync(), p => Assert.Equal(allowed.TrimEnd('/'), p.BaseUrl.TrimEnd('/')));
        using var discovery = new HttpClient();
        var modelCatalog = new ModelCatalogClient(db, new InMemoryLlmProviderSecretStore(), new OpenAiCompatibleProviderClient(discovery));
        var github = new PublishedSource(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "catalog5"));
        using var assets = new HttpClient(github);
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "harness-packages", Guid.NewGuid().ToString("N"));
        var store = new FileSystemAgentArtifactStore(new() { RootPath = root },
            new DataProtectionAgentArtifactSigner(new EphemeralDataProtectionProvider()));
        var prebuilt = new PrebuiltBundleInstallService(db, assets, store, github, audit);
        var builds = new AgentBuildService(db, null!, audit, NullLogger<AgentBuildService>.Instance, prebuiltInstallService: prebuilt);
        var definitions = new AgentDefinitionService(db, audit, builds, modelCatalog, prebuiltInstallService: prebuilt);
        var hiring = new HiringService(db, new OrganizationUserService(db, audit, modelCatalog: modelCatalog), audit, agentDefinitions: definitions,
            importPreview: new AgentImportPreviewService(db, github, audit),
            agentCatalog: catalog, resourceChanges: resources, teams: new TeamService(db, audit, TimeProvider.System));
        var actions = new UserActionService(db, [new HiringMarketplaceUserActionWorkflowResolver()]);
        var hub = new CommunicationHubService(db, audit, new ChatTurnService(db));
        var session = new AgentSession("test", "chief", installation.ToString(), Organization.ToString(),
            Guid.NewGuid().ToString(), Guid.NewGuid().ToString(),
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), permissions, Revision: grant.GrantRevision));
        async Task<TResponse> Broker<TRequest, TResponse>(string capability, TRequest input, CancellationToken token)
        {
            Assert.Contains(capability, permissions);
            IPlatformCapabilityHandler[] handlers = [
                new WorkforcePlatformCapabilityHandler(db, audit, [], [], hiring: hiring, resourceChanges: resources, agentCatalog: catalog, hiringAutonomy: hiring),
                new PluginOperationsCapabilityHandler(db, audit),
                new PersonalTodoCapabilityHandler(db, new PersonalTodoService(db, TimeProvider.System)),
                new CommunicationHubCapabilityHandler(db, hub, userActions: actions)];
            var handler = handlers.Single(x => x.CanHandle(capability));
            await foreach (var result in handler.HandleAsync(session, new RequestCapability {
                RequestId = Guid.NewGuid().ToString(), Capability = capability,
                Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input, json)) }, token))
            {
                if (!result.Succeeded)
                {
                    var error = JsonSerializer.Deserialize<PlatformCapabilityError>(result.Payload.Span, json)!;
                    throw new PlatformCapabilityException(capability, error.Code, error.Message);
                }
                var response = JsonSerializer.Deserialize<TResponse>(result.Payload.Span, json)!;
                if (response is HiringCandidateSelectionResponse selected) Console.WriteLine($"Selected {selected.Mode}: {selected.Rationale}");
                if (response is DelegatedHireResponse hire) Console.WriteLine($"Delegated hire {hire.Status}: {hire.Message}");
                return response;
            }
            throw new InvalidOperationException("Missing broker response.");
        }
        var runtime = new AgentTestRuntime()
            .RegisterCapability<JsonElement, OrganizationSnapshotResponse>(PlatformCapabilities.OrganizationSnapshotRead,
                (_, _) => Task.FromResult(OperatingFixture(db, Organization).Organization!))
            .RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead,
                (r, t) => Broker<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead, r, t))
            .RegisterCapability<UpsertHiringRecommendationRequest, HiringRecommendationResponse>(PlatformCapabilities.HiringRecommendationUpsert,
                (r, t) => Broker<UpsertHiringRecommendationRequest, HiringRecommendationResponse>(PlatformCapabilities.HiringRecommendationUpsert, r, t))
            .RegisterCapability<JsonElement, HiringBacklogResponse>(PlatformCapabilities.HiringRecommendationList,
                (r, t) => Broker<JsonElement, HiringBacklogResponse>(PlatformCapabilities.HiringRecommendationList, r, t))
            .RegisterCapability<SelectHiringCandidateRequest, HiringCandidateSelectionResponse>(HiringAutonomyCapabilities.SelectCandidate,
                (r, t) => Broker<SelectHiringCandidateRequest, HiringCandidateSelectionResponse>(HiringAutonomyCapabilities.SelectCandidate, r, t))
            .RegisterCapability<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit,
                (r, t) => Broker<SubmitDelegatedHireRequest, DelegatedHireResponse>(HiringAutonomyCapabilities.Submit, r, t))
            .RegisterCapability<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead,
                (r, t) => Broker<AgentOperatingStateReadRequest, AgentOperatingStateReadResponse>(PlatformCapabilities.AgentOperatingStateRead, r, t))
            .RegisterCapability<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite,
                (r, t) => Broker<AgentOperatingStateWriteRequest, AgentOperatingStateResponse>(PlatformCapabilities.AgentOperatingStateWrite, r, t))
            .RegisterCapability<JsonElement, Wire.PersonalTodoDirectory>(Wire.PersonalTodoCapabilities.Read,
                (r, t) => Broker<JsonElement, Wire.PersonalTodoDirectory>(Wire.PersonalTodoCapabilities.Read, r, t))
            .RegisterCapability<Wire.AddPersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Add,
                (r, t) => Broker<Wire.AddPersonalTodoItemRequest, Wire.PersonalTodoItem>(Wire.PersonalTodoCapabilities.Add, r, t))
            .RegisterCapability<JsonElement, JsonElement>(ChiefOfStaffProfile.ReadCommunicationCapability,
                (r, t) => Broker<JsonElement, JsonElement>(ChiefOfStaffProfile.ReadCommunicationCapability, r, t))
            .RegisterCapability<SendCommunicationMessageRequest, JsonElement>(ChiefOfStaffProfile.SendCommunicationMessageCapability,
                (r, t) => Broker<SendCommunicationMessageRequest, JsonElement>(ChiefOfStaffProfile.SendCommunicationMessageCapability, r, t))
            .RegisterCapability<SuggestUserActionRequest, SuggestedUserActionResponse>(PlatformCapabilities.UserActionSuggest,
                (r, t) => Broker<SuggestUserActionRequest, SuggestedUserActionResponse>(PlatformCapabilities.UserActionSuggest, r, t));
        var context = runtime.CreateContext(Organization.ToString(), installation.ToString(),
            new(chief.Id.ToString(), chief.DisplayName, null, null, null, [], null, null, null));
        Guid[]? first = null;
        Guid[]? installed = null;
        var roster = Roster.Members.ToList();
        var hires = new List<AgentCoordinationParticipant>();
        for (var i = 0; i < 2; i++)
        {
            db.ChangeTracker.Clear();
            var agent = new ChiefOfStaffAgent(NullLogger<ChiefOfStaffAgent>.Instance, new Orchestrator(() => OperatingFixture(db, Organization)));
            var host = new CSweet.Agent.Testing.AgentTestHost(agent, runtime, context.Identity, Organization.ToString(), installation.ToString());
            var result = await host.DeliverEventAsync(message.EventType, JsonSerializer.Deserialize<JsonElement>(message.DataJson), message.Id);
            Assert.True(result.Succeeded, result.Error);
            var plans = await db.WorkforcePlans.AsNoTracking().Where(w => w.SourceResourceChangeRequestId == approved).OrderBy(w => w.RoleKey).ToArrayAsync();
            foreach (var plan in plans) Console.WriteLine($"Chief {plan.RoleKey} {plan.Status} {plan.FulfilledHeadcount}/{plan.Headcount}: {plan.SelectionRationale}");
            Assert.Equal(new[] { "game-designer", "game-ui-ux-accessibility-designer" }, plans.Select(p => p.RoleKey).ToArray());
            Assert.Equal(first ??= plans.Select(p => p.Id).ToArray(), plans.Select(p => p.Id).ToArray());
            foreach (var job in await db.AgentBuildJobs.AsNoTracking().ToArrayAsync())
                Console.WriteLine($"Package job {job.Status} {job.FailureMessage}");
            foreach (var pkg in await db.AgentPackageVersions.AsNoTracking().Where(p => p.AgentId.Contains("accessibility")).ToArrayAsync())
                Console.WriteLine($"Catalog package {pkg.AgentId} {pkg.Version} {pkg.Status} {pkg.ReleaseTag} {pkg.ReleaseAssetName}");
            Assert.All(plans, p => { Assert.Equal("Approved", p.Status.ToString()); Assert.Equal(1, p.FulfilledHeadcount); });
            var employees = (await db.CoreOrganizationUsers.AsNoTracking().Where(p => p.IsActive && p.AgentInstallationId != null &&
                p.Id != chief.Id).ToListAsync()).Where(p => !people.ContainsKey(p.Id)).OrderBy(p => p.Id).ToArray();
            Assert.Equal(2, employees.Length);
            Assert.Equal(installed ??= employees.Select(p => p.AgentInstallationId!.Value).ToArray(),
                employees.Select(p => p.AgentInstallationId!.Value).ToArray());
            foreach (var employee in employees)
            {
                var hired = await db.AgentInstallations.AsNoTracking().Include(a => a.PackageVersion).Include(a => a.Grant)
                    .SingleAsync(a => a.Id == employee.AgentInstallationId && a.IsEnabled);
                var manifest = JsonSerializer.Deserialize<JsonElement>(hired.PackageVersion!.ManifestJson);
                var declared = manifest.GetProperty("rolePolicy").GetProperty("declaredRoleKeys").Deserialize<string[]>()!;
                var role = Assert.Single(plans, plan => declared.Contains(plan.RoleKey)).RoleKey!;
                var capabilities = JsonSerializer.Deserialize<string[]>(hired.Grant!.ProvidedCapabilitiesJson)!;
                Assert.Contains("work.execution.run", capabilities);
                var create = Assert.Single(await db.ScopedActionGrants.AsNoTracking().Where(g =>
                    g.OrganizationId == Organization && g.SubjectId == hired.Id && g.RevokedAt == null &&
                    g.ScopeKind == CSweet.Domain.Security.GrantScopeKind.Organization && g.Action == "artifact.create")
                    .ToArrayAsync());
                Assert.Equal(policy.OwnerId, create.GrantedBySubjectId);
                Assert.Single(await db.TeamMemberships.AsNoTracking().Where(m => m.TeamId == Team &&
                    m.OrganizationUserId == employee.Id && m.EndedAt == null).ToListAsync());
                Console.WriteLine($"Hired {employee.DisplayName} {role} {hired.Id}, one active membership");
                if (i != 0) continue;
                hires.Add(new(employee.Id, hired.Id, employee.DisplayName, role));
                roster.Add(new(employee.Id.ToString(), employee.DisplayName, "Agent", null, null, "Peer", "Online")
                {
                    AgentInstallationId = hired.Id, DeclaredRoleKeys = declared, EffectiveCapabilities = capabilities,
                    IsAvailable = true, RuntimeEligibility = "Eligible",
                    SpecializationKeys = manifest.GetProperty("rolePolicy").TryGetProperty("specializationKeys", out var skills)
                        ? skills.Deserialize<string[]>()! : []
                });
            }
        }
        foreach (var hire in hires) people.Add(hire.OrganizationUserId, hire);
        var revision = await db.OrganizationTeams.AsNoTracking().Where(t => t.Id == Team).Select(t => t.Revision).SingleAsync();
        Roster = Roster with { Members = roster, Revision = revision, TotalMemberCount = roster.Count };
        return hires.ToArray();
    }

    private static ChiefOperatingContext OperatingFixture(CSweetDbContext db, Guid organization) => new(null, null,
        new OrganizationSnapshotResponse(organization, "Active", db.CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organization)
            .Select(x => new OrganizationPerson(x.Id, x.DisplayName, x.EmployeeType.ToString(), x.RoleId, x.ReportsToOrganizationUserId,
                x.AgentInstallationId, x.IsActive)).ToArray(), [], [],
            db.Workstreams.AsNoTracking().Where(x => x.OrganizationId == organization)
                .Select(x => new WorkstreamSummary(x.Id, x.Name, x.Outcome, x.Status.ToString(), x.LifecycleStage,
                    x.AccountableManagerOrganizationUserId, x.TargetDate, x.BudgetAmount, x.BudgetCurrency)).ToArray(), [], DateTimeOffset.UtcNow),
        null, null, null, []);

    private sealed class Orchestrator(Func<ChiefOperatingContext>? assemble = null) : IChiefOfStaffOrchestrator
    {
        public Task<ChiefOperatingContext> AssembleContextAsync(AgentRuntimeContext context, CancellationToken token) => Task.FromResult(assemble?.Invoke() ?? new ChiefOperatingContext(null, null, null, null, null, null, []));
        public string BuildGroundedPrompt(string prompt, string capability, ChiefOperatingContext context, AgentSettings settings) => prompt;
        public Task CaptureExplicitFactsAsync(IChatClient model, AssistantCapabilityInput input, ChiefOperatingContext context, AgentRuntimeContext runtime, CancellationToken token) => Task.CompletedTask;
    }
}


public sealed partial class FreshTeamSprintJourneyTests
{
    internal sealed partial class PlanningTeam
    {
        private readonly Dictionary<Guid, Guid> hiredProviders = [];

        public async Task ConnectHiresAsync(AgentCoordinationParticipant[] hires, bool live)
        {
            foreach (var actor in hires)
            {
                var runtime = platforms[actor.OrganizationUserId] = new AgentTestRuntime();
                _ = new OperatingStateFixture(runtime);
                platform.Connect(runtime, actor);
                platform.ConnectProjectReads(runtime, actor);
                platform.ConnectCreativeDocuments(actor, runtime);
                queue.Connect(runtime, actor.OrganizationUserId);
                runtime.RegisterCapability<ReadAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRead,
                    (r, _) => Task.FromResult(sessions.Values.Single(v => v.Id == r.SessionId)));
                runtime.RegisterCapability<RespondToAgentCoordinationRequest, AgentCoordinationSession>(CommunicationCapabilities.CoordinationRespond,
                    (r, _) => Task.FromResult(Respond(actor, r)));
                var settings = await platform.Db.AgentInstallationConfigurations.AsNoTracking()
                    .SingleAsync(c => c.AgentInstallationId == actor.AgentInstallationId);
                hiredProviders[actor.OrganizationUserId] = JsonSerializer.Deserialize<JsonElement>(settings.SettingsJson)
                    .GetProperty("llmProviderId").GetGuid();
                var person = await platform.Db.CoreOrganizationUsers.AsNoTracking().SingleAsync(p => p.Id == actor.OrganizationUserId);
                reportingManagers[actor.OrganizationUserId] = person.ReportsToOrganizationUserId?.ToString();
            }
            await ConnectSavedModelsAsync(live, hires);
        }
    }
}
