namespace CSweet.TrustedServices;

public sealed partial class InternalGitRepositoryStore
{
    // Contention is safe to retry here, before the caller has executed any Git
    // operation. Never replay an entire write, promotion or cleanup on an I/O error.
    private static async Task<FileStream> AcquireRepositoryLockAsync(string repository, CancellationToken ct)
    {
        const int maximumAttempts = 30;
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(repository + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when (IsSharingViolation(error))
            {
                if (attempt == maximumAttempts) throw new RepositoryBusyException(error);
                await Task.Delay(Math.Min(500, 100 * (1 + (attempt - 1) / 4)), ct);
            }
        }
    }

    private static bool IsSharingViolation(IOException error) => OperatingSystem.IsWindows()
        ? (error.HResult & 0xffff) is 32 or 33 // ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION
        : (error.HResult & 0xffff) == (OperatingSystem.IsMacOS() ? 35 : 11); // EWOULDBLOCK
}
