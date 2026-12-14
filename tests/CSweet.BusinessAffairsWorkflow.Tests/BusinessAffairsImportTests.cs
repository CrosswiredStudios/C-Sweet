using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Plugins;
using CSweet.Infrastructure.Persistence;
using CSweet.Infrastructure.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.BusinessAffairsWorkflow.Tests;

// Exercise the same preview path used when hiring. Only GitHub transport and the
// audit sink are fixtures. Recreate the service and context between attempts.
public sealed class BusinessAffairsImportTests
{
    [Theory]
    [InlineData("ChiefBusinessAffairsOfficer")]
    [InlineData("BusinessAffairs.FormationCoordinator")]
    [InlineData("BusinessAffairs.IPRecordsSpecialist")]
    [InlineData("BusinessAffairs.RecordsCoordinator")]
    [InlineData("BusinessAffairs.PublicResearchSpecialist")]
    [InlineData("BusinessAffairs.FilingCoordinator")]
    public async Task CatalogSourcePreviewsOnceAndRejectsMissingLicense(string suffix)
    {
        var repository = "CSweet.Agent." + suffix;
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "manifests", repository + ".json"));
        var manifest = JsonNode.Parse(bytes)!;
        var id = manifest["id"]!.GetValue<string>();
        var catalog = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "first-party-agents.json")))!;
        var listing = Assert.Single(catalog["CSweet"]!["Marketplace"]!["FirstPartyAgents"]!.AsArray(),
            node => node!["AgentId"]!.GetValue<string>() == id)!;
        var request = new PreviewAgentImportRequest(listing["RepositoryUrl"]!.GetValue<string>());
        var options = new DbContextOptionsBuilder<CSweetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var audit = new Audit();
        var incomplete = manifest.DeepClone();
        incomplete["catalog"]!.AsObject().Remove("license");
        await using (var db = new CSweetDbContext(options))
        {
            var invalid = new AgentImportPreviewService(db, new Source(repository, JsonSerializer.SerializeToUtf8Bytes(incomplete)), audit);
            var error = await Assert.ThrowsAsync<AgentImportPreviewException>(() => invalid.PreviewAsync(request));
            Assert.Contains("catalog.license.spdxId", error.Message);
            Assert.Empty(db.AgentPackageVersions);
            Assert.Empty(db.AgentPackageSources);
            Assert.Empty(audit.Previews);
        }

        var source = new Source(repository, bytes);
        Guid importId;
        await using (var db = new CSweetDbContext(options))
        {
            var preview = await new AgentImportPreviewService(db, source, audit).PreviewAsync(request);
            importId = preview.ImportId;
            Assert.Equal(id, preview.AgentId);
            Assert.Equal(manifest["version"]!.GetValue<string>(), preview.AgentVersion);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), preview.ManifestDigest);
            Assert.Equal(listing["RoleKey"]!.GetValue<string>(), manifest["catalog"]!["role"]!["key"]!.GetValue<string>());
            Assert.Equal(listing["Capabilities"]!.Deserialize<string[]>()!.Order(), preview.Capabilities.Order());
            Assert.Equal(listing["SpecializationKeys"]!.Deserialize<string[]>()!.Order(),
                manifest["rolePolicy"]!["specializationKeys"]!.Deserialize<string[]>()!.Order());
            Assert.Empty(preview.CredentialBindings);
            Assert.Empty(preview.Connections);
            if (suffix == "BusinessAffairs.PublicResearchSpecialist")
            {
                Assert.Equal(PluginWebAccessMode.Allowlist, preview.WebAccess.Mode);
                Assert.NotEmpty(preview.WebAccess.Rules);
                Assert.All(preview.WebAccess.Rules, rule =>
                {
                    Assert.Equal("https", rule.Scheme);
                    Assert.EndsWith(".gov", rule.Host);
                    Assert.Equal("GET", Assert.Single(rule.Methods));
                });
            }
            else Assert.Equal(PluginWebAccessMode.None, preview.WebAccess.Mode);
            if (suffix != "ChiefBusinessAffairsOfficer" && suffix != "BusinessAffairs.PublicResearchSpecialist")
                Assert.Empty(preview.RequestedCapabilities);
        }
        await using var fresh = new CSweetDbContext(options);
        var replay = await new AgentImportPreviewService(fresh, source, audit).PreviewAsync(request);
        Assert.Equal(importId, replay.ImportId);
        Assert.Equal(importId, Assert.Single(fresh.AgentPackageVersions).Id);
        Assert.Single(fresh.AgentPackageSources);
        Assert.Equal(importId, Assert.Single(audit.Previews));
    }

    private sealed class Source(string repository, byte[] bytes) : IGitHubAgentRepositoryClient
    {
        private const string Commit = "1234567890abcdef1234567890abcdef12345678";
        public Task<string> GetDefaultBranchAsync(string owner, string name, CancellationToken ct) => Task.FromResult("main");
        public Task<string> ResolveCommitShaAsync(string owner, string name, string reference, CancellationToken ct)
        {
            Assert.Equal("main", reference);
            return Task.FromResult(Commit);
        }
        public Task<byte[]> GetRootManifestAsync(string owner, string name, string sha, CancellationToken ct)
        {
            Assert.Equal("CrosswiredStudios", owner);
            Assert.Equal(repository, name);
            Assert.Equal(Commit, sha);
            return Task.FromResult(bytes);
        }
    }

    private sealed class Audit : IAuditEventWriter
    {
        public List<Guid?> Previews { get; } = [];
        public Task WriteAsync(string eventType, string entityType, Guid? entityId, string? summary,
            string? metadataJson = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("agent-import.previewed", eventType);
            Previews.Add(entityId);
            return Task.CompletedTask;
        }
    }
}
