using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.BusinessAffairs.PublicResearchSpecialist;
using CSweet.Agent.BusinessAffairs.FilingCoordinator;
using System.Text.RegularExpressions;
using CSweet.Agent.ChiefBusinessAffairsOfficer;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.ConnectionService.Protocol;
using Formation = CSweet.Agent.BusinessAffairs.FormationCoordinator.ChecklistAgent;
using Inventory = CSweet.Agent.BusinessAffairs.IPRecordsSpecialist.ChecklistAgent;
using Records = CSweet.Agent.BusinessAffairs.RecordsCoordinator.ChecklistAgent;

namespace CSweet.BusinessAffairsWorkflow.Tests;

[Trait("Category", "AgentHarness")]
public sealed partial class BusinessAffairsJourneyTests
{
    private readonly AgentTestRuntime platform = new();
    private readonly Guid self = Guid.NewGuid(), owner = Guid.NewGuid(), chat = Guid.NewGuid(), docId = Guid.NewGuid();
    private readonly List<string> sent = [], providers = [];
    private readonly List<CreateArtifactDocument> documents = [];
    private readonly List<(string Capability, JsonElement Arguments)> requests = [];
    private readonly List<string> downloads = [];
    private string? fault;
    private bool authorized = true;

    private async Task BindAsync(string? topic)
    {
        var manager = new BusinessAffairsOfficer();
        var manifest = await AgentManifestLoader.LoadAsync($"manifests/{manager.GetType().Namespace}.json", default);
        _ = new OperatingStateFixture(platform);
        foreach (var agent in new CSweetAgentBase[] { new Formation(), new Inventory(), new Records(), new ResearchAgent(), new FilingAgent() })
        {
            var provider = await AgentManifestLoader.LoadAsync($"manifests/{agent.GetType().Namespace}.json", default);
            Assert.Equal(agent.AgentId, provider.Id);
            Assert.Equal(agent.Version, provider.Version);
            var capability = Assert.Single(provider.Provides);
            Assert.Contains(capability.Name, manifest.RequestedCapabilities);
            ManagedRequestSchemaValidator.ValidateSchema(capability.InputSchema);
            ManagedRequestSchemaValidator.ValidateSchema(capability.OutputSchema);
            providers.Add(capability.Name);
            platform.RegisterCapability<JsonElement, JsonElement>(capability.Name, async (args, ct) =>
            {
                ManagedRequestSchemaValidator.Validate(args, capability.InputSchema);
                if (topic != null && agent is not ResearchAgent and not FilingAgent)
                    Assert.Equal(topic, args.GetProperty("topic").GetString());
                Assert.DoesNotContain("2028-05-26", args.GetRawText());
                Assert.DoesNotContain(owner.ToString(), args.GetRawText());
                Assert.DoesNotContain("private-history", args.GetRawText());
                sent.Add(args.GetProperty("idempotencyKey").GetString()!);
                requests.Add((capability.Name, args.Clone()));
                var transport = new AgentTestRuntime();
                if (agent is ResearchAgent)
                    transport.RegisterCapability<JsonElement, object>(WebCapabilities.Fetch, (get, _) =>
                    {
                        Assert.Equal(3, get.EnumerateObject().Count());
                        Assert.Equal("CSweet-PublicResearch/0.1", get.GetProperty("headers").GetProperty("User-Agent").GetString());
                        Assert.Equal("GET", get.GetProperty("method").GetString());
                        var url = get.GetProperty("url").GetString()!;
                        downloads.Add(url);
                        var body = Page(url);
                        return Task.FromResult<object>(new
                        {
                            statusCode = 200, finalUrl = fault == "redirect" ? "https://example.org/" : url,
                            contentType = "text/html", body, truncated = false
                        });
                    });
                var host = new AgentTestHost(agent, transport);
                var result = await host.ExecuteCapabilityAsync(capability.Name, args, cancellationToken: ct);
                if (fault == "redirect" && agent is ResearchAgent)
                {
                    Assert.False(result.Succeeded);
                    throw new PlatformCapabilityException(capability.Name, PlatformCapabilityErrorCode.Denied, "Unconfirmed page");
                }
                Assert.True(result.Succeeded, result.Error);
                ManagedRequestSchemaValidator.Validate(result.Value!.Value, capability.OutputSchema);
                // Simulate a broken binding or a change between dispatch and acceptance.
                if (fault == "revoked" && agent is ResearchAgent) authorized = false;
                var response = JsonNode.Parse(result.Value.Value.GetRawText())!;
                if (agent is ResearchAgent && fault == "expired") response["checkedAt"] = DateTimeOffset.UtcNow.AddDays(-2);
                if (agent is FilingAgent && fault == "packet") response["packetHash"] = new string('0', 64);
                if (agent is FilingAgent && fault == "source") response["sourceHash"] = new string('0', 64);
                if (agent is FilingAgent && fault == "representation") response["steps"]![0] = "patent-center";
                if (agent is FilingAgent && fault == "authority") response["submitted"] = true;
                return JsonSerializer.SerializeToElement(response);
            });
        }
        Assert.Equal(5, providers.Distinct().Count());
        platform.RegisterCapability<JsonElement, CommunicationHub>(CommunicationCapabilities.ChatRead, (_, _) =>
            Task.FromResult(new CommunicationHub(self, self, false, true,
                [new(chat, "DM", null, true, true, false, false, DateTimeOffset.UtcNow,
                    [new(self, "Manager", "Agent", "Employee"), new(owner, "CEO", "Human", "Employee")], null, null, 0)])));
        platform.RegisterCapability<JsonElement, object>(PlatformCapabilities.FinanceProfileRead, (_, _) =>
            Task.FromResult<object>(new { executiveIds = authorized ? new[] { owner } : Array.Empty<Guid>() }));
        platform.RegisterCapability<CreateArtifactDocument, ArtifactDocument>(PlatformCapabilities.ArtifactCreate, (request, _) =>
        {
            documents.Add(request);
            return Task.FromResult(new ArtifactDocument(docId, request.Title, "Report", "Draft", null, null, null, chat, null, []));
        });
    }

