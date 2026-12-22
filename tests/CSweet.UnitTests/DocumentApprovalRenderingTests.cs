using System.Net;
using System.Net.Http.Json;
using CSweet.Contracts.Core;
using CSweet.Contracts.Plugins;
using CSweet.UI.Components;
using CSweet.UI.Localization;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;

namespace CSweet.UnitTests;

public sealed class DocumentApprovalRenderingTests
{
    [Fact]
    public async Task InstalledViewsShareOneStarterPerTypeAndPreserveBuiltInTemplates()
    {
        await using var f = new Fixture();
        f.Api.ViewsAvailable = true;
        f.Api.Tools =
        [
            new("a", "Planner", new("plan.cards.v1", "project-plan", "Cards", "cards", "Milestone", 3)),
            new("b", "Editor", new("plan.outline.v1", "project-plan", "Outline", "outline", "Milestone", 3)),
            new("b", "Editor", new("notes.outline.v1", "meeting-notes", "Outline", "outline", "Point", 2))
        ];
        DocumentStarters? starters = null;
        f.Configure = component => { if (component is DocumentStarters s) starters = s; };
        var library = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        var html = await f.Html(library);
        Assert.Contains("Project plan", html);
        Assert.Contains("Milestone cards", html);
        var items = starters!.Items;
        Assert.Equal(DocumentStarter.All.Count + 1, items.Count);
        var plan = Assert.Single(items, x => x.Type == "project-plan");
        Assert.Equal(2, plan.Views.Count);
        var notes = Assert.Single(items, x => x.Type == "meeting-notes");
        Assert.Equal("Documents.NotesContent", notes.ContentKey);
        Assert.Single(notes.Views);

        var composer = await f.RenderAsync<DocumentComposer>(new()
        {
            ["OrganizationId"] = f.Api.Organization, ["Initial"] = plan, ["InitialItems"] = items
        });
        html = await f.Html(composer);
        Assert.Equal("project-plan", starters!.SelectedType);
        Assert.Contains("Open in", html);
        Assert.Contains("Outline", html);
        Assert.Contains("### Milestone 1", html);
        Assert.DoesNotContain("## Attendees", html);
    }

