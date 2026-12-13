using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Schema;

namespace CSweet.Finance.FilingCheck;

// Offline developer check for one XML document. Never load an issuer package
// into the public client or take validation input from a web request.
internal static partial class Program
{
    private const int MiB = 1 << 20;
    private const string Root = "https://schemas.invalid/";
    private static int Main(string[] args) => Run(args, Console.Out);

    internal static int Run(string[] args, TextWriter output)
    {
        if (args is ["suite", ..]) return RunSuite(args, output, DateOnly.FromDateTime(DateTime.UtcNow));
        if (args is not [var zip, var sha256, var entry, var xml] || sha256.Length != 64 ||
            !sha256.All(Uri.IsHexDigit) || !ValidName(entry))
        {
            output.WriteLine("Usage: CSweet.Finance.FilingCheck <package.zip> <expected-sha256> <entry/path.xsd> <fixture.xml>");
            return 2;
        }
        bool validating = false;
        try
        {
            using var package = LocalFile(zip, 64 * MiB);
            if (!Convert.ToHexString(SHA256.HashData(package)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Unexpected schema package digest. No XML checked.");
                return 2;
            }
            package.Position = 0;
            var schemas = Compile(package, entry);
            using var fixture = LocalFile(xml, 16 * MiB);
            validating = true;
            Validate(fixture, schemas);
            output.WriteLine("XML matches the supplied schema. Business rules, signatures and filing acceptance were not checked. Nothing was sent.");
            return 0;
        }
        catch (Exception ex) when (ex is XmlException or XmlSchemaException or InvalidDataException or IOException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException or UriFormatException or OverflowException)
        {
            // Framework diagnostics can include verbatim values or local file paths.
            if (validating && ex is XmlException or XmlSchemaException)
            {
                int line = ex is XmlException parse ? parse.LineNumber : ((XmlSchemaException)ex).LineNumber;
                output.WriteLine($"XML check failed near line {line}. No values printed.");
                return 1;
            }
            output.WriteLine("Could not verify local inputs. Check the package, entry schema, imports and file limits.");
            return 2;
        }
    }

    private static XmlSchemaSet Compile(Stream package, string entry)
    {
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var resolver = new ArchiveResolver(archive);
        var schemas = new XmlSchemaSet { XmlResolver = resolver };
        schemas.ValidationEventHandler += Reject;
        using (var source = resolver.Open(entry))
        using (var reader = XmlReader.Create(source, Settings(), new Uri(new Uri(Root), entry).AbsoluteUri))
            schemas.Add(null, reader);
        schemas.Compile();
        if (schemas.GlobalElements.Count == 0) throw new InvalidDataException();
        return schemas;
    }

    private static void Validate(Stream fixture, XmlSchemaSet schemas)
    {
        var settings = Settings();
        settings.ValidationType = ValidationType.Schema;
        settings.Schemas = schemas;
        // Reject missing declarations. Instance hints cannot add new schemas.
        settings.ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings |
            XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.AllowXmlAttributes;
        settings.ValidationEventHandler += Reject;
        using var document = XmlReader.Create(fixture, settings);
        while (document.Read()) { }
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * MiB
    };

    private static void Reject(object? sender, ValidationEventArgs e) => throw e.Exception;

    private static FileStream LocalFile(string path, long max)
    {
        string full = Path.GetFullPath(path);
        if (new Uri(full).IsUnc) throw new InvalidDataException();
        var file = File.OpenRead(full);
        if (file.Length > 0 && file.Length <= max) return file;
        file.Dispose();
        throw new InvalidDataException();
    }

    private static bool ValidName(string path) => path.Length <= 1024 &&
        path.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase) &&
        path.Split('/').All(s => s is not ("" or "." or "..") &&
            s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ' '));

    // URI paths are virtual. No disk extraction, external resolver or HTTP client.
    private sealed class ArchiveResolver : XmlResolver
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        public override ICredentials? Credentials { set { } }

        public ArchiveResolver(ZipArchive package)
        {
            if (package.Entries.Count > 12000) throw new InvalidDataException();
            long remaining = 128 * MiB;
            foreach (var item in package.Entries.Where(e => e.Name.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase)))
            {
                if (!ValidName(item.FullName) || item.Length is <= 0 or > 16 * MiB || (remaining -= item.Length) < 0)
                    throw new InvalidDataException();
                byte[] bytes = new byte[(int)item.Length];
                using var input = item.Open();
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1 || !_files.TryAdd(item.FullName, bytes)) throw new InvalidDataException();
            }
        }

        public Stream Open(string path) => _files.TryGetValue(path, out var content)
            ? new MemoryStream(content, writable: false) : throw new InvalidDataException();

        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (!absoluteUri.AbsoluteUri.StartsWith(Root, StringComparison.Ordinal) ||
                absoluteUri.Query.Length != 0 || absoluteUri.Fragment.Length != 0)
                throw new InvalidDataException();
            var path = Uri.UnescapeDataString(absoluteUri.AbsolutePath[1..]);
            if (!ValidName(path)) throw new InvalidDataException();
            return Open(path);
        }
    }
}
