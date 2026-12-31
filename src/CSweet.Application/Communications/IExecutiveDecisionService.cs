using CSweet.Contracts.Communications;

namespace CSweet.Application.Communications;

public sealed record CreateExecutiveDecisionOption(string Id, string Label, string? Description, string? Impact = null);

public sealed record CreateExecutiveDecisionCommand(
    Guid OrganizationId,
    Guid ConversationId,
    Guid? ChatTurnId,
    Guid? ConversationMessageId,
    Guid RequestingInstallationId,
    string Prompt,
    IReadOnlyList<CreateExecutiveDecisionOption> Options,
    string RecommendedOptionId,
    string IdempotencyKey)
{
    public AgentConfigurationChoice? ConfigurationChange { get; init; }
    public Guid? WorkstreamDecisionId { get; init; }
    public TaskMergeChoice? TaskMerge { get; init; }
    public IncidentDecisionChoice? Incident { get; init; }
}
public sealed record IncidentDecisionChoice(Guid IncidentId, long ReportRevision);

public sealed record TaskMergeChoice(Guid ReviewId, long Revision);

/// <summary>A user-confirmed change to a preset field on the requesting employee.</summary>
public sealed record AgentConfigurationChoice(string Key, string CurrentValue, string ProposedValue);

public interface IExecutiveDecisionService
{
    Task<IReadOnlyList<PendingAgentQuestionResponse>> ListPendingForUserAsync(Guid organizationId,
        Guid actorOrganizationUserId, CancellationToken cancellationToken = default);
    Task<ExecutiveDecisionCardResponse> CreateAsync(CreateExecutiveDecisionCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, ExecutiveDecisionCardResponse>> ListForMessagesAsync(Guid organizationId, Guid conversationId,
        CancellationToken cancellationToken = default, Guid? viewerId = null);
    Task<AnswerExecutiveDecisionResponse> AnswerAsync(Guid organizationId, Guid conversationId, Guid decisionId,
        Guid actorOrganizationUserId, AnswerExecutiveDecisionRequest request, CancellationToken cancellationToken = default);
    Task CancelPendingForTurnAsync(Guid chatTurnId, CancellationToken cancellationToken = default);
}
