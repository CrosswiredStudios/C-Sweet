using CSweet.Contracts.Core;
using CSweet.UI.Components;
using CSweet.UI.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CSweet.UnitTests;
public sealed class IssueAttentionCardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullEvidenceIsRetainedInNativeCollapsedDetailsAndRetryPermissionAloneAddsNoAction(bool requiresAction)
    {
        var detail = "Full diagnostic evidence " + new string('x', 12000);
        const string diagnostic = "11111111-2222-3333-4444-555555555555";
        var item = new OverviewIssueCard("case", Guid.NewGuid(), Guid.NewGuid(), "Brickwave", "Technical review needs reconciliation",
            "The manager is handling the remaining responsibility.", "Gabriel", "Review current evidence", requiresAction, false,
            [new(Guid.NewGuid(), Guid.NewGuid(), "Victor", "Gabriel", "Review feasibility", "Original failure", 2, true, "/work") { RetryKey = "overview-retry:verified" }], [], [], detail)
        {
            Actions = requiresAction ? [new(Guid.NewGuid(), "Open collaboration", "/communications/collaboration")] : [],
            Impact = "The team is waiting for planning advice.",
            TechnicalDetails = "**Diagnostic ID:** `" + diagnostic + "`"
        };
        var html = await RenderAsync(item);
        Assert.Contains("<details class=\"issue-details\"", html); Assert.Contains("<summary", html); Assert.Contains(detail, html);
        var visible = html[..html.IndexOf("<details", StringComparison.Ordinal)];
        Assert.Contains("The team is waiting for planning advice.", visible);
        Assert.Contains("Review current evidence", visible);
        Assert.DoesNotContain("Full diagnostic evidence", visible);
        Assert.DoesNotContain(diagnostic, visible);
        var technicalPanel = html[html.LastIndexOf("<details", StringComparison.Ordinal)..];
        Assert.Contains("Technical details", technicalPanel);
        Assert.Contains(diagnostic, technicalPanel);
        Assert.Equal(requiresAction, html.Contains(">Retry<", StringComparison.Ordinal));
        Assert.Equal(requiresAction, html.Contains("href=\"/communications/collaboration\"", StringComparison.Ordinal));
        Assert.Equal(!requiresAction, html.Contains("No action needed from you.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CollaborationCardShowsOneCopyOfTheEvidenceAndOnlyOffersASelectorForDistinctActions(int actionCount)
    {
        var project = Guid.NewGuid();
        var work = new OverviewAffectedWork(Guid.NewGuid(), "Planning consultation", "/work/planning");
        const string transcript = "/communications/collaboration";
        const string diagnostic = "11111111-2222-3333-4444-555555555555";
        var report = new ProjectIncidentAttentionResponse(Guid.NewGuid(), project, "Prism Breaker", "Marcus",
            "Report", "Move this card back to To Do to retry.", "Retry", "/communications/report", DateTimeOffset.UtcNow)
            { InvestigateUri = transcript, OwnerReport = $"Stale report containing {diagnostic}" };
        OverviewIssueAction open = new(Guid.NewGuid(), "Open collaboration", transcript) { Description = "Read the conversation." };
        OverviewIssueAction other = new(Guid.NewGuid(), "Open document", "/documents/plan") { Description = "Read the plan." };
        var card = new OverviewIssueCard("collaboration", null, project, "Prism Breaker", "Planning advice is paused",
            "C-Sweet could not use an AI reply.", "Gabriel", "The reporting manager is reviewing the failed step.", false, false,
            [new(work.ItemId, Guid.NewGuid(), "Gabriel", "Marcus", work.Title, diagnostic, 1, true, work.ActionUri) { RetryKey = "old-retry" }],
            [], [report, report with { Id = Guid.NewGuid() }], report.Facts)
        {
            IsCollaborationFailure = true,
            Impact = "Work that depends on the planning advice may be delayed.",
            AffectedWork = [work],
            TechnicalDetails = $"**Diagnostic ID:** `{diagnostic}`",
            Actions = actionCount switch { 0 => [], 1 => [open, open with { Id = Guid.NewGuid() }], _ => [open, other] }
        };
        var html = await RenderAsync(card, inActivity: true);
        Assert.Contains("Waiting for manager review", html);
        Assert.DoesNotContain("Move this card", html);
        Assert.DoesNotContain("Stale report", html);
        Assert.DoesNotContain("/communications/report", html);
        Assert.DoesNotContain(">Retry<", html);
        Assert.Equal(2, html.Split(diagnostic).Length);
        Assert.Equal(2, html.Split(work.ActionUri).Length);
        Assert.Equal(actionCount > 1, html.Contains("type=\"radio\"", StringComparison.Ordinal));
        Assert.Equal(actionCount == 1, html.Contains($"href=\"{transcript}\"", StringComparison.Ordinal));
        if (actionCount == 2)
        {
            Assert.Contains($"value=\"{transcript}\"", html);
            Assert.Contains("value=\"/documents/plan\"", html);
            Assert.DoesNotContain("href=\"/documents/plan\"", html);
        }
    }

    private static async Task<string> RenderAsync(OverviewIssueCard item, bool inActivity = false)
    {
        var services = new ServiceCollection().AddLogging(); services.AddMudServices(); services.AddCSweetLocalization(); services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton(new HttpClient { BaseAddress = new("http://localhost/") });
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<IssueAttentionCard>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["OrganizationId"] = Guid.NewGuid(), ["Item"] = item, ["InActivity"] = inActivity }))).ToHtmlString());
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string id, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string id, CancellationToken ct, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
