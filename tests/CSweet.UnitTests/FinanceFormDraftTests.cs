using System.IO.Compression;
using System.Text;
using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private const string PersonalForms = """
        # 2026 form drafts · personal 2026
        Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
        Synthetic review
        ```text
        CSWEET-2026/1
        1040 status=2 1a=120000 1z=120000 2b=0 8=48500 9=168500 10=732.57 11a=167767.43 11b=167767.43 12e=32200 12f=0 13a=0 14=32200 15=135567.43 16=19248.83 18=19248.83 19=4400 21=4400 22=14848.83 23=1465.13 24a=16313.96 24c=16313.96 28=0 33=3000 37=13313.96
        SE-primary 2=12500 3=12500 4a=11543.75 4c=11543.75 6=11543.75 8d=184500 9=0 10=0 11=334.77 12=334.77 13=167.39
        SE-spouse 2=8000 3=8000 4a=7388 4c=7388 6=7388 8d=40000 9=144500 10=916.11 11=214.25 12=1130.36 13=565.18
        8812 1=167767.43 2d=0 3=167767.43 4=2 5=4400 6=0 7=0 8=4400 9=400000 10=0 11=0 12=4400 13=19248.83 14=4400 16a=0
        S1 3=0 5=48500 10=48500 15=732.57 26=732.57
        S2 4=1465.13 15=1465.13 21=1465.13
        E Adays=310 Ause=0 A3=24000 A12=3000 A14=1000 A18=4000 A16=1200 A17=200 A9=600 A20=10000 A21=14000 Bdays=310 Buse=0 B3=24000 B12=3000 B14=1000 B18=4000 B11=1000 B13b=500 B5=500 B20=10000 B21=14000 23a=48000 23c=6000 23d=8000 23e=20000 24=28000 25=0 26=28000 32=20500 41=48500
        END
        ```
        ## State worksheet · CA
        State reconciliation
        End of review · personal 2026 · 1 state worksheets
        """;
    private const string PartnershipForms = """
        # 2026 form drafts · business 2026 north
        Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
        Synthetic partnership
        ```text
        CSWEET-2026/1
        1065 1a=40000 1b=0 1c=40000 2=5000 3=35000 7=0 8=35000 10=500 16c=3000 22=15000 23=20000 K1=20000 K4c=500
        K1 1=12000 4c=500
        K1 1=8000 4c=0
        END
        ```
        ## State worksheet · CA
        Entity review
        End of review · business 2026 north · 1 state worksheets
        """;
    private const string FamilyForms = """
        # 2026 form drafts · personal 2026
        Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
        Synthetic family
        ```text
        CSWEET-2026/1
        8812 1=2000 2d=0 3=2000 4=3 5=6600 6=0 7=0 8=6600 9=200000 10=0 11=0 12=6600 13=0 14=0 16a=6600 count=3 16b=5100 17=5100 18a=2000 20=0 21=120 22=30 23=150 24=50 25=100 26=100 27=100
        1040 status=1 1a=2000 1z=2000 2b=0 8=0 9=2000 10=0 11a=2000 11b=2000 12e=16100 12f=0 13a=0 14=16100 15=0 16=0 18=0 19=0 21=0 22=0 23=0 24a=0 24c=0 28=100
        END
        ```
        End of review · personal 2026 · 0 state worksheets
        """;

    private static string FormReply(string name, string fallback) =>
        Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder
            ? File.ReadAllText(Path.Combine(folder, $"forms-{name}.txt")) : fallback;

    [Theory]
    [InlineData("household", "personal 2026", 7)]
    [InlineData("family", "personal 2026", 2)]
    [InlineData("partnership", "business 2026 north", 3)]
    [InlineData("member-lines", "business 2026 boats", 4)]
    [InlineData("split-lines", "business 2026 sample", 3)]
    [InlineData("wage-lines", "personal 2026", 1)]
    [InlineData("additional", "personal 2026", 2)]
    [InlineData("resident", "personal 2026", 1)]
    [InlineData("llc", "business 2026 north", 3)]
    [InlineData("surtaxes", "personal 2026", 7)]
    [InlineData("activities", "personal 2026", 4)]
    public void FinanceWorkspaceDownloadsOnlyMatchingNumericReviewForms(string name, string title, int count)
    {
        var reply = DraftReply(name);
        var bytes = ReturnForms2026.CreateZip(title, reply);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(count, zip.Entries.Count(e => e.FullName.StartsWith("Federal/") && e.Name.EndsWith(".pdf")));
        Assert.Equal(name is "household" or "partnership" or "resident" or "llc", zip.GetEntry("Worksheets/CA.txt") != null);
        Assert.Equal(reply.Contains("CSWEET-STATE/1 CA"), zip.GetEntry("State/CA.pdf") != null);
        Assert.NotNull(zip.GetEntry("Read-me-DO-NOT-FILE.txt"));
        foreach (var file in zip.Entries.Where(e => e.Name.EndsWith(".pdf")))
        {
            using var reader = new StreamReader(file.Open(), Encoding.Latin1);
            var pdf = reader.ReadToEnd();
            Assert.StartsWith("%PDF-", pdf);
            Assert.DoesNotContain("CS26000", pdf);
            Assert.DoesNotContain("/Choice1", pdf);
            Assert.DoesNotContain("/JavaScript", pdf);
            Assert.DoesNotContain("/XFA", pdf);
            if (file.Name == "CA.pdf")
            {
                Assert.Contains("STATE WORKSHEET    /    CA", pdf);
                Assert.DoesNotContain("CALCULATION-METHOD", pdf);
            }
            if (file.Name == "Form-1040.pdf" && name is "family" or "wage-lines" or "household")
                Assert.Contains(name switch { "family" => "/V (100)", "wage-lines" => "/V (6385)", _ => "/V (167767.43)" }, pdf);
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
            File.WriteAllBytes(Path.Combine(folder, $"forms-{name}.zip"), bytes);
    }

    private static string DraftReply(string name) => FormReply(name, name switch
    {
            "activities" => """
                # 2026 form drafts · personal 2026
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic worksheet
                ```text
                CSWEET-2026/1
                1040 status=1 1a=50000 1z=50000 2b=0 8=2000 9=52000 10=0 11a=52000 11b=52000 12e=16100 12f=0 13a=0 14=16100 15=35900 16=4063 18=4063 19=0 21=0 22=4063 23=0 24a=4063 24c=4063 28=0 33=3000 37=1063
                S1 3=0 5=2000 10=2000 15=0 26=0
                E PAg=200 PAh=0 PAi=0 PAk=600 PBg=200 PBh=0 PBi=0 PBk=600 PCg=200 PCh=0 PCi=0 PCk=600 PDg=200 PDh=0 PDi=0 PDk=600 32=2000 41=2000 29ah=0 29ak=3000 29bg=1000 29bi=0 30=3000 31=1000
                E PAg=200 PAh=0 PAi=0 PAk=600
                END
                ```
                End of review · personal 2026 · 0 state worksheets
                """,
            "surtaxes" => """
                # 2026 form drafts · personal 2026
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic fixture
                ```text
                CSWEET-2026/1
                SE-primary 2=10000 3=10000 4a=9235 4c=9235 6=9235 8d=184500 9=0 10=0 11=267.82 12=267.82 13=133.91
                8959 1=260000 2=0 3=0 4=260000 5=250000 6=10000 7=90 8=0 9=250000 10=0 11=0 12=90 13=9235 14=250000 15=260000 16=0 17=9235 18=83.12 19=4310 20=260000 21=3770 22=540 23=0 24=540
                8960 1=1000 2=0 3=0 4a=24000 4b=-10000 4c=14000 5d=0 6=0 7=0 8=15000 9a=100 9b=200 9c=0 9d=300 10=0 11=300 12=14700 13=284866.09 14=250000 15=34866.09 16=14700 17=558.6
                1040 status=2 1a=260000 1z=260000 2b=1000 8=24000 9=285000 10=133.91 11a=284866.09 11b=284866.09 12e=32200 12f=0 13a=0 14=32200 15=252666.09 16=45835.86 18=45835.86 19=0 21=0 22=45835.86 23=999.54 24a=46835.4 24c=46835.4 25a=30000 25b=0 25c=540 25d=30540 26=0 28=0 33=30540 37=16295.4
                S1 3=0 5=24000 10=24000 15=133.91 26=133.91
                S2 4=267.82 6=558.6 11=83.12 15=909.54 17b=90 17d=90 20=90 21=999.54
                E Adays=310 Ause=0 A3=24000 A12=3000 A14=1000 A18=4000 A20=10000 A21=14000 23a=24000 23c=3000 23d=4000 23e=10000 24=14000 25=0 26=14000 32=10000 41=24000
                END
                ```
                End of review · personal 2026 · 0 state worksheets
                """,
            "additional" => """
                # 2026 form drafts · personal 2026
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic fixture
                ```text
                CSWEET-2026/1
                S1A 1=300501 2e=0 3=300501 8=5000 9=5000 10=300501 11=300000 12=501 13=0 14=0 15=5000 20=1000 21=1000 22=300501 23=300000 24=501 25=0 26=0 27=1000 29=5000 30=5000 31=300501 32=200000 33=100501 34=101 35=20200 36=0 37=300501 38=150000 39=150501 40=9030.06 41=0 42a=0 42b=0 43=0 44=6000
                1040 status=2 1a=300501 1z=300501 2b=0 8=0 9=300501 10=0 11a=300501 11b=300501 12e=35500 12f=0 13a=6000 14=41500 15=259001 16=47356.24 18=47356.24 19=0 21=0 22=47356.24 23=0 24a=47356.24 24c=47356.24 28=0 33=3000 37=44356.24
                END
                ```
                End of review · personal 2026 · 0 state worksheets
                """,
            "resident" => """
                # 2026 form drafts · personal 2026
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic fixture
                ```text
                CSWEET-2026/1
                1040 status=2 1a=140000 1z=140000 2b=0 8=0 9=140000 10=0 11a=140000 11b=140000 12e=32200 12f=0 13a=0 14=32200 15=107800 16=13140 18=13140 19=0 21=0 22=13140 23=0 24a=13140 24c=13140 28=0 33=3000 37=10140
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA resident california STATE federal=140000 sub=5000 add=2000 agi=137000 deduction=12000 basis=125000 regular=4590 credits=100 health=0 other=20 tax=4510 paid=4900 over=390 due=0
                Synthetic worksheet
                End of review · personal 2026 · 1 state worksheets
                """,
            "llc" => """
                # 2026 form drafts · business 2026 north
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic fixture
                ```text
                CSWEET-2026/1
                1065 1a=40000 1b=0 1c=40000 2=0 3=40000 7=0 8=40000 10=0 16c=0 22=20000 23=20000 K1=20000 K4c=0 K4a=0 K4b=0
                K1 1=10000 4c=0
                K1 1=10000 4c=0
                END
                ```
                ## State worksheet · CA
                CSWEET-STATE/1 CA nexus llc STATE revenue=500000 annual=800 fee=2500 tax=3300 paid=3000 over=0 due=300
                Synthetic worksheet
                End of review · business 2026 north · 1 state worksheets
                """,
            "member-lines" => """
                # 2026 form drafts · business 2026 boats
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic draft
                ```text
                CSWEET-2026/1
                1065 1a=435300387 1b=0 1c=435300387 2=0 3=435300387 7=0 8=435300387 10=0 16c=0 22=52122551 23=383177836 K1=383177836 K4c=0 9=0 11=0 12=0 13=0 14=0 15=0 17=0 18=0 19=0 20=0 21=52122551 K4a=0 K4b=0
                K1 1=114953351 4c=0 L1=741958 L2=0 L3=125187 L4=0 L5=42300 L6=824845
                K1 1=153271134 4c=0 L1=1189277 L2=0 L3=0 L4=-87834 L5=1650 L6=1099793
                K1 1=114953351 4c=0 L1=741958 L2=0 L3=125187 L4=0 L5=42300 L6=824845
                END
                ```
                End of review · business 2026 boats · 0 state worksheets
                """,
            "wage-lines" => """
                # 2026 form drafts · personal 2026
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic draft
                ```text
                CSWEET-2026/1
                1040 status=1 1a=50510 1z=50510 2b=0 8=0 9=50510 10=0 11a=50510 11b=50510 12e=16100 12f=0 13a=0 14=16100 15=34410 16=3883 18=3883 19=0 21=0 22=3883 23=0 24a=3883 24c=3883 25a=10268 25b=0 25c=0 25d=10268 26=0 28=0 33=10268 34=6385
                END
                ```
                End of review · personal 2026 · 0 state worksheets
                """,
            "split-lines" => """
                # 2026 form drafts · business 2026 sample
                Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D
                Synthetic draft
                ```text
                CSWEET-2026/1
                1065 1a=40000 1b=0 1c=40000 2=5000 3=35000 7=0 8=35000 10=500 16c=3000 22=15000 23=20000 K1=20000 K4c=500 9=5000 11=0 12=0 13=6000 14=0 15=0 17=0 18=0 19=0 20=0 21=500 K4a=375 K4b=125
                K1 1=12000 4c=400 4a=300 4b=100
                K1 1=8000 4c=100 4a=75 4b=25
                END
                ```
                End of review · business 2026 sample · 0 state worksheets
                """,
        "household" => PersonalForms,
        "family" => FamilyForms,
        _ => PartnershipForms
    });

    [Theory]
    [InlineData("member-lines", "L6=824845", "L6=824846")]
    [InlineData("member-lines", " L4=-87834", "")]
    [InlineData("member-lines", "21=52122551", "21=52122552")]
    [InlineData("split-lines", "4a=75", "4a=76")]
    [InlineData("split-lines", "K4a=375 K4b=125", "K4a=374 K4b=126")]
    [InlineData("split-lines", "13=6000", "13=6500")]
    [InlineData("wage-lines", "25b=0", "25b=200")]
    [InlineData("wage-lines", "26=0", "26=400")]
    [InlineData("wage-lines", " 25c=0", "")]
    [InlineData("surtaxes", "18=83.12", "18=83.13")]
    [InlineData("surtaxes", "24=540", "24=541")]
    [InlineData("surtaxes", "16=14700", "16=14000")]
    [InlineData("surtaxes", "17b=90", "17b=91")]
    [InlineData("additional", "34=101", "34=100")]
    [InlineData("additional", "44=6000", "44=6001")]
    [InlineData("llc", "fee=2500", "fee=900")]
    [InlineData("resident", "federal=140000", "federal=130000")]
    [InlineData("resident", "over=390", "over=500")]
    [InlineData("resident", "CA resident california", "AZ resident california")]
    [InlineData("activities", "PAk=600", "PAk=601")]
    [InlineData("activities", "31=1000", "31=1100")]
    public void FinanceWorkspaceRejectsUnbalancedLineDetails(string name, string original, string revised)
    {
        var draft = DraftReply(name);
        Assert.Contains(original, draft);
        string title = draft.Split('\n')[0].TrimEnd().Split(" · ")[1];
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip(title, draft.Replace(original, revised)));
    }

    [Theory]
    [InlineData("A21=14000", "A21=7000")]
    [InlineData("14=4400", "14=1")]
    [InlineData("4=1465.13", "4=1465.12")]
    [InlineData("A16=1200", "A16=12)")]
    [InlineData("A16=1200", "A16=1200 A16=1200")]
    [InlineData("A16=1200", "A16=123456789012345")]
    [InlineData("A16=1200", "unknown=1200")]
    [InlineData("status=2", "status=1")]
    [InlineData("SE-primary", "../../fake")]
    [InlineData("· CA", "· ../bad")]
    [InlineData("END", "truncated")]
    [InlineData("1 state worksheets", "2 state worksheets")]
    public void FinanceWorkspaceRejectsBrokenOrInjectedFormBlocks(string original, string altered) =>
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("personal 2026", PersonalForms.Replace(original, altered)));

    [Fact]
    public void FinanceWorkspaceRejectsAConflictingAnnualEdition()
    {
        const string original = "Tax rules · 2026 revision 1 · 34032594144975342783E3BA3828A6749C1550AD0DE0ED413066ADA5DE25C24D";
        Assert.Contains(original, PersonalForms);
        foreach (var replacement in new[] { "", original + "\n" + original, original[..^1] + "0", original.Replace("revision 1", "revision 2") })
            Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("personal 2026", PersonalForms.Replace(original, replacement)));
    }

    [Fact]
    public void FinanceWorkspaceRefusesMismatchedCaseAllocationOrUnreviewedRefund()
    {
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("business 2026 south", PartnershipForms));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("business 2026 north", PartnershipForms.Replace("1=8000", "1=7000")));
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateZip("personal 2026", FamilyForms.Replace("28=100", "28=100 33=100")));
    }

    [Fact]
    public void FinanceWorkspaceExportsEveryStateAndDcWorksheetSeparately()
    {
        const string codes = "AK AL AR AZ CA CO CT DC DE FL GA HI IA ID IL IN KS KY LA MA MD ME MI MN MO MS MT NC ND NE NH NJ NM NV NY OH OK OR PA RI SC SD TN TX UT VA VT WA WI WV WY";
        var all = codes.Split(' ');
        string sample = PersonalForms.Split("## State worksheet")[0] +
            string.Concat(all.Select(code => $"## State worksheet · {code}\nSynthetic review\n")) +
            "End of review · personal 2026 · 51 state worksheets";
        var bytes = ReturnForms2026.CreateZip("personal 2026", FormReply("jurisdictions", sample));
        using var zip = new ZipArchive(new MemoryStream(bytes));
        foreach (var code in all) Assert.NotNull(zip.GetEntry($"Worksheets/{code}.txt"));
        Assert.Equal(51, zip.Entries.Count(e => e.FullName.StartsWith("Worksheets/")));
    }
}
