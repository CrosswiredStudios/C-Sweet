using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Security;
using CSweet.Infrastructure.Setup;
using CSweet.Infrastructure.WorkManagement;
using CSweet.UnitTests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using W = CSweet.WorkManagement.Contracts;
using C = CSweet.Contracts.WorkManagement;

namespace CSweet.GameRoleWorkflow.Tests;

// An approved game project with a staffed, empty board. Board writes, readiness, dispatch and
// the worker lease use the production services. The trusted Git remote is the existing test double.
internal sealed partial class FreshTeamSprintPlatform(bool useSoftwareDeveloper = false, bool secondEngineer = false, bool withCreative = false,
    DbContextOptions<CSweetDbContext>? database = null) : IAsyncDisposable
{
    private readonly HierarchicalDeliveryServiceTests.Fixture studio = new(false,
        database ?? new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private readonly Dictionary<Guid, AgentCoordinationParticipant> people = [];
    private readonly McpAgentSessionServiceTests.MutableTimeProvider clock = new(DateTimeOffset.UtcNow);
    public void AdvanceToReviewRetry(DateTimeOffset retryAt) => clock.Advance(retryAt - clock.GetUtcNow() + TimeSpan.FromSeconds(1));
    private McpAgentSession session = null!;
    // A redelivered result still comes from its original runtime after another employee claims work.
    private readonly Dictionary<(Guid WorkId, int Attempt), McpAgentSession> holders = [];

    private McpAgentSession Holder(ClaimedAgentWork lease) => holders[(lease.WorkId, lease.Attempt)];
    private readonly EphemeralDataProtectionProvider protection = new();
    private WorkManagementCapabilityHandler work = null!;
    private WorkRecoveryCapabilityHandler recovery = null!;
    private ArtifactCapabilityHandler artifacts = null!;
    private WorkstreamGovernanceCapabilityHandler governance = null!;
    public Guid PitchId { get; init; } = Guid.NewGuid();
    public Guid RevisionId { get; init; } = Guid.NewGuid();
    public Guid PackageId { get; init; } = Guid.NewGuid();
    public bool StableEmployeeIds { get; init; }
    public bool IntegrateTasks { get; set; }
    public HierarchicalDeliveryServiceTests.HostProxy Git => studio.Host;
    private WorkOrchestrator Dispatcher(AgentWorkInbox inbox) => new(studio.Db, inbox, new AgentAttentionInvalidationService(Db, clock),
        replayRuntime ?? new WorkDispatchRecoveryTests.Runtime(studio.Db), IntegrateTasks ? [new TaskIntegrationWorkActionExecutor(Db, studio.Client, clock)] : [],
        clock, dispatchLogger, studio.Client, studio.Service);

    private readonly DispatchLogger dispatchLogger = new();
    private sealed class DispatchLogger : ILogger<WorkOrchestrator>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public Guid? ExpectedIsolation { get; set; }
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            // An adversarial scenario may expect one isolated error on one known item.
            // Continue to fail immediately on any other error, including a repeat.
            if (level >= LogLevel.Error && ExpectedIsolation is Guid expected && exception is InvalidOperationException &&
                state is IEnumerable<KeyValuePair<string, object?>> fields &&
                fields.Any(f => f.Key == "ItemId" && Equals(f.Value, expected)) &&
                fields.Any(f => f.Key == "Step" && f.Value?.ToString() == "Advance"))
            {
                ExpectedIsolation = null;
                return;
            }
            if (level >= LogLevel.Error) throw new InvalidOperationException(format(state, exception), exception);
        }
    }

    public CSweetDbContext Db => studio.Db;
    public Guid Organization => studio.Org;
    public Guid Project => studio.Project;
    public Guid Team => studio.Board.TeamId!.Value;
    public Guid Board => studio.Board.Id;
    public Guid Repository => studio.Repositories.Single();
    public AgentCoordinationParticipant Gabriel => people[studio.Manager.Id];
    public AgentCoordinationParticipant Victor => people[studio.Technical.Id];
    public AgentCoordinationParticipant Quality => people[studio.Qa.Id];
    public AgentCoordinationParticipant? Creative => people.Values.SingleOrDefault(p => p.Role == "creative-director");
    public AgentCoordinationParticipant Engineer => people[studio.Author.Id];
    public IReadOnlyList<AgentCoordinationParticipant> Engineers => people.Values.Where(p => p.Role is "game-engineer" or "software-developer").ToArray();
    public AgentTeamContext Roster { get; private set; } = null!;
    public string ProfileDigest { get; private set; } = null!;
    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static readonly string[] BoardActions = [C.WorkBoardActions.Read, C.WorkBoardActions.Configure,
        C.WorkBoardActions.ConfigureColumns, C.WorkItemActions.ReadTypes, C.WorkItemActions.Read, C.WorkItemActions.Create, C.WorkItemActions.RevisePlanning,
        C.WorkItemActions.FinalizeDelivery, C.WorkItemActions.Estimate, C.WorkItemActions.Move, C.WorkItemActions.ReadComments, C.WorkItemActions.Comment,
        C.WorkSprintActions.Read, C.WorkSprintActions.ReadReports, C.WorkSprintActions.Create, C.WorkSprintActions.ManageCapacity, C.WorkSprintActions.ManageScope,
        C.WorkOrchestrationActions.ConfigureProfile, C.WorkOrchestrationActions.Preflight, C.WorkOrchestrationActions.Start,
        C.WorkOrchestrationActions.Read, C.WorkOrchestrationActions.Retry];
    private static readonly string[] ParticipantActions = [C.WorkItemActions.Read, C.WorkBoardActions.Read,
        C.WorkSprintActions.Read, C.WorkItemActions.ReadComments, C.WorkItemActions.Comment, C.WorkOrchestrationActions.Read];

    public async Task AddApprovedPlanningSourceAsync(string content)
    {
        var documentId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        const string type = "video-game.design.v1";
        Db.CoreArtifacts.Add(new() { Id = documentId, OrganizationId = Organization, WorkstreamId = Project, TeamId = Team,
            CreatedByOrganizationUserId = Gabriel.OrganizationUserId, StewardOrganizationUserId = Gabriel.OrganizationUserId,
            Title = "Accepted design", DocumentType = type, DocumentStatus = ArtifactDocumentStatus.Approved,
            LatestRevisionId = revisionId, AcceptedRevisionId = revisionId,
            Revisions = [new() { Id = revisionId, Number = 1, OrganizationId = Organization, Content = content,
                ContentSha256 = Digest(content), Status = ArtifactRevisionStatus.Accepted }] });
        Db.ArtifactPackageMembers.Add(new() { Id = Guid.NewGuid(), PackageId = PackageId, Position = 1,
            ArtifactId = documentId, AcceptedRevisionId = revisionId, RequiredDocumentType = type });
        Grant(Gabriel.AgentInstallationId, CSweet.Contracts.Core.ArtifactActions.Read, GrantScopeKind.Artifact, documentId);
        await Db.SaveChangesAsync();
    }

    public async Task OpenAsync(string pitch, Guid? repositoryId = null, Guid? managerId = null, string[]? successCriteria = null)
    {
        var employeeNumber = 0;
        await studio.Seed(includeWorkItems: false, firstRepositoryId: repositoryId,managerId:managerId,
            employeeId: !StableEmployeeIds && AllocateDocumentId == null ? null : () => Guid.Parse($"14500000-0000-0000-0002-{++employeeNumber:D12}"));
        using var stream = typeof(FreshTeamSprintPlatform).Assembly.GetManifestResourceStream("first-sprint-profile.json")!;
        using var reader = new StreamReader(stream);
        var definition = await reader.ReadToEndAsync();
        var profile = JsonDocument.Parse(definition).RootElement;
        ProfileDigest = Digest(definition);
        var project = await Db.Workstreams.SingleAsync();
        const string vision = "video-game.vision.v1";
        // As in production, the Producer stewards the approved production sources he shares with his team.
        Db.CoreArtifacts.Add(new() { Id = PitchId, OrganizationId = Organization, WorkstreamId = Project, TeamId = Team,
            CreatedByOrganizationUserId = studio.Manager.Id, StewardOrganizationUserId = studio.Manager.Id,
            Title = "Game pitch", DocumentType = vision, DocumentStatus = ArtifactDocumentStatus.Approved, LatestRevisionId = RevisionId, AcceptedRevisionId = RevisionId,
            Revisions = [new() { Id = RevisionId, Number = 1, OrganizationId = Organization, Content = pitch, ContentSha256 = Digest(pitch), Status = ArtifactRevisionStatus.Accepted }] });
        Db.ArtifactPackages.Add(new() { Id = PackageId, OrganizationId = Organization, WorkstreamId = Project, TeamId = Team,
            Name = "Approved game", PackageType = "video-game.production", Status = ArtifactDocumentStatus.Approved, AcceptedAt = DateTimeOffset.UtcNow,
            Members = [new() { Id = Guid.NewGuid(), ArtifactId = PitchId, AcceptedRevisionId = RevisionId, RequiredDocumentType = vision }] });
        project.ProfileKey = profile.GetProperty("key").GetString();
        project.ProfileVersion = profile.GetProperty("version").GetInt32();
        project.ProfileDefinitionDigest = ProfileDigest;
        project.Name = "First playable"; project.Outcome = pitch;
        if (successCriteria != null) project.SuccessCriteriaJson = JsonSerializer.Serialize(successCriteria);
        studio.Board.ProfileKey = profile.GetProperty("defaultBoardProfileKey").GetString()!;
        Db.WorkstreamProfileDefinitions.Add(new() { Id = Guid.NewGuid(), Key = project.ProfileKey!, Version = project.ProfileVersion.Value,
            DefinitionJson = definition, DefinitionDigest = ProfileDigest, DefaultBoardProfileKey = studio.Board.ProfileKey, MetadataSchemaJson = "{}", Status = "Active" });
        Db.WorkstreamTeamAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, WorkstreamId = Project, TeamId = Team, StartsAt = DateTimeOffset.UtcNow });
        var team = await Db.OrganizationTeams.SingleAsync();
        var members = new List<AgentTeammate>();
        var participants = new List<(OrganizationUser, string, string)> { (studio.Manager, "Gabriel", "game-producer"),
            (studio.Technical, "Victor", "game-technical-director"), (studio.Author, useSoftwareDeveloper ? "Daniel Kim" : "Adrian", useSoftwareDeveloper ? "software-developer" : "game-engineer"), (studio.Qa, "Quinn", "game-quality-assurance") };
        if (secondEngineer)
        {
            var person = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, DisplayName = "Second engineer", IsActive = true };
            Db.CoreOrganizationUsers.Add(person);
            Db.ProjectParticipants.Add(new() { OrganizationId = Organization, WorkstreamId = Project, OrganizationUserId = person.Id, AddedByOrganizationUserId = studio.Manager.Id });
            Db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, OrganizationUserId = person.Id, TeamId = Team });
            participants.Add((person, person.DisplayName, "game-engineer"));
        }
        if (withCreative)
        {
            var person = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, DisplayName = "Naomi", IsActive = true };
            Db.CoreOrganizationUsers.Add(person);
            Db.ProjectParticipants.Add(new() { OrganizationId = Organization, WorkstreamId = Project, OrganizationUserId = person.Id, AddedByOrganizationUserId = studio.Manager.Id });
            Db.TeamMemberships.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, OrganizationUserId = person.Id, TeamId = Team });
            participants.Add((person, person.DisplayName, "creative-director"));
        }
        foreach (var (person, name, role) in participants)
        {
            var installation = AddParticipant(person, name, role, members);
            foreach (var action in person == studio.Manager ? BoardActions : ParticipantActions)
                Grant(installation, action, GrantScopeKind.Team, Team);
            if (person == studio.Manager || person == studio.Technical)
                Grant(installation, C.WorkFlowMetricActions.Read, GrantScopeKind.Team, Team);
            if (person == studio.Manager) Grant(installation, CSweet.Contracts.Core.ArtifactActions.Create, GrantScopeKind.Organization, Organization);
            Grant(installation, CSweet.Contracts.Core.ArtifactActions.Read, GrantScopeKind.Artifact, PitchId);
            if (person == studio.Manager)
                foreach (var action in W.WorkDeliveryCapabilities.All) Grant(installation, action, GrantScopeKind.Workstream, Project);
        }
        await InitializeBrokersAsync(team, members);
        await InvokeAsync(Gabriel, C.WorkOrchestrationActions.ConfigureProfile, JsonSerializer.SerializeToElement(
            new W.ConfigureProfileOrchestrationRequest(Project, Board, studio.Board.Revision, ProfileDigest, "initial-profile"), JsonSerializerOptions.Web));
    }

    private Guid AddParticipant(OrganizationUser person, string name, string role, List<AgentTeammate> members)
    {
        var installation = person.AgentInstallationId ?? Guid.NewGuid();
        person.DisplayName = name; person.AgentInstallationId = installation; person.EmployeeType = EmployeeType.Agent;
        using var manifestStream = typeof(FreshTeamSprintPlatform).Assembly.GetManifestResourceStream(role + ".json")!;
        using var manifestDoc = JsonDocument.Parse(manifestStream);
        var manifest = manifestDoc.RootElement;
        var capabilities = manifest.GetProperty("provides").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray();
        var policy = manifest.GetProperty("rolePolicy");
        var package = new AgentPackageVersion { Id = Guid.NewGuid(), Version = manifest.GetProperty("version").GetString()!, AgentId = manifest.GetProperty("id").GetString()!,
            PackageSource = new() { Id = Guid.NewGuid(), RepositoryUrl = "https://example.test/" + role },
            ManifestJson = manifest.GetRawText() };
        Db.AgentInstallations.Add(new() { Id = installation, InstallationKey = Guid.NewGuid(), BusinessId = Organization.ToString(),
            PackageVersion = package, Schedule = new() { Id = Guid.NewGuid(), IsEnabled = true },
            Grant = new() { Id = Guid.NewGuid(), ProvidedCapabilitiesJson = JsonSerializer.Serialize(capabilities),
                EventSubscriptionsJson = manifest.TryGetProperty("events", out var events) &&
                    events.TryGetProperty("subscribes", out var subscriptions) ? subscriptions.GetRawText() : "[]",
                RequiredCapabilitiesJson = JsonSerializer.Serialize(manifest.GetProperty("requires").EnumerateArray().Select(r => r.GetProperty("name").GetString())) } });
        people[person.Id] = new(person.Id, installation, name, role);
        members.Add(new(person.Id.ToString(), name, "Agent", null, null, "Peer", "Online") { AgentInstallationId = installation,
            IsAvailable = true, RuntimeEligibility = "Eligible", DeclaredRoleKeys = policy.GetProperty("declaredRoleKeys").Deserialize<string[]>()!,
            SpecializationKeys = policy.TryGetProperty("specializationKeys", out var strengths) ? strengths.Deserialize<string[]>()! : [], EffectiveCapabilities = capabilities });
        return installation;
    }

    private async Task InitializeBrokersAsync(OrganizationTeam team, List<AgentTeammate> members)
    {
        Roster = new(Team.ToString(), "game", "Game", team.Revision, Gabriel.OrganizationUserId.ToString(), "Gabriel", members, [], members.Count, false);
        await Db.SaveChangesAsync();
        var authorization = new ScopedActionAuthorizationService(Db);
        var turns = new ChatTurnService(Db);
        var decisions = new CSweet.Infrastructure.Communications.ExecutiveDecisionService(Db, turns);
        governance = new(Db, new TestAuditEventWriter(), new AgentEmployeeIdentityResolver(Db), clock,
            new CSweet.Infrastructure.Communications.CommunicationHubService(Db, new TestAuditEventWriter(), turns, decisions), decisions, studio.Service);
        artifacts = new(Db, new ArtifactDocumentService(Db, new TestAuditEventWriter(), TimeProvider.System), new TestAuditEventWriter(), clock)
        {
            NewDocumentId = AllocateDocumentId ?? Guid.NewGuid
        };
        recovery = new(Db, new WorkRecoveryService(Db, new PersonalTodoService(Db, clock), authorization,
            new WorkIssueService(Db, authorization, clock)));
        work = new(Db, authorization, new TestAuditEventWriter(), new WorkOrchestrationService(Db, TimeProvider.System, authorization, studio.Client));
    }

    private void Grant(Guid installation, string action, GrantScopeKind kind, Guid scope) =>
        Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation, Action = action, ScopeKind = kind, ScopeId = scope });

    public void ConnectDecisions(AgentTestRuntime runtime, AgentCoordinationParticipant actor)
    {
        foreach (var action in new[] { PlatformCapabilities.DecisionRead, PlatformCapabilities.DecisionRequest, PlatformCapabilities.DecisionDecide })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(actor, action, input));
    }

    public void ConnectLifecycle(AgentTestRuntime runtime)
    {
        foreach (var action in new[] { PlatformCapabilities.PortfolioRead, W.WorkstreamCapabilityNames.AdvanceLifecycleV1,
            W.WorkstreamCapabilityNames.GateReadV1, W.WorkstreamCapabilityNames.GateSubmitV1,
            W.WorkstreamCapabilityNames.GateDecideV1, W.WorkstreamCapabilityNames.ChangeProposeV1 })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(Gabriel, action, input));
    }

    public async Task ConnectBriefRevisionAsync(AgentTestRuntime runtime, AgentTestRuntime directorRuntime, AgentCoordinationParticipant director, Guid document)
    {
        foreach (var action in new[] { CSweet.Contracts.Core.ArtifactActions.Revise, CSweet.Contracts.Core.ArtifactActions.Submit })
            Grant(Gabriel.AgentInstallationId, action, GrantScopeKind.Artifact, document);
        foreach (var capability in new[] { PlatformCapabilities.ArtifactRevise, PlatformCapabilities.ArtifactSubmit,
                     PlatformCapabilities.ArtifactPackageCreate, PlatformCapabilities.ArtifactPackageSubmit })
            runtime.RegisterCapability<JsonElement, JsonElement>(capability, (input, _) => InvokeAsync(Gabriel, capability, input));
        Grant(director.AgentInstallationId, CSweet.Contracts.Core.ArtifactActions.Decide, GrantScopeKind.Artifact, document);
        directorRuntime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.ArtifactDecide, (input, _) =>
            InvokeAsync(director, PlatformCapabilities.ArtifactDecide, input));
        directorRuntime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.ArtifactPackageDecide, (input, _) =>
            InvokeAsync(director, PlatformCapabilities.ArtifactPackageDecide, input));
        Grant(Gabriel.AgentInstallationId, C.WorkItemActions.Cancel, GrantScopeKind.Team, Team);
        Grant(Gabriel.AgentInstallationId, C.WorkItemActions.ApplyChangeSet, GrantScopeKind.Team, Team);
        foreach (var action in new[] { C.WorkItemActions.ApplyChangeSet, C.WorkItemActions.Cancel })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(Gabriel, action, input));
        await Db.SaveChangesAsync();
    }

    public async Task<(Guid Document, Guid Revision)> AddProductionBriefAsync(string content, AgentCoordinationParticipant director)
    {
        var document = Guid.NewGuid(); var revision = Guid.NewGuid();
        Db.CoreArtifacts.Add(new() { Id = document, OrganizationId = Organization, WorkstreamId = Project, TeamId = Team, Title = "Production plan",
            DocumentType = "video-game.production-plan.v1", DocumentStatus = ArtifactDocumentStatus.Approved, LatestRevisionId = revision, AcceptedRevisionId = revision,
            Revisions = [new() { Id = revision, Number = 1, OrganizationId = Organization, Content = content,
                IdempotencyKey = $"production-brief:{document:N}", ContentSha256 = Digest(content), Status = ArtifactRevisionStatus.Accepted }] });
        foreach (var actor in new[] { director, Gabriel, Victor, Creative }.OfType<AgentCoordinationParticipant>())
            Grant(actor.AgentInstallationId, CSweet.Contracts.Core.ArtifactActions.Read, GrantScopeKind.Artifact, document);
        await Db.SaveChangesAsync();
        return (document, revision);
    }

    public async Task<AgentCoordinationParticipant> AddProjectDirectorAsync()
    {
        var owner = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, DisplayName = "Business owner",
            EmployeeType = EmployeeType.Human, PermissionLevel = OrganizationPermissionLevel.Owner, IsActive = true };
        var director = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, DisplayName = "Marcus", AgentInstallationId = Guid.NewGuid(),
            EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id, IsActive = true };
        Db.CoreOrganizationUsers.AddRange(owner, director);
        using var stream = typeof(FreshTeamSprintPlatform).Assembly.GetManifestResourceStream("game-director.json")!;
        using var manifest = await JsonDocument.ParseAsync(stream);
        var root = manifest.RootElement;
        var approved = new[] { C.WorkBoardActions.Read, C.WorkItemActions.Read, C.WorkSprintActions.Read };
        Db.AgentInstallations.Add(new() { Id = director.AgentInstallationId.Value, InstallationKey = Guid.NewGuid(), BusinessId = Organization.ToString(),
            PackageVersion = new() { Id = Guid.NewGuid(), Version = root.GetProperty("version").GetString()!, AgentId = root.GetProperty("id").GetString()!,
                ManifestJson = root.GetRawText(), PackageSource = new() { Id = Guid.NewGuid(), RepositoryUrl = "https://example.test/director" } },
            Schedule = new() { Id = Guid.NewGuid(), IsEnabled = true },
            Grant = new() { Id = Guid.NewGuid(), RequiredCapabilitiesJson = JsonSerializer.Serialize(approved) } });
        // A previous scheduling pulse may have detached the original studio seed.
        var manager = await Db.CoreOrganizationUsers.SingleAsync(u => u.Id == studio.Manager.Id && u.OrganizationId == Organization);
        manager.ReportsToOrganizationUserId = director.Id;
        Db.WorkstreamSupervisionAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, WorkstreamId = Project,
            SupervisorOrganizationUserId = director.Id, RoleKey = "video-game-director", StartsAt = DateTimeOffset.UtcNow });
        Db.WorkstreamAuthorityEnvelopes.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, WorkstreamId = Project,
            AgentAuthorizedActionKeysJson = """["work-planning"]""", HumanRequiredActionKeysJson = """["material-strategy-change"]""" });
        await Db.SaveChangesAsync();
        await TeamAgentGrantProvisioner.EnsureAsync(Db, Organization, director.AgentInstallationId.Value, Team,
            owner.Id, DateTimeOffset.UtcNow, default);
        Grant(director.AgentInstallationId.Value, CSweet.Contracts.Core.ArtifactActions.Read, GrantScopeKind.Artifact, PitchId);
        await Db.SaveChangesAsync();
        return new(director.Id, director.AgentInstallationId.Value, director.DisplayName, "video-game-director");
    }

    private W.EligibleToolchainAdapter? reviewedWebAdapter;

    // Browser delivery journeys start with a previously approved project pipeline.
    // Keep proposal and authorization coverage separate from the sprint fixture.
    public async Task SeedReviewedWebPipelineAsync()
    {
        var owner = Guid.NewGuid();
        var provider = Guid.NewGuid();
        var definition = Guid.NewGuid();
        var account = Guid.NewGuid();
        Db.Users.Add(new() { Id = account, DisplayName = "Pipeline approver" });
        Db.AddRange(
            new OrganizationUser { Id = owner, OrganizationId = Organization, EmployeeType = EmployeeType.Human,
                PermissionLevel = OrganizationPermissionLevel.Owner, ApplicationUserId = account, IsActive = true },
            new AgentInstallation { Id = provider, BusinessId = Organization.ToString(), InstallationKey = Guid.NewGuid(),
                PackageVersion = new AgentPackageVersion { Id = Guid.NewGuid(), AgentId = "test.web", Version = "1.0.0",
                    PackageSource = new() { Id = Guid.NewGuid(), RepositoryUrl = "https://example.test/web" },
                    ArtifactSignature = "test", PackageDigest = new string('a', 64), ProjectPath = "Web.csproj" } },
            new ExecutionNodeProvider { Id = Guid.NewGuid(), IsAvailable = true, SupportsToolchainBuildWorkloads = true,
                ExecutionNode = new ExecutionNode { Id = Guid.NewGuid(), ExecutionPool = new() { Id = Guid.NewGuid() },
                    LastHeartbeatAt = DateTimeOffset.UtcNow, Status = ExecutionNodeStatus.Ready } },
            new ToolchainAdapterDefinitionRecord { Id = definition, ProviderPackageId = "test.web", ProviderPackageVersion = "1.0.0",
                DefinitionJson = """{"recipes":[{"key":"vite.static.v1","operations":["build"],"targetKeys":["web"]}],"previewModes":["live-web"]}""" },
            new ToolchainInstallationEligibilityRecord { Id = Guid.NewGuid(), OrganizationId = Organization,
                ProviderInstallationId = provider, ToolchainDefinitionId = definition, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) },
            new ProjectPipeline { Id = Guid.NewGuid(), WorkstreamId = Project, OrganizationId = Organization,
                Status = "Active", Revision = 1, ApprovedBy = owner, RepositoryId = Repository, WebRoot = "dist",
                InstallationId = Victor.AgentInstallationId, ActorId = Victor.OrganizationUserId,
                Specification = JsonSerializer.Serialize(new W.WorkDeliveryBuildSpecification(definition, provider,
                    "vite.static.v1", "web", JsonSerializer.SerializeToElement(new { })), JsonSerializerOptions.Web) });
        var env = await Db.Set<ProjectEnvironments>().AsTracking().SingleOrDefaultAsync(e => e.WorkstreamId == Project);
        if (env == null) Db.Add(new ProjectEnvironments { OrganizationId = Organization, WorkstreamId = Project, ReadinessStatus = "Active" });
        else env.ReadinessStatus = "Active";
        await Db.SaveChangesAsync();
        Assert.Null(await PipelineAuthority.SprintGapAsync(Db, Organization, Project, Repository, DateTimeOffset.UtcNow, default));
        var config = JsonSerializer.SerializeToElement(new { });
        reviewedWebAdapter = new(new(definition, "test.web", 1, "Web", "test.web", "1.0.0", "digest",
            [new("vite.static.v1", ["build"], ["web"], config, [], [])],
            config, config, [], ["live-web"], clock.GetUtcNow()), new(definition, provider,
            Guid.NewGuid(), "test", "digest", clock.GetUtcNow(), clock.GetUtcNow().AddDays(1), true));
    }

    private Action<AgentTestRuntime>? connectRecipe;

    public void SetRecipe(string mode, string requirement)
    {
        var id = Guid.NewGuid();
        var provider = Guid.NewGuid();
        var config = JsonSerializer.SerializeToElement(new { });
        var spec = new W.WorkDeliveryBuildSpecification(id, provider, "sample", "web", config);
        var snapshot = new W.ProjectPipelineSnapshot(Project,
            mode == "active" ? [new(Repository, 1, "Active", spec, "dist")] : [], [], null, null, null, 0)
            { PlannedBuild = mode == "active" ? null : spec };
        var recipe = new W.ToolchainRecipeDefinition("sample", ["build"], ["web"], config, ["test"],
            [new("fixture", "fixtures/sample", ["fixture-only-check"])])
            { ProjectRequirements = mode == "empty" ? [] : [requirement] };
        var catalog = new W.EligibleToolchainAdapter(new(id, "adapter", 1, "Example", "sample", "1.0", "digest",
            [recipe with { Key = "other", ProjectRequirements = ["Unselected recipe requirement"] }, recipe],
            config, config, [], [], clock.GetUtcNow()), new(id, mode == "different-provider" ? Guid.NewGuid() : provider,
            Guid.NewGuid(), "test", "digest", clock.GetUtcNow(), clock.GetUtcNow().AddDays(1), true));
        connectRecipe = runtime => runtime
            .RegisterCapability<W.ReadProjectPipeline, W.ProjectPipelineSnapshot>(W.ProjectPipelineCapabilities.Read,
                (r, _) => { Assert.Equal(Project, r.WorkstreamId); return Task.FromResult(snapshot); })
            .RegisterCapability<W.ReadToolchainCatalogV2Request, IReadOnlyList<W.EligibleToolchainAdapter>>(
                W.DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2, (r, _) =>
                { Assert.Equal("sample", r.RecipeKey); return Task.FromResult<IReadOnlyList<W.EligibleToolchainAdapter>>([catalog]); });
    }

    public void Connect(AgentTestRuntime runtime, AgentCoordinationParticipant actor)
    {
        if (actor == Victor && connectRecipe != null) connectRecipe(runtime);
        else if (actor == Victor || actor == Gabriel)
        {
            runtime.RegisterCapability<W.ReadProjectPipeline, W.ProjectPipelineSnapshot>(W.ProjectPipelineCapabilities.Read,
                (r, ct) => ProjectPipelines.ReadAsync(Db, Organization, r.WorkstreamId, ct));
            if (actor == Victor)
                runtime.RegisterCapability<W.ReadToolchainCatalogV2Request, IReadOnlyList<W.EligibleToolchainAdapter>>(
                    W.DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2, (r, _) =>
                        Task.FromResult<IReadOnlyList<W.EligibleToolchainAdapter>>(
                            reviewedWebAdapter is { } adapter && r.RecipeKey == "vite.static.v1" ? [adapter] : []));
        }
        foreach (var action in new[] { PlatformCapabilities.ArtifactRead, PlatformCapabilities.ArtifactPackageRead })
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(actor, action, input));
        foreach (var action in actor == Gabriel ? BoardActions : ParticipantActions)
            runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(actor, action, input));
        if (actor == Gabriel || actor == Victor)
            runtime.RegisterCapability<JsonElement, JsonElement>(C.WorkFlowMetricActions.Read, (input, _) => InvokeAsync(actor, C.WorkFlowMetricActions.Read, input));
        runtime.RegisterCapability<W.ReadWorkDeliveryPlansRequest, IReadOnlyList<W.WorkDeliveryPlanResponse>>(W.WorkDeliveryCapabilities.Read,
            (r, ct) => studio.Service.ReadAsync(Organization, actor.OrganizationUserId, r, ct));
        if (actor == Gabriel)
        {
            foreach (var action in new[] { PlatformCapabilities.WorkstreamOutcomesRead, PlatformCapabilities.WorkstreamOutcomesReconcile })
                runtime.RegisterCapability<JsonElement, JsonElement>(action, (input, _) => InvokeAsync(actor, action, input));
            runtime.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.ArtifactCreate, (input, _) => InvokeAsync(actor, PlatformCapabilities.ArtifactCreate, input));
            var issues = new WorkIssueService(Db, new ScopedActionAuthorizationService(Db), clock);
            runtime.RegisterCapability<W.ReadWorkIssuesRequest, W.WorkIssueDirectory>(W.WorkIssueCapabilities.Read,
                (r, ct) => issues.ReadAsync(Organization, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<W.ReconcileWorkIssuesRequest, W.WorkIssueDirectory>(W.WorkIssueCapabilities.Reconcile,
                (r, ct) => issues.ReconcileAsync(Organization, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<W.ConfigureWorkDeliveryPlanRequest, W.WorkDeliveryPlanResponse>(W.WorkDeliveryCapabilities.Configure,
                (r, ct) => studio.Service.ConfigureAsync(Organization, actor.OrganizationUserId, r, ct));
            runtime.RegisterCapability<W.ControlWorkDeliveryPlanRequest, W.WorkDeliveryPlanResponse>(W.WorkDeliveryCapabilities.Control,
                (r, ct) => studio.Service.ControlAsync(Organization, actor.OrganizationUserId, r, ct));
        }
    }

    public async Task RetryBlockedCardAsPersonAsync(Guid ticket)
    {
        var account = Guid.NewGuid();
        var person = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, IsActive = true,
            DisplayName = "Board operator", EmployeeType = EmployeeType.Human, ApplicationUserId = account };
        Db.CoreOrganizationUsers.Add(person);
        await Db.SaveChangesAsync();
        var authorization = new ScopedActionAuthorizationService(Db);
        var boards = new WorkBoardService(Db, authorization, new TestAuditEventWriter(),
            new WorkOrchestrationService(Db, clock, authorization, studio.Client));
        Db.ChangeTracker.Clear();
        var revision = await Db.CoreWorkTasks.AsNoTracking().Where(t => t.Id == ticket).Select(t => t.Revision).SingleAsync();
        Task Retry() => boards.RetryItemAsync(Organization, Board, ticket, account, revision);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(Retry);
        Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization,
            SubjectKind = GrantSubjectKind.OrganizationUser, SubjectId = person.Id, ScopeKind = GrantScopeKind.Board,
            ScopeId = Board, Action = C.WorkOrchestrationActions.Retry, GrantedAt = clock.GetUtcNow() });
        await Db.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            boards.RetryItemAsync(Organization, Board, ticket, account, revision - 1));
        await Retry();
        Db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(Retry);
    }

    public async Task<CSweet.Contracts.Core.OverviewIssueDirectory> ReadOverviewAsOwnerAsync()
    {
        var viewer = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = Organization, DisplayName = "Studio owner",
            EmployeeType = EmployeeType.Human, ApplicationUserId = Guid.NewGuid(), PermissionLevel = OrganizationPermissionLevel.Owner };
        Db.CoreOrganizationUsers.Add(viewer);
        Db.ScopedActionGrants.Add(new() { Id = Guid.NewGuid(), OrganizationId = Organization, SubjectKind = GrantSubjectKind.OrganizationUser,
            SubjectId = viewer.Id, ScopeKind = GrantScopeKind.Board, ScopeId = Board, Action = C.WorkBoardActions.Read, GrantedAt = clock.GetUtcNow() });
        await Db.SaveChangesAsync();
        var authorization = new ScopedActionAuthorizationService(Db);
        var todos = new PersonalTodoService(Db, clock);
        var issues = new WorkIssueService(Db, authorization, clock);
        var reader = new OverviewIssueReader(Db, todos, new(Db, todos, clock, new(Db, todos, authorization, issues)),
            new CSweet.Infrastructure.Communications.ExecutiveDecisionService(Db, new ChatTurnService(Db)),
            new(Db, new(Db, clock), clock), issues);
        return await reader.ReadAsync(Organization, new CSweet.Application.WorkManagement.PersonalTodoActor(viewer.Id, null), false, default);
    }

    public Func<Task>? BeforePreflight { get; set; }
    public List<(string Action, JsonElement Result)> SprintCommands { get; } = [];

    public bool LoseNextChangeSetReply { get; set; }
    public Action<W.WorkItem>? AfterProposalWrite { get; set; }

    public async Task<W.WorkOperationFacts> ReadOperationAsync(Guid itemId, Guid stageId)
    {
        var data = await InvokeAsync(Gabriel, W.WorkRecoveryCapabilities.Read,
            JsonSerializer.SerializeToElement(new W.ReadWorkRecoveryRequest(itemId) { StageExecutionId = stageId }, JsonSerializerOptions.Web));
        var facts = data.Deserialize<W.WorkRecoveryFacts>(JsonSerializerOptions.Web)!;
        Assert.False(facts.CanResume);
        Assert.Equal(itemId, facts.ItemId);
        Assert.Equal(stageId, facts.Operation!.StageExecutionId);
        return facts.Operation;
    }

    private async Task<JsonElement> InvokeAsync(AgentCoordinationParticipant actor, string action, JsonElement input)
    {
        if (action == C.WorkOrchestrationActions.Preflight && BeforePreflight != null) await BeforePreflight();
        var active = this.session?.AgentInstallationId == actor.AgentInstallationId ? this.session : null;
        var session = new AgentSession("first-sprint", actor.Role, actor.AgentInstallationId.ToString(), Organization.ToString(),
            (active?.RuntimeInstanceId ?? Guid.NewGuid()).ToString(), (active?.TickId ?? Guid.NewGuid()).ToString(),
            new(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { action }, 1));
        var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(), Capability = action, Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input)) };
        // Exercise the same wire validation as the gateway before dispatching approval requests and reads.
        if (action is W.WorkstreamCapabilityNames.ReadOutcomesV1 or W.WorkstreamCapabilityNames.ReconcileOutcomesV1 or W.WorkRecoveryCapabilities.Read or PlatformCapabilities.ArtifactRead or W.DecisionCapabilityNames.ReadV1 or W.DecisionCapabilityNames.RequestV1)
            JsonSchemaValidator.Validate(input, McpToolCatalog.Registered.Single(t => t.Capability == action).InputSchema);
        IPlatformCapabilityHandler handler = recovery.CanHandle(action) ? recovery : artifacts.CanHandle(action) ? artifacts : governance.CanHandle(action) ? governance : work;
        await foreach (var response in handler.HandleAsync(session, request, default))
        {
            if (!response.Succeeded && handler == artifacts)
            {
                var failure = JsonSerializer.Deserialize<CSweet.Agent.SDK.PlatformCapabilityError>(response.Payload.Span, JsonSerializerOptions.Web)!;
                throw new CSweet.Agent.SDK.PlatformCapabilityException(action,failure.Code,response.Error?.ToString() ?? "Document action rejected.");
            }
            if (action is C.WorkItemActions.Cancel or C.WorkItemActions.ApplyChangeSet && !response.Succeeded)
                throw new CSweet.Agent.SDK.PlatformCapabilityException(action, CSweet.Agent.SDK.PlatformCapabilityErrorCode.Conflict,
                    response.Error?.ToString() ?? "The platform rejected ticket retirement.");
            Assert.True(response.Succeeded, $"{actor.DisplayName} {action}: {response.Error}");
            if (action == C.WorkItemActions.ApplyChangeSet && LoseNextChangeSetReply)
            {
                LoseNextChangeSetReply = false;
                throw new IOException("Simulated lost acknowledgment after the planning change set committed.");
            }
            var result = JsonSerializer.Deserialize<JsonElement>(response.Payload.Span);
            if (action == C.WorkItemActions.Create && AfterProposalWrite != null &&
                result.Deserialize<W.WorkItem>(JsonSerializerOptions.Web) is { ProposalProvenance: not null } created)
                AfterProposalWrite(created);
            if (action is C.WorkOrchestrationActions.Preflight or C.WorkOrchestrationActions.Start) SprintCommands.Add((action, result));
            return result;
        }
        throw new InvalidOperationException("Missing broker response to " + action);
    }

    public async Task<ClaimedAgentWork?> ClaimAsync(AgentCoordinationParticipant? worker = null, bool useModelRuntime = false,
        bool reuseProcess = false)
    {
        // A new process represents reconnect. The inbox and orchestrator keep their state in the database.
        worker ??= Engineer;
        // Planning and approvals can take longer than a lease. Start the lease on the
        // same clock as subsequent live renewals so planning time never consumes it.
        if (useModelRuntime) SyncModelClock();
        var process = useModelRuntime
            ? await Db.AgentRuntimeInstances.SingleAsync(r => r.AgentInstallationId == worker.AgentInstallationId &&
                r.Status == AgentRuntimeStatus.Running)
            : reuseProcess ? await Db.AgentRuntimeInstances.SingleAsync(r => r.AgentInstallationId == worker.AgentInstallationId &&
                r.Status == AgentRuntimeStatus.Queued && r.CompletedAt == null)
            : new AgentRuntimeInstance { Id = Guid.NewGuid(), TickId = Guid.NewGuid(), AgentInstallationId = worker.AgentInstallationId,
                QueuedAt = DateTimeOffset.UtcNow, RuntimeDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10) };
        if (!useModelRuntime && !reuseProcess) Db.AgentRuntimeInstances.Add(process);
        await Db.SaveChangesAsync();
        var inbox = new AgentWorkInbox(Db, protection, clock);
        await Dispatcher(inbox).PulseAsync();
        session = new McpAgentSession { Id = Guid.NewGuid(), OrganizationId = Organization.ToString(),
            AgentInstallationId = worker.AgentInstallationId, RuntimeInstanceId = process.Id, TickId = process.TickId };
        var lease = await inbox.ClaimAsync(session, default);
        if (lease != null) holders.Add((lease.WorkId, lease.Attempt), session);
        return lease;
    }

    public async Task<ClaimedAgentWork?> ClaimDeliveryReviewAsync()
    {
        var inbox = new AgentWorkInbox(Db, protection, clock);
        await new WorkDeliveryService(Db, new ScopedActionAuthorizationService(Db), studio.Client, clock, inbox).PulseAsync();
        return await ClaimAsync(people[studio.Qa.Id]);
    }

    public async Task ReportRejectedAsync(ClaimedAgentWork lease, string reason)
    {
        var inbox = new AgentWorkInbox(Db, protection, clock);
        await inbox.CompleteAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken,
            new(false, null, reason, "agent.rejected", false), default);
        await Dispatcher(inbox).PulseAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
        var installation = await Db.AgentInstallations.Include(i => i.PackageVersion).SingleAsync(i => i.Id == Engineer.AgentInstallationId);
        // Rejection occurred before any inference, so only the session knows the old package.
        var prior = new AgentPackageVersion { Id = Guid.NewGuid(), AgentId = installation.PackageVersion!.AgentId,
            Version = "1.0.0", PackageSourceId = installation.PackageVersion.PackageSourceId };
        Db.AgentPackageVersions.Add(prior);
        var holder = Holder(lease);
        holder.PackageVersionId = prior.Id;
        Db.McpAgentSessions.Add(holder);
        installation.UpdatedAt = clock.GetUtcNow();
        installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.Current;
        installation.RevisionStatus = PluginRevisionStatus.Active;
        installation.SetupState = PluginSetupState.Ready;
        installation.IsEnabled = true;
        await Db.SaveChangesAsync();
    }

    public async Task RetireWorkerBeforeLeaseExpiresAsync(ClaimedAgentWork lease, string reason, string? excerpt)
    {
        var attempt = await Db.AgentWorkAttempts.Include(a => a.RuntimeInstance)
            .SingleAsync(a => a.AgentWorkItemId == lease.WorkId && a.Attempt == lease.Attempt);
        var runtime = attempt.RuntimeInstance!;
        Assert.Equal(Holder(lease).RuntimeInstanceId, runtime.Id);
        runtime.TransitionTo(AgentRuntimeStatus.Failed, clock.GetUtcNow(), reason);
        runtime.LogExcerpt = excerpt;
        await Db.SaveChangesAsync();
        // A replacement's public claim settles the abandoned lease even before its deadline.
        Assert.Null(await ClaimAsync());
        var settled = await Db.AgentWorkAttempts.AsNoTracking().SingleAsync(a => a.Id == attempt.Id);
        Assert.True(settled.FinishedAt < settled.LeaseExpiresAt);
        Assert.Equal("lease_expired", settled.Error);
        await Dispatcher(new AgentWorkInbox(Db, protection, clock)).PulseAsync();
        clock.Advance(TimeSpan.FromMinutes(3));
    }

    public async Task ReportRenewalInterruptionAsync(ClaimedAgentWork lease,
        string failure = "agent-failure:v1;code=runtime.lease_renewal;retryable=true;httpStatus=500")
    {
        var inbox = new AgentWorkInbox(Db, protection, clock);
        foreach (var sequence in new[] { 337, 338, 339 })
            await inbox.AppendProgressAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken, sequence,
                JsonSerializer.SerializeToElement(new { stage = "validation" }), default);
        await inbox.FailAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken, failure, default);
        await Dispatcher(inbox).PulseAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
    }

    public async Task ReportTimeoutAsync(ClaimedAgentWork lease, string? command)
    {
        var inbox = new AgentWorkInbox(Db, protection, clock);
        if (command is not null)
            await inbox.AppendProgressAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken, 1,
                JsonSerializer.SerializeToElement(new { kind = "workspace-tool", phase = "started",
                    commandDigest = Digest(command).ToUpperInvariant(), scriptCommand = command }), default);
        await inbox.CompleteAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken,
            new(false, null, "workspace command exceeded its deadline", "workspace.command.timeout", true), default);
        await Dispatcher(inbox).PulseAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
    }

    public async Task ReportPlanningEvidenceAsync(ClaimedAgentWork lease, string observation)
    {
        var assignment = lease.Payload.Deserialize<W.WorkExecutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Contains("completed", assignment.PermittedOutcomes);
        var outcome = new W.WorkExecutionOutcomeV1(assignment.StageExecutionId, assignment.AttemptId, "Completed", "completed",
            observation, JsonSerializer.SerializeToElement(new { observation }), [], []);
        await ReportExecutionAsync(lease, AgentWorkResult.Success(outcome));
        var stage = await Db.WorkStageExecutions.SingleAsync(x => x.Id == assignment.StageExecutionId);
        Assert.Equal(observation, stage.LastSummary);
    }

    public async Task ReportExecutionAsync(ClaimedAgentWork lease, AgentWorkResult result)
    {
        Assert.True(result.Succeeded, result.Error);
        var inbox = new AgentWorkInbox(Db, protection, clock);
        await inbox.CompleteAsync(Holder(lease), lease.WorkId, lease.Attempt, lease.LeaseToken,
            new(true, result.Value, null), default);
        await Dispatcher(inbox).PulseAsync();
    }

    public ValueTask DisposeAsync() => studio.DisposeAsync();
}
