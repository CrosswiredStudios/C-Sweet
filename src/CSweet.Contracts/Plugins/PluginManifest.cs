using System.Text.Json;
using System.Text.Json.Serialization;

namespace CSweet.Contracts.Plugins;

public sealed record PluginManifest
{
    public string ManifestVersion { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public PluginPublisher Publisher { get; init; } = new();
    public PluginRuntime Runtime { get; init; } = new();
    public PluginRolePolicy? RolePolicy { get; init; }
    public PluginWorkItemTypes WorkItemTypes { get; init; } = new();
    public PluginWorkstreamProfiles WorkstreamProfiles { get; init; } = new();
    public PluginToolchainAdapters ToolchainAdapters { get; init; } = new();
    public PluginDocumentTools DocumentTools { get; init; } = new();
    public PluginProtocol Protocol { get; init; } = new();
    public IReadOnlyList<PluginCapabilityDeclaration> Provides { get; init; } = [];
    public IReadOnlyList<PluginCapabilityRequirement> Requires { get; init; } = [];
    public IReadOnlyList<PluginDependencyDeclaration> Dependencies { get; init; } = [];
    public PluginEventDeclarations Events { get; init; } = new();
    public IReadOnlyList<PluginConfigurationField> Configuration { get; init; } = [];
    public IReadOnlyList<PluginCredentialBinding> Credentials { get; init; } = [];
    public IReadOnlyList<PluginConnectionDeclaration> Connections { get; init; } = [];
    public PluginReviewedRemoteMcpManifest? ReviewedRemoteMcp { get; init; }
    public IReadOnlyList<PluginMcpServerDeclaration> McpServers { get; init; } = [];
    public IReadOnlyList<PluginProviderOperationDeclaration> ProviderOperations { get; init; } = [];
    public IReadOnlyList<PluginFileTransferTargetDeclaration> FileTransferTargets { get; init; } = [];
    public PluginSetupManifest? Setup { get; init; }
    public PluginAccountManagement? Accounts { get; init; }
    public PluginWebAccess WebAccess { get; init; } = new();
    public IReadOnlyList<PluginUiContribution> Ui { get; init; } = [];
    public PluginCatalogMetadata Catalog { get; init; } = new();
}

public sealed record PluginWorkItemTypes
{
    public IReadOnlyList<string> Requires { get; init; } = [];
}

public sealed record PluginWorkstreamProfiles
{
    public IReadOnlyList<PluginWorkstreamProfileContribution> Provides { get; init; } = [];
    public IReadOnlyList<string> Requires { get; init; } = [];
}

public sealed record PluginWorkstreamProfileContribution
{
    public string Key { get; init; } = string.Empty;
    public int Version { get; init; }
    public string DefinitionResource { get; init; } = string.Empty;
}

public sealed record PluginToolchainAdapters
{
    public IReadOnlyList<PluginToolchainAdapterContribution> Provides { get; init; } = [];
    public IReadOnlyList<string> Requires { get; init; } = [];
}

public sealed record PluginToolchainAdapterContribution
{
    public string Key { get; init; } = string.Empty;
    public int Version { get; init; }
    public string DefinitionResource { get; init; } = string.Empty;
}

public sealed record PluginRolePolicy
{
    /// <summary>Common behavioral family; job-specific categories stay in DeclaredRoleKeys.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseType { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? EffectiveBaseType => BaseType ?? (Profile switch
    {
        "manager.v1" => "manager", "individual-contributor.v1" => "individual-contributor",
        "independent-reviewer.v1" => "independent-reviewer", "executive-advisor.v1" => "executive-advisor", _ => null
    });
    /// <summary>Delivery requires an active project, explicit participation and scoped grants. Setup and clarification remain available.</summary>
    public bool RequiresProject { get; init; }
    public string Profile { get; init; } = string.Empty;
    public IReadOnlyList<string> DeclaredRoleKeys { get; init; } = [];
    public IReadOnlyList<string> SpecializationKeys { get; init; } = [];
}

public sealed record PluginCatalogMetadata
{
    public string? LongDescription { get; init; }
    public string? ImageUrl { get; init; }
    public string? CompanyLogoUrl { get; init; }
    public string? AccentColor { get; init; }
    public string? Summary { get; init; }
    public string? Category { get; init; }
    public PluginCatalogRole? Role { get; init; }
    public PluginCatalogLicense? License { get; init; }
    public IReadOnlyList<string> IconUrls { get; init; } = [];
    public IReadOnlyList<string> RoleAliases { get; init; } = [];
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public string? DocumentationUrl { get; init; }
}

