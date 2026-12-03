namespace CSweet.AI.Providers;

/// <summary>Identifies the platform's durable usage receipt to the provider transport.</summary>
public sealed class InferenceReceiptScope(Guid receiptId) : IDisposable
{
    private static readonly AsyncLocal<InferenceReceiptScope?> Slot = new();
    private readonly InferenceReceiptScope? previous = Slot.Value;
    public static Guid? Current => Slot.Value?.Id;
    private Guid Id { get; } = receiptId;
    public static InferenceReceiptScope Enter(Guid receiptId) => Slot.Value = new(receiptId);
    public void Dispose() => Slot.Value = previous;
}
