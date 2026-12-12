using System.Text.Json;
using CSweet.Application.Setup;
using CSweet.Contracts.Agents;
using CSweet.Contracts.Llm;
using CSweet.Domain.Setup;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

public sealed partial class AgentInstallationConfigurationService
{
    public async Task<IReadOnlyList<AgentProviderMigrationCandidate>> ListMigrationCandidatesAsync(
        CancellationToken cancellationToken = default)
    {
        var definitions = await DefinitionQuery().Include(x => x.Installations).ToListAsync(cancellationToken);
        return definitions.Where(x => x.Configuration is not null && MigrationFields(x).Count > 0)
            .OrderBy(x => x.AgentId).Select(Candidate).ToArray();
    }

    private static AgentProviderMigrationCandidate Candidate(AgentDefinition definition)
    {
        var settings = Deserialize(definition.Configuration!.SettingsJson);
        var fields = MigrationFields(definition);
        string? Value(string type) => settings.TryGetValue(fields.First(f => f.Type == type).Key, out var value)
            ? value.ToString() : null;
        return new(definition.Id, definition.AgentId,
            string.IsNullOrWhiteSpace(definition.PackageVersion!.AgentName) ? definition.AgentId : definition.PackageVersion.AgentName,
            definition.Configuration.Revision, definition.Installations.Count,
            Guid.TryParse(Value(AgentConfigurationFieldTypes.LlmProvider), out var id) ? id : null,
            Value(AgentConfigurationFieldTypes.LlmModel), ReasoningCapabilityResolver.Read(settings));
    }