    [Fact]
    public async Task RemovedStarterDoesNotSilentlyBecomeAStandardDocument()
    {
        await using var f = new Fixture();
        f.Api.ViewsAvailable = true;
        f.Api.Tools = [];
        var previous = DocumentStarter.ForViews([
            new("old", "Previous", new("old.view.v1", "retired", "Cards", "cards", "Task", 2))
        ]);
        DocumentStarters? starters = null;
        f.Configure = component => { if (component is DocumentStarters s) starters = s; };
        var composer = await f.RenderAsync<DocumentComposer>(new()
        {
            ["OrganizationId"] = f.Api.Organization,
            ["Initial"] = previous.Single(x => x.Type == "retired"), ["InitialItems"] = previous
        });
        Assert.Contains("no longer installed", await f.Html(composer));
        Assert.DoesNotContain(starters!.Items, x => x.Type == "retired");
        await f.Renderer.Dispatcher.InvokeAsync(() => starters.Pick.InvokeAsync(DocumentStarter.Blank));
        Assert.DoesNotContain("no longer installed", await f.Html(composer));
        Assert.Equal("document", starters.SelectedType);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public async Task OpenInUsesOnlyCurrentAuthorizedViews(bool installed, bool reviewOnly, bool opens)
    {
        await using var f = new Fixture();
        InstalledDocumentView cards = new("a", "Steps", new("steps.v1", "game-design", "Steps", "cards", "Step", 2));
        f.Api.Detail = f.Api.Detail with { Views = installed ? [cards] : [], CanRevise = true };
        var output = await f.RenderAsync<ArtifactWorkspace>(new()
        {
            ["OrganizationId"] = f.Api.Organization, ["ArtifactId"] = f.Api.Artifact,
            ["InitialView"] = cards, ["ReviewOnly"] = reviewOnly
        });
        var html = await f.Html(output);
        Assert.Equal(opens, html.Contains("Add Step", StringComparison.Ordinal));
        Assert.Equal(opens, html.Contains("Start with your first step", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LibraryOffersStartersAndDistinguishesEmptyFromPopulated(bool populated)
    {
        await using var f = new Fixture();
        f.Api.Populated = populated;
        var html = await f.Html(await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization }));
        Assert.Contains("Blank document", html);
        Assert.Contains("Meeting notes", html);
        Assert.Contains("Project brief", html);
        Assert.Contains("Checklist", html);
        Assert.Contains("Sort documents", html);
        Assert.Contains("Grid view", html);
        Assert.DoesNotContain("No matching documents", html);
        if (populated)
        {
            Assert.DoesNotContain("Create your first document", html);
            Assert.Contains("Game design document", html);
            Assert.Contains("Naomi Chen", html);
            Assert.Contains("Revision 2", html);
            Assert.Contains("In review", html);
        }
        else Assert.Contains("Create your first document", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComposerOffersInstalledTypesAndRemainsUsableWhenDiscoveryFails(bool available)
    {
        await using var f = new Fixture();
        f.Api.ViewsAvailable = available;
        DocumentStarters? starters = null;
        f.Configure = component => { if (component is DocumentStarters s) starters = s; };
        var output = await f.RenderAsync<DocumentComposer>(new()
        {
            ["OrganizationId"] = f.Api.Organization,
            ["Initial"] = DocumentStarter.Find("meeting-notes")
        });
        var html = await f.Html(output);
        Assert.Contains("## Attendees", html);
        Assert.Contains("Custom type", html);
        Assert.Contains("Create document", html);
        if (available)
        {
            Assert.Contains("Installed tools", html);
            Assert.Contains("Example outline", html);
            Assert.DoesNotContain("Installed types are unavailable", html);
        }
        else
        {
            Assert.DoesNotContain("Example outline", html);
            Assert.Contains("Installed types are unavailable", html);
        }
        await f.Renderer.Dispatcher.InvokeAsync(() => starters!.Pick.InvokeAsync(DocumentStarter.Find("checklist")));
        html = await f.Html(output);
        Assert.DoesNotContain("## Attendees", html);
        Assert.Contains("## To do", html);
        await f.Renderer.Dispatcher.InvokeAsync(() => starters!.Pick.InvokeAsync(DocumentStarter.Blank));
        html = await f.Html(output);
        Assert.DoesNotContain("## To do", html);
        Assert.DoesNotContain("# New document", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentToolEditsSaveAndSubmitOnlyTheReturnedRevision(bool conflict)
    {
        await using var f = new Fixture();
        f.Api.Detail = f.Api.Detail with
        {
            CanRevise = true,
            Views = [new("test.cards", "Example", new("test.cards.v1", "game-design", "Cards", "cards", "Step", 2))]
        };
        f.Api.Conflict = conflict;
        MudTabs? tabs = null;
        DocumentSectionView? view = null;
        f.Configure = component =>
        {
            if (component is MudTabs t) tabs = t;
            if (component is DocumentSectionView v) view = v;
        };
        var output = await f.RenderAsync<ArtifactWorkspace>(new()
            { ["OrganizationId"] = f.Api.Organization, ["ArtifactId"] = f.Api.Artifact });
        await f.Renderer.Dispatcher.InvokeAsync(() => tabs!.ActivePanelIndexChanged.InvokeAsync(2));
        Assert.Contains("Add Step", await f.Html(output));
        const string markdown = "## New direction\nA new draft.";
        await f.Renderer.Dispatcher.InvokeAsync(() => view!.ContentChanged.InvokeAsync(markdown));
        await f.Renderer.Dispatcher.InvokeAsync(() => tabs!.ActivePanelIndexChanged.InvokeAsync(1));
        Assert.Contains("New direction", await f.Html(output));
        await f.Click(f.Buttons.Last(b => b.Color == Color.Primary && b.Variant == Variant.Filled));
        var request = Assert.Single(f.Api.Edits);
        Assert.Equal(f.Api.Latest, request.ExpectedBaseRevisionId);
        Assert.Equal(markdown, request.Content);
        if (conflict)
        {
            Assert.Empty(f.Api.Submissions);
            Assert.Contains("New direction", await f.Html(output));
            Assert.Contains("Discard local edits", await f.Html(output));
        }
        else
        {
            Assert.Equal(f.Api.Saved, Assert.Single(f.Api.Submissions).RevisionId);
            Assert.Equal(markdown, f.Api.Detail.LatestRevision.Content);
        }
    }

    [Fact]
    public async Task DocumentApprovalExplainsTheDecisionAndItsEffect()
    {
        await using var f = new Fixture();
        var html = await f.Html(await f.RenderCard());
        Assert.Contains("Approve Game design document?", html);
        Assert.Contains("Accept revision 1 as the reviewed version your team can use.", html);
        Assert.Contains("Request changes if it needs more work.", html);
        Assert.DoesNotContain("give your team direction", html);
        html = await f.Html(await f.RenderPane());
        Assert.Contains("Requesting changes sends it back to the author for revision.", html);
    }

    [Fact]
    public async Task HistoricalEvidenceHasNoDecisionAndKeepsOriginalLogsBehindADisclosure()
    {
        await using var f = new Fixture();
        f.Api.Detail = f.Api.Detail with {
            Document = f.Api.Detail.Document with { DocumentType = ArtifactDocumentTypes.RecoveredQaEvidence },
            Revisions = f.Api.Detail.Revisions.Select(r => r.Id == f.Api.Submitted
                ? r with { Content = "{\"result\":\"<script>original log</script>\\n\\u001b[32m\"}" } : r).ToList()
        };
        var html = await f.Html(await f.RenderPane());
        Assert.Contains("Evidence saved", html);
        Assert.Contains("No action is needed from you.", html);
        Assert.Contains("View original command logs", html);
        Assert.Contains("<details>", html);
        Assert.DoesNotContain("<details open", html);
        Assert.Contains("&lt;script&gt;original log&lt;/script&gt;", html);
        Assert.DoesNotContain("artifact-decision-bar", html);
        Assert.DoesNotContain("Accepted none", html);
    }

    [Fact]
    public async Task LibraryRestoresFolderFiltersSortAndViewAndKeepsLayoutWhenClearingFilters()
    {
        await using var f = new Fixture();
        f.Api.Populated = true;
        var now = DateTimeOffset.UtcNow;
        var org = f.Api.Organization;
        var folder = Guid.NewGuid();
        var package = Guid.NewGuid();
        f.Api.ExtraDocument = f.Api.Detail.Document with { Id = Guid.NewGuid(), Title = "Zenith" };
        f.Api.Folders = [new(folder, org, null, "Planning", now, now, null)];
        f.Api.Packages = [new(package, org, "Release", "plan", 1, "Draft", [], now, now, null, null)];
        f.Navigation.SetUri($"http://localhost/organizations/{org:D}/documents");
        await using var page = f.Library();
        await page.Dispatcher.InvokeAsync(async () =>
        {
            await page.Mount(org);
            await page.Click("title", "Planning");
            await page.Change("aria-label", "Sort documents", "desc");
            await page.Click("aria-label", "Grid view");
            await page.Click("aria-controls", "library-filters");
            await page.Change("aria-label", "Search documents", "A & B", "oninput");
            await page.Change("aria-label", "Status", "InReview");
            await page.Change("name", "packageId", package.ToString());
            await page.Change("list", "library-types", "game-design", "oninput");
            await page.Change("name", "creatorOrSteward", "Naomi Chen", "oninput");
            await page.Change("type", "checkbox", true);

            f.Api.LibraryQueries.Clear();
            await page.Mount(org);
            var query = System.Web.HttpUtility.ParseQueryString(Assert.Single(f.Api.LibraryQueries));
            Assert.Equal(folder.ToString(), query["folderId"]);
            Assert.Equal(package.ToString(), query["packageId"]);
            Assert.Equal("A & B", query["search"]);
            Assert.Equal("InReview", query["status"]);
            Assert.Equal("game-design", query["documentType"]);
            Assert.Equal("Naomi Chen", query["creatorOrSteward"]);
            Assert.Equal("true", query["includeArchived"]);
            var html = page.Html();
            Assert.Contains("files tiles", html);
            Assert.Contains("aria-expanded=\"true\"", html);
            Assert.Matches("(?s)title=\"Zenith\".*title=\"Game design document\"", html);
            Assert.Contains(">Planning</h2>", html);

            await page.Click("class", "doc-btn quiet clear");
            await page.Mount(org);
            Assert.Equal($"?includeArchived=false&folderId={folder:D}", f.Api.LibraryQueries.Last());
            Assert.Contains("files tiles", page.Html());
            Assert.Matches("(?s)title=\"Zenith\".*title=\"Game design document\"", page.Html());
            await page.Click("aria-label", "List view");
            await page.Change("aria-label", "Folder", "");
            await page.Mount(org);
            Assert.Contains("files rows", page.Html());
            Assert.Equal("?includeArchived=false", f.Api.LibraryQueries.Last());
            Assert.Matches("(?s)title=\"Zenith\".*title=\"Game design document\"", page.Html());
        });
    }

    [Fact]
    public async Task LibraryPreservesOtherPreferencesWhenStaleFolderAndPackageAreRemoved()
    {
        await using var f = new Fixture();
        var org = f.Api.Organization;
        f.Api.Populated = true;
        f.Storage.Values[$"csweet.documents.{org:D}.library"] = System.Text.Json.JsonSerializer.Serialize(new
        {
            folderId = Guid.NewGuid(), packageId = Guid.NewGuid(), grid = true, search = "budget", status = "invalid"
        });
        await using var page = f.Library();
        await page.Dispatcher.InvokeAsync(async () =>
        {
            await page.Mount(org);
            f.Api.LibraryQueries.Clear();
            await page.Mount(org);
            Assert.Equal("?includeArchived=false&search=budget", Assert.Single(f.Api.LibraryQueries));
            Assert.Contains("files tiles", page.Html());
        });
    }

    [Fact]
    public async Task LibraryPackageAndRevisionLinksOverrideSavedIdsWhileRestoringOtherSettings()
    {
        await using var f = new Fixture();
        var org = f.Api.Organization;
        var linked = Guid.NewGuid();
        f.Api.Populated = true;
        f.Storage.Values[$"csweet.documents.{org:D}.library"] = System.Text.Json.JsonSerializer.Serialize(new
        {
            packageId = Guid.NewGuid(), grid = true, status = "Draft"
        });
        f.Navigation.SetUri($"http://localhost/organizations/{org:D}/documents?packageId={linked:D}&artifact={f.Api.Artifact:D}&revision={f.Api.Submitted:D}");
        var html = await f.Html(await f.RenderAsync<Documents>(new() { ["OrganizationId"] = org }));
        Assert.Equal($"?includeArchived=false&status=Draft&packageId={linked:D}", Assert.Single(f.Api.LibraryQueries));
        Assert.Contains("files tiles", html);
        Assert.Contains("SUBMITTED CONTENT", html);
        Assert.DoesNotContain("Save draft", html);
    }

    [Fact]
    public async Task DocumentsRemembersSelectionPerOrganizationAndExplicitCloseClearsIt()
    {
        await using var f = new Fixture();
        f.Api.Populated = true;
        var url = $"http://localhost/organizations/{f.Api.Organization:D}/documents";
        var key = $"csweet.documents.{f.Api.Organization:D}.selected";
        f.Navigation.SetUri($"{url}?artifact={f.Api.Artifact:D}&revision={f.Api.Submitted:D}");
        await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.Equal(f.Api.Artifact.ToString("D"), f.Storage.Values[key]);

        var other = Guid.NewGuid();
        f.Navigation.SetUri($"http://localhost/organizations/{other:D}/documents");
        var separate = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = other });
        Assert.DoesNotContain("artifact-workspace", await f.Html(separate));

        f.Navigation.SetUri(url);
        ArtifactWorkspace? restored = null;
        f.Configure = component => { if (component is ArtifactWorkspace pane) restored = pane; };
        var library = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.Contains("SUBMITTED CONTENT", await f.Html(library));
        Assert.Equal(f.Api.Artifact, restored!.ArtifactId);
        Assert.Null(restored.RevisionId);
        Assert.False(restored.ReviewOnly);

        await f.Renderer.Dispatcher.InvokeAsync(() => restored.Closed.InvokeAsync());
        Assert.DoesNotContain(key, f.Storage.Values.Keys);
        Assert.DoesNotContain("artifact-workspace", await f.Html(library));
        var returned = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.DoesNotContain("artifact-workspace", await f.Html(returned));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task DocumentsForgetsOnlyPermanentlyUnavailableRestoredSelections(HttpStatusCode error, bool keep)
    {
        await using var f = new Fixture();
        var key = $"csweet.documents.{f.Api.Organization:D}.selected";
        f.Storage.Values[key] = f.Api.Artifact.ToString();
        f.Api.ReadError = error;
        var library = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.Equal(keep, f.Storage.Values.ContainsKey(key));
        Assert.Equal(keep, (await f.Html(library)).Contains("artifact-workspace"));
    }

    [Fact]
    public async Task UnavailableDocumentLinkStillOffersAccessAndPreservesLastGoodSelection()
    {
        await using var f = new Fixture();
        var key = $"csweet.documents.{f.Api.Organization:D}.selected";
        var saved = Guid.NewGuid().ToString();
        f.Storage.Values[key] = saved;
        f.Api.ReadError = HttpStatusCode.Forbidden;
        f.Navigation.SetUri($"http://localhost/organizations/{f.Api.Organization:D}/documents?artifact={f.Api.Artifact:D}");
        var library = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.Contains("Request access", await f.Html(library));
        Assert.Equal(saved, f.Storage.Values[key]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentsToleratesInvalidOrUnavailableStorage(bool blocked)
    {
        await using var f = new Fixture();
        f.Storage.Values[$"csweet.documents.{f.Api.Organization:D}.selected"] = "invalid";
        f.Storage.Values[$"csweet.documents.{f.Api.Organization:D}.library"] = "{";
        f.Storage.Blocked = blocked;
        var library = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.DoesNotContain("artifact-workspace", await f.Html(library));
        Assert.Equal("?includeArchived=false", Assert.Single(f.Api.LibraryQueries));
        f.Navigation.SetUri($"http://localhost/organizations/{f.Api.Organization:D}/documents?artifact={f.Api.Artifact:D}");
        var linked = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        Assert.Contains("SUBMITTED CONTENT", await f.Html(linked));
    }

    [Fact]
    public async Task DocumentsRevisionDeepLinkShowsTheReferencedContentInsteadOfTheLatestDraft()
    {
        await using var f = new Fixture();
        ArtifactWorkspace? pane = null;
        f.Configure = component => { if (component is ArtifactWorkspace workspace) pane = workspace; };
        var key = $"csweet.documents.{f.Api.Organization:D}.selected";
        f.Storage.Values[key] = Guid.NewGuid().ToString();
        f.Navigation.SetUri($"http://localhost/organizations/{f.Api.Organization:D}/documents?artifact={f.Api.Artifact:D}&revision={f.Api.Submitted:D}");
        var output = await f.RenderAsync<Documents>(new() { ["OrganizationId"] = f.Api.Organization });
        var html = await f.Html(output);
        Assert.Contains("SUBMITTED CONTENT", html);
        Assert.DoesNotContain("LATEST DRAFT CONTENT", html);
        Assert.DoesNotContain("Save draft", html);
        Assert.DoesNotContain("artifact-decision-bar", html);
        Assert.Contains("The latest draft is revision 2", html);
        Assert.Equal(f.Api.Artifact.ToString(), f.Storage.Values[key]);
        await f.Renderer.Dispatcher.InvokeAsync(() => pane!.Closed.InvokeAsync());
        Assert.Equal($"http://localhost/organizations/{f.Api.Organization:D}/documents", f.Navigation.Uri);
        Assert.DoesNotContain(key, f.Storage.Values.Keys);
        Assert.DoesNotContain("artifact-workspace", await f.Html(output));
    }

    [Fact]
    public async Task OverviewChipOpensTheExactSubmittedRevisionWithoutNavigation()
    {
        await using var f = new Fixture();
        DocumentApprovalSelection? selection = null;
        var output = await f.RenderAsync<PendingAgentQuestions>(new()
        {
            ["OrganizationId"] = f.Api.Organization, ["SummaryOnly"] = true,
            ["Approvals"] = new[] { f.Api.Item },
            ["DocumentOpened"] = EventCallback.Factory.Create<DocumentApprovalSelection>(f, value => selection = value)
        });
        var html = await f.Html(output);
        Assert.Contains("Open document", html);
        Assert.Contains("Submitted revision 1", html);
        Assert.Contains("Approve revision 1", html);
        Assert.DoesNotContain("Review approval", html);
        CaptureMarkup(html, "overview-card.html");
        var chip = f.Buttons.Single(x => x.Class == "document-approval-open");
        Assert.Null(chip.Href);
        await f.Click(chip);
        Assert.Equal(new(f.Api.Artifact, f.Api.Submitted, true), selection);
        Assert.Empty(f.Api.Decisions);
    }

    [Fact]
    public async Task ApprovalsDeepLinkOpensTheExistingPaneWithSubmittedContent()
    {
        await using var f = new Fixture();
        f.Navigation.SetUri($"http://localhost/organizations/{f.Api.Organization:D}/approvals?approvalId={f.Api.Item.Id:D}");
        var output = await f.RenderAsync<Approvals>(new()
        { ["OrganizationId"] = f.Api.Organization });
        var html = await f.Html(output);
        Assert.Contains("approval-document-host", html);
        Assert.Contains("artifact-workspace", html);
        Assert.Contains("SUBMITTED CONTENT", html);
        Assert.DoesNotContain("LATEST DRAFT CONTENT", html);
        Assert.Contains("The latest draft is revision 2", html);
        Assert.Contains("Decision for submitted revision 1", html);
        Assert.DoesNotContain("Save draft", html);
        CaptureMarkup(html, "approvals-pane.html");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaneKeepsPinnedContentAndSuppressesUnauthorizedOrSupersededDecisions(bool superseded)
    {
        await using var f = new Fixture();
        if (superseded)
            f.Api.Detail = f.Api.Detail with { Document = f.Api.Detail.Document with { SubmittedRevisionId = f.Api.Latest } };
        var output = await f.RenderPane(canDecide:superseded);
        var html = await f.Html(output);
        Assert.Contains("SUBMITTED CONTENT", html);
        Assert.DoesNotContain("LATEST DRAFT CONTENT", html);
        Assert.DoesNotContain("artifact-decision-bar", html);
        Assert.DoesNotContain(f.Buttons, b => b.Color == Color.Warning);
    }

    [Fact]
    public async Task MissingPinnedRevisionDoesNotFallBackToLatestDraft()
    {
        await using var f = new Fixture();
        var output = await f.RenderPane(revision:Guid.NewGuid());
        var html = await f.Html(output);
        Assert.Contains("linked revision is unavailable", html);
        Assert.DoesNotContain("LATEST DRAFT CONTENT", html);
        Assert.DoesNotContain("artifact-decision-bar", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CardAndPaneApproveTheDisplayedRevisionAndRefreshTheirHost(bool pane)
    {
        await using var f = new Fixture();
        var output = pane ? await f.RenderPane() : await f.RenderCard();
        var approve = f.Buttons.Single(b => pane ? b.Color == Color.Primary && b.Variant == Variant.Filled : b.Color == Color.Success);
        await f.Click(approve);
        var decision = Assert.Single(f.Api.Decisions);
        Assert.Equal(f.Api.Submitted, decision.RevisionId);
        Assert.Equal("accept", decision.Decision);
        Assert.Equal(1, f.Refreshes);
        await f.Click(approve);
        Assert.Single(f.Api.Decisions);
        Assert.DoesNotContain("LATEST DRAFT CONTENT", await f.Html(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CardAndPaneRequireRevisionFeedbackAndPreserveIt(bool pane)
    {
        await using var f = new Fixture();
        var output = pane ? await f.RenderPane() : await f.RenderCard();
        if (!pane)
            await f.Click(f.Buttons.Single(b => b.Color == Color.Primary && b.Variant == Variant.Outlined && b.Class != "document-approval-open"));
        var submit = pane ? f.Buttons.Single(b => b.Color == Color.Warning) : f.Buttons.Last(b => b.Variant == Variant.Filled && b.Color == Color.Primary);
        await f.Click(submit);
        Assert.Empty(f.Api.Decisions);
        Assert.Contains("Feedback is required", await f.Html(output));
        await f.Renderer.Dispatcher.InvokeAsync(() => f.Inputs.Last().ValueChanged.InvokeAsync("Clarify the first playable scope."));
        await f.Click(submit);
        var decision = Assert.Single(f.Api.Decisions);
        Assert.Equal(f.Api.Submitted, decision.RevisionId);
        Assert.Equal("request-revision", decision.Decision);
        Assert.Equal("Clarify the first playable scope.", decision.Comment);
        Assert.Equal(1, f.Refreshes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissedSubmissionChangeCannotApproveANewerRevision(bool pane)
    {
        await using var f = new Fixture();
        var output = pane ? await f.RenderPane() : await f.RenderCard();
        var approve = f.Buttons.Single(b => pane ? b.Color == Color.Primary && b.Variant == Variant.Filled : b.Color == Color.Success);
        f.Api.Detail = f.Api.Detail with { Document = f.Api.Detail.Document with { SubmittedRevisionId = f.Api.Latest } };
        await f.Click(approve);
        Assert.Empty(f.Api.Decisions);
        Assert.Contains("no longer awaiting", await f.Html(output));
        Assert.Equal(1, f.Refreshes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task UnavailableDocumentHasAnActionableErrorAndNoDecisions(HttpStatusCode error)
    {
        await using var f = new Fixture();
        f.Api.ReadError = error;
        var output = await f.RenderPane();
        var html = await f.Html(output);
        Assert.Contains(error == HttpStatusCode.InternalServerError ? "could not be loaded" : "unavailable or has not been shared", html);
        Assert.DoesNotContain("artifact-decision-bar", html);
        Assert.Empty(f.Api.Decisions);
    }

    [Fact]
    public async Task HistoryRetainsReviewedRevisionAuthorAndFeedback()
    {
        await using var f = new Fixture();
        f.Api.Item = f.Api.Item with { Status = "RevisionRequested", CanDecide = false,
            DecisionComment = "Clarify scope <script>unsafe</script>", ActualDecisionMaker = "CEO", DecidedAt = DateTimeOffset.UtcNow };
        var output = await f.RenderCard();
        var html = await f.Html(output);
        Assert.Contains("Reviewed revision 1", html);
        Assert.Contains("Revision requested", html);
        Assert.Contains("Decided by CEO", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("Send revision request", html);
        Assert.DoesNotContain(f.Buttons, b => b.Color == Color.Success);
    }

    private static void CaptureMarkup(string html, string name)
    {
        if (Environment.GetEnvironmentVariable("CSWEET_DOCUMENT_APPROVAL_PREVIEW") is not { } directory) return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), html);
    }

#pragma warning disable BL0006 // Exercise the page's rendered event handlers and after-render storage writes.
    private sealed class LibraryRenderer(IServiceProvider services, ILoggerFactory logs) : StaticHtmlRenderer(services, logs)
    {
        private int? _root;
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;

        public Task Mount(Guid organization)
        {
            if (_root is int previous) RemoveRootComponent(previous);
            _root = AssignRootComponentId(InstantiateComponent(typeof(Documents)));
            return RenderRootComponentAsync(_root.Value, ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["OrganizationId"] = organization }));
        }

        public string Html()
        {
            using var output = new StringWriter();
            WriteComponentHtml(_root!.Value, output);
            return output.ToString();
        }

        public Task Click(string attribute, string value) => Send(attribute, value, "onclick", new MouseEventArgs());
        public Task Change(string attribute, string value, object input, string handler = "onchange") =>
            Send(attribute, value, handler, new ChangeEventArgs { Value = input });

        private Task Send(string attribute, string value, string handler, EventArgs args)
        {
            var frames = GetCurrentRenderTreeFrames(_root!.Value);
            for (var i = 0; i < frames.Count; i++)
            {
                if (frames.Array[i].FrameType != RenderTreeFrameType.Element) continue;
                var attrs = frames.Array.Skip(i + 1).TakeWhile(x => x.FrameType == RenderTreeFrameType.Attribute).ToArray();
                if (attrs.Any(x => x.AttributeName == attribute && x.AttributeValue?.ToString() == value))
                    return DispatchEventAsync(attrs.Single(x => x.AttributeName == handler).AttributeEventHandlerId, null, args);
            }
            throw new InvalidOperationException($"Missing {handler} on {attribute}={value}");
        }
    }
#pragma warning restore BL0006

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly CapturingActivator _activator = new();
        public ApiHandler Api { get; } = new();
        public TestNavigation Navigation { get; } = new();
        public BrowserStorage Storage { get; } = new();
        public HtmlRenderer Renderer { get; }
        public LibraryRenderer Library() => new(_services, _services.GetRequiredService<ILoggerFactory>());
        public List<MudButton> Buttons => _activator.Buttons;
        public List<MudTextField<string>> Inputs => _activator.Inputs;
        public int Refreshes { get; private set; }
        public Action<IComponent>? Configure { set => _activator.Configure = value; }
        public Fixture()
        {
            var services = new ServiceCollection().AddLogging();
            services.AddMudServices(); services.AddCSweetLocalization(); services.AddCSweetApiClients();
            services.AddSingleton<IComponentActivator>(_activator);
            services.AddSingleton<IJSRuntime>(Storage);
            services.AddSingleton<NavigationManager>(Navigation);
            services.AddSupplyValueFromQueryProvider();
            services.AddSingleton(new HttpClient(Api) { BaseAddress = new Uri("http://localhost/") });
            _services = services.BuildServiceProvider();
            Renderer = new(_services, _services.GetRequiredService<ILoggerFactory>());
        }
        public Task<HtmlRootComponent> RenderAsync<T>(Dictionary<string, object?> parameters) where T : IComponent =>
            Renderer.Dispatcher.InvokeAsync(() => Renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters)));
        public Task<HtmlRootComponent> RenderCard() => RenderAsync<DocumentApprovalCard>(new()
        { ["OrganizationId"] = Api.Organization, ["Approval"] = Api.Item,
          ["RefreshRequested"] = EventCallback.Factory.Create(this, () => Refreshes++) });
        public Task<HtmlRootComponent> RenderPane(bool canDecide = true, Guid? revision = null) => RenderAsync<ArtifactWorkspace>(new()
        { ["OrganizationId"] = Api.Organization, ["ArtifactId"] = Api.Artifact, ["RevisionId"] = revision ?? Api.Submitted,
          ["ReviewOnly"] = true, ["CanDecide"] = canDecide,
          ["Changed"] = EventCallback.Factory.Create<ArtifactDocumentDetail>(this, _ => Refreshes++) });
        public Task Click(MudButton button) => Renderer.Dispatcher.InvokeAsync(() => button.OnClick.InvokeAsync(new MouseEventArgs()));
        public Task<string> Html(HtmlRootComponent output) => Renderer.Dispatcher.InvokeAsync(output.ToHtmlString);
        public async ValueTask DisposeAsync() { await Renderer.DisposeAsync(); await _services.DisposeAsync(); }
    }
    private sealed class CapturingActivator : IComponentActivator
    {
        public List<MudButton> Buttons { get; } = [];
        public List<MudTextField<string>> Inputs { get; } = [];
        public Action<IComponent>? Configure { get; set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            Configure?.Invoke(component);
            if (component is MudButton button) Buttons.Add(button);
            if (component is MudTextField<string> input) Inputs.Add(input);
            return component;
        }
    }
    private sealed class ApiHandler : HttpMessageHandler
    {
        public bool Populated { get; set; }
        public ArtifactDocumentSummary? ExtraDocument { get; set; }
        public List<string> LibraryQueries { get; } = [];
        public ArtifactFolderResponse[] Folders { get; set; } = [];
        public ArtifactPackageResponse[] Packages { get; set; } = [];
        public bool ViewsAvailable { get; set; }
        public InstalledDocumentView[] Tools { get; set; } =
            [new("sample", "Example", new("sample.outline", "example", "Example outline", "outline", "Topic", 2))];
        public Guid Organization { get; } = Guid.NewGuid();
        public Guid Artifact { get; } = Guid.NewGuid();
        public Guid Submitted { get; } = Guid.NewGuid();
        public Guid Latest { get; } = Guid.NewGuid();
        public ArtifactDocumentDetail Detail { get; set; }
        public ApprovalDashboardItemResponse Item { get; set; }
        public HttpStatusCode? ReadError { get; set; }
        public List<DecideArtifactRevisionRequest> Decisions { get; } = [];
        public bool Conflict { get; set; }
        public Guid Saved { get; } = Guid.NewGuid();
        public List<CreateArtifactRevisionRequest> Edits { get; } = [];
        public List<SubmitArtifactRevisionRequest> Submissions { get; } = [];
        public ApiHandler()
        {
            var now = DateTimeOffset.UtcNow;
            var submitted = new ArtifactRevisionResponse(Submitted, Artifact, 1, null, "SUBMITTED CONTENT", "submitted-hash", "Submitted", "Naomi Chen", now, now, null);
            var latest = new ArtifactRevisionResponse(Latest, Artifact, 2, Submitted, "LATEST DRAFT CONTENT", "latest-hash", "Draft", "Naomi Chen", now, null, null);
            var summary = new ArtifactDocumentSummary(Artifact, Organization, "Game design document", "game-design", "InReview", null, null,
                Latest, Submitted, null, 2, "Naomi Chen", false, null, now, now, null);
            Detail = new(summary, latest, null, [latest, submitted], [], []);
            Item = new(Artifact, ApprovalDashboardKinds.Artifact, "Artifact: Game design document", "Version 2 Document.",
                "Pending", "Naomi Chen", "CEO", now, null, $"/organizations/{Organization}/documents?artifact={Artifact}", true)
                { Artifact = new(Artifact, Submitted) };
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                if (path.EndsWith("/revisions"))
                {
                    var edit = (await request.Content!.ReadFromJsonAsync<CreateArtifactRevisionRequest>(token))!;
                    Edits.Add(edit);
                    var saved = Detail.LatestRevision with { Id = Saved, BaseRevisionId = Latest, Number = 3,
                        Content = Conflict ? "Concurrent edit" : edit.Content };
                    Detail = Detail with { LatestRevision = saved, Revisions = [saved, .. Detail.Revisions] };
                    return Conflict ? new(HttpStatusCode.Conflict) : Json(saved);
                }
                if (path.EndsWith("/submit"))
                {
                    Submissions.Add((await request.Content!.ReadFromJsonAsync<SubmitArtifactRevisionRequest>(token))!);
                    return Json(Detail);
                }
                Assert.Equal($"/api/organizations/{Organization:D}/documents/{Artifact:D}/decisions", path);
                var decision = (await request.Content!.ReadFromJsonAsync<DecideArtifactRevisionRequest>(token))!;
                Decisions.Add(decision);
                var accepted = decision.Decision == "accept";
                Detail = Detail with { Document = Detail.Document with { SubmittedRevisionId = null,
                    Status = accepted ? "Approved" : "ChangesRequested", AcceptedRevisionId = accepted ? Submitted : null },
                    Revisions = Detail.Revisions.Select(x => x.Id == Submitted ? x with { Status = accepted ? "Accepted" : "Rejected" } : x).ToList() };
                return Json(Detail);
            }
            if (path == $"/api/organizations/{Organization:D}/documents/{Artifact:D}")
                return ReadError is { } error ? new(error) : Json(Detail);
            if (path == $"/api/organizations/{Organization:D}/documents")
            {
                LibraryQueries.Add(request.RequestUri.Query);
                if (ExtraDocument is not null) return Json(new[] { Detail.Document, ExtraDocument });
                return Json(Populated ? new[] { Detail.Document } : Array.Empty<ArtifactDocumentSummary>());
            }
            if (path == $"/api/organizations/{Organization:D}/documents/folders") return Json(Folders);
            if (path == $"/api/organizations/{Organization:D}/documents/packages") return Json(Packages);
            if (path == $"/api/organizations/{Organization:D}/documents/views")
                return ViewsAvailable ? Json(Tools) : new(HttpStatusCode.ServiceUnavailable);
            if (path.EndsWith("/approvals")) return Json(new ApprovalDashboardResponse(Guid.NewGuid(), 1, [Item]));
            if (path.EndsWith("/inference-budgets")) return new(HttpStatusCode.Forbidden);
            return Json(Array.Empty<object>());
        }
        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
    private sealed class BrowserStorage : IJSRuntime
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool Blocked { get; set; }
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => InvokeAsync<T>(identifier, default, args);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
        {
            if (!identifier.StartsWith("localStorage.")) return ValueTask.FromResult(default(T)!);
            if (Blocked) throw new JSException("Storage disabled");
            var key = (string)args![0]!;
            if (identifier == "localStorage.getItem") return ValueTask.FromResult((T)(object)Values.GetValueOrDefault(key)!);
            if (identifier == "localStorage.setItem") Values[key] = (string)args[1]!;
            if (identifier == "localStorage.removeItem") Values.Remove(key);
            return ValueTask.FromResult(default(T)!);
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        public void SetUri(string uri) => Uri = uri;
        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Assert.EndsWith("/documents", uri);
            Assert.True(options.ReplaceHistoryEntry);
            Uri = ToAbsoluteUri(uri).AbsoluteUri;
            NotifyLocationChanged(false);
        }
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Document review must stay on the current page.");
    }
}