public sealed record PluginCatalogRole
{
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
}

public sealed record PluginCatalogLicense
{
    public string SpdxId { get; init; } = string.Empty;
    public string? Url { get; init; }
}

public sealed record PluginPublisher
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
}

public sealed record PluginRuntime
{
    public string Type { get; init; } = string.Empty;
    public string? ProjectPath { get; init; }
    public string? TargetFramework { get; init; }
    public string DefaultActivationMode { get; init; } = "OnDemand";
    public int? DefaultTickFrequencySeconds { get; init; }
    public bool SupportsMultipleInstallations { get; init; }
    public int MaximumConcurrentJobs { get; init; } = 1;
    public string? EnvironmentProfile { get; init; }
    public string WorkspaceAccess { get; init; } = "None";
}

public sealed record PluginProtocol
{
    public string MinimumVersion { get; init; } = string.Empty;
    public string MaximumVersion { get; init; } = string.Empty;
}

public sealed record PluginCapabilityDeclaration
{
    public const int MaximumExecutionTimeoutSeconds = 86_400;

    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public JsonElement InputSchema { get; init; }
    public JsonElement OutputSchema { get; init; }
    public int ExecutionTimeoutSeconds { get; init; } = 30;
    public string Idempotency { get; init; } = "work-item";
    public string RiskClass { get; init; } = "standard";
    public string? DescriptorHash { get; init; }
}

public sealed record PluginCapabilityRequirement
{
    public string? Dependency { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Scope { get; init; } = "organization";
    public string? Purpose { get; init; }
    public bool ModelVisible { get; init; } = true;
}

public sealed record PluginEventDeclarations
{
    public IReadOnlyList<string> Publishes { get; init; } = [];
    public IReadOnlyList<string> Subscribes { get; init; } = [];
}

public sealed record PluginConfigurationField
{
    public string Key { get; init; } = string.Empty;
    public string Type { get; init; } = "string";
    public string Label { get; init; } = string.Empty;
    public bool Required { get; init; }
    public bool Secret { get; init; }
    public string? Description { get; init; }
    public JsonElement? DefaultValue { get; init; }
    public IReadOnlyList<PluginConfigurationOption>? Options { get; init; }
    public decimal? Minimum { get; init; }
    public decimal? Maximum { get; init; }
    public decimal? Step { get; init; }
    public string? DependsOnFieldKey { get; init; }
    public string? LessThanFieldKey { get; init; }
    public string? VisibleWhenFieldKey { get; init; }
    public string? VisibleWhenValue { get; init; }
}

public sealed record PluginConfigurationOption(string Value, string Label);

public sealed record PluginCredentialBinding
{
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];
}

