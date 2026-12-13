using CSweet.Contracts.Communications;
using CSweet.Contracts.GenAi;
using CSweet.Contracts.Realtime;
using CSweet.UI.Services;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.Communications;

public partial class ContextualAgentChat
{
    [Inject] private AgentConversationService Conversations { get; set; } = default!;
    [Inject] private IAppRealtimeConnection Realtime { get; set; } = default!;
    [Parameter, EditorRequired] public Guid OrganizationId { get; set; }
    [Parameter, EditorRequired] public Guid MemberId { get; set; }
    [Parameter, EditorRequired] public Guid Recipient { get; set; }
    [Parameter, EditorRequired] public string Name { get; set; } = "";
    [Parameter] public string ContextLabel { get; set; } = "";
    [Parameter] public string Prefix { get; set; } = "";
    [Parameter] public string? AttachmentCommand { get; set; }
    [Parameter] public string? AttachmentNotice { get; set; }
    [Parameter] public bool AllowAttachments { get; set; }
    [Parameter] public int MaxDraftLength { get; set; } = 900;
    [Parameter] public Dictionary<string, string> Suggestions { get; set; } = [];
    [Parameter] public int HistoryLimit { get; set; }
    [Parameter] public RenderFragment<CommunicationHubMessageResponse>? MessageTemplate { get; set; }
    [Parameter] public RenderFragment<string>? CompletedAnswerTools { get; set; }
    [Parameter] public RenderFragment? ComposerTools { get; set; }
    [Parameter] public Func<string, string>? ComposeMessage { get; set; }
    [Parameter] public EventCallback<Guid> HistoryUpdated { get; set; }
    [Parameter] public EventCallback<bool> BusyChanged { get; set; }
    [Parameter] public EventCallback Sent { get; set; }
    [Parameter] public EventCallback Completed { get; set; }

    private AgentConversation _conversation = default!;
    private (Guid, Guid, Guid) _participants;
    private CancellationTokenSource _life = new();
    private readonly List<MediaAssetResponse> _assets = [];
    private IReadOnlyList<CommunicationHubMessageResponse> _messages = [];
    private string _draft = "";
    private string? _lastQuestion, _selection, _preview, _error, _historyError;
    private bool _busy, _uploading, _attach;
    private int _historyVersion;
    private int AttachmentLimit => AttachmentCommand != null ? 1 : AllowAttachments ? MediaAttachmentPolicy.MaximumCount : 0;
    private bool Blocked => _busy || _conversation.AwaitingReply;
    private string Outgoing => Prefix + (ComposeMessage?.Invoke(_draft) ?? _draft.Trim());

    protected override void OnInitialized()
    {
        Realtime.EventReceived += OnEvent;
        Realtime.Reconnected += OnReconnect;
    }

    protected override void OnParametersSet()
    {
        var participants = (OrganizationId, MemberId, Recipient);
        if (_conversation != null && participants == _participants) return;
        if (_conversation != null)
        {
            _life.Cancel();
            _life.Dispose();
            _life = new();
            ClearDraft();
            _messages = [];
            _busy = _uploading = false;
            _lastQuestion = _preview = _error = _historyError = null;
        }
        _participants = participants;
        _conversation = Conversations.Create(OrganizationId, MemberId, Recipient);
    }

    // Module shortcuts only stage work. A send always requires a separate user action.
    public bool Choose(string text, string? label = null)
    {
        if (Blocked || _uploading || (AttachmentCommand != null && _assets.Count != 0)) return false;
        _selection = label;
        _draft = text;
        StateHasChanged();
        return true;
    }

    public bool StageAttachment(Guid chatId, MediaAssetResponse asset, string request)
    {
        if (!AllowAttachments || AttachmentCommand != null || chatId != _conversation.ChatId || Blocked || _uploading)
            return false;
        if (_assets.All(x => x.Id != asset.Id))
        {
            if (_assets.Count >= AttachmentLimit) return false;
            _assets.Add(asset);
        }
        return Choose(request);
    }

    private void ClearSelection() { _selection = null; _draft = ""; }
    private void ClearDraft() { ClearSelection(); _assets.Clear(); _attach = false; }
    private void RemoveAttachment(MediaAssetResponse asset)
    {
        _assets.Remove(asset);
        if (AttachmentCommand != null) ClearDraft();
    }

    private async Task UploadState(ConversationUploadState state)
    {
        if (state.OrganizationId != OrganizationId || state.ConversationId != _conversation.ChatId) return;
        _uploading = state.Pending;
        await BusyChanged.InvokeAsync(_busy || _uploading);
    }

    private void Uploaded(ConversationMediaUploaded item)
    {
        if (item.OrganizationId != OrganizationId || item.ConversationId != _conversation.ChatId ||
            _assets.Count >= AttachmentLimit || _assets.Any(a => a.Id == item.Asset.Id)) return;
        _assets.Add(item.Asset);
        if (AttachmentCommand == null) return;
        _selection = null;
        _draft = AttachmentCommand;
    }

