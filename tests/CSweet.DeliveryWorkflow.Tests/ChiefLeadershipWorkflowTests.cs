using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Agents.ChiefOfStaff.Agent;
using CSweet.Agents.ChiefOfStaff.Contracts;
using CSweet.Agents.ChiefOfStaff.Orchestration;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Communications;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.WorkManagement;
using Wire = CSweet.WorkManagement.Contracts;
using CSweet.UnitTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CSweet.DeliveryWorkflow.Tests;

// These integration checks join the shipping Chief entrypoint to the real broker and
// platform services. They supplement, rather than replace, installed/UI/model acceptance.
public sealed partial class ChiefLeadershipWorkflowTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Trait("Category", "AgentHarness")]
    [Theory]
    [InlineData("owner")]
    [InlineData("external")]
    [InlineData("defer")]
    [InlineData("hire")]
    [InlineData("creative-hire")]
    [InlineData("research-hire")]
    [InlineData("finance-hire")]
    [InlineData("legal-hire")]
    public Task NativeFocusThroughCoverageDecisionRecoversAcrossRestarts(string outcome) => JourneyAsync(outcome, false);

    [ChiefPostgresFact]
    public Task NativeFocusAndDecisionUseRealPostgresTransactions() => JourneyAsync("owner", true);

    [ChiefPostgresFact]
    public Task HiringDeliveryFulfillmentAndContinuationUseRealPostgresTransactions() => JourneyAsync("hire", true);

    [ChiefPostgresFact]
    public Task CreativeFocusStartsWithoutRolloutConfigurationAndTracksDirectorFulfillment() => JourneyAsync("creative-hire", true);

    [ChiefPostgresFact]
    public Task ResearchFocusTracksResearchLeadershipWithoutADirector() => JourneyAsync("research-hire", true);

    [ChiefPostgresFact]
    public Task FinanceFocusTracksFinanceLeadershipWithoutADirector() => JourneyAsync("finance-hire", true);

    [ChiefPostgresFact]
    public Task LegalFocusTracksLegalCoordinationWithoutADirector() => JourneyAsync("legal-hire", true);

    [Fact, Trait("Category", "AgentHarness")]
    public Task Approved_corrected_vacancy_reaches_one_fresh_recommendation_after_replay() =>
        JourneyAsync("corrected-vacancy", false);

    private static async Task JourneyAsync(string outcome, bool postgres)
    {
        var creative = outcome == "creative-hire";
        var game = outcome.EndsWith("-hire", StringComparison.Ordinal);
        var (domain, role, title) = outcome switch
        {
            "creative-hire" => ("creative-product", "game-director", "Video Game Director"),
            "research-hire" => ("research", "research-lead", "Research Lead"),
            "finance-hire" => ("financial", "chief-financial-officer", "Chief Financial Officer"),
            "legal-hire" => ("legal", "legal-lead", "Legal Coordination Lead"),
            _ => ("product", "product-manager", "Product Manager")
        };
        var continuationDomain = domain == "research" ? "operations" : "research";
        if (game) outcome = "hire";
        var builder = new DbContextOptionsBuilder<CSweetDbContext>();
        if (postgres)
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CSWEET_HIRING_TEST_POSTGRES"))
                { Database = "chief_workflow_" + Guid.NewGuid().ToString("N") };
            Assert.Contains(connection.Host, new[] { "localhost", "127.0.0.1", "::1" });
            connection.Pooling = false;
            builder.UseNpgsql(connection.ConnectionString);
        }
        else builder.UseInMemoryDatabase(Guid.NewGuid().ToString());
        await using var db = new CSweetDbContext(builder.Options);
        try
        {
            await db.Database.EnsureCreatedAsync();
            var f = await UserActionServiceTests.ChiefAcceptanceFixtureAsync(db);
            var loseCoverageAcknowledgment = outcome == "hire";
            var audit = new TestAuditEventWriter();
            var hiring = new HiringService(db, new OrganizationUserService(db, audit), audit);
            var actions = new UserActionService(db, [new HiringMarketplaceUserActionWorkflowResolver()]);
            var hub = new CommunicationHubService(db, audit, new ChatTurnService(db));
            var permissions = new HashSet<string>(ChiefLeadershipCapabilities.All);
            permissions.UnionWith([PlatformCapabilities.AgentOperatingStateRead, PlatformCapabilities.AgentOperatingStateWrite,
                Wire.PersonalTodoCapabilities.Read, Wire.PersonalTodoCapabilities.Add,
                ChiefOfStaffProfile.ReadCommunicationCapability, ChiefOfStaffProfile.SendCommunicationMessageCapability,
                PlatformCapabilities.UserActionSuggest]);
            var session = new AgentSession("test", "chief", f.Installation.ToString(), f.Organization.ToString(),
                Guid.NewGuid().ToString(), Guid.NewGuid().ToString(),
                new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), permissions, Revision: 1));
            async Task<TResponse> Broker<TRequest, TResponse>(string capability, TRequest input, CancellationToken token)
            {
                if (loseCoverageAcknowledgment && input is AgentOperatingStateWriteRequest { Status: "Acknowledged" })
                    throw new IOException("Simulated interruption after real hiring notification effects, before acknowledgment.");
                // A new service and broker for each request exercises durable reads, not agent memory.
                IPlatformCapabilityHandler[] handlers = [new ChiefLeadershipCapabilityHandler(UserActionServiceTests.ChiefAcceptanceService(db)),
                    new PluginOperationsCapabilityHandler(db, audit),
                    new PersonalTodoCapabilityHandler(db, new PersonalTodoService(db, TimeProvider.System)),
                    new CommunicationHubCapabilityHandler(db, hub, userActions: actions)];
                var handler = handlers.Single(x => x.CanHandle(capability));
                await foreach (var result in handler.HandleAsync(session, new RequestCapability {
                    RequestId = Guid.NewGuid().ToString(), Capability = capability,
                    Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input, Json)) }, token))
                {
                    if (!result.Succeeded)
                    {
                        var error = JsonSerializer.Deserialize<PlatformCapabilityError>(result.Payload.Span, Json)!;
                        throw new PlatformCapabilityException(capability, error.Code, error.Message);
                    }
                    return JsonSerializer.Deserialize<TResponse>(result.Payload.Span, Json)!;
                }
                throw new InvalidOperationException("Missing broker response.");
            }
            var runtime = new AgentTestRuntime()
                .RegisterCapability<SelectHiringCandidateRequest, HiringCandidateSelectionResponse>(HiringAutonomyCapabilities.SelectCandidate,
                    (request, _) => Task.FromResult(new HiringCandidateSelectionResponse(request.RecommendationId,
                        HiringSelectionMode.RecommendCandidates, null, "The owner will select the employee in this workflow.")))
                .RegisterCapability<ReadChiefLeadershipRequest, ChiefLeadershipSnapshot>(ChiefLeadershipCapabilities.Read,
                    (r, t) => Broker<ReadChiefLeadershipRequest, ChiefLeadershipSnapshot>(ChiefLeadershipCapabilities.Read, r, t))
                .RegisterCapability<PresentChiefFocusRequest, PresentedChiefFocus>(ChiefLeadershipCapabilities.Present,
                    (r, t) => Broker<PresentChiefFocusRequest, PresentedChiefFocus>(ChiefLeadershipCapabilities.Present, r, t))
                .RegisterCapability<RecordChiefAssessmentRequest, ChiefCoverageAssessment>(ChiefLeadershipCapabilities.Assess,
                    (r, t) => Broker<RecordChiefAssessmentRequest, ChiefCoverageAssessment>(ChiefLeadershipCapabilities.Assess, r, t))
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
                    (r, t) => Broker<SuggestUserActionRequest, SuggestedUserActionResponse>(PlatformCapabilities.UserActionSuggest, r, t))
                .RegisterCapability<JsonElement, HiringBacklogResponse>(PlatformCapabilities.HiringRecommendationList, async (_, t) =>
                    new(JsonSerializer.Deserialize<HiringRecommendationResponse[]>(JsonSerializer.Serialize(
                        await hiring.ListRecommendationsForInstallationAsync(f.Organization, f.Installation, t), Json), Json)!));
            var context = runtime.CreateContext(f.Organization.ToString(), f.Installation.ToString(),
                new(f.Chief.ToString(), "Chief", null, null, null, [], null, null, null));
            var question = new ChiefCoverageResult("NeedsCoverage", "Unresolved", null,
                "Current platform assignments do not establish product accountability.", "Question", [], Question: "Who owns product decisions?");
            var model = new Model(question);
            if (outcome == "hire") model.Result = new("NeedsCoverage", "Unresolved", null, "Verified product accountability gap.", "Hire", [],
                RoleKey: role, RoleTitle: title, RoleObjective: "Own creative and product outcomes.");
            ChiefOfStaffAgent Agent() => new(model, NullLogger<ChiefOfStaffAgent>.Instance,
                new Orchestrator(() => OperatingFixture(db, f.Organization)));
            if (outcome == "corrected-vacancy")
            {
                var resources = new ResourceChangeService(db, audit);
                T ConvertContract<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
                runtime.RegisterCapability<JsonElement, OrganizationSnapshotResponse>(PlatformCapabilities.OrganizationSnapshotRead,
                    (_, _) => Task.FromResult(OperatingFixture(db, f.Organization).Organization!))
                    .RegisterCapability<ResourceChangeReadRequest, ResourceChangeReadResponse>(PlatformCapabilities.ResourceChangeRead,
                        async (read, ct) => ConvertContract<ResourceChangeReadResponse>(await resources.ReadForInstallationAsync(
                            f.Organization, f.Installation, new(read.RequestId, read.Statuses), ct)))
                    .RegisterCapability<UpsertHiringRecommendationRequest, HiringRecommendationResponse>(PlatformCapabilities.HiringRecommendationUpsert,
                        async (write, ct) => ConvertContract<HiringRecommendationResponse>(await hiring.UpsertRecommendationAsync(
                            f.Organization, f.Installation, ConvertContract<CSweet.Contracts.Core.UpsertHiringRecommendationRequest>(write), ct)));
                var previous = Guid.NewGuid();
                var current = Guid.NewGuid();
                var cancelled = Guid.NewGuid();
                var correction = Guid.NewGuid();
                const string position = "game-engineer";
                ResourceChangeRequestRecord Plan(Guid id, bool active) => new()
                {
                    Id = id, OrganizationId = f.Organization, RequesterOrganizationUserId = f.Hire,
                    RequesterInstallationId = f.Installation, ManagerOrganizationUserId = f.Chief,
                    Status = active ? ResourceChangeRequestStatus.Approved : ResourceChangeRequestStatus.Superseded,
                    SupersedesRequestId = active ? previous : null, CorrectionId = active ? correction : null,
                    Roles = [new() { Id = Guid.NewGuid(), RoleKey = position, Title = "Engineer", Priority = 1,
                        Purpose = active ? "Build the approved slice" : "Build the game", Headcount = 1,
                        ChangeKind = active ? "Modify" : "Add" }]
                };
                db.AddRange(Plan(previous, false), Plan(current, true),
                    new WorkforcePlan { Id = cancelled, OrganizationId = f.Organization, RequestingInstallationId = f.Installation,
                        Status = ProposalStatus.Cancelled, RoleKey = position, Headcount = 1, SourceResourceChangeRequestId = previous },
                    new StaffingCorrection { Id = correction, OrganizationId = f.Organization, RecommendationId = cancelled,
                        SourceRequestId = previous, ReplacementRequestId = current, RoleKey = position, Status = "Completed" });
                await db.SaveChangesAsync();
                var delivery = Guid.NewGuid();
                var approved = new ResourceChangeDecisionEvent(current, f.Organization, f.Hire, f.Chief, "Approved", DateTimeOffset.UtcNow);
                Guid? accepted = null;
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    db.ChangeTracker.Clear();
                    var host = new CSweet.Agent.Testing.AgentTestHost(Agent(), runtime, context.Identity,
                        f.Organization.ToString(), f.Installation.ToString());
                    var result = await host.DeliverEventAsync(ManagementEvents.ResourceChangeDecided, approved, delivery);
                    Assert.True(result.Succeeded, result.Error);
                    var open = await db.WorkforcePlans.SingleAsync(x => x.Status == ProposalStatus.Pending);
                    accepted ??= open.Id;
                    Assert.Equal(accepted, open.Id);
                    Assert.Equal(position, open.RoleKey);
                    Assert.Equal(current, open.SourceResourceChangeRequestId);
                    Assert.Equal(1, open.Headcount);
                    Assert.Equal(ProposalStatus.Cancelled, (await db.WorkforcePlans.SingleAsync(x => x.Id == cancelled)).Status);
                }
                Assert.Equal(0, model.Calls);
                return;
            }
            async Task Wake()
            {
                var agent = Agent();
                var configured = await runtime.ExecuteCapabilityAsync(agent, AgentConfigurationCapabilities.Update,
                    new UpdateAgentConfigurationRequest(new Dictionary<string, JsonElement>
                    {
                        ["llmProviderId"] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString()),
                        ["llmModel"] = JsonSerializer.SerializeToElement("fixture-model"),
                        ["businessOperatingProfile"] = JsonSerializer.SerializeToElement(game ? "game-studio" : "general")
                    }));
                Assert.True(configured.Succeeded);
                var host = new CSweet.Agent.Testing.AgentTestHost(agent, runtime, context.Identity,
                    f.Organization.ToString(), f.Installation.ToString());
                var delivered = await host.DeliverEventAsync(ChiefLeadershipCapabilities.Changed, new { });
                Assert.True(delivered.Succeeded, delivered.Error);
            }

            var focus = await context.Platform.ChiefLeadership.PresentAsync(new(game ? "game-studio" : "general", 1, f.Conversation, f.Message,
                [new(domain, title, "Selected accountability", 1), new(continuationDomain, "Next area", "Validate remaining needs", 2)], 0, "present"));
            var answer = await new ExecutiveDecisionService(db, new ChatTurnService(db)).AnswerAsync(f.Organization, f.Conversation,
                focus.DecisionId!.Value, f.Owner, new(domain, null, "native-focus"));
            Assert.True(answer.Succeeded, answer.Message);
            await new ChatTurnService(db).CompleteAsync(answer.Turn!.Id, f.Message, false);
            db.ChangeTracker.Clear();
            if (creative)
            {
                var ready = await context.Platform.ChiefLeadership.ReadAsync();
                Assert.True(ready.ProactiveEnabled); Assert.Null(ready.ConfigurationBlock);
                Assert.Equal(domain, ready.Focus!.DomainId); Assert.NotNull(ready.NextAssessmentId);
                Assert.Equal(0, model.Calls); Assert.Empty(await db.WorkforcePlans.ToListAsync());
            }
            // Miss the callback entirely: the next wake recovers the immutable native answer.
            if (outcome == "hire")
            {
                await Assert.ThrowsAsync<IOException>(Wake);
                loseCoverageAcknowledgment = false;
                db.ChangeTracker.Clear();
            }
            await Wake();
            var waiting = await context.Platform.ChiefLeadership.ReadAsync();
            var product = waiting.Assessments.Single(x => x.DomainId == domain);
            Assert.Equal(outcome == "hire" ? "WaitingHire" : "WaitingDecision", product.ExecutionStatus);
            Assert.Null(waiting.NextAssessmentId);
            Assert.Equal(outcome == "hire" ? 1 : 0, await db.WorkforcePlans.CountAsync());
            Assert.Equal(WorkTaskStatus.Running, (await db.CoreWorkTasks.SingleAsync(x => x.Id == product.WorkItemId)).Status);
            await Wake(); // duplicate/out-of-order hint while waiting has no new model/effect
            Assert.Equal(creative ? 0 : 1, model.Calls);
            if (outcome == "hire")
            {
                Assert.Single(await db.SuggestedUserActions.ToListAsync());
                Assert.Equal(role, (await db.WorkforcePlans.SingleAsync()).RoleKey);
                await hiring.ResolveRecommendationAsync(f.Organization, f.Installation, new(product.RecommendationId!.Value, f.Hire, "fulfill"));
                db.LeadershipAssignments.Add(new() { Id = Guid.NewGuid(), OrganizationId = f.Organization, OrganizationUserId = f.Hire,
                    PositionKey = role, StartsAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync();
            }
            else
            {
                var decision = await new ExecutiveDecisionService(db, new ChatTurnService(db)).AnswerAsync(f.Organization, f.Conversation,
                    product.DecisionId!.Value, f.Owner, new(outcome, null, "coverage-choice"));
                Assert.True(decision.Succeeded, decision.Message);
                await new ChatTurnService(db).CompleteAsync(decision.Turn!.Id, f.Message, false);
            }
            db.ChangeTracker.Clear();
            // Interrupt after the owner's commit but before the agent callback.
            if (outcome == "hire")
            {
                model.Result = new("AdequatelyCovered", "Combined", f.Hire, "The assigned manager owns product outcomes with capacity for this scope.", "None", [f.Hire]);
                await Wake();
            }
            // Completion returns control to the owner. Duplicate wakes and process
            // restarts cannot activate the next area or infer another hire.
            var callsAfterCoverage = model.Calls;
            await Wake(); await Wake();
            var choosing = await context.Platform.ChiefLeadership.ReadAsync();
            Assert.Null(choosing.NextAssessmentId);
            Assert.Equal(callsAfterCoverage, model.Calls);
            Assert.Equal("Backlog", choosing.Assessments.Single(x => x.DomainId == continuationDomain).ExecutionStatus);
            var nextPrompts = await db.ChiefFocusPrompts.Where(x => x.Purpose == "NextFocus").ToListAsync();
            if (outcome == "external") Assert.Empty(nextPrompts);
            else
            {
                var nextPrompt = Assert.Single(nextPrompts);
                var card = await db.ExecutiveDecisions.SingleAsync(x => x.Id == nextPrompt.Id);
                using var options = JsonDocument.Parse(card.OptionsJson);
                var ids = options.RootElement.GetProperty("options").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToArray();
                Assert.Equal(new[] { continuationDomain, "not-now" }, ids);
                var nextAnswer = await new ExecutiveDecisionService(db, new ChatTurnService(db)).AnswerAsync(f.Organization, f.Conversation,
                    card.Id, f.Owner, new(continuationDomain, null, "next-focus-choice"));
                Assert.True(nextAnswer.Succeeded, nextAnswer.Message);
                await new ChatTurnService(db).CompleteAsync(nextAnswer.Turn!.Id, f.Message, false);
                db.ChangeTracker.Clear();
            }
            model.Result = new("NotApplicable", "Unresolved", null, "No additional research responsibility in the current scope.", "None", []);
            await Wake(); await Wake();
            var final = await context.Platform.ChiefLeadership.ReadAsync();
            var finalProduct = final.Assessments.Single(x => x.Id == product.Id);
            Assert.Equal(outcome == "external" ? "Blocked" : "Complete", finalProduct.ExecutionStatus);
            Assert.Equal(outcome == "external" ? WorkTaskStatus.Blocked : WorkTaskStatus.Completed,
                (await db.CoreWorkTasks.SingleAsync(x => x.Id == product.WorkItemId)).Status);
            Assert.Equal(outcome == "external" ? 1 : creative ? 1 : outcome == "hire" ? domain == "product" ? 2 : 3 : 2, model.Calls);
            Assert.Equal(outcome == "hire" ? 1 : 0, await db.WorkforcePlans.CountAsync());
            Assert.Equal(outcome == "hire" || outcome == "external" ? 2 : 3, await db.ChiefFocusPrompts.CountAsync());
            Assert.Equal(outcome == "external" ? 1 : 2, await db.ChiefFocusRecords.CountAsync());
            Assert.Equal(2, await db.CoreWorkTasks.CountAsync(x => x.CorrelationId!.StartsWith("chief-assessment:")));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class Model(ChiefCoverageResult result) : IChatClient, IAgentLlmClientFactory
    {
        public ChiefCoverageResult Result = result;
        public int Calls;
        public Task<IChatClient> CreateChatClientAsync(AgentLlmSelection selection, CancellationToken cancellationToken = default) => Task.FromResult<IChatClient>(this);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); Calls++; return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(Result, Json)))); }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? key = null) => null;
        public void Dispose() { }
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
    private sealed class ChiefPostgresFactAttribute : FactAttribute
    {
        public ChiefPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSWEET_HIRING_TEST_POSTGRES")))
                Skip = "Set CSWEET_HIRING_TEST_POSTGRES to a disposable loopback PostgreSQL test server.";
        }
    }
}
