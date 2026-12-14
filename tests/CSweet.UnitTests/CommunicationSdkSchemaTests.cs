using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;
using CSweet.Contracts.Communications;

namespace CSweet.UnitTests;

public sealed class CommunicationSdkSchemaTests
{
    [Fact]
    public void SdkDecisionContentHasNoBrokerLengthLimit()
    {
        var text = new string('x', 100_000);
        var request = new AskUserRequest(Guid.NewGuid(), Guid.NewGuid(), text,
            [new("proceed", text, text), new("revise", "Revise")], "proceed", "direction");
        Validate(CommunicationHubCapabilities.AskUser,
            JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void LongAgentHandoffKeepsTheFullMessageAndStillValidatesTheDeliveryKey()
    {
        var text = new string('x', 40_000) + " end";
        var start = new StartAgentCoordinationRequest(Guid.NewGuid(), text, text, [text], text,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "initial");
        var reply = new RespondToAgentCoordinationRequest(Guid.NewGuid(), 1, 1, "Completed", text, "reply");
        Validate(CommunicationCapabilities.CoordinationStart, JsonSerializer.SerializeToElement(start, JsonSerializerOptions.Web));
        Validate(CommunicationCapabilities.CoordinationRespond, JsonSerializer.SerializeToElement(reply, JsonSerializerOptions.Web));
        Assert.Throws<InvalidOperationException>(() => Validate(CommunicationCapabilities.CoordinationRespond,
            JsonSerializer.SerializeToElement(reply with { IdempotencyKey = new string('k', 161) }, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void SdkOpenEndedQuestionPassesHostSchemaValidation()
    {
        var request = new AskUserRequest(Guid.NewGuid(), Guid.NewGuid(), "What should I build?", [], "", "direction");
        Validate(CommunicationHubCapabilities.AskUser,
            JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Theory]
    [InlineData(0, "a")]
    [InlineData(1, "a")]
    [InlineData(2, "")]
    public void QuestionSchemaRejectsIncompleteChoiceShapes(int count, string recommendation)
    {
        var request = new AskUserRequest(Guid.NewGuid(), Guid.NewGuid(), "Choose",
            Enumerable.Range(0, count).Select(i => new AskUserOption(i.ToString(), "Option")).ToArray(), recommendation, "direction");
        Assert.Throws<InvalidOperationException>(() => Validate(CommunicationHubCapabilities.AskUser,
            JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SdkProjectDecisionAcceptsOptionalTypeData(bool populated)
    {
        var request = new CSweet.WorkManagement.Contracts.DecisionRequest(Guid.NewGuid(), "game.toolchain",
            "Choose the project toolchain", "creative-owner", [new("a", "A", null), new("b", "B", null)],
            "a", [], null, "Technical planning awaits the choice.", null, "toolchain-decision",
            populated ? JsonSerializer.SerializeToElement(new { engine = "Godot" }) : null);
        Validate(CSweet.WorkManagement.Contracts.DecisionCapabilityNames.RequestV1,
            JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
    private static void Validate(string capability, JsonElement payload)
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { capability }));
        JsonSchemaValidator.Validate(payload, tool.InputSchema);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedChatCreationAcceptsNullAndAssignedProjectContext(bool scoped)
    {
        var request = new CreateCommunicationChat(null, null, true, true, [Guid.NewGuid()])
        {
            WorkstreamId = scoped ? Guid.NewGuid() : null,
            TeamId = scoped ? Guid.NewGuid() : null
        };
        Validate("communication.chat.create.v1", JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task SdkDirectAgentMessagePassesHostValidationForChatCreationAndSending()
    {
        var director = Guid.NewGuid(); var chat = Guid.NewGuid(); var sends = 0;
        var runtime = new AgentTestRuntime()
            .RegisterCapability<JsonElement, JsonElement>("communication.chat.create.v1", (r, _) => {
                Validate("communication.chat.create.v1", r);
                return Task.FromResult(JsonSerializer.SerializeToElement(new { succeeded = true, message = "Created", chat = new {
                    id = chat, isDirect = true, isPrivate = true, participants = new[] {
                        new { organizationUserId = director, employeeType = "Agent", displayName = "Director", role = "Member" } } } }));
            })
            .RegisterCapability<JsonElement, CommunicationMessage>("communication.message.send.v1", (r, _) => {
                Validate("communication.message.send.v1", r); sends++;
                return Task.FromResult(new CommunicationMessage(Guid.NewGuid(), 1, chat, Guid.NewGuid(), "Producer", "Agent",
                    r.GetProperty("content").GetString()!, DateTimeOffset.UtcNow, Guid.NewGuid(), null, []));
            });
        await runtime.CreateContext().Platform.Communication.SendDirectAgentMessageAsync(director,
            "Please share the accepted pitch and GDD.", "producer-kickoff-schema-test", default);
        Assert.Equal(1, sends);
    }
}