    private Task Attach() => Run(async ct =>
    {
        await _conversation.OpenAsync(ct);
        ct.ThrowIfCancellationRequested();
        _attach = true;
    });

    private Task Open() => Run(async ct =>
    {
        await _conversation.OpenAsync(ct);
        ct.ThrowIfCancellationRequested();
        await RefreshHistory();
    });

    private Task Send()
    {
        if (Blocked || _uploading || string.IsNullOrWhiteSpace(_draft)) return Task.CompletedTask;
        var content = Outgoing;
        if (content.Length > AgentConversation.MaximumMessageLength)
        {
            _error = "Shorten the request or remove some context before sending.";
            return Task.CompletedTask;
        }
        var files = _assets.Select(a => a.Id).ToArray();
        return Run(async ct =>
        {
            await _conversation.SendAsync(content, files, ct);
            ct.ThrowIfCancellationRequested();
            _lastQuestion = _selection ?? _draft;
            ClearDraft();
            await Sent.InvokeAsync();
            ct.ThrowIfCancellationRequested();
            if (_conversation.AwaitingReply) await RefreshHistory();
            ct.ThrowIfCancellationRequested();
            StateHasChanged();
            await Observe(ct);
        });
    }

    private Task CheckResponse() => !_conversation.AwaitingReply ? Task.CompletedTask : Run(async ct =>
    {
        await _conversation.RefreshAsync(ct);
        ct.ThrowIfCancellationRequested();
        await Observe(ct);
    });

    private async Task Observe(CancellationToken ct)
    {
        try
        {
            await _conversation.ObserveAsync(text =>
            {
                ct.ThrowIfCancellationRequested();
                _preview = text;
                return InvokeAsync(StateHasChanged);
            }, ct);
            ct.ThrowIfCancellationRequested();
            switch (_conversation.Turn?.Status)
            {
                case null:
                    _error = "Message delivered. Open the direct conversation for updates.";
                    break;
                case "Failed" or "Cancelled":
                    _error = "The turn did not complete. Check Communications before trying again.";
                    break;
                case "Completed" or "CompletedWithWarnings":
                    await Completed.InvokeAsync();
                    break;
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _preview = null;
                await RefreshHistory();
            }
        }
    }

    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (_busy || _life.IsCancellationRequested) return;
        var ct = _life.Token;
        _busy = true;
        _error = null;
        try
        {
            await BusyChanged.InvokeAsync(true);
            ct.ThrowIfCancellationRequested();
            await action(ct);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            _error = _conversation.ChatId == null ? "Could not verify this private conversation. Check the selected employee and try again."
                : _conversation.HasUnconfirmedMessage ? "Could not confirm delivery. Check your direct conversation or retry the same message."
                : "Could not refresh the response. Open the direct conversation for updates.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _busy = false;
                await BusyChanged.InvokeAsync(_uploading);
            }
        }
    }

    private void OnEvent(AppRealtimeEventEnvelope e)
    {
        if (e.OrganizationId != OrganizationId || _conversation.ChatId is not Guid chatId) return;
        if (e.Subject == CommunicationEvents.Subject(OrganizationId, chatId) ||
            (AllowAttachments && (e.EventType is AppRealtimeEvents.NotificationCreated or AppRealtimeEvents.NotificationUpdated ||
                e.EventType.Contains("media.", StringComparison.Ordinal))))
            OnReconnect();
    }

    private void OnReconnect()
    {
        if (_life.IsCancellationRequested || _conversation.ChatId == null) return;
        _ = InvokeAsync(async () =>
        {
            if (!_busy && _conversation.AwaitingReply) await CheckResponse();
            else await RefreshHistory();
            if (!_life.IsCancellationRequested) StateHasChanged();
        });
    }

    private async Task RefreshHistory()
    {
        if (HistoryLimit <= 0 || _conversation.ChatId is not Guid id || _life.IsCancellationRequested) return;
        var ct = _life.Token;
        var version = ++_historyVersion;
        try
        {
            var messages = await _conversation.ReadRecentAsync(HistoryLimit, ct);
            if (ct.IsCancellationRequested || version != _historyVersion) return;
            _messages = messages;
            _historyError = null;
            await HistoryUpdated.InvokeAsync(id);
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested && version == _historyVersion)
            {
                _messages = [];
                _historyError = "Unable to refresh the conversation. Try Refresh or open the direct conversation.";
            }
        }
    }

    public void Dispose()
    {
        Realtime.EventReceived -= OnEvent;
        Realtime.Reconnected -= OnReconnect;
        _life.Cancel();
        _life.Dispose();
    }
}
