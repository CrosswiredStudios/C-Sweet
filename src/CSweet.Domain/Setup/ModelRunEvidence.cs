namespace CSweet.Domain.Setup;

// Lifecycle, authorization and erasure are owned by the parent run. Never auto-include this payload.
public sealed class ModelRunEvidence
{
    public Guid Id { get; set; }
    public byte[] ProtectedPayload { get; set; } = [];
}
