using System.Text;
using System.Text.Json;
using CSweet.Application.Core;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Plugins;
using CSweet.Domain.Core;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using CSweet.UI.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CSweet.UnitTests;

public sealed partial class DocumentToolTests : IDisposable
{
    private readonly CSweetDbContext _db = new(new DbContextOptionsBuilder<CSweetDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly TestAuditEventWriter _audit = new();
    private IPluginInstallationService Installations => new AgentInstallationService(_db, _audit, null!, null!,
        Options.Create(new AgentRuntimeManagerOptions()), NullLogger<AgentInstallationService>.Instance);
    private static string Example(string name = "Storyboard", [System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "Plugins", "DocumentTools", name + ".csdt"));
    private Task<AgentImportPreviewResponse> Preview(string json) =>
        new PluginBundleImportService(_db, new PluginManifestReader(), null!,
            new AgentImportPreviewService(_db, null!, _audit), _audit, Options.Create(new AgentRuntimeManagerOptions()))
            .PreviewAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)), "tool.csdt");

    private static InstallAgentRequest Approval(Guid org, AgentImportPreviewResponse preview) =>
        new(org.ToString(), "", 0, "", [], [], [], [], [], 0, 0, 0)
        { PluginScope = "Organization", ExpectedPackageDigest = preview.BundleDigest };

    private async Task<(Guid Org, ArtifactHumanActor Actor)> Owner()
    {
        var org = Guid.NewGuid();
        var actor = new ArtifactHumanActor(Guid.NewGuid());
        _db.AddRange(new Organization { Id = org, Name = "Example", Status = OrganizationStatus.Active },
            new OrganizationUser { Id = Guid.NewGuid(), OrganizationId = org, DisplayName = "Owner", IsActive = true,
                ApplicationUserId = actor.ApplicationUserId, PermissionLevel = OrganizationPermissionLevel.Owner, EmployeeType = EmployeeType.Human });
        await _db.SaveChangesAsync();
        return (org, actor);
    }

    [Fact]
    public async Task ReviewedViewsAreBusinessScopedAndShareOneDurableRevisionHistory()
    {
        var (org, actor) = await Owner();
        var (other, otherActor) = await Owner();
        var docs = new ArtifactDocumentService(_db, _audit, TimeProvider.System);
        var service = Installations;
        var preview = await Preview(Example());
        Assert.Equal("DocumentTool", preview.PackageSourceMode);
        Assert.Equal(preview.ImportId, (await Preview(Example())).ImportId);
        Assert.Empty(await docs.ListViewsAsync(org, actor));
        var approval = Approval(org, preview);
        await Assert.ThrowsAsync<AgentInstallationException>(() => service.InstallAsync(preview.ImportId, approval with { ExpectedPackageDigest = "wrong" }));
        await Assert.ThrowsAsync<AgentInstallationException>(() => service.InstallAsync(preview.ImportId, approval with { PluginScope = "System" }));
        var tool = await service.InstallAsync(preview.ImportId, approval);
        Assert.Null(tool.Schedule);
        Assert.Empty(_db.AgentBuildJobs);
        Assert.Empty(_db.AgentRuntimeInstances);
        Assert.Empty(await docs.ListViewsAsync(other, otherActor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => docs.ListViewsAsync(org, otherActor));
        var second = await Preview(Example("Manuscript"));
        await service.InstallAsync(second.ImportId, Approval(org, second));
        var plain = await docs.CreateAsync(org, actor, new("Notes", "Draft", "document", "ordinary"));
        Assert.Empty((await docs.GetAsync(org, actor, plain.Document.Id))!.Views);
        const string text = "# Draft\n\n## One\nBody\n\n## Two\nEnd";
        var created = await docs.CreateAsync(org, actor, new("Draft", text, "manuscript", "book"));
        var id = created.Document.Id;
        var read = (await docs.GetAsync(org, actor, id))!;
        Assert.True(read.CanRevise);
        Assert.Equal(2, read.Views.Count);
        var moved = new DocumentSections(text, read.Views.Single(x => x.View.Layout == "cards").View.HeadingLevel).Move(1, 0);
        var saved = await docs.ReviseAsync(org, actor, id, new(read.LatestRevision.Id, moved, "reorder"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => docs.ReviseAsync(org, actor, id, new(read.LatestRevision.Id, text, "stale")));
        await service.DisableAsync(tool.Id);
        _db.ChangeTracker.Clear();
        var refreshed = (await docs.GetAsync(org, actor, id))!;
        Assert.Equal("outline", Assert.Single(refreshed.Views).View.Layout);
        Assert.Equal(moved, refreshed.LatestRevision.Content);
        Assert.Equal(saved.Id, refreshed.LatestRevision.Id);
        Assert.Equal(text, refreshed.Revisions.Single(r => r.Number == 1).Content);
        await service.EnableAsync(tool.Id);
        Assert.Equal(2, (await docs.GetAsync(org, actor, id))!.Views.Count);
    }

    [Fact]
    public async Task ToolUpgradeNeedsNewApprovalAndRetainsTheCurrentViewUntilApproved()
    {
        var (org, _) = await Owner();
        var service = Installations;
        var first = await Preview(Example());
        var current = await service.InstallAsync(first.ImportId, Approval(org, first));
        var next = await Preview(Example().Replace("1.0.0", "1.1.0").Replace("Scene", "Shot"));
        var staged = await service.UpdateAsync(current.Id, new(next.ImportId));
        async Task<string> Label() => (await DocumentToolCatalog.ListAsync(_db, org, default))
            .Single(x => x.View.DocumentType == "storyboard").View.ItemLabel;
        Assert.Equal("Scene", await Label());
        await Assert.ThrowsAsync<AgentInstallationException>(() => service.ApproveUpdateAsync(staged.Id, Approval(org, first)));
        Assert.Equal("Scene", await Label());
        var approved = await service.ApproveUpdateAsync(staged.Id, Approval(org, next));
        Assert.Null(approved.Schedule);
        Assert.Equal("Shot", await Label());
        Assert.Empty(_db.AgentBuildJobs);
    }

    [Fact]
    public async Task HiringChecksTheBusinessBeforeCreatingAnEmployeeAndCanResumeAfterInstallation()
    {
        var (org, actor) = await Owner();
        var manager = await _db.CoreOrganizationUsers.SingleAsync();
        var users = new OrganizationUserService(_db, _audit);
        var package = new AgentPackageVersion
        {
            Id = Guid.NewGuid(), AgentId = "test.writer", AgentName = "Writer", Version = "1.0.0",
            Status = AgentPackageVersionStatus.Built, PackageDigest = "built", ArtifactSignature = "signed",
            ManifestJson = """{"id":"test.writer","kind":"agent","documentTools":{"requires":["storyboard.manage.v1"],"optional":["extra.view.v1"]}}"""
        };
        var definition = new AgentDefinition
        {
            Id = Guid.NewGuid(), AgentId = package.AgentId, PackageVersion = package, PackageVersionId = package.Id,
            Status = AgentDefinitionStatus.Available, IsAvailableForHire = true
        };
        _db.Add(definition);
        await _db.SaveChangesAsync();
        var request = new CSweet.Contracts.Core.CreateOrganizationUserRequest("Writer", null,
            (int)OrganizationPermissionLevel.Contributor, (int)EmployeeType.Agent,
            ReportsToOrganizationUserId: manager.Id, AgentDefinitionId: definition.Id);
        var unavailable = await users.CreateAsync(org, request, hiringApplicationUserId: actor.ApplicationUserId);
        Assert.Equal("document_tool_required", unavailable.ErrorCode);
        Assert.Contains("storyboard.manage.v1", unavailable.Message);
        Assert.Empty(_db.AgentInstallations);
        Assert.Single(_db.CoreOrganizationUsers);
        var provider = await Preview(Example());
        await Installations.InstallAsync(provider.ImportId, Approval(org, provider));
        var hired = await users.CreateAsync(org, request, hiringApplicationUserId: actor.ApplicationUserId);
        Assert.True(hired.Succeeded, hired.Message);
        var employee = await _db.CoreOrganizationUsers.SingleAsync(x => x.EmployeeType == EmployeeType.Agent);
        Assert.Equal(definition.Id, (await _db.AgentInstallations.SingleAsync(i => i.Id == employee.AgentInstallationId)).AgentDefinitionId);
    }

    [Fact]
    public async Task RequiredToolsUseExactCapabilitiesAndAllowAnIndependentProvider()
    {
        var (org, _) = await Owner();
        var consumer = new PluginManifest { DocumentTools = new()
            { Requires = ["storyboard.manage.v1"], Optional = ["extra.view.v1"] } };
        var provider = await Preview(Example().Replace("com.csweet", "org.other"));
        Assert.Contains("storyboard.manage.v1", await DocumentToolCatalog.MissingAsync(_db, consumer, org.ToString(), default));
        var approved = await Installations.InstallAsync(provider.ImportId, Approval(org, provider));
        Assert.Null(await DocumentToolCatalog.MissingAsync(_db, consumer, org.ToString(), default));
        Assert.NotNull(await DocumentToolCatalog.MissingAsync(_db, consumer, Guid.NewGuid().ToString(), default));
        await Installations.DisableAsync(approved.Id);
        Assert.NotNull(await DocumentToolCatalog.MissingAsync(_db, consumer, org.ToString(), default));
    }

    [Theory]
    [InlineData("cards", "javascript")]
    [InlineData("Scene", "<script>")]
    [InlineData("storyboard.manage.v1", "storyboard.manage")]
    [InlineData("\"headingLevel\": 2", "\"headingLevel\": 0")]
    [InlineData("\"format\":", "\"runtime\":{},\"format\":")]
    [InlineData("\"format\":", "\"format\":null,\"format\":")]
    public async Task MalformedToolsNeverReachInstallation(string original, string invalid)
    {
        await Assert.ThrowsAsync<AgentImportPreviewException>(() => Preview(Example().Replace(original, invalid)));
        Assert.Empty(_db.AgentPackageVersions);
    }

    [Fact]
    public void CardsPreserveMarkdownAndIgnoreNestedAndFencedHeadings()
    {
        const string intro = "# Book\r\n\r\n";
        const string first = "## First\r\n### Detail\r\n> ## Quoted\r\n```\r\n## Example\r\n```\r\n";
        const string last = "## Last\r\nEnding";
        var sections = new DocumentSections(intro + first + last, 2);
        Assert.Equal(2, sections.Items.Count);
        Assert.Equal(intro + last + "\r\n" + first, sections.Move(1, 0));
        Assert.Equal(intro + first, sections.Remove(1));
        Assert.Equal(intro + first + "## Final\r\nEdited", sections.Replace(1, "Final", "Edited"));
        Assert.Equal(intro + first + last + "\r\n## Extra\r\n", sections.Replace(2, "Extra", ""));
    }

    [Fact]
    public void ComparisonPreservesUnchangedContextAndBoundsLargeRewrites()
    {
        Assert.Empty(DocumentRevisionDiff.Changes("same", "same"));
        var diff = DocumentRevisionDiff.Changes("Title\nleft\nEnd", "Title\nright\nEnd");
        Assert.Equal(new[] { (' ', "Title"), ('-', "left"), ('+', "right"), (' ', "End") }, diff);
        Assert.Equal(2, DocumentRevisionDiff.Changes(string.Concat(Enumerable.Repeat("x\n", 4000)),
            string.Concat(Enumerable.Repeat("y\n", 4000))).Count);
    }

    public void Dispose() => _db.Dispose();
}
