using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace CSweet.Finance.FilingCheck.Tests;

public sealed class FilingCheckTests : IDisposable
{
    private readonly string package = Path.GetTempFileName();
    private readonly string fixture = Path.GetTempFileName();
    private const string Entry = "sample/form.xsd";
    private const string Include = "../common/values.xsd";
    private const string Schema = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
            <xs:element name="Example" type="xs:integer"/>
        </xs:schema>
        """;

    // Entirely fictional. Only the XML reader, local resolver and failure boundaries are under test.
    private int Check(string xml, string include = Include, string? hash = null, string path = Entry,
        string schema = Schema, bool duplicate = false)
    {
        using (var zip = new ZipArchive(File.Create(package), ZipArchiveMode.Create))
        {
            void Add(string key, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(key).Open(), Encoding.UTF8);
                writer.Write(text);
            }
            Add(Entry, $"""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
                    <xs:include schemaLocation="{include}"/>
                </xs:schema>
                """);
            Add("common/values.xsd", schema);
            if (duplicate) Add("common/values.xsd", schema);
        }
        File.WriteAllText(fixture, xml);
        var expected = hash ?? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)));
        using var writerResult = new StringWriter();
        int code = Program.Run([package, expected, path, fixture], writerResult);
        var output = writerResult.ToString();
        Assert.DoesNotContain("secret", output);
        Assert.DoesNotContain(package, output);
        Assert.DoesNotContain(fixture, output);
        if (code == 0) Assert.Contains("Nothing was sent", output);
        return code;
    }

    [Fact]
    public void ValidatesAnIncludedTypeOffline()
        => Assert.Equal(0, Check("<Example>123</Example>"));

    [Theory]
    [InlineData("<Example>secret</Example>")]
    [InlineData("<Unknown>1</Unknown>")]
    [InlineData("<Example>")]
    [InlineData("<!DOCTYPE Example [<!ENTITY hidden 'secret'>]><Example>&hidden;</Example>")]
    [InlineData("<Unknown xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:noNamespaceSchemaLocation='https://secret.invalid/malicious.xsd'/>")]
    public void RejectsInvalidDocumentsWithoutEchoingData(string xml) => Assert.Equal(1, Check(xml));

    [Theory]
    [InlineData("https://secret.invalid/values.xsd")]
    [InlineData("file:///secret.xsd")]
    [InlineData("absent.xsd")]
    public void BlocksExternalOrMissingDependencies(string source)
        => Assert.Equal(2, Check("<Example>1</Example>", source));

    [Fact]
    public void RequiresTheExpectedPackageBeforeInspectingXml()
    {
        Assert.Equal(2, Check("<secret>", hash: new string('0', 64)));
        Assert.Equal(2, Check("<secret>", path: "../form.xsd"));
        Assert.Equal(2, Check("<secret>", schema: "<!DOCTYPE xs:schema>" + Schema));
        Assert.Equal(2, Check("<secret>", duplicate: true));
    }

    public void Dispose()
    {
        File.Delete(fixture);
        File.Delete(package);
    }
}
