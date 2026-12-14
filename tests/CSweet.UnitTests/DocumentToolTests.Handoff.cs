using System.Text.Json;
using CSweet.Agent.Testing;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Infrastructure.Core;
using CSweet.UI.Components;
using Microsoft.EntityFrameworkCore;
using Sdk = CSweet.Agent.SDK;

namespace CSweet.UnitTests;

public sealed partial class DocumentToolTests
{
    [Fact, Trait("Category", "AgentHarness")]
    public async Task AgentStoryboardSurvivesRestartRedeliveryAndToolRemoval()
    {
        var (org, actor) = await Owner();
        var preview = await Preview(Example());
        var tool = await Installations.InstallAsync(preview.ImportId, Approval(org, preview));
        var installation = Guid.NewGuid();
        var author = Guid.NewGuid();
        _db.CoreOrganizationUsers.Add(new OrganizationUser
        {
            Id = author, DisplayName = "Author", OrganizationId = org, AgentInstallationId = installation,
            EmployeeType = EmployeeType.Agent, IsActive = true
        });
        _db.ScopedActionGrants.Add(new()
        {
            Id = Guid.NewGuid(), OrganizationId = org, SubjectKind = GrantSubjectKind.AgentInstallation,
            SubjectId = installation, ScopeKind = GrantScopeKind.Organization, ScopeId = org, Action = ArtifactActions.Create
        });
        await _db.SaveChangesAsync();
        var docs = new ArtifactDocumentService(_db, _audit, TimeProvider.System);
        var delivery = Guid.NewGuid();
        var message = new Sdk.CommunicationMessageReceivedEvent(Guid.NewGuid(), Guid.NewGuid().ToString(),
            actor.ApplicationUserId.ToString(), "## Arrival\nTrain\n## Departure\nShip", null, Guid.NewGuid(), 1, Guid.NewGuid());
        async Task Deliver()
        {
            var handler = new ArtifactCapabilityHandler(_db, docs, _audit, TimeProvider.System);
            var session = new AgentSession("session", "test.author", installation.ToString(), org.ToString(), "runtime", "tick",
                new(new HashSet<string>(), new HashSet<string>(), new HashSet<string> { Sdk.PlatformCapabilities.ArtifactCreate }, 1));
            var runtime = new Sdk.AgentTestRuntime().RegisterCapability<JsonElement, JsonElement>(
                Sdk.PlatformCapabilities.ArtifactCreate, async (input, ct) =>
                {
                    var request = new RequestCapability { RequestId = Guid.NewGuid().ToString(),
                        Capability = Sdk.PlatformCapabilities.ArtifactCreate, Payload = JsonPayload.From(JsonSerializer.SerializeToUtf8Bytes(input)) };
                    await foreach (var response in handler.HandleAsync(session, request, ct))
                    {
                        Assert.True(response.Succeeded, response.Error?.ToString());
                        return JsonSerializer.Deserialize<JsonElement>(response.Payload.Span);
                    }
                    throw new InvalidOperationException("Missing document receipt.");
                });
            var host = new AgentTestHost(new Author(), runtime, businessId: org.ToString(), installationId: installation.ToString());
            Assert.True((await host.DeliverEventAsync(Sdk.CommunicationEvents.MessageReceived, message, delivery)).Succeeded);
        }
        await Deliver();
        var created = await _db.CoreArtifacts.AsNoTracking().SingleAsync();
        var read = (await docs.GetAsync(org, actor, created.Id))!;
        var storyboard = Assert.Single(read.Views);
        var cards = new DocumentSections(read.LatestRevision.Content, storyboard.View.HeadingLevel);
        Assert.Equal("Arrival", cards.Items[0].Title);
        Assert.Equal("Departure", cards.Items[1].Title);
        var draft = await docs.ReviseAsync(org, actor, created.Id, new(read.LatestRevision.Id, cards.Move(1, 0), "reorder"));
        await Installations.RemoveAsync(tool.Id);
        _db.ChangeTracker.Clear();
        await Deliver();
        var after = (await docs.GetAsync(org, actor, created.Id))!;
        Assert.Empty(after.Views);
        Assert.Equal(created.Id, (await _db.CoreArtifacts.SingleAsync()).Id);
        Assert.Equal(2, after.Revisions.Count);
        Assert.Equal(installation, (await _db.ArtifactRevisions.SingleAsync(x => x.Id == read.LatestRevision.Id)).CreatedByAgentInstallationId);
        Assert.Equal(draft.Id, after.LatestRevision.Id);
        Assert.StartsWith("## Departure", after.LatestRevision.Content);
    }

    private sealed class Author : Sdk.CSweetAgentBase
    {
        public override string AgentId => "test.author";
        public override string Version => "1.0.0";
        public override async Task HandleEventAsync(Sdk.AgentEventEnvelope envelope, Sdk.AgentRuntimeContext context, CancellationToken ct)
        {
            var message = envelope.Data.Deserialize<Sdk.CommunicationMessageReceivedEvent>(JsonSerializerOptions.Web)!;
            await context.Platform.Artifacts.CreateAsync(new("Journey", message.Message, "storyboard", $"board-{envelope.EventId}"), ct);
        }
    }
}
