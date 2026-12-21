using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Agent.SDK;
using CSweet.AgentHost.Broker;

namespace CSweet.UnitTests;

public sealed class GitReviewSdkSchemaTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("blame")]
    [InlineData("show")]
    public void History_schema_accepts_sdk_reads_and_denies_repository_ref_and_oversized_input(string operation)
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { GitWorkspaceCapabilities.History }));
        var assignment = new GitHistoryAssignment(Guid.NewGuid(), 3, new string('a', 40), Guid.NewGuid());
        var request = new GitHistoryQuery(assignment, operation, operation == "blame" ? "file.cs" : null);
        var payload = JsonSerializer.SerializeToNode(request, Json)!.AsObject();
        object? ValidateHistory() => McpGatewayEndpoints.ValidateToolInput("history", JsonSerializer.SerializeToElement(payload, Json), tool.InputSchema);
        Assert.Null(ValidateHistory());
        payload["lineCount"] = 101;
        Assert.NotNull(ValidateHistory());
        payload["lineCount"] = 20;
        payload["commitSha"] = "HEAD";
        Assert.NotNull(ValidateHistory());
        payload["commitSha"] = null;
        payload["assignment"]!["repositoryId"] = Guid.NewGuid();
        Assert.NotNull(ValidateHistory());
    }

    [Fact]
    public void Assignment_history_request_matches_inspection_schema_and_rejects_arbitrary_refs()
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { GitWorkspaceCapabilities.Inspect }));
        var request = new InspectGitWorkspaceRequest(Guid.NewGuid(), 3) { IncludeHistory = true, HistoryOffset = 20, HistoryLimit = 20 };
        var payload = JsonSerializer.SerializeToNode(request, Json)!.AsObject();
        Assert.Null(McpGatewayEndpoints.ValidateToolInput("history", JsonSerializer.SerializeToElement(payload, Json), tool.InputSchema));
        payload["commitSha"] = new string('a', 40);
        Assert.NotNull(McpGatewayEndpoints.ValidateToolInput("history", JsonSerializer.SerializeToElement(payload, Json), tool.InputSchema));
        payload.Remove("commitSha"); payload["historyLimit"] = 101;
        Assert.NotNull(McpGatewayEndpoints.ValidateToolInput("history", JsonSerializer.SerializeToElement(payload, Json), tool.InputSchema));
        payload["historyLimit"] = 20; payload["historyOffset"] = -1;
        Assert.NotNull(McpGatewayEndpoints.ValidateToolInput("history", JsonSerializer.SerializeToElement(payload, Json), tool.InputSchema));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SerializedSdkReferencePassesGatewayValidation(bool includePatch)
    {
        var request = new ReviewGitMergeRequest(Guid.NewGuid(), 1, "reference") { IncludePatch = includePatch };
        Assert.Null(Validate(JsonSerializer.SerializeToElement(request, Json)));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", true)]
    [InlineData("null", false)]
    [InlineData("1", false)]
    [InlineData("\"true\"", false)]
    public void Source_context_accepts_only_a_boolean(string value, bool valid)
    {
        var payload = JsonSerializer.SerializeToNode(new ReviewGitMergeRequest(Guid.NewGuid(), 1, "reference"), Json)!.AsObject();
        payload["includeSourceContext"] = JsonNode.Parse(value);
        Assert.Equal(valid, Validate(JsonSerializer.SerializeToElement(payload, Json)) is null);
    }

    // Exercise the actual SDK request through gateway validation before the simulated Git provider.
    internal static void ValidateReviewCall(ReviewGitMergeRequest request, bool legacy)
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { GitMergeCapabilities.Review }));
        var schema = JsonSerializer.SerializeToNode(tool.InputSchema)!.AsObject();
        if (legacy) Assert.True(schema["properties"]!.AsObject().Remove("includeSourceContext"));
        var result = McpGatewayEndpoints.ValidateToolInput("review", JsonSerializer.SerializeToElement(request, Json),
            JsonSerializer.SerializeToElement(schema), GitMergeCapabilities.Review);
        if (result != null)
            throw new PlatformCapabilityException(GitMergeCapabilities.Review, PlatformCapabilityErrorCode.ValidationFailed,
                result.Error!, failureCode: result.FailureCode, retryable: result.Retryable);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    public void SerializedSdkPagePassesGatewayValidation(string? target)
    {
        var request = Request() with { DiffRead = Request().DiffRead! with { TargetCommitSha = target } };
        Assert.Null(Validate(JsonSerializer.SerializeToElement(request, Json)));
    }

    [Theory]
    [InlineData("offset", "-1")]
    [InlineData("maximumCharacters", "0")]
    [InlineData("maximumCharacters", "12001")]
    [InlineData("publicationId", "\"invalid\"")]
    [InlineData("candidateCommitSha", "\"invalid\"")]
    [InlineData("targetCommitSha", "\"invalid\"")]
    [InlineData("patchDigest", "\"invalid\"")]
    [InlineData("unknownField", "true")]
    public void InvalidPageFieldsFailBeforeInvokingTheHandler(string field, string value)
    {
        var payload = JsonSerializer.SerializeToNode(Request(), Json)!.AsObject();
        payload["diffRead"]![field] = JsonNode.Parse(value);
        var result = Validate(JsonSerializer.SerializeToElement(payload, Json));
        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.False(result.Retryable);
        Assert.Equal("platform.capability.validation_failed", result.FailureCode);
    }

    [Fact]
    public void UnknownRootFieldsRemainRejected()
    {
        var payload = JsonSerializer.SerializeToNode(Request(), Json)!.AsObject();
        payload["installationId"] = Guid.NewGuid().ToString();
        Assert.NotNull(Validate(JsonSerializer.SerializeToElement(payload, Json)));
    }

    private static ReviewGitMergeRequest Request() => new(Guid.NewGuid(), 1, "page")
    {
        IncludePatch = false,
        DiffRead = new(Guid.NewGuid(), new string('a', 40), new string('b', 40), new string('c', 64), 0)
    };

    private static CapabilityResult? Validate(JsonElement payload)
    {
        var tool = Assert.Single(new McpToolCatalog([]).List(new HashSet<string> { GitMergeCapabilities.Review }));
        return McpGatewayEndpoints.ValidateToolInput("review", payload, tool.InputSchema);
    }
}
