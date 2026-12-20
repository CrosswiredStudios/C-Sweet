using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Contracts.Realtime;
using CSweet.Infrastructure.Setup;
using CSweet.Application.Setup;
using CSweet.Application.PersonalAssistant;
using CSweet.Contracts.Agents;
using CSweet.Contracts.PersonalAssistant;
using CSweet.Domain.PersonalAssistant;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.PersonalAssistant;

/// <summary>Ships source with the platform, then uses its ordinary reviewed build/install pipeline.</summary>
public sealed class BundledPersonalAssistantInstaller(CSweetDbContext db, IPluginArchiveImportService archives,
    IBundledAssistantInstallationService installations)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<Guid> EnsureAsync(Guid userId, IReadOnlyDictionary<string, JsonElement> settings, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            var existing = await db.PersonalAssistantProfiles.SingleOrDefaultAsync(x => x.ApplicationUserId == userId, token);
            if (existing is not null) return existing.AgentInstallationId;
            await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"personal-assistant-install"}, 0))", token);
            existing = await db.PersonalAssistantProfiles.SingleOrDefaultAsync(x => x.ApplicationUserId == userId, token);
            if (existing is not null) return existing.AgentInstallationId;
            var version = await PreviewBundleAsync(token);
            var result = await installations.InstallAsync(version.Id, userId, new InstallAgentRequest(
                PersonalAssistantCapabilities.UserScope(userId), "OnDemand", 300, "Skip",
                [PersonalAssistantCapabilities.Converse, PersonalAssistantCapabilities.Analyze,
                 "agent.configuration.describe.v1", "agent.configuration.update.v1"], [], [], [], [], 1800, 1024, 50)
            {
                PluginScope = "User",
                GrantedRequestedCapabilities = ["platform.llm.chat-stream.v1"],
                ConfigurationSchemaVersion = "1.0",
                ConfigurationSettings = settings
            }, token);
            var installation = await db.AgentInstallations.SingleAsync(x => x.Id == result.Id, token);
            installation.OwnerApplicationUserId = userId;
            db.PersonalAssistantProfiles.Add(new PersonalAssistantProfile
            { ApplicationUserId = userId, AgentInstallationId = result.Id, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(token);
            if (transaction is not null) await transaction.CommitAsync(token);
            return result.Id;
        }
        finally { Gate.Release(); }
    }

    private async Task<AgentPackageVersion> PreviewBundleAsync(CancellationToken token)
    {
        using var source = CreateSourceArchive();
        var preview = await archives.PreviewSourceArchiveAsync(source, "csweet-personal-assistant.zip", token);
        var version = await db.AgentPackageVersions.Include(x => x.PackageSource).SingleAsync(x => x.Id == preview.ImportId, token);
        version.PackageSource!.IsBundled = true;
        await db.SaveChangesAsync(token);
        return version;
    }

    // Only the embedded source can be selected. The first request queues a build.
    // A subsequent explicit request can activate it after the ordinary build checks.
    public async Task<string> UpdateAsync(Guid userId, IAgentBuildService builds, IAuditEventWriter audit, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(token) : null;
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"personal-assistant-install"}, 0))", token);
            var profile = await db.PersonalAssistantProfiles.SingleOrDefaultAsync(x => x.ApplicationUserId == userId, token)
                ?? throw new InvalidOperationException("Configure your Personal Assistant first.");
            var id = profile.AgentInstallationId;
            if (!await UserScopedAgentPolicy.IsAuthorizedAsync(db, id, PersonalAssistantCapabilities.UserScope(userId), token))
                throw new UnauthorizedAccessException();
            var installation = await db.AgentInstallations.Include(x => x.PackageVersion).Include(x => x.Schedule)
                .SingleAsync(x => x.Id == id, token);
            var current = installation.PackageVersion!;
            if (current.Status == AgentPackageVersionStatus.Revoked)
                throw new InvalidOperationException("The installed Personal Assistant was revoked.");
            if (SemanticVersionComparer.Compare(ReadManifest().Version, current.Version) <= 0)
                return $"No newer bundled Personal Assistant is available. Installed version {current.Version}.";

            var next = await PreviewBundleAsync(token);
            var previousManifest = JsonNode.Parse(current.ManifestJson)!.AsObject();
            previousManifest["version"] = next.Version;
            if (next.Status == AgentPackageVersionStatus.Revoked || next.AgentId != current.AgentId ||
                next.PublisherId != current.PublisherId || next.PluginKind != current.PluginKind ||
                !JsonNode.DeepEquals(previousManifest, JsonNode.Parse(next.ManifestJson)))
                throw new InvalidOperationException("This assistant release requires a separate access review.");
            if (next.Status != AgentPackageVersionStatus.Built)
            {
                await builds.QueueAsync(next.Id, token);
                if (transaction is not null) await transaction.CommitAsync(token);
                return $"Building Personal Assistant {next.Version}. Select Update again after the build finishes to activate it.";
            }
            if (string.IsNullOrWhiteSpace(next.PackageDigest) || string.IsNullOrWhiteSpace(next.ArtifactSignature))
                throw new InvalidOperationException("The assistant build has no verified artifact.");
            var active = Enum.GetValues<AgentRuntimeStatus>().Where(AgentRuntimeInstance.IsActive).ToArray();
            if (await db.AgentRuntimeInstances.AnyAsync(x => x.AgentInstallationId == id && active.Contains(x.Status), token) ||
                await db.AgentWorkItems.AnyAsync(x => x.AgentInstallationId == id && x.Status == AgentWorkStatus.Leased, token))
                throw new InvalidOperationException("Your assistant is busy. Select Update again when it is idle.");

            var now = DateTimeOffset.UtcNow;
            foreach (var session in await db.McpAgentSessions.Where(x => x.AgentInstallationId == id && x.RevokedAt == null).ToListAsync(token))
            {
                session.RevokedAt = now;
                session.RevocationReason = "The user updated the bundled Personal Assistant.";
            }
            installation.PackageVersion = next;
            installation.PackageVersionId = next.Id;
            installation.RevisionNumber++;
            installation.DesiredConfigurationRevision++;
            installation.ConfigurationSyncStatus = AgentConfigurationSyncStatus.PendingNextStart;
            installation.ConfigurationSyncLastAttemptAt = null;
            installation.ConfigurationSyncLastError = null;
            installation.UpdatedAt = now;
            AgentStartupRecovery.ConfigurationChanged(installation);
            PersonalAssistantRealtime.Queue(db, userId, AppRealtimeEvents.PersonalAssistantChanged, id);
            await db.SaveChangesAsync(token);
            var message = $"Updated Personal Assistant from {current.Version} to {next.Version}.";
            await audit.WriteAsync("personal-assistant.updated", nameof(AgentInstallation), id, message, cancellationToken: token);
            if (transaction is not null) await transaction.CommitAsync(token);
            return message;
        }
        finally { Gate.Release(); }
    }

    internal static bool IsBundledSource(AgentPackageVersion package) =>
        package.AgentId == PersonalAssistantCapabilities.AgentId &&
        package.PackageSource is { IsBundled: true, SourceType: "SourceArchive" };

    // Office accepts a single repository root. Reproduce only the platform's own
    // embedded source, after checking the original flat archive against the approval.
    internal static byte[] BuilderSource(AgentPackageVersion package, long maximumBytes)
    {
        using var source = CreateSourceArchive();
        var digest = Convert.ToHexStringLower(SHA256.HashData(source));
        if (!IsBundledSource(package) || package.CommitSha != digest[..40] ||
            package.PackageSource!.RepositoryUrl != $"upload://{digest}/csweet-personal-assistant.zip" ||
            source.Length > maximumBytes)
            throw new InvalidDataException("The approved bundled assistant source is unavailable.");
        using var rooted = CreateSourceArchive("source/");
        if (rooted.Length > maximumBytes)
            throw new InvalidDataException("The assistant source exceeds the Office build limit.");
        return rooted.ToArray();
    }

    internal static MemoryStream CreateSourceArchive(string prefix = "")
    {
        var assembly = typeof(BundledPersonalAssistantInstaller).Assembly;
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var name in assembly.GetManifestResourceNames().Where(x => x.StartsWith("PersonalAssistant/", StringComparison.Ordinal)).Order())
            {
                var path = name["PersonalAssistant/".Length..].Replace('\\', '/');
                var entry = zip.CreateEntry(prefix + path, CompressionLevel.Fastest);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var source = assembly.GetManifestResourceStream(name)!;
                using var destination = entry.Open();
                source.CopyTo(destination);
            }
        output.Position = 0;
        return output;
    }

    internal static CSweet.Contracts.Plugins.PluginManifest ReadManifest()
    {
        using var source = typeof(BundledPersonalAssistantInstaller).Assembly.GetManifestResourceStream("PersonalAssistant/csweet-plugin.json")!;
        return JsonSerializer.Deserialize<CSweet.Contracts.Plugins.PluginManifest>(source, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}