public sealed record PluginConnectionDeclaration
{
    public OAuthProviderMetadata? Provider { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Type { get; init; } = "oauth2";
    public string ProviderProfile { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];
    public IReadOnlyList<PluginConnectionScopeSet> ScopeSets { get; init; } = [];
    public IReadOnlyList<string> SecretResponseFields { get; init; } = [];
}

public sealed record PluginConnectionScopeSet
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Purpose { get; init; } = string.Empty;
    public bool Required { get; init; }
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

public sealed record PluginMcpServerDeclaration
{
    public string Id { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
    public string Transport { get; init; } = "streamable-http";
    public string? Connection { get; init; }
    public IReadOnlyList<string> ProtocolVersions { get; init; } = [];
    public IReadOnlyList<PluginMcpToolDeclaration> Tools { get; init; } = [];
}

public sealed record PluginMcpToolDeclaration
{
    public string Capability { get; init; } = string.Empty;
    public string RemoteName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public JsonElement InputSchema { get; init; }
    public JsonElement OutputSchema { get; init; }
    public string DescriptorHash { get; init; } = string.Empty;
    public string Effect { get; init; } = "read";
}

public sealed record PluginProviderOperationDeclaration
{
    public ConnectorHttpOperation? Http { get; init; }
    public string Capability { get; init; } = string.Empty;
    public string ProviderProfile { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string ProductionEndpoint { get; init; } = string.Empty;
    public string? SandboxEndpoint { get; init; }
    public string Credential { get; init; } = string.Empty;
    public JsonElement InputSchema { get; init; }
    public JsonElement OutputSchema { get; init; }
    public string Effect { get; init; } = "read";
    public string Idempotency { get; init; } = "provider-reconciliation";
}

public sealed record PluginFileTransferTargetDeclaration
{
    public string Id { get; init; } = string.Empty;
    public string Protocol { get; init; } = "sftp";
    public string Credential { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedHostSuffixes { get; init; } = [];
    public int Port { get; init; }
    public string RootPath { get; init; } = string.Empty;
    public IReadOnlyList<string> Operations { get; init; } = [];
}

public sealed record PluginSetupManifest
{
    public PluginSetupAssistance? Assistance { get; init; }
    public bool Required { get; init; } = true;
    public string EntryFlow { get; init; } = string.Empty;
    public IReadOnlyList<PluginSetupFlow> Flows { get; init; } = [];
}

public sealed record PluginSetupFlow
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<PluginSetupStep> Steps { get; init; } = [];
}

public sealed record PluginSetupStep
{
    public ConnectorAccountOptions? AccountOptions { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? Connection { get; init; }
    public string? ScopeSet { get; init; }
    public string? Capability { get; init; }
    public IReadOnlyList<string> ConfigurationKeys { get; init; } = [];
}

public sealed record PluginWebAccess
{
    [JsonConverter(typeof(JsonStringEnumConverter<PluginWebAccessMode>))]
    public PluginWebAccessMode Mode { get; init; } = PluginWebAccessMode.None;
    public IReadOnlyList<PluginWebAccessRule> Rules { get; init; } = [];
    public string? Purpose { get; init; }
}

public enum PluginWebAccessMode
{
    None,
    Allowlist,
    AllPublic
}

public sealed record PluginWebAccessRule
{
    public string Scheme { get; init; } = "https";
    public string Host { get; init; } = string.Empty;
    public int? Port { get; init; }
    public string PathPrefix { get; init; } = "/";
    public IReadOnlyList<string> Methods { get; init; } = ["GET"];
    public string Protocol { get; init; } = "http";
    public string Purpose { get; init; } = string.Empty;
    public string? Credential { get; init; }
    public string? Connection { get; init; }
    public bool Bootstrap { get; init; }
}

public sealed record PluginUiContribution
{
    public string Kind { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Capability { get; init; }
    public string? Flow { get; init; }
}

public sealed record PlatformWebFetchRequest(
    string Url,
    string Method = "GET",
    IReadOnlyDictionary<string, string>? Headers = null,
    string? Credential = null,
    byte[]? Body = null,
    string? ContentType = null,
    string? Connection = null,
    string? BoundResourceId = null)
{
    public string? ExpectedConnectionVersion { get; init; }
    public string? ResourceTokenId { get; init; }
}

public sealed record PlatformWebFetchResponse(
    int StatusCode,
    string FinalUrl,
    string ContentType,
    byte[] Body,
    bool Truncated)
{
    public string? ConnectionVersion { get; init; }
    public string? CreatedResourceId { get; init; }
}

public sealed record PlatformWebSocketRequest(
    string Operation,
    string? Url = null,
    string? ConnectionId = null,
    byte[]? Payload = null,
    string MessageType = "text",
    string? Credential = null);

public sealed record PlatformWebSocketResponse(
    string ConnectionId,
    byte[]? Payload = null,
    string MessageType = "text",
    bool EndOfMessage = true,
    int? CloseStatus = null,
    string? CloseDescription = null);

public sealed record PluginReviewedRemoteMcpManifest
{
    public string Profile { get; init; } = "";
    public string Endpoint { get; init; } = "";
    public string Authentication { get; init; } = "";
    public string Header { get; init; } = "";
    public string AccountBinding { get; init; } = "";
    public string Transport { get; init; } = "";
    public IReadOnlyList<string> ProtocolVersions { get; init; } = [];
    public IReadOnlyList<PluginReviewedRemoteMcpTool> Tools { get; init; } = [];
}

public sealed record PluginReviewedRemoteMcpTool
{
    public string Capability { get; init; } = "";
    public string RemoteTool { get; init; } = "";
    public string Effect { get; init; } = "";
}
