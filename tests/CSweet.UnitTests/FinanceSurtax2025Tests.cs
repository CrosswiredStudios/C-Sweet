using System.IO.Compression;
using System.Text.Json;
using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static JsonElement SurtaxKit(string sample, string reply)
    {
        byte[] bytes = ReturnForms2026.CreateOfficialTransfer("personal 2025", reply);
        using var source = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(source.GetEntry("Start.html")!.Open());
        var json = reader.ReadToEnd().Split("id=\"source\">")[1].Split("</script>")[0];
        using var doc = JsonDocument.Parse(json);
        var lines = doc.RootElement.GetProperty("lines").Clone();
        foreach (var kind in new[] { "8959", "8960", "S2" })
            Assert.Equal(lines.TryGetProperty(kind, out _), source.GetEntry(kind + ".pdf") != null);
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), bytes);
        return lines;
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025SurtaxWithholdingCannotBeClaimedTwice()
    {
        var reply = FormReply("withheld-official25", """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-W2/1 0 210000.00,30000.00,210000.00,1800.00
            ```text
            CSWEET-2025/1
            8959 1=210000 2=0 3=0 4=210000 5=250000 6=0 7=0 8=0 9=250000 10=0 11=0 12=0 13=0 14=250000 15=210000 16=40000 17=0 18=0 19=3135 20=210000 21=3045 22=90 23=0 24=90
            1040 status=2 1a=210000 1z=210000 2b=0 8=0 9=210000 10=0 11a=210000 11b=210000 12e=31500 13b=0 14=31500 15=178500 16=29098 18=29098 19=0 21=0 22=29098 23=0 24=29098 25a=30000 25b=0 25c=90 25d=30090 26=0 28=0 27a=0 32=0 33=30090 34=992
            S2 4=0 11=0 12=0 21=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=210000 sub=0 add=0 agi=210000 deduction=11412 basis=198588 regular=11346 credits=306 health=0 other=0 tax=11040 paid=1800 over=0 due=9240 wages=210000 withheld=1800 dependents=0 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """);
        var lines = SurtaxKit("withheld25", reply);
        var main = lines.GetProperty("1040");
        Assert.False(lines.TryGetProperty("S2", out _));
        Assert.False(lines.TryGetProperty("8960", out _));
        Assert.Equal(90m, main.GetProperty("25c").GetDecimal());
        Assert.Equal(992m, main.GetProperty("35a").GetDecimal());
        Assert.False(lines.GetProperty("8959").TryGetProperty("8", out _));
        var duplicate = reply.Replace("25c=90", "25c=180").Replace("30090", "30180").Replace("34=992", "34=1082");
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", duplicate));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025SurtaxesAreRebuiltFromScheduleEAndBothSchedulesSE()
    {
        var reply = FormReply("surtaxes-official25", """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|0|build=7:330000,7:330000|earn=12000,8000
            CA-E/1 2 260000.00,40000.00,260000.00,1800.00
            ```text
            CSWEET-2025/1
            SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=176100 9=0 10=0 11=321 12=321 13=161
            SE-spouse 2=8000 3=8000 4a=7388 4c=7388 6=7388 8d=0 9=176100 10=916 11=214 12=1130 13=565
            8959 1=260000 2=0 3=0 4=260000 5=250000 6=10000 7=90 8=0 9=250000 10=0 11=0 12=90 13=18470 14=250000 15=260000 16=0 17=18470 18=166.23 19=4310 20=260000 21=3770 22=540 23=0 24=540
            8960 1=0 2=0 3=0 4a=45000 4b=-20000 4c=25000 5d=0 6=0 7=0 8=25000 9a=0 9b=0 9c=0 9d=0 10=0 11=0 12=25000 13=304274 14=250000 15=54274 16=25000 17=950
            8812 1=304274 2d=0 3=304274 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=51159.76 14=4400 16a=0
            1040 status=2 1a=260000 1z=260000 2b=0 8=45000 9=305000 10=726 11a=304274 11b=304274 12e=31500 13b=0 14=31500 15=272774 16=51159.76 18=51159.76 19=4400 21=4400 22=46759.76 23=2657.23 24=49416.99 25a=40000 25b=0 25c=540 25d=40540 26=0 28=0 27a=0 32=0 33=40540 37=8876.99
            S1 3=0 5=45000 10=45000 15=726 26=726
            S2 4=1451 11=256.23 12=950 21=2657.23
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=180 Buse=0 B3=24000 B12=3000 B14=1000 B18=5500 B16=1200 B17=200 B9=600 B13=0 B20=11500 B21=12500 PAg=0 PAh=0 PAi=0 PAk=12000 PBg=0 PBh=0 PBi=0 PBk=8000 23a=48000 23c=6000 23d=11000 23e=23000 24=25000 25=0 26=25000 32=20000 41=45000 29ah=0 29ak=20000 29bg=0 29bi=0 30=20000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=304274 sub=0 add=0 agi=304274 deduction=11412 basis=292862 regular=20113 credits=1256 health=0 other=0 tax=18857 paid=1800 over=0 due=17057 wages=260000 withheld=1800 dependents=2 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """);
        var lines = SurtaxKit("surtaxes25", reply);
        void Amount(string form, string line, decimal expected) =>
            Assert.Equal(expected, lines.GetProperty(form).GetProperty(line).GetDecimal());
        Amount("8959", "8", 18470);
        Amount("8959", "13", 166);
        Amount("8959", "18", 256);
        Amount("8960", "4b", -20000);
        Amount("8960", "12", 25000);
        Amount("S2", "4", 1451);
        Amount("S2", "11", 256);
        Amount("S2", "12", 950);
        Amount("S2", "21", 2657);
        Amount("1040", "24", 49417);
        Amount("1040", "25c", 540);
        Amount("1040", "37", 8877);
        Amount("CA540", "114", 17057);
        foreach (var wrong in new[] {
            reply.Replace("4b=-20000", "4b=-21000").Replace("2=0 3=0 4a=45000", "2=1000 3=0 4a=45000")
                .Replace("4c=25000", "4c=24000"),
            reply.Replace("4b=-20000", "4b=-19999").Replace("4c=25000", "4c=25001").Replace("8=25000 9a=0 9b=0", "8=25001 9a=0 9b=1")
                .Replace("9d=0 10=0 11=0", "9d=1 10=0 11=1"),
            reply.Replace("8=0 9=250000", "8=1000 9=250000"),
            reply.Replace("4=1451 11=256.23 12=950", "4=1451 11=950 12=256.23"),
            reply.Replace("13=18470", "13=12000"), reply.Replace("19=4310", "19=4311") })
        {
            Assert.NotEqual(reply, wrong);
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", wrong));
        }
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("interest-surtax25", 0, 38, 0, 18412)]
    [InlineData("zero-investment25", 45, 0, 0, -2076)]
    [InlineData("reduced-credit25", 1350, 0, 4350, -20666)]
    [InlineData("phased-credit25", 2142, 0, 0, 9756)]
    public void Finance2025SurtaxThresholdsRetainRequiredZeroForms(string sample, int payroll, int niit, int child, int due)
    {
        var reply = FormReply(sample, sample switch
        {
            "zero-investment25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-W2/1 0 251000.00,40000.00,251000.00,1800.00
                ```text
                CSWEET-2025/1
                8959 1=255000 2=0 3=0 4=255000 5=250000 6=5000 7=45 8=0 9=250000 10=0 11=0 12=45 13=0 14=250000 15=255000 16=0 17=0 18=0 19=4192.5 20=255000 21=3697.5 22=495 23=0 24=495
                8960 1=0 2=0 3=0 4a=0 4b=0 4c=0 5d=0 6=0 7=0 8=0 9a=0 9b=0 9c=0 9d=0 10=0 11=0 12=0 13=251000 14=250000 15=1000 16=0 17=0
                1040 status=2 1a=251000 1z=251000 2b=0 8=0 9=251000 10=0 11a=251000 11b=251000 12e=31500 13b=0 14=31500 15=219500 16=38374 18=38374 19=0 21=0 22=38374 23=45 24=38419 25a=40000 25b=0 25c=495 25d=40495 26=0 28=0 27a=0 32=0 33=40495 34=2076
                S2 4=0 11=45 12=0 21=45
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=251000 sub=0 add=0 agi=251000 deduction=11412 basis=239588 regular=15159 credits=306 health=0 other=0 tax=14853 paid=1800 over=0 due=13053 wages=251000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "interest-surtax25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-INT/1 71000.00,0.00
                CA-W2/1 0 180000.00,20000.00,180000.00,1800.00
                ```text
                CSWEET-2025/1
                8960 1=71000 2=0 3=0 4a=0 4b=0 4c=0 5d=0 6=0 7=0 8=71000 9a=0 9b=0 9c=0 9d=0 10=0 11=0 12=71000 13=251000 14=250000 15=1000 16=1000 17=38
                1040 status=2 1a=180000 1z=180000 2b=71000 8=0 9=251000 10=0 11a=251000 11b=251000 12e=31500 13b=0 14=31500 15=219500 16=38374 18=38374 19=0 21=0 22=38374 23=38 24=38412 25a=20000 25b=0 25c=0 25d=20000 26=0 28=0 27a=0 32=0 33=20000 37=18412
                S2 4=0 11=0 12=38 21=38
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=251000 sub=0 add=0 agi=251000 deduction=11412 basis=239588 regular=15159 credits=306 health=0 other=0 tax=14853 paid=1800 over=0 due=13053 wages=180000 withheld=1800 dependents=0 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "phased-credit25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-W2/1 2 488000.00,90000.00,488000.00,1800.00
                ```text
                CSWEET-2025/1
                8959 1=488000 2=0 3=0 4=488000 5=250000 6=238000 7=2142 8=0 9=250000 10=0 11=0 12=2142 13=0 14=250000 15=488000 16=0 17=0 18=0 19=9668 20=488000 21=7076 22=2592 23=0 24=2592
                8960 1=0 2=0 3=0 4a=0 4b=0 4c=0 5d=0 6=0 7=0 8=0 9a=0 9b=0 9c=0 9d=0 10=0 11=0 12=0 13=488000 14=250000 15=238000 16=0 17=0
                8812 1=488000 2d=0 3=488000 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=88000 11=4400 12=0 13=100206 14=0 16a=0
                1040 status=2 1a=488000 1z=488000 2b=0 8=0 9=488000 10=0 11a=488000 11b=488000 12e=31500 13b=0 14=31500 15=456500 16=100206 18=100206 19=0 21=0 22=100206 23=2142 24=102348 25a=90000 25b=0 25c=2592 25d=92592 26=0 28=0 27a=0 32=0 33=92592 37=9756
                S2 4=0 11=2142 12=0 21=2142
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=488000 sub=0 add=0 agi=488000 deduction=11412 basis=476588 regular=37200 credits=1256 health=0 other=0 tax=35944 paid=1800 over=0 due=34144 wages=488000 withheld=1800 dependents=2 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            "reduced-credit25" => """
                # 2025 form drafts · personal 2025
                Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
                CA-W2/1 2 400001.00,90000.00,400001.00,1800.00
                ```text
                CSWEET-2025/1
                8959 1=400001 2=0 3=0 4=400001 5=250000 6=150001 7=1350.01 8=0 9=250000 10=0 11=0 12=1350.01 13=0 14=250000 15=400001 16=0 17=0 18=0 19=7600.02 20=400001 21=5800.01 22=1800.01 23=0 24=1800.01
                8960 1=0 2=0 3=0 4a=0 4b=0 4c=0 5d=0 6=0 7=0 8=0 9a=0 9b=0 9c=0 9d=0 10=0 11=0 12=0 13=400001 14=250000 15=150001 16=0 17=0
                8812 1=400001 2d=0 3=400001 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=1000 11=50 12=4350 13=74134.24 14=4350 16a=0
                1040 status=2 1a=400001 1z=400001 2b=0 8=0 9=400001 10=0 11a=400001 11b=400001 12e=31500 13b=0 14=31500 15=368501 16=74134.24 18=74134.24 19=4350 21=4350 22=69784.24 23=1350.01 24=71134.25 25a=90000 25b=0 25c=1800.01 25d=91800.01 26=0 28=0 27a=0 32=0 33=91800.01 34=20665.76
                S2 4=0 11=1350.01 12=0 21=1350.01
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=400001 sub=0 add=0 agi=400001 deduction=11412 basis=388589 regular=29016 credits=1256 health=0 other=0 tax=27760 paid=1800 over=0 due=25960 wages=400001 withheld=1800 dependents=2 taxpayers=2
                End of review · personal 2025 · 1 state worksheets
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        });
        var lines = SurtaxKit(sample, reply);
        decimal Read(string kind, string key) => lines.GetProperty(kind).TryGetProperty(key, out var n) ? n.GetDecimal() : 0;
        Assert.Equal((decimal)payroll, Read("S2", "11"));
        Assert.Equal((decimal)niit, Read("S2", "12"));
        Assert.Equal((decimal)child, Read("1040", "19"));
        Assert.Equal((decimal)due, Read("1040", "37") - Read("1040", "35a"));
        Assert.Equal((decimal)niit, lines.GetProperty("8960").GetProperty("17").GetDecimal());
        var omitted = string.Join("\n", reply.ReplaceLineEndings("\n").Split('\n').Where(l => !l.StartsWith("8960 ")));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", omitted));
        if (sample == "phased-credit25")
            foreach (var line in new[] { "12", "13", "14" })
                Assert.False(lines.GetProperty("8812").TryGetProperty(line, out _));
        if (sample == "reduced-credit25")
            Assert.Equal(1800m, Read("1040", "25c"));
    }
}
