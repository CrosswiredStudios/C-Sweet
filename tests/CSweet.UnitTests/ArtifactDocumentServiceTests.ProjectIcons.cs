using System.Security.Cryptography;
using CSweet.Application.Core;
using CSweet.Application.GenAi;
using CSweet.Contracts.Core;
using CSweet.Domain.Core;
using CSweet.Infrastructure.Core;
using CSweet.Infrastructure.GenAi;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class ArtifactDocumentServiceTests
{
    private static SetProjectIconRequest Upload() => new(null, Guid.NewGuid(), "icon.png", "image/png",
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));

    [Fact]
    public async Task IconIsAProjectDocumentAndReplacementsAndResetKeepTheOriginalBytes()
    {
        await using var db = CreateDb();
        var (org, owner) = SeedHuman(db, OrganizationPermissionLevel.Owner);
        var project = new Workstream { Id = Guid.NewGuid(), Name = "Campaign", OrganizationId = org.Id };
        db.Workstreams.Add(project);
        await db.SaveChangesAsync();
        var actor = new ArtifactHumanActor(owner.ApplicationUserId!.Value);
        var store = new ImageStore();
        var media = new MediaAssetService(db, store);
        var service = new ArtifactDocumentService(db, new TestAuditEventWriter(), TimeProvider.System, media);
        var request = Upload();
        var id = (await service.SetProjectIconAsync(org.Id, actor, project.Id, request, default))!.Value;
        db.ChangeTracker.Clear();

        Assert.Equal(id, await service.SetProjectIconAsync(org.Id, actor, project.Id, request, default));
        var document = Assert.Single(await service.BrowseAsync(org.Id, actor, new(), default));
        Assert.Equal(project.Id, document.WorkstreamId);
        Assert.Equal(id, document.Id);
        Assert.Equal(id, (await db.Workstreams.SingleAsync()).IconArtifactId);
        Assert.Equal(ArtifactDocumentTypes.ProjectIcon, document.DocumentType);
        Assert.Contains("icon.png", document.Title);
        Assert.Equal("Retained", document.Status);
        Assert.Null(document.AcceptedRevisionId);
        Assert.False((await service.GetAsync(org.Id, actor, id))!.CanRevise);
        var image = await db.MediaAssets.SingleAsync();
        Assert.Equal(project.Id, image.WorkstreamId);
        Assert.Equal(id, image.ArtifactId);
        Assert.Equal(image.Id, await service.GetProjectImageAsync(org.Id, actor, id, default));
        Assert.Equal(request.Image, store.Files[image.StorageKey]);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            service.SetProjectIconAsync(org.Id, actor, project.Id, Upload(), default));
        var next = await service.SetProjectIconAsync(org.Id, actor, project.Id,
            Upload() with { ExpectedArtifactId = id, FileName = "new.png" }, default);
        Assert.NotEqual(id, next);
        Assert.Equal(id, await service.SetProjectIconAsync(org.Id, actor, project.Id, request, default));
        Assert.Equal(next, (await db.Workstreams.SingleAsync()).IconArtifactId);
        Assert.Null(await service.SetProjectIconAsync(org.Id, actor, project.Id,
            new(next, Guid.NewGuid(), null, null, null, true), default));
        db.ChangeTracker.Clear();
        Assert.Null((await db.Workstreams.SingleAsync()).IconArtifactId);
        Assert.Equal(2, (await service.BrowseAsync(org.Id, actor, new(DocumentType: ArtifactDocumentTypes.ProjectIcon))).Count);
        Assert.Equal(2, store.Files.Count);
        Assert.Equal(image.Id, await service.GetProjectImageAsync(org.Id, actor, id, default));
    }

    [Fact]
    public async Task IconRejectsUnrelatedProjectsInvalidImagesAndStaleEdits()
    {
        await using var db = CreateDb();
        var (org, user) = SeedHuman(db, OrganizationPermissionLevel.Contributor);
        var project = new Workstream { Id = Guid.NewGuid(), OrganizationId = org.Id };
        var foreign = new Workstream { Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid() };
        db.Workstreams.AddRange(project, foreign);
        await db.SaveChangesAsync();
        var service = new ArtifactDocumentService(db, new TestAuditEventWriter(), TimeProvider.System,
            new MediaAssetService(db, new ImageStore()));
        var actor = new ArtifactHumanActor(user.ApplicationUserId!.Value);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetProjectIconAsync(org.Id, actor, project.Id, Upload(), default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SetProjectIconAsync(org.Id, actor, foreign.Id, Upload(), default));
        project.AccountableManagerOrganizationUserId = user.Id;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => service.SetProjectIconAsync(org.Id, actor, project.Id,
            Upload() with { Image = "bad data"u8.ToArray() }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(org.Id, actor,
            new("Fake", "text", ArtifactDocumentTypes.ProjectIcon, "other") { WorkstreamId = project.Id }));
        Assert.Empty(await service.BrowseAsync(org.Id, actor, new()));
        Assert.Null(project.IconArtifactId);
        var id = await service.SetProjectIconAsync(org.Id, actor, project.Id, Upload(), default);
        Assert.Equal(project.Id, Assert.Single(await service.BrowseAsync(org.Id, actor, new())).WorkstreamId);
        user.PermissionLevel = OrganizationPermissionLevel.Owner;
        await db.SaveChangesAsync();
        await service.SetArchivedAsync(org.Id, actor, id!.Value, true, new("archive"));
        Assert.Null(project.IconArtifactId);
        Assert.Empty(await service.BrowseAsync(org.Id, actor, new()));
        Assert.Single(await service.BrowseAsync(org.Id, actor, new(IncludeArchived: true)));
    }

    private sealed class ImageStore : IMediaAssetStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public async Task<(string StorageKey, long SizeBytes, string Sha256)> SaveAsync(string fileName, Stream content, CancellationToken token)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, token);
            var bytes = Files[fileName] = buffer.ToArray();
            return (fileName, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        public Task<Stream> OpenReadAsync(string key, CancellationToken token) => Task.FromResult<Stream>(new MemoryStream(Files[key]));
        public Task DeleteAsync(string key, CancellationToken token) { Files.Remove(key); return Task.CompletedTask; }
    }
}
