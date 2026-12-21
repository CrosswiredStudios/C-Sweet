namespace CSweet.Contracts.SourceControl;

/// <summary>Core-to-trusted-host request. Provider credentials never cross this boundary.</summary>
public sealed record DeliveryBranchOperation(Guid OrganizationId, Guid RepositoryId,
    string Provider, long? InstallationId, string Owner, string Repository,
    string Operation, string SourceBranch, string TargetBranch, string IdempotencyKey,
    string? ExpectedSourceSha = null, string? ExpectedTargetSha = null,
    string? CandidateCommitSha = null)
{
    // Optional provenance for a replacement publication. Never used for promotion.
    public string? ReworkBaseSha { get; init; }
}
public sealed record DeliveryBranchResult(string SourceCommitSha, string TargetCommitSha,
    string? CandidateCommitSha, bool Promoted = false, string? Error = null)
{
    public string? ErrorCode { get; init; }
    public IReadOnlyList<string> ConflictPaths { get; init; } = [];
    // A private, unapproved authoring base. Never a candidate or promotion receipt.
    public string? ReworkCommitSha { get; init; }
    public bool Mergeable { get; init; }
    public DeliveryResolutionComparison? Resolution { get; init; }
    public IReadOnlyList<DeliveryConflictOrigin> ConflictOrigins { get; init; } = [];
}

// A comparison of the entire replacement with the private merge. Never an approval.
public sealed record DeliveryResolutionComparison(string SelectedSide, bool RetainsBothAlternatives,
    int HunkCount, IReadOnlyList<string> Paths);

// Positions refer to the named input before the merge. No author email or file contents.
public sealed record DeliveryConflictOrigin(string Path, int Hunk, string Side, int StartLine,
    int LineCount, string CommitSha, string Subject);
