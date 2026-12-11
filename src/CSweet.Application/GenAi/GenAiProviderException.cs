namespace CSweet.Application.GenAi;

/// <summary>
/// A provider outcome with a stable error code and a message that is safe to show the owner,
/// for example ComfyUI's own validation or execution error. Non-transient failures are never retried.
/// </summary>
public sealed class GenAiProviderException(string errorCode, string message, bool isTransient = false, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ErrorCode { get; } = errorCode;
    public bool IsTransient { get; } = isTransient;
}
