using System.IO.Compression;
using System.Text.Json;
using CSweet.TaxEngine.Forms;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static JsonElement ServiceKit(string title, string sample, string reply)
    {
        byte[] bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var source = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(source.GetEntry("Start.html")!.Open());
        var json = reader.ReadToEnd().Split("id=\"source\">")[1].Split("</script>")[0];
        using var doc = JsonDocument.Parse(json);
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}.zip"), bytes);
        return doc.RootElement.Clone();
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("north", 3000)]
    [InlineData("south", 2000)]
    public void Finance2025ServicePaymentsReconcileBothCapitalSchedules(string alias, int payment)
    {
        var title = $"business 2025 {alias}";
        var sample = $"service-{alias}25";
        var reply = FormReply(sample, alias == "north" ? """
            # 2025 form drafts · business 2025 north
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|se=15000:18000,8000:12000|qbi=12000:0:0,8000:0:0|close=f:3600:120:active,a:2400:80:passive|books=11000:26800:20000:400:300:600:500
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=3000 16c=0 22=10000 23=20000 K1=20000 K4c=3000 9=0 11=0 12=0 13=7000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=3000 K4b=0
            K1 1=12000 4c=3000 4a=3000 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600
            K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 north · 1 state worksheets
            """ : """
            # 2025 form drafts · business 2025 south
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|se=14000:18000,8000:12000|qbi=12000:0:0,8000:0:0|close=f:3600:120:active,a:2400:80:passive|books=11000:26800:20000:400:300:600:500
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=2000 16c=0 22=10000 23=20000 K1=20000 K4c=2000 9=0 11=0 12=0 13=8000 14=0 15=0 17=0 18=0 19=0 20=0 21=0 K4a=2000 K4b=0
            K1 1=12000 4c=2000 4a=2000 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600
            K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 south · 1 state worksheets
            """);
        var kit = ServiceKit(title, sample, reply);
        var lines = kit.GetProperty("lines");
        void Amount(string form, string line, int expected) =>
            Assert.Equal(expected, lines.GetProperty(form).GetProperty(line).GetInt32());
        Amount("1065", "10", payment);
        Amount("1065", "22", 10000);
        Amount("1065", "23", 20000);
        Amount("1065", "analysis1", 20000 + payment);
        Amount("1065", "analysisActive", 12000 + payment);
        Amount("1065", "analysisPassive", 8000);
        Amount("1065", "M1_3", payment);
        Amount("1065", "M1_9", 20000 + payment);
        Amount("1065", "M2_3", 20000 + payment);
        Amount("1065", "M2_7", payment);
        Amount("1065", "M2_8", 6000 + payment);
        Amount("1065", "M2_9", 26000);
        Amount("CA568", "B14", payment);
        Amount("CA568", "B21", 10000 - payment);
        Amount("CA568", "K21aCA", 20000 + payment);
        Amount("CA568", "M1_3", payment);
        Amount("CA568", "M2_3", 20000);
        Amount("CA568", "M2_8", 6000);
        Amount("CA568", "M2_9", 26000);
        Amount("K1-01", "4a", payment);
        Amount("K1-01", "4c", payment);
        Amount("CAK1-01", "4ad", payment);
        Amount("CAK1-01", "4cd", payment);
        Assert.False(lines.GetProperty("CAK1-01").TryGetProperty("4ce", out _));
        Amount("K1-01", "L6", 15600);
        Amount("K1-01", "14a", 12000 + payment);
        Assert.Equal(12000, kit.GetProperty("statements")[0].GetProperty("Ordinary").GetInt32());
        foreach (var broken in new[] {
            reply.Replace($"|se={12000+payment}:18000", "|se=12000:18000"),
            reply.Replace($"|se={12000+payment}:18000,8000:12000", ""),
            reply.Replace($"4a={payment} 4b=0", $"4a=0 4b={payment}")
                .Replace($"K4a={payment} K4b=0", $"K4a=0 K4b={payment}"),
            reply.Replace("|close=f:", "|close=a:"),
            reply.Replace("|qbi=12000:", $"|qbi={12000+payment}:"),
            reply.Replace("|books=11000:26800:20000:", $"|books=11000:26800:{20000+payment}:")
        })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, broken));
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025ServiceIncomeIsCheckedAgainstEachSpousesEarnings()
    {
        const string sample = "service-household25";
        var reply = FormReply(sample, """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|2|build=7:330000,7:330000|earn=15000,14000|services=12000:3000,12000:2000
            CA-E/1 2 120000.00,16500.00,120000.00,1800.00
            ```text
            CSWEET-2025/1
            SE-primary 2=15000 3=15000 4a=13853 4c=13853 6=13853 8d=120000 9=56100 10=1718 11=402 12=2120 13=1060
            SE-spouse 2=14000 3=14000 4a=12929 4c=12929 6=12929 8d=0 9=176100 10=1603 11=375 12=1978 13=989
            8995 B1=10940 B2=11011 2=21951 3=0 4=21951 5=4390 6=0 7=0 8=0 9=0 10=4390 11=140451 12=0 13=140451 14=28090 15=4390 16=0 17=0
            8812 1=171951 2d=0 3=171951 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=19761.42 14=4400 16a=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=54000 9=174000 10=2049 11a=171951 11b=171951 12e=31500 13a=4390 13b=0 14=35890 15=136061 16=19761.42 18=19761.42 19=4400 21=4400 22=15361.42 23=4098 24=19459.42 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 37=2959.42
            S1 3=0 5=54000 10=54000 15=2049 26=2049
            S2 4=4098 11=0 12=0 21=4098
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=180 Buse=0 B3=24000 B12=3000 B14=1000 B18=5500 B16=1200 B17=200 B9=600 B13=0 B20=11500 B21=12500 PAg=0 PAh=0 PAi=0 PAk=15000 PBg=0 PBh=0 PBi=0 PBk=14000 23a=48000 23c=6000 23d=11000 23e=23000 24=25000 25=0 26=25000 32=29000 41=54000 29ah=0 29ak=29000 29bg=0 29bi=0 30=29000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=171951 sub=0 add=0 agi=171951 deduction=11412 basis=160539 regular=7807 credits=1256 health=0 other=0 tax=6551 paid=1800 over=0 due=4751 wages=120000 withheld=1800 dependents=2 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """);
        var kit = ServiceKit("personal 2025", sample, reply);
        var lines = kit.GetProperty("lines");
        void Amount(string form, string line, decimal expected) =>
            Assert.Equal(expected, lines.GetProperty(form).GetProperty(line).GetDecimal());
        Amount("SE-primary", "2", 15000);
        Amount("SE-spouse", "2", 14000);
        Amount("E", "PAk", 15000);
        Amount("E", "PBk", 14000);
        Amount("1040", "8", 54000);
        Amount("1040", "10", 2049);
        Amount("1040", "11b", 171951);
        Amount("1040", "13a", 4390);
        Amount("1040", "37", 2959);
        var shares = kit.GetProperty("serviceShares");
        Assert.Equal(3000, shares[0].GetProperty("Payment").GetInt32());
        Assert.Equal(2000, shares[1].GetProperty("Payment").GetInt32());
        foreach (var broken in new[] {
            reply.Replace("12000:3000,12000:2000", "12000:2000,12000:3000"),
            reply.Replace("|services=12000:3000", "|services=12000:0"),
            reply.Replace("|earn=15000,14000", "")
        })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer("personal 2025", broken));
    }
}
