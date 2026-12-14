using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using CSweet.Contracts.BusinessAffairs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed class AffairsStorageUnavailableException(string message) : Exception(message);

// The dedicated ring is independent of the Headquarters database. Older data
// can still be read with the original ring, but a new ciphertext never falls back.
public sealed class AffairsStorage(IDataProtectionProvider legacy, IDataProtectionProvider? dedicated,
    int? scannerPort, bool testEnvironment = false)
{
    private const string Prefix = "ba2:";
    public bool SeparateKeys => dedicated != null;
    public bool CanSaveNumber => SeparateKeys || testEnvironment;
    public bool CanStoreOriginal => CanSaveNumber && (scannerPort.HasValue || testEnvironment);
    public bool ScansConfigured => scannerPort.HasValue;
    internal string? ImageReader { get; init; }
    private bool CertificateConfigured { get; init; }

    public async Task<StorageReport> TestAsync(CancellationToken ct)
    {
        var keys = false;
        var scanner = false;
        if (SeparateKeys)
        {
            try
            {
                var probe = Guid.NewGuid().ToString("N");
                var protector = dedicated!.CreateProtector("CSweet.BusinessAffairs.StorageProbe");
                keys = protector.Unprotect(protector.Protect(probe)) == probe;
            }
            catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException
                or UnauthorizedAccessException or InvalidOperationException) { }
        }
        if (ScansConfigured)
        {
            try
            {
                await ScanAsync("CSweet local scanner readiness test"u8.ToArray(), ct);
                scanner = true;
            }
            catch (Exception e) when (e is AffairsStorageUnavailableException or ArgumentException) { }
        }
        return new(SeparateKeys, keys, ScansConfigured, scanner, CertificateConfigured, ImageReader != null);
    }
    public static bool UsesDedicatedKeys(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);

    public static AffairsStorage Create(IDataProtectionProvider legacy, IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection("CSweet:BusinessAffairs");
        var path = section["KeyDirectory"];
        var port = section.GetValue<int?>("ClamPort");
        if (port is < 1 or > 65535) throw new InvalidOperationException("Invalid Business Affairs ClamPort.");
        IDataProtectionProvider? ring = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                throw new InvalidOperationException("Provide an existing absolute Business Affairs key directory.");
            var directory = new DirectoryInfo(path);
            ring = DataProtectionProvider.Create(directory, options =>
            {
                options.SetApplicationName("CSweet.BusinessAffairs");
                if (section["CertificateThumbprint"] is { Length: > 0 } thumbprint)
                    options.ProtectKeysWithCertificate(thumbprint);
            });
        }
        var reader = section["TesseractPath"];
        return new(legacy, ring, port, environment.IsEnvironment("Testing"))
        {
            CertificateConfigured = ring != null && !string.IsNullOrWhiteSpace(section["CertificateThumbprint"]),
            ImageReader = !string.IsNullOrWhiteSpace(reader) && Path.IsPathFullyQualified(reader) && File.Exists(reader)
                ? reader : null
        };
    }

    private IDataProtector Protector(Guid org, string purpose, bool useDedicated)
    {
        var provider = useDedicated ? dedicated ?? throw new AffairsStorageUnavailableException(
            "The Business Affairs key ring is unavailable. Restore access before continuing.") : legacy;
        return provider.CreateProtector("CSweet.BusinessAffairs.v1", org.ToString("N"), purpose);
    }

    public string Seal(Guid org, string value) =>
        (SeparateKeys ? Prefix : "") + Protector(org, "register", SeparateKeys).Protect(value);

    public string Open(Guid org, string value)
    {
        var separate = UsesDedicatedKeys(value);
        return Protector(org, "register", separate).Unprotect(separate ? value[Prefix.Length..] : value);
    }

    public byte[] SealFile(Guid org, Guid id, byte[] bytes) =>
        Protector(org, id.ToString("N"), SeparateKeys).Protect(bytes);

    public byte[] OpenFile(Guid org, Guid id, byte[] bytes, bool separate) =>
        Protector(org, id.ToString("N"), separate).Unprotect(bytes);

    // Local clamd only. Never send a path, name or record metadata to the scanner.
    // Require a complete, positive acknowledgement before storage or download.
    public async Task ScanAsync(byte[] bytes, CancellationToken ct)
    {
        if (scannerPort == null && testEnvironment) return;
        if (scannerPort == null) throw Unavailable();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, scannerPort.Value, token);
            await using var stream = client.GetStream();
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), token);
            var size = new byte[4];
            for (int i = 0; i < bytes.Length; i += 65536)
            {
                var part = bytes.AsMemory(i, Math.Min(65536, bytes.Length - i));
                BinaryPrimitives.WriteInt32BigEndian(size, part.Length);
                await stream.WriteAsync(size, token);
                await stream.WriteAsync(part, token);
            }
            await stream.WriteAsync(new byte[4], token);
            var reply = new byte[1024];
            for (var i = 0; i < reply.Length; i++)
            {
                await stream.ReadExactlyAsync(reply.AsMemory(i, 1), token);
                if (reply[i] != 0) continue;
                if (reply.AsSpan(0, i).SequenceEqual("stream: OK"u8)) return;
                if (reply.AsSpan(0, i).EndsWith(" FOUND"u8))
                    throw new ArgumentException("The scanner blocked this file. Keep it isolated and obtain a clean copy.");
                break;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
        }
        throw Unavailable();
    }

    private static AffairsStorageUnavailableException Unavailable() =>
        new("File scanning is unavailable. Check the local scanner before trying again.");
}
