using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Compute;
using CSweet.Domain.Core;
using CSweet.Domain.Security;
using CSweet.Domain.Setup;
using CSweet.Contracts.Compute;
using CSweet.Contracts.Realtime;
using CSweet.Infrastructure.Compute;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Persistence;

public sealed partial class CSweetDbContext
{
    public DbSet<ComputeEnvironment> ComputeEnvironments => Set<ComputeEnvironment>();
    public DbSet<ComputeProjectPackages> ComputeProjectPackages => Set<ComputeProjectPackages>();
    public DbSet<ComputeOperation> ComputeOperations => Set<ComputeOperation>();
    public DbSet<ComputeEvidencePart> ComputeEvidenceParts => Set<ComputeEvidencePart>();
    public DbSet<ComputeProviderWake> ComputeProviderWakes => Set<ComputeProviderWake>();
    public DbSet<ComputeAdmission> ComputeAdmissions => Set<ComputeAdmission>();
    public DbSet<ComputeRequestReceipt> ComputeRequestReceipts => Set<ComputeRequestReceipt>();

    // Physical table retained for compatibility; this is the shared audit delivery queue.
    public DbSet<ComputeAuditOutbox> AuditOutbox => Set<ComputeAuditOutbox>();

    public DbSet<ComputeNodeRegistration> ComputeNodes => Set<ComputeNodeRegistration>();
    public DbSet<ComputeTemplateRegistration> ComputeTemplates => Set<ComputeTemplateRegistration>();
    public DbSet<ComputeTemplatePlacement> ComputeTemplatePlacements => Set<ComputeTemplatePlacement>();

