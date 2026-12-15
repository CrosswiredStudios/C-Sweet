using System.Net;
using System.Security.Cryptography;
using CSweet.Compute.Contracts;
using CSweet.Infrastructure.Setup;
using Microsoft.Extensions.Caching.Memory;

namespace CSweet.Infrastructure.Packages;

// One service per Execution Gateway. Only public, verified artifacts are shared.
// A grant is checked for this caller on both sides of every cache lookup or download.
internal sealed class VerifiedPackageService(Func<Uri, CancellationToken, Task<byte[]>> download)
{
    internal static readonly VerifiedPackageService Shared = new(DownloadAsync);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 256L * 1024 * 1024 });
    private readonly SemaphoreSlim[] stripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly SemaphoreSlim transfers = new(8, 8);

    internal async Task<byte[]?> FetchAsync(ComputeNodeDependencies manifest, ComputeNodePackage pin, long remaining,
        Func<CancellationToken, Task<bool>> authorized, CancellationToken ct)
    {
        if (remaining <= 0) throw new InvalidDataException("Package budget exhausted.");
        // Only the trusted adapter selects a URL. Never use a request-supplied URL.
        if (!manifest.Validate().Packages.Contains(pin)) throw new UnauthorizedAccessException();
        if (!pin.Url.StartsWith("https://registry.npmjs.org/", StringComparison.Ordinal) ||
            new Uri(pin.Url).AbsoluteUri != pin.Url || pin.Url.Contains("..", StringComparison.Ordinal) ||
            pin.Url.Contains('\\')) throw new InvalidDataException("Unexpected registry path.");
        if (!await authorized(ct)) return null;
        var gate = stripes[(uint)pin.GetHashCode() % stripes.Length];
        await gate.WaitAsync(ct);
        try
        {
            var bytes = cache.Get<byte[]>(pin);
            if (bytes == null)
            {
                await transfers.WaitAsync(ct);
                try
                {
                    if (!await authorized(ct)) return null;
                    bytes = await download(new Uri(pin.Url), ct);
                }
                finally { transfers.Release(); }
            }
            if (bytes.Length is 0 or > ComputeNodeDependencies.MaximumPackageBytes || bytes.Length > remaining ||
                !CryptographicOperations.FixedTimeEquals(SHA512.HashData(bytes), Convert.FromBase64String(pin.Integrity[7..])))
                throw new InvalidDataException("Package size or integrity mismatch.");
            if (!await authorized(ct)) return null;
            cache.Set(pin, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length).SetSlidingExpiration(TimeSpan.FromMinutes(30)));
            return bytes;
        }
        finally { gate.Release(); }
    }

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
        ConnectCallback = ToolchainBuildBrokerOperationHandler.ConnectPublicAsync,
        AutomaticDecompression = DecompressionMethods.None
    });

    private static async Task<byte[]> DownloadAsync(Uri uri, CancellationToken ct)
    {
        const int maximum = ComputeNodeDependencies.MaximumPackageBytes;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > maximum)
            throw new InvalidDataException("Registry did not supply a bounded package.");
        await response.Content.LoadIntoBufferAsync(maximum, timeout.Token);
        return await response.Content.ReadAsByteArrayAsync(timeout.Token);
    }
}
