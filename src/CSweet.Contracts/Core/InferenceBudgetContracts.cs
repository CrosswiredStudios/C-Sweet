namespace CSweet.Contracts.Core;

public sealed record InferenceBudgetChange(Guid RequestId, Guid? ProjectId, decimal CeilingUsd, long ExpectedRevision, string Reason,
    Guid? EmployeeId = null, bool? Monthly = null, int? WarningPercent = null);
public sealed record InferenceBudgetDecision(bool Approve);
public sealed record InferenceBudgetPosition(Guid? ProjectId, string Name, decimal CeilingUsd, long Revision, decimal HeldUsd, decimal SettledUsd, int Waiting,
    Guid? EmployeeId = null, bool Monthly = false, int WarningPercent = 80, bool HasLimit = true, decimal FundedOnceUsd = 0, DateTimeOffset? EndsAt = null);
public sealed record InferenceBudgetReview(Guid Id, Guid? ProjectId, decimal PreviousUsd, decimal ProposedUsd, string Reason, string Status,
    Guid? EmployeeId = null, bool? Monthly = null, int? WarningPercent = null);
public sealed record InferenceCfoCandidate(Guid Id, string Name);
public sealed record InferenceBudgetOverview(bool CanPropose, bool CanDecide, bool HasCfo,
    IReadOnlyList<InferenceBudgetPosition> Scopes, IReadOnlyList<InferenceBudgetReview> Proposals, IReadOnlyList<InferenceCfoCandidate> CfoCandidates);

public sealed record InferenceFallbackChange(Guid? EmployeeId, string Mode, Guid? ProviderId, bool NotifyOnSwitch, long ExpectedRevision);
public sealed record InferenceFallbackRule(Guid? EmployeeId, string Mode, Guid? ProviderId, bool NotifyOnSwitch, long Revision);
public sealed record InferenceFallbackOption(Guid Id, string Name);
public sealed record InferenceFallbackSettings(IReadOnlyList<InferenceFallbackRule> Rules,
    IReadOnlyList<InferenceFallbackOption> Employees, IReadOnlyList<InferenceFallbackOption> LocalProviders);
public sealed record FinancialAlert(Guid Id, string Title, string Body, DateTimeOffset CreatedAt);
public sealed record FinancialTokenUsage(long ReportedInput, long ReportedOutput, int IncompleteCalls);
public sealed record FinancialBriefing(DateTimeOffset AsOf, DateTimeOffset UsageSince, InferenceBudgetOverview Budget,
    IReadOnlyList<Guid> ExecutiveIds, FinancialTokenUsage Tokens, IReadOnlyList<FinancialAlert> Alerts)
{
    public IReadOnlyList<InferenceFallbackRule> FallbackInstructions { get; init; } = [];
    public InferenceHoldSummary? Charges { get; init; }
    public IReadOnlyList<SpendingRequest> WaitingRequests { get; init; } = [];
}
