namespace CSweet.Contracts.Llm;

public sealed record ProviderTestProject(Guid Id, string Name);
public sealed record ProviderTestQuote(string Business, string Project, string Account, string Model, decimal MaximumUsd,
    decimal BusinessAvailable, decimal ProjectAvailable, string? Fallback, string ReviewKey, string Prompt)
{
    public decimal BusinessLimit { get; init; }
    public decimal ProjectLimit { get; init; }
    public decimal? EmployeeAvailable { get; init; }
    public bool BusinessHasLimit { get; init; } = true;
    public bool ProjectHasLimit { get; init; } = true;
    public bool FitsBudget => (!BusinessHasLimit || BusinessAvailable >= MaximumUsd) && (!ProjectHasLimit || ProjectAvailable >= MaximumUsd) &&
        (EmployeeAvailable == null || EmployeeAvailable >= MaximumUsd);
}
public sealed record ProviderTestApproval(Guid RequestId, string ReviewKey);
public sealed record ProviderTestPlan(string ReviewKey, decimal BusinessLimit, decimal ProjectLimit);
public sealed record ProviderTestResult(Guid ReceiptId, string Status, string Message)
{
    public bool HasProviderReceipt { get; init; }
}
