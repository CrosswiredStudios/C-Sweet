namespace CSweet.Contracts.Core;

public sealed class ConnectBank
{
    public required string Token { get; init; }
}

public sealed record BankSelection(string Key, decimal? AlertBelow);
public sealed record BankConsent(Guid Revision, Guid? OfficerId, BankSelection[] Selected, Guid? ReviewerId = null);
public sealed record BankReviewer(Guid Id, string Name);
public sealed record PersonalBankGrant(Guid Revision, Guid? ReviewerId, string[] Keys);
public sealed record PersonalBankSettings(Guid Revision, string Status, DateTimeOffset? NextRefresh,
    int? Year, BankChoice[] Accounts, BankReviewer[] Reviewers, Guid? ReviewerId, int Posted, bool HasConnection);
public sealed record PersonalStatement(Guid Revision, int Year, string Csv);
public sealed record PersonalBankRead(Guid PersonalTurnId, int Year, int Offset = 0, Guid? Revision = null);
public sealed record FinanceContacts(Guid[] ExecutiveIds, Guid? OfficerId, Guid? ReviewerId);
public sealed record BankChoice(string Key, string Name, string Currency, bool Selected, decimal? AlertBelow);
public sealed record BankSettings(Guid Revision, string Status, DateTimeOffset? SyncedAt, DateTimeOffset? NextAttempt,
    Guid? OfficerId, string? OfficerName, BankChoice[] Accounts, BankReviewer[]? Reviewers = null, Guid? ReviewerId = null);
public sealed record BankBalance(string Key, string Name, string Currency, decimal Balance, decimal? Available, DateTimeOffset AsOf);
public sealed record BankEntry(string Account, DateTimeOffset Posted, decimal Amount, string Description, string Reference);
public sealed record BankActivity(string Status, Guid Revision, DateTimeOffset SyncedAt, DateTimeOffset Since,
    BankBalance[] Accounts, BankEntry[] Entries, int? NextOffset);
