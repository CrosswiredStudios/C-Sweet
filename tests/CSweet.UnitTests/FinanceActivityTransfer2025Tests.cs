using System.IO.Compression;
using CSweet.UI.Components.Finance;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    private static string OfficialReply(string sample)
    {
        string marker = sample is "north" or "south" ? "CA-LLC/1 alpha,beta" :
            "CA-ROWS/1 birch,loft|north:primary,south:spouse|" + (sample == "qbi" ? 2 : 0) +
            "\nCA-E/1 2 120000.00,16500.00,120000.00,1800.00";
        return FormReply(sample + "-official25",
            Reply2025(sample + "25").Replace("Tax rules ·", marker + "\nTax rules ·"));
    }

    [Theory]
    [Trait("Category", "AgentHarness")]
    [InlineData("household", "personal 2025", 5)]
    [InlineData("qbi", "personal 2025", 6)]
    [InlineData("north", "business 2025 north", 6)]
    [InlineData("south", "business 2025 south", 6)]
    public void Finance2025TransfersScheduleEAndMatchedEntityCopies(string sample, string title, int forms)
    {
        var reply = OfficialReply(sample);
        Assert.True(ReturnForms2026.HasOfficialTransfer(title, reply));
        var bytes = ReturnForms2026.CreateOfficialTransfer(title, reply);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(forms + 1, archive.Entries.Count);
        using var html = new StreamReader(archive.GetEntry("Start.html")!.Open());
        string page = html.ReadToEnd();
        if (title.StartsWith("personal"))
        {
            Assert.NotNull(archive.GetEntry("E.pdf"));
            Assert.NotNull(archive.GetEntry("S1.pdf"));
            Assert.Equal(sample == "qbi", archive.GetEntry("8995.pdf") != null);
            Assert.Contains("\"41\":48000", page);
            Assert.Contains("\"114\":4384", page);
            Assert.Contains(sample == "qbi" ? "\"35a\":1922" : "\"35a\":1042", page);
        }
        else
        {
            foreach (string form in new[] { "1065", "K1-01", "K1-02", "CA568", "CAK1-01", "CAK1-02" })
                Assert.NotNull(archive.GetEntry(form + ".pdf"));
            Assert.Contains("\"B21\":10000", page);
            Assert.Contains("\"B23\":20000", page);
            Assert.Contains("\"IW7\":30000", page);
            Assert.Contains("\"members\":[\"alpha\",\"beta\"]", page);
            Assert.False(ReturnForms2026.HasOfficialTransfer("personal 2025", reply));
        }
        if (Environment.GetEnvironmentVariable("CSWEET_TEST_PACKET_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, $"official-{sample}25.zip"), bytes);
            if (sample == "qbi" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSWEET_TAX_FIXTURE_OCR")))
            {
                string scan = File.ReadAllText(Path.Combine(folder, "forms-ocr-activity25.txt"));
                var fromPhoto = ReturnForms2026.CreateOfficialTransfer(title, scan);
                using var packet = new ZipArchive(new MemoryStream(fromPhoto));
                using var reader = new StreamReader(packet.GetEntry("Start.html")!.Open());
                string guide = reader.ReadToEnd();
                Assert.Contains("\"35a\":2174", guide);
                Assert.Contains("\"115\":190", guide);
                File.WriteAllBytes(Path.Combine(folder, "official-ocr-activity25.zip"), fromPhoto);
            }
        }
    }

    [Theory]
    [InlineData("qbi","A9=600","A9=601")]
    [InlineData("qbi","Adays=310","Adays=366")]
    [InlineData("qbi","Ause=0","Ause=1")]
    [InlineData("qbi","A20=10000","A20=8000")]
    [InlineData("qbi","birch,loft","loft,loft")]
    [InlineData("qbi","north:primary","<script>")]
    [InlineData("qbi","south:spouse|2","south:spouse|0")]
    [InlineData("qbi","CA-E/1 ","CA-W2/1 ")]
    [InlineData("qbi","23e=20000","23e=18000")]
    [InlineData("qbi","regular=7440","regular=7350")]
    [InlineData("qbi","16=18978","16=18979")]
    [InlineData("north","alpha,beta","alpha")]
    [InlineData("north","annual=800","annual=700")]
    [InlineData("north","revenue=30000","revenue=34000")]
    [InlineData("north","paid=800","paid=850")]
    [InlineData("north","CA nexus llc","CA nexus partnership")]
    [InlineData("north","1=12000 4c","1=11000 4c")]
    public void Finance2025RejectsAlteredActivityPackets(string sample, string before, string after)
    {
        string reply = OfficialReply(sample);
        Assert.Contains(before, reply);
        string title = sample == "north" ? "business 2025 north" : "personal 2025";
        Assert.Throws<InvalidDataException>(() => ReturnForms2026.CreateOfficialTransfer(title, reply.Replace(before, after)));
    }
}
