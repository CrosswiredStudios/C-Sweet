using System.Text.Json;
using CSweet.Contracts.Plugins;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Setup;
using CSweet.UI.Components;

namespace CSweet.UnitTests;

public sealed partial class DocumentToolTests
{
    [Fact]
    public async Task Creator_tools_match_the_optional_producer_contract_and_leave_documents_after_removal()
    {
        var (org, actor) = await Owner();
        var preview = await Preview(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CreatorStudio.csdt")));
        var tools = await Installations.InstallAsync(preview.ImportId, Approval(org, preview));
        var service = new ArtifactDocumentService(_db, _audit, TimeProvider.System);
        var views = await service.ListViewsAsync(org, actor);
        var manifest = ReadManifest("SeriesProducer");
        foreach (var plugin in new[] {manifest,ReadManifest("EditorialReviewer"),ReadManifest("MediaProduction"),ReadManifest("TikTok")})
            AgentImportPreviewService.ValidateManifest(plugin);
        Assert.Empty(manifest.DocumentTools.Requires);
        Assert.Equal(3, views.Count);
        Assert.Equal(manifest.DocumentTools.Optional.Order(), views.Select(x => x.View.Capability).Order());
        var retained = new List<Guid>();
        foreach (var view in views)
        {
            const string body = "# Show\n\n## First\nOne\n\n## Second\nTwo";
            var doc = await service.CreateAsync(org, actor, new("Show", body, view.View.DocumentType, view.View.Capability));
            var opened = await service.GetAsync(org, actor, doc.Document.Id);
            var active = Assert.Single(opened!.Views);
            var sections = new DocumentSections(doc.LatestRevision.Content, active.View.HeadingLevel);
            Assert.Equal(2, sections.Items.Count);
            retained.Add(doc.Document.Id);
        }
        await Installations.RemoveAsync(tools.Id);
        _db.ChangeTracker.Clear();
        foreach (var id in retained)
        {
            var doc = await service.GetAsync(org, actor, id);
            Assert.Empty(doc!.Views);
            Assert.Contains("## Second", doc.LatestRevision.Content);
        }
    }

    private static PluginManifest ReadManifest(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "manifests",name+".json");
        var envelope = new PluginManifestReader().Read(File.ReadAllBytes(path), "csweet-plugin.json");
        return JsonSerializer.Deserialize<PluginManifest>(envelope.ManifestJson, JsonSerializerOptions.Web)!;
    }
}
