namespace CSweet.Contracts.Core;

public sealed record SpendingLimitView(string Name, decimal Limit, decimal Available, long Revision, bool Monthly, bool HasLimit = true);
public sealed record LocalModelChoice(Guid Id, string Name, string Identity);
public sealed record SpendingRequest(Guid ReceiptId, Guid WorkId, Guid? TaskId, string Title, string Employee, string Account, string Model,
    SpendingLimitView Business, SpendingLimitView? Project, SpendingLimitView? EmployeeLimit, decimal? MaximumUsd, string? Issue,
    DateTimeOffset ExpiresAt, DateTimeOffset PlanEndsAt, string ReviewKey, IReadOnlyList<LocalModelChoice> LocalModels)
{
    public bool CanFundOnce { get; init; }
    public bool CanPlan { get; init; }
}
public sealed record SpendingRequestPage(IReadOnlyList<SpendingRequest> Items, bool HasMore);
public sealed record SpendingChoice(string Mode, string ReviewKey, Guid? LocalProviderId = null, string? LocalIdentity = null,
    decimal? BusinessUsd = null, decimal? ProjectUsd = null);
public sealed record SpendingOutcome(Guid ReceiptId, string WorkStatus, string Mode);
