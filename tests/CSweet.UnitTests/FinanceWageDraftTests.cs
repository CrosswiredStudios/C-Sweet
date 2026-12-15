using System.Text;
using CSweet.TaxEngine.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace CSweet.UnitTests;

public sealed partial class BankAccountsRenderingTests
{
    // The same public reply asserted by WageWorksheetReplaysOnlyConfirmedAmountsAfterRestart.
    private const string Wages = "W2-2026|single|2\n60000.49|6000.00\n2300.49|500.00";

    [Fact]
    public void FinanceWorkspaceWageDraftMatchesEverySupportedOrdinaryTaxInterval()
    {
        foreach (bool joint in new[] { false, true })
        {
            int deduction = joint ? 32200 : 16100;
            for (int taxable = 40000 - deduction; taxable < 100000; taxable += 50)
            {
                decimal midpoint = taxable + 25;
                decimal edge1 = joint ? 24800 : 12400, edge2 = joint ? 100800 : 50400;
                decimal expected = Math.Round(.10m * midpoint + .02m * Math.Max(0, midpoint - edge1)
                    + .10m * Math.Max(0, midpoint - edge2), MidpointRounding.AwayFromZero);
                foreach (var delta in new[] { 0, 49 })
                {
                    var draft = WageDraft2026.Calculate(joint ? "joint" : "single", [new(taxable + deduction + delta, 0)]);
                    Assert.Equal(taxable + delta, draft.Taxable);
                    Assert.Equal(expected, draft.Tax);
                }
            }
        }
    }

    [Theory]
    [InlineData("W2-2025|single|1\n64000|4300")]
    [InlineData("W2-2026|separate|1\n64000|4300")]
    [InlineData("W2-2026|joint|2\n64000|4300")]
    [InlineData("W2-2026|single|1\n64000|4300\nsecret")]
    [InlineData("W2-2026|single|1\n64000|123-45-6789")]
    [InlineData("W2-2026|single|1\n64000|")]
    [InlineData("W2-2026|single|1\n64000|1.001")]
    [InlineData("W2-2026|single|1\n64000|-10")]
    [InlineData("W2-2026|single|1\n64000|64001")]
    [InlineData("W2-2026|single|1\n39999.49|4000")]
    [InlineData("W2-2026|single|1\n116099.50|5000")]
    [InlineData("W2-2026|joint|1\n132199.50|5000")]
    [InlineData("W2-2026|single|1\n6e4|5000")]
    public void FinanceWorkspaceRejectsInvalidWageBlocksWithoutEchoingThem(string input)
    {
        var error = Assert.Throws<ArgumentException>(() => WageDraft2026.Import(input));
        Assert.DoesNotContain(input.Split('\n')[1], error.Message);
    }

    [Fact]
    public void FinanceWorkspaceDraftWritesBothAppearancesAndLogicalValuesAndLeavesElectionsEmpty()
    {
        var input = WageDraft2026.Import(Wages.ReplaceLineEndings("\r\n"));
        var draft = WageDraft2026.Calculate(input.Filing, input.Rows);
        Assert.Equal((62301, 6500, 46201, 5299, 1201), (draft.Wages, draft.Withholding, draft.Taxable, draft.Tax, draft.Difference));
        var joint = WageDraft2026.Calculate("joint", [new(90000.50m, 1234.49m)]);
        Assert.Equal((90001, 1234, 57801, 6443, -5209), (joint.Wages, joint.Withholding, joint.Taxable, joint.Tax, joint.Difference));
        var equal = WageDraft2026.Calculate("single", [new(62301, 5299)]);
        foreach (var copy in new[] { draft, joint, equal })
        {
            var bytes = copy.CreatePdf();
            var body = Encoding.ASCII.GetString(bytes);
            Assert.StartsWith("%PDF-", body);
            Assert.DoesNotContain("/JavaScript", body);
            Assert.DoesNotContain("/XFA", body);
            Assert.DoesNotContain("(CS26", body);
            Assert.DoesNotContain("/DraftSingle", body);
            Assert.DoesNotContain("/DraftJoint", body);
            Assert.Contains("/V (" + copy.Wages + ")", body);
            Assert.Contains("(" + copy.Wages.ToString().PadLeft(8) + ") Tj", body);
            Assert.Contains("/V (" + copy.Tax + ")", body);
            Assert.Contains("(" + copy.Tax.ToString().PadLeft(8) + ") Tj", body);
            Assert.Equal(copy.Difference == 0 ? 2 : 1, body.Split("/V ()").Length - 1);
            Assert.Equal(bytes, copy.CreatePdf());
            // Optional artifact for offline AcroForm and rendering verification. Only synthetic amounts.
            var directory = Environment.GetEnvironmentVariable("CSWEET_TEST_WAGE_PDF_DIR");
            if (!string.IsNullOrEmpty(directory))
                File.WriteAllBytes(Path.Combine(directory, copy == equal ? "equal.pdf" : copy.Filing + ".pdf"), bytes);
        }
    }

