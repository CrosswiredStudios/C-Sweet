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

    // Selected dollar amounts from 2026 IRS partnership scenario 2 in a
    // deliberately synthetic schema. These files are never sent to MeF.
    private int RunAmounts(string result = "383177836", bool balance = true,
        string expensePath = "Book/Costs", string extra = "", bool negativeCheck = false)
    {
        using (var zip = new ZipArchive(File.Create(FileName("local.zip")), ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("local.xsd").Open());
            writer.Write("""
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:demo">
                    <xs:element name="Sample"><xs:complexType><xs:sequence>
                        <xs:any minOccurs="1" maxOccurs="unbounded" processContents="skip"/>
                    </xs:sequence></xs:complexType></xs:element>
                </xs:schema>
                """);
        }
        File.WriteAllText(FileName("rules.txt"), Secret);
        File.WriteAllText(FileName("positive.xml"), $"""
            <Sample xmlns="urn:demo"><Book><Receipts>435300387</Receipts><Costs>52122551</Costs>
                <Result>{result}</Result>{extra}
                <Start>1189277</Start><Other>-87834</Other><Withdrawals>1650</Withdrawals><End>1099793</End>
            </Book></Sample>
            """);
        File.WriteAllText(FileName("negative.xml"), """<Sample xmlns="urn:demo"/>""");
        var checks = new[]
        {
            new { Total = "Book/Result", Add = new[] { "Book/Receipts" }, Subtract = new[] { expensePath }, ShouldBalance = balance },
            new { Total = "Book/End", Add = new[] { "Book/Start", "Book/Other" }, Subtract = new[] { "Book/Withdrawals" }, ShouldBalance = true }
        };
        File.WriteAllText(FileName("profile.json"), JsonSerializer.Serialize(new
        {
            Year = 2026, Authority = "US", Form = "1065", Version = "fixture.v1",
            StartUtc = Start, EndUtc = Start.AddDays(1), Schemas = Asset("local.zip"), Rules = Asset("rules.txt"),
            Entry = "local.xsd", RootName = "Sample", Namespace = "urn:demo",
            Cases = new[] { new { Xml = Asset("positive.xml"), ShouldMatch = true, Checks = checks },
                new { Xml = Asset("negative.xml"), ShouldMatch = false, Checks = negativeCheck ? checks : [] } }
        }));
        var output = new StringWriter();
        int code = Program.RunSuite(["suite", "2026", "US", "1065", FileName("profile.json"), Hash("profile.json")], output, Start);
        Assert.DoesNotContain("435300387", output.ToString());
        Assert.DoesNotContain(Secret, output.ToString());
        Assert.DoesNotContain("Book", output.ToString());
        if (code != 2) Assert.Contains("arithmetic comparisons 2", output.ToString());
        return code;
    }

    [Fact]
    public void ArithmeticDistinguishesSchemaValidButUnbalancedAmounts()
    {
        Assert.Equal(0, RunAmounts());
        Assert.Equal(1, RunAmounts("383177836.01"));
        Assert.Equal(0, RunAmounts("383177836.01", false));
        Assert.Equal(1, RunAmounts(balance: false));
        Assert.Equal(2, RunAmounts(negativeCheck: true));
    }

    [Theory]
    [InlineData("Book/Unknown")]
    [InlineData("Book/Result")]
    [InlineData("Book/Receipts")]
    [InlineData("Book//Costs")]
    [InlineData("Book/../Costs")]
    [InlineData("Book/Costs[1]")]
    public void InvalidPathsCannotCountAsExpectedFailures(string path) =>
        Assert.Equal(2, RunAmounts(balance: false, expensePath: path));

    [Theory]
    [InlineData("383177836.119")]
    [InlineData("38e10")]
    [InlineData("PrivateSample")]
    [InlineData("")]
    [InlineData("<Result>1</Result>")]
    public void RejectMalformedAmounts(string amount) =>
        Assert.Equal(2, RunAmounts(amount, false));

    [Fact]
    public void RequireUniqueAmountsInTheProfileNamespace()
    {
        Assert.Equal(2, RunAmounts(extra: "<Costs>52122551</Costs>"));
        Assert.Equal(2, RunAmounts(expensePath: "Book/Foreign", extra: "<Foreign xmlns='urn:other'>52122551</Foreign>"));
        Assert.Equal(0, RunAmounts(extra: "<Costs xmlns='urn:other'>1</Costs>"));
    }

    public void Dispose() => folder.Delete(recursive: true);
}
