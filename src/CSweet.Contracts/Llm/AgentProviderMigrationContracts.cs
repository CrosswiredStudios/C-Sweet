namespace CSweet.Contracts.Llm;

public sealed record AgentProviderMigrationCandidate(Guid DefinitionId, string AgentId, string Name, long Revision, int InstanceCount,
    Guid? ProviderId = null, string? Model = null, string? Effort = null);
public sealed record AgentProviderMigrationSelection(Guid DefinitionId, long ExpectedRevision);
public sealed record MigrateAgentProvidersRequest(Guid ProviderId, string Model,
    IReadOnlyList<AgentProviderMigrationSelection> Agents, bool IncludeInstances, bool ChangeModel = true,
    bool ChangeEffort = false, string? Effort = null);
public sealed record MigrateAgentProvidersResponse(int AgentCount, int InstanceCount, string[]? SkippedAgents = null);
