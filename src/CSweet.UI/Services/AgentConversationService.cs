using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.Communications;
using CSweet.Contracts.Core;
using CSweet.Contracts.GenAi;

namespace CSweet.UI.Services;

/// <summary>Creates isolated conversations for module panels. Construction never opens a chat.</summary>
public sealed class AgentConversationService(HttpClient http, IChatTurnApiClient turns)
{
    public AgentConversation Create(Guid organizationId, Guid memberId, Guid recipient) =>
        new(http, turns, organizationId, memberId, recipient);
}

/// <summary>One human/agent pair in one workspace. The Communications hub owns durable state.</summary>
public sealed class AgentConversation
{
    public const int MaximumMessageLength = 32768;
    private readonly HttpClient _http;
    private readonly IChatTurnApiClient _turns;
    private readonly Guid _organization, _member, _recipient;
    private readonly string _chats;
    private SendCommunicationMessageRequest? _pending;
    private bool _sending;

    internal AgentConversation(HttpClient http, IChatTurnApiClient turns, Guid organization, Guid member, Guid recipient)
    {
        (_http, _turns, _organization, _member, _recipient) = (http, turns, organization, member, recipient);
        _chats = $"api/organizations/{organization}/communications/hub/chats";
    }

    public Guid? ChatId { get; private set; }
    public ChatTurnResponse? Turn { get; private set; }
    public bool HasUnconfirmedMessage => _pending != null;
    public bool AwaitingReply => Turn != null && Turn.Status is not ("Completed" or "CompletedWithWarnings" or "Failed" or "Cancelled");

    public async Task<Guid> OpenAsync(CancellationToken ct)
    {
        if (ChatId is Guid id) return id;
        if (_organization == Guid.Empty || _member == Guid.Empty || _recipient == Guid.Empty || _recipient == _member)
            throw new InvalidOperationException("Missing direct conversation participants.");

        using var response = await _http.PostAsJsonAsync(_chats,
            new CreateCommunicationChatRequest(null, null, true, true, [_recipient]), ct);
        response.EnsureSuccessStatusCode();
        var chat = await response.Content.ReadFromJsonAsync<CommunicationChatResponse>(ct);
        ct.ThrowIfCancellationRequested();
        if (chat is not { IsPrivate: true, IsDirect: true, Participants.Count: 2 } || chat.Id == Guid.Empty ||
            !chat.Participants.Any(p => p.OrganizationUserId == _member && p.EmployeeType == "Human") ||
            !chat.Participants.Any(p => p.OrganizationUserId == _recipient && p.EmployeeType == "Agent"))
            throw new InvalidOperationException("Unexpected direct conversation participants.");
        ChatId = chat.Id;
        return chat.Id;
    }

    public async Task<IReadOnlyList<CommunicationHubMessageResponse>> ReadRecentAsync(int count, CancellationToken ct)
    {
        if (ChatId is not Guid id || count <= 0) return [];
        var messages = await _http.GetFromJsonAsync<CommunicationHubMessageResponse[]>($"{_chats}/{id}/messages", ct);
        return (messages ?? []).Where(m => m.ChatId == id &&
                (m.SenderOrganizationUserId == _member || m.SenderOrganizationUserId == _recipient))
            .OrderByDescending(m => m.Sequence).Take(count).ToArray();
    }

    public async Task SendAsync(string content, IReadOnlyList<Guid> attachments, CancellationToken ct)
    {
        if (_sending || AwaitingReply) throw new InvalidOperationException("A message is already in progress.");
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaximumMessageLength ||
            attachments.Count > MediaAttachmentPolicy.MaximumCount || attachments.Contains(Guid.Empty) ||
            attachments.Distinct().Count() != attachments.Count)
            throw new ArgumentException("Invalid message or attachments.");

        _sending = true;
        try
        {
            var id = await OpenAsync(ct);
            ct.ThrowIfCancellationRequested();
            // Only an identical, unconfirmed request can reuse the operation key.
            if (_pending?.Content != content || !_pending.AttachmentMediaAssetIds!.SequenceEqual(attachments))
                _pending = new(content, Guid.NewGuid().ToString("N"), null, attachments.ToArray());
            using var response = await _http.PostAsJsonAsync($"{_chats}/{id}/messages", _pending, ct);
            response.EnsureSuccessStatusCode();
            var sent = await response.Content.ReadFromJsonAsync<CommunicationMessageSendResponse>(ct);
            if (sent?.Message is not { } message || message.ChatId != id || message.SenderOrganizationUserId != _member ||
                message.Id == Guid.Empty || (sent.Turn != null && !Matches(sent.Turn, message.Id, message.ChatTurnId)))
                throw new InvalidOperationException("Unexpected message confirmation.");
            Turn = sent.Turn;
            _pending = null;
        }
        finally { _sending = false; }
    }

    private bool Matches(ChatTurnResponse turn, Guid message, Guid? turnId) =>
        turn.Id != Guid.Empty && turn.Id == turnId && turn.UserMessageId == message &&
        turn.OrganizationId == _organization && turn.ConversationId == ChatId &&
        turn.TargetAgentOrganizationUserId == _recipient;

    public async Task ObserveAsync(Func<string, Task> preview, CancellationToken ct)
    {
        if (!AwaitingReply || Turn is not { } turn) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await foreach (var trace in _turns.StreamTurnEventsAsync(_organization, turn.ConversationId,
                turn.Id, turn.LastSequence, timeout.Token))
            {
                if (trace.ChatTurnId != turn.Id) continue;
                if (trace.EventType == "chat.text" && trace.Details is { ValueKind: JsonValueKind.Object } details &&
                    details.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.String)
                    await preview(output.GetString()!);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is OperationCanceledException or HttpRequestException or IOException or ApiClientException or JsonException)
        {
            // A lost stream does not imply a failed send. Read the durable turn below.
        }
        await RefreshAsync(ct);
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        if (!AwaitingReply || Turn is not { } turn) return;
        var next = await _turns.GetTurnAsync(_organization, turn.ConversationId, turn.Id, ct);
        if (next == null || !Matches(next, turn.UserMessageId, turn.Id))
            throw new InvalidOperationException("Unexpected conversation turn.");
        Turn = next;
    }
}
