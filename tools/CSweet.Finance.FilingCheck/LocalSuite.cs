using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Schema;

namespace CSweet.Finance.FilingCheck;

internal static partial class Program
{
    private sealed record Asset(string File, string Sha256);
    private sealed record Example(Asset Xml, bool ShouldMatch)
    {
        public LineCheck[] Checks { get; init; } = [];
    }
    private sealed record Suite(int Year, string Authority, string Form, string Version, DateOnly StartUtc,
        DateOnly EndUtc, Asset Schemas, Asset Rules, string Entry, string RootName, string Namespace, Example[] Cases);

    // A release inventory maintained outside the repository pins a profile for
    // one agency/form/version. No production transport or credentials here.
    internal static int RunSuite(string[] args, TextWriter output, DateOnly today)
    {
        if (args is not ["suite", "2026", var authority, var form, var profile, var hash] ||
            authority.Length != 2 || !authority.All(char.IsAsciiLetterUpper) || !Token(form))
        {
            output.WriteLine("Usage: CSweet.Finance.FilingCheck suite 2026 <authority> <form> <profile.json> <expected-profile-sha256>");
            return 2;
        }
        try
        {
            using var source = LocalFile(profile, 256 * 1024);
            Verify(source, hash);
            var options = new JsonSerializerOptions
            {
                RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
                AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            };
            var suite = JsonSerializer.Deserialize<Suite>(source, options) ?? throw new InvalidDataException();
            if (suite.Year != 2026 || suite.Authority != authority || suite.Form != form || !Token(suite.Version) ||
                today < suite.StartUtc || today > suite.EndUtc || suite.StartUtc.Year < 2025 ||
                !ValidName(suite.Entry) || suite.RootName.Length == 0 || suite.Cases.Length is < 2 or > 128 ||
                suite.Cases.Any(c => c == null) || suite.Cases.All(c => c.ShouldMatch) || suite.Cases.All(c => !c.ShouldMatch))
                throw new InvalidDataException();

            string folder = Path.GetDirectoryName(Path.GetFullPath(profile))!;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(profile) };
            long remaining = 256 * MiB;
            FileStream Open(Asset asset, int max)
            {
                if (!Token(asset.File) || !used.Add(asset.File)) throw new InvalidDataException();
                string path = Path.Combine(folder, asset.File);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                var file = LocalFile(path, max);
                try
                {
                    if ((remaining -= file.Length) < 0) throw new InvalidDataException();
                    Verify(file, asset.Sha256);
                    return file;
                }
                catch { file.Dispose(); throw; }
            }

            // Verifying the rule artifact is inventory control only. Do not
            // load a vendor spreadsheet or treat a hash as rule execution.
            using var rules = Open(suite.Rules, 64 * MiB);
            using var package = Open(suite.Schemas, 64 * MiB);
            var schemas = Compile(package, suite.Entry);
            var root = new XmlQualifiedName(suite.RootName, suite.Namespace);
            if (!schemas.GlobalElements.Contains(root)) throw new InvalidDataException();
            int mismatches = 0;
            int comparisons = 0;
            for (int i = 0; i < suite.Cases.Length; i++)
            {
                var example = suite.Cases[i];
                if (!example.ShouldMatch && example.Checks.Length != 0) throw new InvalidDataException();
                using var fixture = Open(example.Xml, 16 * MiB);
                // Malformed XML, wrong roots and DTDs never count as a
                // successful negative schema test. Read to EOF before validation.
                using (var reader = XmlReader.Create(fixture, Settings()))
                {
                    if (reader.MoveToContent() != XmlNodeType.Element ||
                        reader.LocalName != root.Name || reader.NamespaceURI != root.Namespace)
                        throw new InvalidDataException();
                    while (reader.Read()) { }
                }
                fixture.Position = 0;
                bool matches = true;
                try { Validate(fixture, schemas); }
                catch (XmlSchemaValidationException) { matches = false; }
                if (matches != example.ShouldMatch)
                {
                    output.WriteLine($"Unexpected XSD result for case {i + 1}.");
                    mismatches++;
                }
                else if (matches && example.Checks.Length != 0)
                {
                    comparisons += example.Checks.Length;
                    mismatches += CheckAmounts(fixture, root.Namespace, example.Checks, i + 1, output);
                }
            }
            output.WriteLine($"Local XSD suite checked {suite.Cases.Length} cases. Unexpected results {mismatches}.");
            if (comparisons != 0) output.WriteLine($"Local arithmetic comparisons {comparisons}.");
            output.WriteLine("Agency rule digest verified only. No business rules executed from agency files, agency testing performed or data transmitted.");
            return mismatches == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is JsonException or XmlException or XmlSchemaException or InvalidDataException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException or OverflowException)
        {
            output.WriteLine("Invalid local suite. Check scope, effective dates, digests, schema, case roots and file limits. No values printed.");
            return 2;
        }
    }

    private static bool Token(string s) => s.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(s[0]) &&
        !s.EndsWith('.') && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static void Verify(Stream file, string sha256)
    {
        if (sha256.Length != 64 || !Convert.ToHexString(SHA256.HashData(file)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        file.Position = 0;
    }
}
