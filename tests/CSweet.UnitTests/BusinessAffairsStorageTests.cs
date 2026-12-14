using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CSweet.Contracts.BusinessAffairs;
using CSweet.Domain.Core;
using CSweet.Infrastructure.BusinessAffairs;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed partial class BusinessAffairsTests
{
    [Fact]
    public async Task MissingKeyOrScannerFailsClosedBeforePersistingSensitiveData()
    {
        await Seed();
        await using var db = new CSweetDbContext(options);
        var service = new AffairsService(db, new(keys, null, null), Calendar(db), clock);
        await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => service.ChangeAsync(org, account,
            new(0, Guid.NewGuid(), Ein: new("Issued", "12-3456789")), default));
        var isolated = new AffairsService(db, new(keys, new EphemeralDataProtectionProvider(), null), Calendar(db), clock);
        await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => isolated.ChangeAsync(org, account,
            new(0, Guid.NewGuid(), Upload: new("file.pdf", "company", null, "%PDF-1.4"u8.ToArray())), default));
        Assert.Empty(db.Set<AffairsOriginal>());
        Assert.Empty(db.Set<AffairsRegister>());
        Assert.Empty(db.Set<AffairsAccess>());
    }

    [Fact]
    public async Task RetentionAndKeyMigrationSurviveRestartWithNoOldKey()
    {
        await Seed();
        var bytes = "%PDF-1.5 private"u8.ToArray();
        var ring = new EphemeralDataProtectionProvider();
        Guid id;
        await using (var db = new CSweetDbContext(options))
        {
            for (var i = 0; i < 4; i++)
                await Service(db).ChangeAsync(org, account,
                    new(i, Guid.NewGuid(), Upload: new($"original{i}.pdf", "company", null, bytes)), default);
            var service = new AffairsService(db, new(keys, ring, null, true), Calendar(db), clock);
            var snapshot = await service.ReadAsync(org, account, default);
            Assert.Equal(5, snapshot.Protection!.PendingProtection);
            id = snapshot.Documents.First().Id;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReprotectAsync(org, Guid.NewGuid(), 4, default));
            await service.ReprotectAsync(org, account, 4, default);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReprotectAsync(org, account, 4, default));
            Assert.Equal(1, (await service.ReadAsync(org, account, default)).Protection!.PendingProtection);
            await service.ReprotectAsync(org, account, 5, default);
            await service.ReprotectAsync(org, account, 5, default);
            await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => Service(db).ReadAsync(org, account, default));
            var policy = new AffairsChange(6, Guid.NewGuid()) { Retention = new(id, new(2026, 11, 30), true) };
            await service.ChangeAsync(org, account, policy, default);
            await service.ChangeAsync(org, account, policy, default);
        }
        await using var fresh = new CSweetDbContext(options);
        var desk = new AffairsService(fresh, new(new EphemeralDataProtectionProvider(), ring, null, true), Calendar(fresh), clock);
        var view = await desk.ReadAsync(org, account, default);
        Assert.Equal(7, view.Revision);
        Assert.Equal(0, view.Protection!.PendingProtection);
        Assert.Contains(view.Alerts, a => a.Destination == "documents");
        Assert.Equal(2, view.Activity.Count(a => a.Action == "Moved records to separate keys"));
        foreach (var doc in view.Documents)
            Assert.Equal(bytes, (await desk.DownloadAsync(org, account, doc.Id, default)).Content);
        await Assert.ThrowsAsync<ArgumentException>(() => desk.ChangeAsync(org, account,
            new(7, Guid.NewGuid(), RemoveDocument: id), default));
        await desk.ChangeAsync(org, account, new(7, Guid.NewGuid()) { Retention = new(id, null, false) }, default);
        await desk.ChangeAsync(org, account, new(8, Guid.NewGuid(), RemoveDocument: id), default);
        Assert.Equal(3, await fresh.Set<AffairsOriginal>().CountAsync());
        Assert.DoesNotContain((await desk.ReadAsync(org, account, default)).Alerts, a => a.Destination == "documents");
    }

    [Theory]
    [InlineData("stream: OK\0")]
    [InlineData("stream: Example FOUND\0")]
    [InlineData("stream: OK")]
    [InlineData("stream: ERROR\0")]
    public async Task ScannerRequiresPositiveAcknowledgementOnUploadAndDownload(string reply)
    {
        await Seed();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        var pdf = new byte[66001];
        "%PDF-1.5"u8.CopyTo(pdf);
        async Task Respond(string message, byte[]? expected = null)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var network = client.GetStream();
            var header = new byte[10];
            await network.ReadExactlyAsync(header, ct);
            Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(header));
            var length = new byte[4];
            using var data = new MemoryStream();
            while (true)
            {
                await network.ReadExactlyAsync(length, ct);
                var size = BinaryPrimitives.ReadInt32BigEndian(length);
                if (size == 0) break;
                Assert.InRange(size, 1, 65536);
                var chunk = new byte[size];
                await network.ReadExactlyAsync(chunk, ct);
                data.Write(chunk);
            }
            Assert.Equal(expected ?? pdf, data.ToArray());
            await network.WriteAsync(Encoding.ASCII.GetBytes(message), ct);
        }

        await using var db = new CSweetDbContext(options);
        var storage = new AffairsStorage(keys, new EphemeralDataProtectionProvider(), ((IPEndPoint)listener.LocalEndpoint).Port);
        var probe = Respond(reply, "CSweet local scanner readiness test"u8.ToArray());
        var report = await storage.TestAsync(ct);
        await probe;
        Assert.True(report.KeyRoundTrip);
        Assert.True(report.ScannerConfigured);
        Assert.Equal(reply == "stream: OK\0", report.ScanPassed);
        var service = new AffairsService(db, storage, Calendar(db), clock);
        var response = Respond(reply);
        var add = service.ChangeAsync(org, account, new(0, Guid.NewGuid(), Upload: new("private.pdf", "company", null, pdf)), ct);
        if (reply == "stream: OK\0")
        {
            await Task.WhenAll(add, response);
            var doc = Assert.Single((await service.ReadAsync(org, account, ct)).Documents);
            response = Respond("stream: Threat FOUND\0");
            await Assert.ThrowsAsync<ArgumentException>(() => service.DownloadAsync(org, account, doc.Id, ct));
            Assert.Single(db.Set<AffairsAccess>());
        }
        else
        {
            if (reply.Contains("FOUND")) await Assert.ThrowsAsync<ArgumentException>(() => add);
            else await Assert.ThrowsAsync<AffairsStorageUnavailableException>(() => add);
            Assert.Empty(db.Set<AffairsOriginal>());
            Assert.Empty(db.Set<AffairsAccess>());
        }
        await response;
    }
}