    [Fact]
    [Trait("Category", "AgentHarness")]
    public void FinanceWorkspaceAcceptsSyntheticPreparerReplyForThePublished2026Form()
    {
        const string fixture = "W2-2026|single|1\n62348.27|6721.49";
        var folder = Environment.GetEnvironmentVariable("CSWEET_TEST_WAGE_HANDOFF_DIR");
        string reply = string.IsNullOrEmpty(folder) ? fixture :
            File.ReadAllText(Path.Combine(folder, "synthetic-worksheet.txt")).ReplaceLineEndings("\n");
        Assert.Equal(fixture, reply);
        var imported = WageDraft2026.Import(reply);
        var draft = WageDraft2026.Calculate(imported.Filing, imported.Rows);
        Assert.Equal((62348,6721,46248,5299,1422), (draft.Wages, draft.Withholding, draft.Taxable, draft.Tax, draft.Difference));
        var pdf = draft.CreatePdf();
        Assert.Contains("/V (1422)", Encoding.ASCII.GetString(pdf));
        if (!string.IsNullOrEmpty(folder)) File.WriteAllBytes(Path.Combine(folder, "synthetic.pdf"), pdf);
    }

    private sealed class DraftDownload : IJSRuntime, IJSObjectReference
    {
        internal List<byte[]> Downloads { get; } = [];
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            InvokeAsync<T>(identifier, default, args);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
        {
            if (identifier == "import")
            {
                Assert.Equal("./_content/CSweet.UI/js/finance.js", Assert.Single(args!));
                return ValueTask.FromResult((T)(object)this);
            }
            Assert.Equal("saveWageDraft", identifier);
            Downloads.Add(Assert.IsType<byte[]>(Assert.Single(args!)));
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FinanceWorkspaceWageDraftRequiresFreshReviewAfterEveryEdit()
    {
        var js = new DraftDownload();
        await using var services = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime>(js).BuildServiceProvider();
        await using var renderer = new ChatEvents(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            int id = await renderer.OpenWageDraft();
            await renderer.Select(id, 0, Wages, "oninput");
            await renderer.Click(id, "Replace rows from worksheet");
            await renderer.Select(id, 1, true);
            await renderer.Select(id, 2, true);
            await renderer.Click(id, "Review federal lines");
            Assert.True(renderer.Shows(id, "$1,201"));
            Assert.Empty(js.Downloads);
            await renderer.Select(id, 3, true);
            await renderer.Select(id, 1, "61100", "oninput");
            Assert.False(renderer.Shows(id, "$1,201"));
            Assert.Empty(js.Downloads);
            await renderer.Select(id, 1, true);
            await renderer.Select(id, 2, true);
            await renderer.Click(id, "Review federal lines");
            await renderer.Select(id, 3, true);
            await renderer.Click(id, "Download review PDF");
            var output = Encoding.ASCII.GetString(Assert.Single(js.Downloads));
            Assert.Contains("/V (63400)", output);
            Assert.DoesNotContain("/V (62301)", output);
            await renderer.Click(id, "Clear worksheet");
            Assert.False(renderer.Shows(id, "$63,400"));
        });
    }
}
