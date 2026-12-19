using CSweet.WorkManagement.Contracts;

namespace CSweet.Contracts.Core;

public sealed record PipelineReview(string Digest, PipelineDefinition Definition, string Proposer,
    string Repository, string Branch, string Reason, string? ApprovalHold, string? Commit,
    ProjectDeclaration? Declaration, string? PreviewWarning);

public sealed record PipelineReviewDecision(string Action, string Digest, string? Note);
