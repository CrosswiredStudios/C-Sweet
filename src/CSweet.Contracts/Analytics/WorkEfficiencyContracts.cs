namespace CSweet.Contracts.Analytics;

public sealed record EfficiencyUsage(
    long ModelCalls, long InputTokens, long OutputTokens, long CachedInputTokens, long ReasoningTokens,
    long InputReportedCalls, long OutputReportedCalls, long FailedCalls, long CancelledCalls,
    long LegacyCalls, long ProviderDurationMs)
{
    public long TotalTokens => InputTokens + OutputTokens;
    public InferenceCostSummary Cost { get; init; } = new();
    public long ActiveAgentTimeMs { get; init; }
    public long FullyReportedCalls { get; init; }
    public long PendingCalls { get; init; }
    public long UnknownUsageCalls => ModelCalls - FullyReportedCalls - PendingCalls;
}

public sealed record EfficiencyLifecycle(DateTimeOffset? CreatedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt, long? LeadTimeMs, long? CycleTimeMs, long WaitingTimeMs,
    int ReopenCount, bool CompleteHistory)
{
    public long? ElapsedTimeMs { get; init; }
    public DateTimeOffset? StoppedAt { get; init; }
    public bool IsOpen { get; init; }
    public string TimingState { get; init; } = "History incomplete";
}

public sealed record WorkEfficiencyRow(Guid Id, Guid? ParentId, Guid? WorkstreamId, string Kind,
    string Title, string Status, EfficiencyUsage Direct, EfficiencyUsage Total, EfficiencyLifecycle Lifecycle)
{
    public IReadOnlyList<EmployeeInferenceCost> EmployeeCosts { get; init; } = [];
    public string TimingCoverage { get; init; } = "History incomplete";
    public string AttributionCoverage { get; init; } = "History incomplete";
}

public sealed record WorkEfficiencyResponse(Guid OrganizationId, DateTimeOffset GeneratedAt,
    DateTimeOffset? From, DateTimeOffset? To, EfficiencyUsage BusinessTotal,
    EfficiencyUsage BusinessOverhead, EfficiencyUsage Unattributed,
    IReadOnlyList<WorkEfficiencyRow> Projects, IReadOnlyList<WorkEfficiencyRow> WorkItems,
    bool Truncated, string CoverageNote)
{
    public IReadOnlyList<EmployeeInferenceCost> EmployeeCosts { get; init; } = [];
}

public sealed record EmployeeInferenceCost(Guid? EmployeeId, string Name, InferenceCostSummary Cost);

public sealed record EfficiencyCallResponse(Guid Id, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    string Status, string? Model, string? AgentVersion, string Purpose, Guid? WorkItemId,
    long? InputTokens, long? OutputTokens, string AttributionKind, string MeasurementKind);

public sealed record EfficiencyActivityResponse(IReadOnlyList<EfficiencyCallResponse> Calls,
    int Offset, bool HasMore);