    private void CaptureComputeEvents()
    {
        ChangeTracker.DetectChanges();
        var changedOrganizations = ChangeTracker.Entries<ComputeProjectPackages>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => e.Entity.OrganizationId).ToHashSet();
        foreach (var update in ChangeTracker.Entries<ComputeOperation>().Where(e =>
            e.State == EntityState.Modified && e.Property(o => o.DependencyProgressAt).IsModified))
            changedOrganizations.Add(update.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<ComputeLocalSetup>().Where(x =>
            x.State is EntityState.Added or EntityState.Deleted ||
            x.State == EntityState.Modified && (x.Property(s => s.State).IsModified || x.Property(s => s.ErrorCode).IsModified)))
            changedOrganizations.Add(entry.Entity.OrganizationId);
        foreach (var request in ChangeTracker.Entries<OfficeComputeCapacityRequest>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Deleted))
            changedOrganizations.Add(request.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<ComputeTemplateRegistration>().Where(x =>
            x.State is EntityState.Added or EntityState.Deleted ||
            x.State == EntityState.Modified && (x.Property(t => t.Enabled).IsModified || x.Property(t => t.TemplateJson).IsModified)))
            changedOrganizations.Add(entry.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<ComputeTemplatePlacement>().Where(x =>
            x.State is EntityState.Added or EntityState.Deleted ||
            x.State == EntityState.Modified && x.Property(p => p.Enabled).IsModified))
            changedOrganizations.Add(entry.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<ComputeNodeRegistration>().Where(x =>
            x.State is EntityState.Added or EntityState.Deleted ||
            x.State == EntityState.Modified && x.Property(n => n.Enabled).IsModified))
            changedOrganizations.Add(entry.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<ExecutionNode>().Where(x => x.State == EntityState.Modified).ToArray())
        {
            if (entry.Entity.ComputeTemplateId is null && entry.Property(n => n.ComputeTemplateId).OriginalValue is null) continue;
            var beforeHeartbeat = entry.Property(n => n.LastHeartbeatAt).OriginalValue;
            var recoveredHeartbeat = entry.Entity.LastHeartbeatAt is { } heartbeat &&
                (beforeHeartbeat is null || heartbeat - beforeHeartbeat.Value > OfficeComputePlacement.MaximumHeartbeatAge);
            if (!new[] { nameof(ExecutionNode.ComputeTemplateId), nameof(ExecutionNode.ComputeCapacityJson),
                nameof(ExecutionNode.WorkspaceBudgetJson), nameof(ExecutionNode.Status), nameof(ExecutionNode.WorkPauseReason),
                nameof(ExecutionNode.DrainingAt), nameof(ExecutionNode.RevokedAt), nameof(ExecutionNode.CertificateExpiresAt) }
                .Any(property => !Equals(entry.OriginalValues[property], entry.CurrentValues[property])) && !recoveredHeartbeat) continue;
            changedOrganizations.UnionWith(ComputeNodes.AsNoTracking().Where(n => n.Id == entry.Entity.Id &&
                OfficeComputePlacement.OfficeProviders.Contains(n.ProviderId)).Select(n => n.OrganizationId));
        }
        foreach (var entry in ChangeTracker.Entries<ComputeOperation>().Where(x => x.State == EntityState.Added ||
            x.State == EntityState.Modified && (x.Property(operation => operation.Status).IsModified ||
                x.Property(operation => operation.CompletedAt).IsModified)))
            changedOrganizations.Add(entry.Entity.OrganizationId);
        foreach (var entry in ChangeTracker.Entries<AgentInstallationGrant>().Where(x =>
            x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray())
        {
            var before = entry.State == EntityState.Added ? "[]" : entry.Property(x => x.RequiredCapabilitiesJson).OriginalValue;
            var after = entry.State == EntityState.Deleted ? "[]" : entry.Entity.RequiredCapabilitiesJson;
            if (before == after || !(RequestsLinks(before) || RequestsLinks(after))) continue;
            var installation = AgentInstallations.Local.FirstOrDefault(x => x.Id == entry.Entity.AgentInstallationId)
                ?? AgentInstallations.AsNoTracking().SingleOrDefault(x => x.Id == entry.Entity.AgentInstallationId);
            if (installation is null || !Guid.TryParse(installation.BusinessId, out var organization)) continue;
            changedOrganizations.Add(organization);
            foreach (var environment in ComputeEnvironments.AsNoTracking().Where(x => x.OrganizationId == organization &&
                x.InstallationId == installation.Id && x.TeardownConfirmedAt == null).Select(x => new { x.Id, x.Revision }).ToArray())
            {
                var id = Guid.NewGuid();
                AgentPlatformEventOutbox.Add(new() { Id = id, OrganizationId = organization, TargetInstallationId = installation.Id,
                    EventType = "com.csweet.compute.changed.v1", DataJson = JsonSerializer.Serialize(new { environmentId = environment.Id, revision = environment.Revision }),
                    IdempotencyKey = $"local-link-permission:{id:N}", Status = AgentPlatformEventOutboxStatus.Pending,
                    OccurredAt = DateTimeOffset.UtcNow, NextAttemptAt = DateTimeOffset.UtcNow });
            }
        }
        foreach (var operation in ChangeTracker.Entries<ComputeOperation>().Where(x => x.State == EntityState.Added).Select(x => x.Entity).ToArray())
        {
            var environment = ComputeEnvironments.Local.SingleOrDefault(x => x.Id == operation.EnvironmentId)
                ?? throw new InvalidOperationException("New compute work requires its tracked environment for atomic provider notification.");
            if (environment.OrganizationId != operation.OrganizationId || environment.ProviderNodeId is not { } nodeId ||
                nodeId == Guid.Empty || string.IsNullOrWhiteSpace(environment.ProviderId))
                throw new InvalidOperationException("New compute work requires complete provider placement.");
            if (ComputeProviderWakes.Local.Any(x => x.Id == operation.Id)) continue;
            ComputeProviderWakes.Add(new()
            {
                Id = operation.Id, OperationId = operation.Id, OrganizationId = operation.OrganizationId,
                NodeId = nodeId, ProviderId = environment.ProviderId,
                CreatedAt = operation.CreatedAt, NextAttemptAt = operation.NextAttemptAt
            });
        }
        foreach (var entry in ChangeTracker.Entries<ComputeEnvironment>().Where(x => x.State is EntityState.Added or EntityState.Modified).ToArray())
        {
            if (entry.State != EntityState.Added && !new[] { nameof(ComputeEnvironment.DesiredState),
                nameof(ComputeEnvironment.State), nameof(ComputeEnvironment.Generation), nameof(ComputeEnvironment.LastFailureCode),
                nameof(ComputeEnvironment.LeaseExpiresAt), nameof(ComputeEnvironment.TeardownConfirmedAt) }
                .Any(name => !Equals(entry.OriginalValues[name], entry.CurrentValues[name]))) continue;
            var environment = entry.Entity;
            changedOrganizations.Add(environment.OrganizationId);
            if (entry.State != EntityState.Added)
                environment.Revision = Math.Max(environment.Revision, checked(entry.Property(x => x.Revision).OriginalValue + 1));
            var key = $"compute:{environment.Id:D}:{environment.Revision}";
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            if (AgentPlatformEventOutbox.Local.Any(x => x.Id == id)) continue;
            AgentPlatformEventOutbox.Add(new()
            {
                Id = id, OrganizationId = environment.OrganizationId, TargetInstallationId = environment.InstallationId,
                EventType = "com.csweet.compute.changed.v1",
                DataJson = JsonSerializer.Serialize(new { environmentId = environment.Id, revision = environment.Revision }),
                IdempotencyKey = key, Status = AgentPlatformEventOutboxStatus.Pending,
                OccurredAt = environment.UpdatedAt, NextAttemptAt = environment.UpdatedAt
            });
        }
        foreach (var entry in ChangeTracker.Entries<ScopedActionGrant>().Where(x =>
            x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            x.Entity.Action is "network.inbound.v1" or "network.publish-port.v1" or "network.outbound.v1").ToArray())
        {
            changedOrganizations.Add(entry.Entity.OrganizationId);
        }
        foreach (var organization in changedOrganizations)
        {
            var recipients = CoreOrganizationUsers.AsNoTracking().Where(x => x.OrganizationId == organization &&
                x.EmployeeType == EmployeeType.Human && x.IsActive && x.ArchivedAt == null).Select(x => x.Id).ToHashSet();
            foreach (var entry in ChangeTracker.Entries<OrganizationUser>().Where(x => x.Entity.OrganizationId == organization))
            {
                if (entry.State == EntityState.Deleted || entry.Entity.EmployeeType != EmployeeType.Human ||
                    !entry.Entity.IsActive || entry.Entity.ArchivedAt != null) recipients.Remove(entry.Entity.Id);
                else if (entry.State is EntityState.Added or EntityState.Modified) recipients.Add(entry.Entity.Id);
            }
            QueueApplicationRealtimeEvent(organization, null, null, AppRealtimeEvents.ComputeChanged,
                $"organizations/{organization:D}/compute", "{}", DateTimeOffset.UtcNow, recipients);
        }

        static bool RequestsLinks(string json) => (JsonSerializer.Deserialize<string[]>(json) ?? []).Contains(ComputePermissions.LocalTestLinks);
    }
}
