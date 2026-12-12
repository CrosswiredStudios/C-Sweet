namespace CSweet.Contracts.Core;

public sealed record ModelPart(string Kind, string Text);
public sealed record ModelRunSummary(Guid Id, string? Model, string Status, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt);
public sealed record ModelRunEvidenceResponse(Guid RunId, string Status, string? Model, Guid ProviderId,
    DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, long DurationMs, long? InputTokens, long? OutputTokens,
    string? FinishReason, string? Error, string Input, IReadOnlyList<ModelPart> Parts, bool Partial,
    string? AdditionalUsage = null);
public sealed record ModelStreamSnapshot(string Input, IReadOnlyList<ModelPart> Parts, bool EarlierOmitted);
public sealed record ModelStreamEvent(Guid RunId, long Sequence, string Status, ModelStreamSnapshot? Snapshot,
    IReadOnlyList<ModelPart> Changes, bool Terminal = false);