    private static byte[] Page(string url)
    {
        var content = url switch
        {
            "https://www.sba.gov/counseling/launch-your-business/" => "<h1>Launch your business</h1>Register your business · Apply for licenses and permits",
            "https://www.sba.gov/counseling/manage-your-business/" => "<h1>Manage your business</h1>Stay legally compliant",
            "https://www.sos.ca.gov/business-programs/business-entities" => "<h1>Business Entities</h1>Name Reservations",
            "https://corp.delaware.gov/howtoform/" => "<h1>How to Form a New Business Entity</h1>Registered Agent",
            "https://sos.wyo.gov/Business/Default.aspx" => "<h1>Business &amp; UCC Center</h1>Registered Agent Information",
            "https://www.uspto.gov/patents/basics/patent-process-overview" => "<h1>How to apply for a patent</h1>Patent Center",
            "https://www.uspto.gov/trademarks/basics" => "<h1>Trademark basics</h1>Trademark examples",
            "https://www.copyright.gov/registration/" => "<h1>Registration Portal</h1>Electronic Copyright Office",
            _ => throw new InvalidOperationException("Unexpected public request")
        };
        return Encoding.UTF8.GetBytes($"<html><body>{content}<aside>private-history</aside></body></html>");
    }

    private async Task<string> Say(string input, Guid? replay = null, CSweetAgentBase? manager = null)
    {
        var turn = replay ?? Guid.NewGuid();
        var host = new AgentTestHost(manager ?? new BusinessAffairsOfficer(), platform,
            new(self.ToString(), "Manager", null, "Manager", null, [], null, null, null));
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived, new
        {
            turnId = turn, messageId = turn, conversationId = chat.ToString(), userId = owner.ToString(),
            message = "private-history", currentMessageContent = input,
            context = new Dictionary<string, string> { [CommunicationMessageContextKeys.SenderOrganizationUserId] = owner.ToString() }
        }, turn);
        Assert.True(result.Succeeded, result.Error);
        return platform.Progress.Last().GetProperty("delta").GetString()!;
    }

    private static string Command(string packet, string action)
    {
        var command = Regex.Match(packet, action + " [0-9a-f]{12}");
        Assert.True(command.Success, packet);
        return command.Value;
    }

    [Theory]
    [InlineData("formation", "state DE;structure llc;have location;have name", "registered agent instructions")]
    [InlineData("formation", "state CA;structure sole;have name;have location", "local permits")]
    [InlineData("formation", "state WY;structure corporation;have agent", "governing records")]
    [InlineData("formation", "state OR;structure partnership;have partners", "operating locations")]
    [InlineData("patent", "applicant company;disclosed yes;have timeline", "applicant identity")]
    [InlineData("patent", "applicant individual;disclosed no;have contributors", "prototype records")]
    [InlineData("copyright", "have creators", "publication records")]
    [InlineData("trademark", "have timeline", "associated goods")]
    [InlineData("license", "have terms", "attribution instructions")]
    [InlineData("permit", "due 2028-05-26 notice", "original dated notice")]
    [InlineData("annual-report", "have instructions", "later response")]
    [InlineData("agreement", "due 2028-05-26 agreement;have copy", "signed copy")]
    [InlineData("privacy", "have purposes", "data category")]
    [InlineData("governance", "have agenda", "governing records")]
    public async Task OwnerPacketReachesOneSpecialistAndOneDocumentAcrossReplay(string topic, string inputs, string check)
    {
        await BindAsync(topic);
        await Say("start " + topic);
        var previous = Command(await Say("packet"), "share");
        foreach (var input in inputs.Split(';')) await Say(input);
        await Say(previous);
        Assert.Empty(sent);
        var preview = await Say("packet");
        var request = Command(preview, "share");
        var reviewTurn = Guid.NewGuid();
        Assert.Contains("Specialist follow-up", await Say(request, reviewTurn));
        await Say(request, reviewTurn);
        Assert.Single(sent);
        Assert.Contains(check, await Say("status"));
        await Say(Command(preview, "document"));
        Assert.Empty(documents);
        var document = Command(await Say("packet"), "document");
        var docTurn = Guid.NewGuid();
        Assert.Contains(docId.ToString(), await Say(document, docTurn));
        await Say(document, docTurn);
        var draft = Assert.Single(documents);
        Assert.Equal(owner, draft.StewardOrganizationUserId);
        Assert.Equal(chat, draft.OriginConversationId);
        Assert.Contains(check, draft.Content);
        Assert.DoesNotContain("private-history", draft.Content);
        if (inputs.Contains("due ")) Assert.Contains("2028-05-26", draft.Content);
        Assert.Single(platform.Calls, c => providers.Contains(c.Capability));
    }
}
