using CSweet.Domain.Setup;

namespace CSweet.Contracts.GenAi;

public static class GenAiCapabilities
{
    public const string ImageGenerate = "genai.image.generate.v1";
    public const string ImageEdit = "genai.image.edit.v1";
    public const string VideoGenerate = "genai.video.generate.v1";
    public const string VideoEdit = "genai.video.edit.v1";
    public const string JobRead = "genai.job.read.v1";
    public const string JobCancel = "genai.job.cancel.v1";

    public static readonly IReadOnlySet<string> Operations = new HashSet<string>(StringComparer.Ordinal)
    {
        ImageGenerate, ImageEdit, VideoGenerate, VideoEdit
    };

    public static GenAiOperationType? ToOperation(string capability) => capability switch
    {
        ImageGenerate => GenAiOperationType.ImageGeneration,
        ImageEdit => GenAiOperationType.ImageEditing,
        VideoGenerate => GenAiOperationType.VideoGeneration,
        VideoEdit => GenAiOperationType.VideoEditing,
        _ => null
    };
}

public sealed record CreateGenAiProviderProfileRequest(
    string Name,
    GenAiProviderType ProviderType,
    string BaseUrl,
    string? ApiKey);

public sealed record UpdateGenAiProviderProfileRequest(
    string Name,
    GenAiProviderType ProviderType,
    string BaseUrl,
    string? ApiKey,
    bool ReplaceApiKey,
    bool IsEnabled);

public sealed record GenAiProviderProfileResponse(
    Guid Id,
    string Name,
    GenAiProviderType ProviderType,
    string BaseUrl,
    bool HasApiKey,
    bool IsEnabled,
    DateTimeOffset? LastSuccessfulConnectionAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<GenAiOperationConfigurationResponse> Operations);

public sealed record SaveGenAiOperationConfigurationRequest(
    GenAiOperationType OperationType,
    string Name,
    string? ModelId,
    string? TemplateJson,
    string? OutputSelector,
    string? DefaultsJson,
    bool IsEnabled);

public sealed record GenAiOperationConfigurationResponse(
    Guid Id,
    Guid ProviderProfileId,
    GenAiOperationType OperationType,
    string Name,
    string? ModelId,
    string? TemplateJson,
    string? OutputSelector,
    string? DefaultsJson,
    bool IsEnabled,
    bool IsDefault,
    DateTimeOffset? LastValidatedAt);

public sealed record GenAiActionResponse(
    bool Succeeded,
    string? ErrorCode,
    string? Message,
    GenAiProviderProfileResponse? Profile = null,
    GenAiOperationConfigurationResponse? Operation = null);

public sealed record GenAiConnectionTestResponse(
    bool Succeeded,
    string? ErrorCode,
    string Message,
    DateTimeOffset TestedAt);

public sealed record TestGenAiProviderConnectionRequest(
    Guid? ProviderProfileId,
    GenAiProviderType ProviderType,
    string BaseUrl,
    string? ApiKey,
    bool ReplaceApiKey = false);

public static class LocalGenAiProviderDiscoveryStatuses
{
    public const string Added = "added";
    public const string AlreadyConfigured = "already_configured";
    public const string NotFound = "not_found";
}

public sealed record LocalGenAiProviderDiscoveryResult(
    GenAiProviderType ProviderType,
    string Name,
    string? BaseUrl,
    string Status,
    string? Message);

public sealed record LocalGenAiProviderDiscoveryResponse(
    IReadOnlyList<GenAiProviderProfileResponse> Profiles,
    IReadOnlyList<LocalGenAiProviderDiscoveryResult> Results);

public sealed record SetGenAiOperationDefaultRequest(Guid OperationConfigurationId);

public sealed record GenAiMediaRequest(
    string Prompt,
    Guid? OperationConfigurationId = null,
    string? NegativePrompt = null,
    int? Seed = null,
    int? Width = null,
    int? Height = null,
    string? AspectRatio = null,
    double? DurationSeconds = null,
    double? EditStrength = null,
    IReadOnlyList<Guid>? SourceAssetIds = null,
    Guid? MaskAssetId = null,
    string? IdempotencyKey = null,
    MediaProduction? Production = null, string? WorkflowSha256 = null, IReadOnlyList<Guid>? ApprovedReferenceIds = null,
    decimal? EstimatedCostUsd = null, int? EstimatedSeconds = null);

public sealed record GenAiJobLookupRequest(Guid JobId);

public sealed record GenAiJobResponse(
    Guid Id,
    GenAiOperationType OperationType,
    GenAiJobStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MediaAssetResponse> Assets,
    Guid? OperationConfigurationId = null,
    string? OperationName = null,
    string Origin = GenAiJobOrigins.Agent,
    string? ProviderJobId = null,
    int AttemptCount = 0,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null);

public static class GenAiJobOrigins
{
    public const string Agent = "agent";
    public const string OperatorTest = "operator_test";
}

/// <summary>An owner-initiated test run of one exact operation configuration.</summary>
public sealed record StartGenAiTestRunRequest(
    Guid OrganizationId,
    Guid OperationConfigurationId,
    GenAiMediaRequest Request);

/// <summary>Render the provider request for an operation without submitting it.</summary>
public sealed record PreviewGenAiTestRunRequest(
    Guid OperationConfigurationId,
    GenAiMediaRequest Request,
    Guid? OrganizationId = null);

public sealed record GenAiRequestPreviewResponse(
    GenAiProviderType ProviderType,
    string OperationName,
    string Payload);

public sealed record GenAiTestRunError(string ErrorCode, string Message);

public sealed record MediaAssetResponse(
    Guid Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    int? Width,
    int? Height,
    double? DurationSeconds,
    DateTimeOffset CreatedAt)
{
    public bool Generated { get; init; }
}

public sealed record CreateMediaUploadSessionRequest(
    string FileName,
    string ContentType,
    long TotalBytes,
    string? Sha256 = null,
    string? IdempotencyKey = null);

public sealed record MediaUploadSessionResponse(
    Guid Id,
    Guid OrganizationId,
    string FileName,
    string ContentType,
    long TotalBytes,
    long ReceivedBytes,
    int ChunkSizeBytes,
    string Status,
    DateTimeOffset ExpiresAt,
    MediaAssetResponse? Asset = null);

public sealed record LibraryReview(string Name, string Tags, bool Approved, Guid? Reviewer = null, DateTimeOffset? ReviewedAt = null,
    string? Collection = null, bool Favorite = false, string? Feedback = null, bool Rejected = false);
public sealed record LibraryAsset(MediaAssetResponse Asset, Guid JobId, Guid ConversationId, string Operation,
    string Provenance, LibraryReview? Review);
public sealed record LibraryActivity(Guid JobId, string Status, DateTimeOffset CreatedAt, DateTimeOffset? ScheduledAt = null);
public sealed record LibraryRequest(Guid JobId, Guid MessageId, string Status, string? ErrorCode);
public sealed record MediaLibraryPage(IReadOnlyList<LibraryAsset> Items, IReadOnlyList<LibraryActivity> Active, bool CanReview)
{
    public IReadOnlyList<LibraryRequest> Requests { get; init; } = [];
}
