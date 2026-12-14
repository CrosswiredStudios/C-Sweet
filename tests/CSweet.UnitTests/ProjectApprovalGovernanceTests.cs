using System.Text.Json;
using CSweet.Application.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using Microsoft.EntityFrameworkCore;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;

namespace CSweet.UnitTests;

public sealed class ProjectApprovalGovernanceTests
{
    private static ProjectApprovalGovernance.Decision Command(ActionProposal proposal, string kind = "Approve") =>
        new(proposal.Id, kind, "Reviewed against the accepted outcome.", new string('b', 64), "plan", "review:" + proposal.Id.ToString("N") + ":" + kind);

    [Fact]
    public async Task BrokerAcceptsNullDiscoveryIdAndRequiresReviewedCapabilityGrant()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, DisplayName = "Naomi",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id };
        producer.ReportsToOrganizationUserId = manager.Id; db.Add(manager); await db.SaveChangesAsync();
        var handler = new PluginOperationsCapabilityHandler(db, new TestAuditEventWriter());
        var request = new RequestCapability { RequestId = "read", Capability = ProjectApprovalGovernance.ReadCapability,
            Payload = JsonPayload.FromUtf8("{\"proposalId\":null}") };
        foreach (var granted in new[] { false, true })
        {
            var session = new AgentSession("session", "director", manager.AgentInstallationId.Value.ToString(), owner.OrganizationId.ToString(), "runtime", "tick",
                new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), granted ? new HashSet<string> { request.Capability } : new HashSet<string>(), 1));
            var responses = new List<CapabilityResult>();
            await foreach (var response in handler.HandleAsync(session, request, default)) responses.Add(response);
            var result = Assert.Single(responses);
            Assert.Equal(granted, result.Succeeded);
            if (granted)
            {
                using var body = JsonDocument.Parse(result.Payload.ToStringUtf8());
                Assert.Equal(proposal.Id, Assert.Single(body.RootElement.EnumerateArray()).GetProperty("proposalId").GetGuid());
            }
        }
    }

    private sealed class Reviewer(ProjectApprovalGovernance.Decision command) : CSweetAgentBase
    {
        public override string AgentId => "test.project.reviewer";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(AgentEventEnvelope envelope, AgentRuntimeContext context, CancellationToken ct)
        {
            Assert.Equal(command.ProposalId, envelope.Data.GetProperty("proposalId").GetGuid());
            await context.Platform.InvokeAsync<ProjectApprovalGovernance.Decision, JsonElement>(
                ProjectApprovalGovernance.DecideCapability, command, ct);
        }
    }

    [Fact, Trait("Category", "AgentHarness")]
    public async Task LongProjectReviewCreatesOneProjectAndPreservesTheFullDecisionAfterRedelivery()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, DisplayName = "Naomi",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id };
        producer.ReportsToOrganizationUserId = manager.Id; db.Add(manager);
        db.WorkstreamProfileDefinitions.Add(new() { Id = Guid.NewGuid(), Key = "video-game", Version = 1, DefinitionDigest = "profile-digest",
            MetadataSchemaJson = "{\"type\":\"object\"}", DefinitionJson = "{\"lifecycle\":{\"stages\":[{\"key\":\"Concept\"}]}}" });
        using var binding = JsonDocument.Parse(proposal.PayloadJson);
        var fields = binding.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        fields["profileDefinitionDigest"] = JsonSerializer.SerializeToElement("profile-digest");
        proposal.PayloadJson = JsonSerializer.Serialize(fields); await db.SaveChangesAsync();
        var service = new ProjectApprovalGovernance(db);
        var executor = new WorkstreamManagedActionExecutor(db, TimeProvider.System);
        using var stream = GetType().Assembly.GetManifestResourceStream("prism-break-project-review.json")!;
        using var verdict = await JsonDocument.ParseAsync(stream);
        var comment = verdict.RootElement.GetProperty("rationale").GetString()!;
        Assert.Equal(4219, comment.Length);
        var command = Command(proposal, verdict.RootElement.GetProperty("decisionKind").GetString()!) with { Comment = comment };
        const string capability = ProjectApprovalGovernance.DecideCapability;
        var schema = McpToolCatalog.Registered.Single(t => t.Capability == capability).InputSchema;
        Assert.False(schema.GetProperty("properties").GetProperty("comment").TryGetProperty("maxLength", out _));
        var handler = new PluginOperationsCapabilityHandler(db, new TestAuditEventWriter(), [executor]);
        var session = new AgentSession("session", "test.project.reviewer", manager.AgentInstallationId.Value.ToString(),
            owner.OrganizationId.ToString(), "runtime", "tick",
            new AuthorizedAgentGrant(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { capability }, 1));
        service.QueueWake(proposal, manager.AgentInstallationId, ProjectApprovalGovernance.RequestedEvent, "requested");
        await db.SaveChangesAsync();
        var wake = Assert.Single(db.AgentPlatformEventOutbox);
        foreach (var attempt in new[] { 1, 2 })
        {
            db.ChangeTracker.Clear();
            var runtime = new AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(capability, async (input, ct) =>
            {
                var request = new RequestCapability { RequestId = $"review-{attempt}", Capability = capability,
                    Payload = JsonPayload.FromUtf8(input.GetRawText()) };
                Assert.Null(McpGatewayEndpoints.ValidateToolInput(request.RequestId, input, schema, capability));
                var responses = new List<CapabilityResult>();
                await foreach (var response in handler.HandleAsync(session, request, ct)) responses.Add(response);
                var result = Assert.Single(responses);
                Assert.True(result.Succeeded, result.Error);
                return result.Payload.ToElement();
            });
            var host = new AgentTestHost(new Reviewer(command), runtime, businessId: session.BusinessId,
                installationId: session.InstallationId);
            var delivery = await host.DeliverEventAsync(wake.EventType, JsonSerializer.Deserialize<JsonElement>(wake.DataJson), wake.Id);
            Assert.True(delivery.Succeeded, delivery.Error);
            Assert.Equal(comment, Assert.Single(await service.ReadAsync(producer, proposal.Id)).Decision!.Comment);
        }
        var notifications = db.AgentPlatformEventOutbox.Where(x => x.EventType == ProjectApprovalGovernance.DecidedEvent).ToArray();
        Assert.Equal(2, notifications.Length);
        Assert.Single(notifications, x => x.TargetInstallationId == manager.AgentInstallationId);
        Assert.Single(notifications, x => x.TargetInstallationId == producer.AgentInstallationId);
        var project = Assert.Single(db.Workstreams);
        Assert.Equal(proposal.Id, project.SourceProposalId);
        Assert.Equal(producer.Id, project.AccountableManagerOrganizationUserId);
        Assert.Equal(WorkstreamStatus.Approved, project.Status);
        Assert.Equal(project.Id, Assert.Single(await service.ReadAsync(producer, proposal.Id)).Decision!.ProjectId);
    }

    [Fact]
    public async Task AgentManagerApprovalExecutesOnceAndOwnerCannotBypassManager()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, DisplayName = "Naomi",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id };
        producer.ReportsToOrganizationUserId = manager.Id; db.Add(manager); await db.SaveChangesAsync();
        var service = new ProjectApprovalGovernance(db); var executor = new Executor();
        Assert.False(await service.CanDecideAsync(proposal, owner));
        Assert.True(await service.CanDecideAsync(proposal, manager));
        Assert.Empty(await service.ReadAsync(owner, null));
        Assert.Equal("Unlimited", Assert.Single(await service.ReadAsync(manager, null)).Spending.Mode);
        await service.DecideAsync(manager, Command(proposal), [executor]);
        await service.DecideAsync(manager, Command(proposal), [executor]);
        Assert.Equal(1, executor.Calls); Assert.Equal(ProposalStatus.Approved, proposal.Status);
        var receipt = Assert.Single(await service.ReadAsync(producer, proposal.Id)).Decision;
        Assert.Equal(executor.ProjectId, receipt!.ProjectId);
        Assert.Equal(manager.Id, receipt.ActorId);
        Assert.Contains(db.AgentPlatformEventOutbox, x => x.TargetInstallationId == producer.AgentInstallationId && x.EventType == ProjectApprovalGovernance.DecidedEvent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(manager, Command(proposal) with { Comment = "Different command" }, [executor]));
    }

    [Fact]
    public async Task EscalationReassignsExactProposalAndPreservesRationaleAndReplay()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, DisplayName = "Naomi",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id };
        producer.ReportsToOrganizationUserId = manager.Id; db.Add(manager); await db.SaveChangesAsync();
        var service = new ProjectApprovalGovernance(db);
        var command = Command(proposal, "Escalate") with { Comment = new string('a', 12000) + " end of review" };
        await service.DecideAsync(manager, command, []);
        await service.DecideAsync(manager, command, []);
        Assert.Equal(ProposalStatus.Pending, proposal.Status);
        Assert.DoesNotContain(command.Comment, proposal.Summary);
        Assert.False(await service.CanDecideAsync(proposal, manager)); Assert.True(await service.CanDecideAsync(proposal, owner));
        Assert.Equal(manager.Id, Assert.Single(await service.ReadAsync(owner, null)).Escalation!.EscalatedBy);
        var card = await new ProjectApprovalReader(db).ReadAsync(owner.OrganizationId, owner.Id, proposal.Id);
        Assert.Contains(command.Comment, card!.ProjectCreation!.Rationale);
        await service.DecideAsync(owner, Command(proposal), [new Executor()]);
        Assert.Equal(ProposalStatus.Approved, proposal.Status);
    }

    [Theory]
    [InlineData("RequestRevision", ProposalStatus.Cancelled)]
    [InlineData("Reject", ProposalStatus.Rejected)]
    [InlineData("Withdraw", ProposalStatus.Cancelled)]
    public async Task NonApprovalPreservesFeedbackWithoutExecution(string kind, ProposalStatus status)
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var service = new ProjectApprovalGovernance(db); var executor = new Executor();
        await service.DecideAsync(kind == "Withdraw" ? producer : owner, Command(proposal, kind), [executor]);
        Assert.Equal(status, proposal.Status); Assert.Equal(0, executor.Calls);
        Assert.Equal(kind, Assert.Single(await service.ReadAsync(producer, proposal.Id)).Decision!.Decision);
    }

    [Fact]
    public async Task StaleBindingAndExecutorFailureRemainPending()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, _, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var service = new ProjectApprovalGovernance(db); var executor = new Executor { Fails = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(owner, Command(proposal) with { PayloadHash = "stale" }, [executor]));
        Assert.Equal(0, executor.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(owner, Command(proposal), [executor]));
        Assert.Equal(ProposalStatus.Pending, proposal.Status);
        Assert.DoesNotContain(db.PluginOperationalStates, x => x.Kind == ProjectApprovalReader.ReceiptKind);
    }

    [Fact]
    public async Task LimitedBudgetRequiresAmountAndCurrencyBeforeAgentApproval()
    {
        await using var db = ProjectApprovalReviewTests.Database();
        var (owner, producer, proposal, _) = await ProjectApprovalReviewTests.Seed(db);
        var manager = new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = owner.OrganizationId, DisplayName = "Naomi",
            AgentInstallationId = Guid.NewGuid(), EmployeeType = EmployeeType.Agent, ReportsToOrganizationUserId = owner.Id };
        producer.ReportsToOrganizationUserId = manager.Id; db.Add(manager);
        db.AgentInstallationConfigurations.Add(new() { AgentInstallationId = manager.AgentInstallationId.Value,
            SettingsJson = JsonSerializer.Serialize(new { maximumProjectBudget = 100, projectBudgetCurrency = "USD" }) });
        await db.SaveChangesAsync();
        var service = new ProjectApprovalGovernance(db); var executor = new Executor();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(manager, Command(proposal), [executor]));
        Assert.Equal(0, executor.Calls); Assert.Equal(ProposalStatus.Pending, proposal.Status);
        await service.DecideAsync(manager, Command(proposal, "Escalate"), []);
        Assert.True(await service.CanDecideAsync(proposal, owner));
    }

    private sealed class Executor : IManagedActionExecutor
    {
        public int Calls; public bool Fails; public Guid ProjectId = Guid.NewGuid();
        public bool CanExecute(string type) => type == ProjectApprovalReader.ActionType;
        public Task<ManagedActionExecutionResult> ExecuteAsync(ActionProposal proposal, OrganizationUser actor, CancellationToken ct = default)
        { Calls++; if (Fails) throw new InvalidOperationException("Execution failed."); return Task.FromResult(new ManagedActionExecutionResult(ProjectId, 1, "Created")); }
    }
}