    public async Task<MigrateAgentProvidersResponse> MigrateProvidersAsync(MigrateAgentProvidersRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Agents is not { Count: > 0 } || (!request.ChangeModel && !request.ChangeEffort) ||
            (request.ChangeModel && string.IsNullOrWhiteSpace(request.Model)))
            throw new AgentInstallationException("Select at least one agent, a provider, and a model.");
        var ids = request.Agents.Select(x => x.DefinitionId).Distinct().ToArray();
        if (ids.Length != request.Agents.Count)
            throw new AgentInstallationException("Each agent can only be selected once.");
        if (request.ChangeEffort && request.Effort != null && !ReasoningCapabilityResolver.Levels.Contains(request.Effort))
            throw new AgentInstallationException("Select a valid reasoning effort.");
        var model = request.Model?.Trim() ?? "";
        var profiles = await db.LlmProviderProfiles.AsNoTracking().Where(x => x.IsEnabled)
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (request.ChangeModel)
        {
            if (!profiles.TryGetValue(request.ProviderId, out var provider))
                throw new AgentInstallationException("Select an enabled LLM provider.");
            if (request.ChangeEffort && request.Effort != null && !Supports(provider, model, request.Effort))
                throw new AgentInstallationException("Select a supported reasoning effort.");
            if (!string.Equals(model, provider.DefaultChatModel, StringComparison.Ordinal))
            {
                if (modelCatalog is null)
                    throw new AgentInstallationException("The provider model catalog is unavailable.");
                IReadOnlyList<ModelDescriptor> models;
                try { models = await modelCatalog.ListModelsAsync(provider.Id, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new AgentInstallationException($"Could not load the provider model catalog: {ex.Message}");
                }
                if (!models.Any(x => x.Id == model))
                    throw new AgentInstallationException("Select a model supported by the provider.");
            }
        }

        var definitions = await db.AgentDefinitions.Include(x => x.Configuration).Include(x => x.PackageVersion)
            .Include(x => x.Installations).ThenInclude(x => x.Configuration)
            .Include(x => x.Installations).ThenInclude(x => x.RuntimeInstances)
            .Include(x => x.Installations).ThenInclude(x => x.Schedule)
            .Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
        if (definitions.Count != ids.Length)
            throw new AgentInstallationException("One or more selected agents no longer exist. Reload the list.");
        // Validate every selection before mutating entities; persist the entire batch in one save.
        foreach (var definition in definitions)
        {
            if (definition.Configuration is null || MigrationFields(definition).Count == 0)
                throw new AgentInstallationException($"{definition.AgentId} does not have configurable providers and models.");
            if (definition.Configuration.Revision != request.Agents.Single(x => x.DefinitionId == definition.Id).ExpectedRevision)
                throw new AgentConfigurationConflictException(definition.Configuration.Revision);
        }

        var skipped = new List<string>();
        if (!request.ChangeModel && request.Effort != null)
        {
            foreach (var definition in definitions.ToArray())
            {
                var candidate = Candidate(definition);
                if (candidate.ProviderId is Guid id && profiles.TryGetValue(id, out var profile) &&
                    Supports(profile, candidate.Model ?? "", request.Effort)) continue;
                skipped.Add(candidate.Name);
                definitions.Remove(definition);
            }
            if (definitions.Count == 0) return new(0, 0, skipped.ToArray());
        }

        var refreshes = new List<(Guid Id, IReadOnlyList<string> Keys)>();
        var instanceCount = 0;
        foreach (var definition in definitions)
        {
            var configuration = definition.Configuration!;
            var fields = request.ChangeModel ? MigrationFields(definition) : [];
            var previousDefaults = Deserialize(configuration.SettingsJson);
            var nextDefaults = Merge(previousDefaults, null);
            foreach (var field in fields)
                nextDefaults[field.Key] = JsonSerializer.SerializeToElement(
                    field.Type == AgentConfigurationFieldTypes.LlmProvider ? request.ProviderId.ToString("D") : model);
            var keys = fields.Select(x => x.Key).ToList();
            if (request.ChangeEffort)
            {
                if (request.Effort == null) nextDefaults.Remove(ReasoningCapabilityResolver.Key);
                else nextDefaults[ReasoningCapabilityResolver.Key] = JsonSerializer.SerializeToElement(request.Effort);
                if (request.IncludeInstances || ReasoningCapabilityResolver.Read(previousDefaults) != request.Effort)
                    keys.Add(ReasoningCapabilityResolver.Key);
            }
            foreach (var installation in definition.Installations)
            {
                var overrides = Deserialize(installation.Configuration?.SettingsJson);
                var previous = Merge(previousDefaults, overrides);
                foreach (var key in keys)
                {
                    if (request.IncludeInstances) overrides.Remove(key);
                    else overrides[key] = previous.TryGetValue(key, out var value)
                        ? value : JsonSerializer.SerializeToElement<string?>(null);
                }
                if (!SettingsEqual(overrides, Deserialize(installation.Configuration?.SettingsJson)))
                {
                    installation.Configuration ??= new AgentInstallationConfiguration
                    {
                        Id = Guid.NewGuid(), AgentInstallationId = installation.Id,
                        SchemaVersion = configuration.SchemaVersion, CreatedAt = DateTimeOffset.UtcNow, Revision = 0
                    };
                    installation.Configuration.SettingsJson = Serialize(overrides);
                    installation.Configuration.Revision++;
                    installation.Configuration.UpdatedAt = DateTimeOffset.UtcNow;
                }
                var next = Merge(nextDefaults, overrides);
                if (!SettingsEqual(previous, next))
                {
                    MarkConfigurationChanged(installation);
                    if (HasActiveRuntime(installation)) refreshes.Add((installation.Id, ChangedKeys(previous, next)));
                }
                if (request.IncludeInstances) instanceCount++;
            }
            if (!SettingsEqual(previousDefaults, nextDefaults))
            {
                configuration.SettingsJson = Serialize(nextDefaults);
                configuration.Revision++;
                configuration.UpdatedAt = DateTimeOffset.UtcNow;
                definition.UpdatedAt = configuration.UpdatedAt;
            }
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new AgentInstallationException("Agent configuration changed during migration. Reload the list and try again.");
        }
        await auditWriter.WriteAsync("agent-definitions.providers-migrated", nameof(LlmProviderProfile), request.ChangeModel ? request.ProviderId : null,
            $"Migrated {definitions.Count} agent defaults and {instanceCount} instances. " +
            $"Model {(request.ChangeModel ? model : "unchanged")}, effort {(request.ChangeEffort ? request.Effort ?? "automatic" : "unchanged")}.",
            cancellationToken: cancellationToken);
        foreach (var refresh in refreshes)
            await QueueRefreshAsync(refresh.Id, refresh.Keys, cancellationToken);
        return new(definitions.Count, instanceCount, skipped.Count == 0 ? null : skipped.ToArray());

        static bool Supports(LlmProviderProfile profile, string model, string effort) =>
            ReasoningCapabilityResolver.Capability(profile.ProviderType, model, ProviderReasoningSettings.Read(profile))
                ?.Levels.Contains(effort) == true;
    }

    private static IReadOnlyList<AgentConfigurationField> MigrationFields(AgentDefinition definition)
    {
        if (definition.PackageVersion is null) return [];
        var fields = AgentConfigurationRules.ToFields(AgentConfigurationRules.DeserializeManifest(definition.PackageVersion.ManifestJson));
        return fields.Any(x => x.Type == AgentConfigurationFieldTypes.LlmProvider) &&
               fields.Any(x => x.Type == AgentConfigurationFieldTypes.LlmModel)
            ? fields.Where(x => x.Type is AgentConfigurationFieldTypes.LlmProvider or AgentConfigurationFieldTypes.LlmModel).ToArray()
            : [];
    }
}
