using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace CSweet.Finance.FilingCheck.Tests;

public sealed class LocalSuiteTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private static readonly DateOnly Start = new(2026, 12, 13);
    private const string Secret = "PrivateSample";
    private const string Positive = "<Sample>27</Sample>";
    private const string Negative = "<Sample>PrivateSample</Sample>";

    private string FileName(string name) => Path.Combine(folder.FullName, name);
    private string Hash(string name) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(FileName(name))));
    private object Asset(string name) => new { File = name, Sha256 = Hash(name) };

    private int Run(string authority = "US", string form = "1040", string bad = Negative, int days = 0,
        string? tamper = null, Func<string, string>? modify = null)
    {
        using (var zip = new ZipArchive(File.Create(FileName("schema.zip")), ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("form.xsd").Open());
            writer.Write("""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
                    <xs:element name="Sample" type="xs:integer"/>
                    <xs:element name="Different" type="xs:string"/>
                </xs:schema>
                """);
        }
        File.WriteAllText(FileName("rules.txt"), Secret);
        File.WriteAllText(FileName("positive.xml"), Positive);
        File.WriteAllText(FileName("negative.xml"), bad);
        var json = JsonSerializer.Serialize(new
        {
            Year = 2026, Authority = authority, Form = form, Version = "fixture.v1",
            StartUtc = Start, EndUtc = Start.AddDays(8), Schemas = Asset("schema.zip"), Rules = Asset("rules.txt"),
            Entry = "form.xsd", RootName = "Sample", Namespace = "",
            Cases = new[] { new { Xml = Asset("positive.xml"), ShouldMatch = true }, new { Xml = Asset("negative.xml"), ShouldMatch = false } }
        });
        File.WriteAllText(FileName("suite.json"), modify?.Invoke(json) ?? json);
        var hash = Hash("suite.json");
        if (tamper != null) File.AppendAllText(FileName(tamper), Secret);
        var output = new StringWriter();
        int result = Program.RunSuite(["suite", "2026", authority, form, FileName("suite.json"), hash],
            output, Start.AddDays(days));
        Assert.DoesNotContain(Secret, output.ToString());
        Assert.DoesNotContain(folder.Name, output.ToString());
        if (result == 0) Assert.Contains("No business rules executed", output.ToString());
        return result;
    }

    [Theory]
    [InlineData("US", "1040", 0)]
    [InlineData("US", "1065", 8)]
    [InlineData("CA", "568", 5)]
    [InlineData("CA", "540", 5)]
    [InlineData("DC", "D-40", 2)]
    public void LocalSuiteBindsOneScopeAndAcceptsTheInclusiveWindow(string area, string form, int days) =>
        Assert.Equal(0, Run(area, form, days: days));

    [Theory]
    [InlineData("suite.json")]
    [InlineData("rules.txt")]
    [InlineData("positive.xml")]
    [InlineData("negative.xml")]
    [InlineData("schema.zip")]
    public void AnyChangedInputInvalidatesTheRun(string name) => Assert.Equal(2, Run(tamper: name));

    [Theory]
    [InlineData("<Sample>7</Sample>", 1)]
    [InlineData("<Sample>PrivateSample", 2)]
    [InlineData("<Different>0</Different>", 2)]
    [InlineData("<!DOCTYPE Sample><Sample>PrivateSample</Sample>", 2)]
    [InlineData("<Sample xmlns='urn:other'>PrivateSample</Sample>", 2)]
    public void NegativeFixtureMustBeWellFormedAndFailTheIntendedSchema(string xml, int code) =>
        Assert.Equal(code, Run(bad: xml));

    [Fact]
    public void WrongScopeDatesTraversalAndMissingExpectationsAreRejected()
    {
        Assert.Equal(2, Run(days: -1));
        Assert.Equal(2, Run(days: 9));
        Assert.Equal(2, Run(modify: s => s.Replace("US", "CA")));
        Assert.Equal(2, Run(modify: s => s.Replace("1040", "1065")));
        Assert.Equal(2, Run(modify: s => s.Replace("2026", "2025")));
        Assert.Equal(2, Run(modify: s => s.Replace("rules.txt", "../rules.txt")));
        Assert.Equal(2, Run(modify: s => s.Replace("negative.xml", "positive.xml")));
        Assert.Equal(2, Run(modify: s => s.Replace("false", "true")));
        Assert.Equal(2, Run(modify: s => s.Replace("\"ShouldMatch\":false", "\"ShouldMatch\":true,\"ShouldMatch\":false")));
        Assert.Equal(2, Run(modify: s => s.Replace(",\"ShouldMatch\":false", "")));
        Assert.Equal(2, Run(modify: s => s.Replace("\"positive.xml\"", "null")));
    }

    public void Dispose() => folder.Delete(recursive: true);
}
