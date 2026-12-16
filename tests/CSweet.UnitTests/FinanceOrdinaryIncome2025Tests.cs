using System.Text.Json;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    // The annual run reads all three actual TaxPrep replies. Keep compact
    // synthetic copies of their transfer sections for standalone client tests.
    [Fact]
    [Trait("Category", "AgentHarness")]
    public void Finance2025MatchesOrdinaryPartnershipIncomeWithoutServicePayments()
    {
        const string company = """
            # 2025 form drafts · business 2025 north
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-LLC/1 alpha,beta|60,60,60,0,0,0,0,600,480|40,40,40,0,0,0,0,400,320|se=12000:18000,8000:12000|qbi=12000:0:0,8000:0:0|close=f:3600:120:active,a:2400:80:passive|books=11000:26800:20000:400:300:600:500|annual=480,320
            ```text
            CSWEET-2025/1
            1065 1a=30000 1b=0 1c=30000 2=0 3=30000 7=0 8=30000 10=0 16c=0 22=10000 23=20000 K1=20000 K4c=0 9=0 11=0 12=0 13=9000 14=1000 15=0 17=0 18=0 19=0 20=0 21=0 K4a=0 K4b=0
            K1 1=12000 4c=0 4a=0 4b=0 L1=6000 L2=1200 L3=12000 L4=0 L5=3600 L6=15600
            K1 1=8000 4c=0 4a=0 4b=0 L1=4000 L2=800 L3=8000 L4=0 L5=2400 L6=10400
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA nexus llc STATE revenue=30000 annual=800 fee=0 tax=800 paid=800 over=0 due=0
            End of review · business 2025 north · 1 state worksheets
            """;
        foreach (var alias in new[] { "north", "south" })
        {
            var sample = $"ordinary-{alias}25";
            var kit = ServiceKit($"business 2025 {alias}", sample, FormReply(sample, company.Replace("north", alias)));
            CheckFilledSet(kit, "1065", 1, "CA568", 3);
            var member = kit.GetProperty("lines").GetProperty("K1-01");
            Assert.Equal(12000, member.GetProperty("1").GetInt32());
            Assert.Equal(12000, member.GetProperty("14a").GetInt32());
            Assert.Equal(3600, member.GetProperty("19F").GetInt32());
            Assert.False(member.TryGetProperty("19A", out _));
            Assert.Equal(2400, kit.GetProperty("lines").GetProperty("K1-02").GetProperty("19A").GetInt32());
            Assert.False(member.TryGetProperty("4c", out var payment) && payment.GetInt32() != 0);
        }
        var reply = FormReply("ordinary25", """
            # 2025 form drafts · personal 2025
            Tax rules · 2025 revision 7 · 16AEDFE852D4298E8286B253EF3738E0B515DCEDDF8F72C7731D7D9CD5DCC31B
            CA-ROWS/1 birch,loft|north:primary,south:spouse|4|build=7:330000,7:330000|earn=12000,12000|annual=480,480|qbiRent=birch:162,loft:162
            CA-E/1 2 120000.00,16500.00,120000.00,1800.00
            ```text
            CSWEET-2025/1
            SE-primary 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=120000 9=56100 10=1374 11=321 12=1695 13=848
            SE-spouse 2=12000 3=12000 4a=11082 4c=11082 6=11082 8d=0 9=176100 10=1374 11=321 12=1695 13=848
            8995 B1=11152 B2=11152 B3=12500 B4=12500 2=47304 3=0 4=47304 5=9461 6=0 7=0 8=0 9=0 10=9461 11=135804 12=0 13=135804 14=27161 15=9461 16=0 17=0
            8812 1=167304 2d=0 3=167304 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=17623.46 14=4400 16a=0
            1040 status=2 1a=120000 1z=120000 2b=0 8=49000 9=169000 10=1696 11a=167304 11b=167304 12e=31500 13a=9461 13b=0 14=40961 15=126343 16=17623.46 18=17623.46 19=4400 21=4400 22=13223.46 23=3390 24=16613.46 25a=16500 25b=0 25c=0 25d=16500 26=0 28=0 27a=0 32=0 33=16500 37=113.46
            S1 3=0 5=49000 10=49000 15=1696 26=1696
            S2 4=3390 11=0 12=0 21=3390
            E Adays=180 Ause=0 A3=24000 A12=3000 A14=1000 A18=5500 A16=1200 A17=200 A9=600 A13=0 A20=11500 A21=12500 Bdays=180 Buse=0 B3=24000 B12=3000 B14=1000 B18=5500 B16=1200 B17=200 B9=600 B13=0 B20=11500 B21=12500 PAg=0 PAh=0 PAi=0 PAk=12000 PBg=0 PBh=0 PBi=0 PBk=12000 23a=48000 23c=6000 23d=11000 23e=23000 24=25000 25=0 26=25000 32=24000 41=49000 29ah=0 29ak=24000 29bg=0 29bi=0 30=24000 31=0
            END
            ```
            ## State worksheet · CA
            CSWEET-STATE/1 CA resident california STATE federal=167304 sub=0 add=960 agi=168264 deduction=11412 basis=156852 regular=7465 credits=1256 health=0 other=0 tax=6209 paid=1800 over=0 due=4409 wages=120000 withheld=1800 dependents=2 taxpayers=2
            End of review · personal 2025 · 1 state worksheets
            """);
        var household = ServiceKit("personal 2025", "ordinary25", reply);
        CheckFilledSet(household, "1040", 2, "CA540", 6);
        Assert.Empty(household.GetProperty("serviceShares").EnumerateArray());
        Assert.Equal(JsonValueKind.Object, household.GetProperty("memberTemplates").ValueKind);
        Assert.Equal(new[] { 12000, 12000 }, household.GetProperty("memberEarnings").EnumerateArray().Select(v => v.GetInt32()));
        var forms = household.GetProperty("lines");
        Assert.Equal(24000, forms.GetProperty("E").GetProperty("32").GetInt32());
        Assert.Equal(9461, forms.GetProperty("1040").GetProperty("13a").GetInt32());
        Assert.Equal(113, forms.GetProperty("1040").GetProperty("37").GetInt32());
        Assert.Equal(4409, forms.GetProperty("CA540").GetProperty("114").GetInt32());

        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 })
        {
            var revised = ServiceKit("personal 2025", "ordinary-corrected25", FormReply("ordinary-corrected25", ""));
            CheckFilledSet(revised, "1040", 2, "CA540", 6);
            var updated = revised.GetProperty("lines");
            Assert.Equal(213, updated.GetProperty("1040").GetProperty("37").GetInt32());
            Assert.Equal(4459, updated.GetProperty("CA540").GetProperty("114").GetInt32());
            Assert.True(JsonElement.DeepEquals(forms.GetProperty("E"), updated.GetProperty("E")));
            Assert.True(JsonElement.DeepEquals(household.GetProperty("memberEarnings"), revised.GetProperty("memberEarnings")));
        }
    }
}
