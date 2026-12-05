using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CSweet.Contracts.WorkManagement;
using Microsoft.AspNetCore.Components;

namespace CSweet.UI.Components.WorkBoards;

/// <summary>
/// Displays the authorized ticket discussion and keeps local drafts while its parent updates the thread.
/// </summary>
public partial class WorkItemComments
{
    private const string AgentAuthorKind = "AgentInstallation";

    [Inject] public HttpClient Http { get; set; } = default!;

    [Parameter, EditorRequired] public Guid OrganizationId { get; set; }
    [Parameter, EditorRequired] public Guid BoardId { get; set; }
    [Parameter, EditorRequired] public Guid ItemId { get; set; }
    /// <summary>Renders tighter spacing for the ticket drawer rather than the dialog.</summary>
    [Parameter] public bool Compact { get; set; }

    [Parameter] public WorkItemCollaborationResponse? Collaboration { get; set; }
    [Parameter] public EventCallback OnChanged { get; set; }

    private readonly List<WorkItemCommentResponse> _comments = [];
    [Parameter] public long UpdateVersion { get; set; }
    private (Guid Organization, Guid Board, Guid Item, long Version)? _loaded;
    private int _request;
    private WorkItemCollaborationResponse? _displayed;
    private long _editingRevision;
    private Guid? _currentOrganizationUserId;
    private string _draft = string.Empty;
    private string _editDraft = string.Empty;
    private Guid? _editingId;
    private Guid? _deleteConfirmId;
    private WorkItemCommentResponse? _replyTo;
    private string _notice = string.Empty;
    private string? _error;
    private bool _busy;
    private bool _saving;
    private bool _canComment;

    private string ComposerFieldId => $"comment-composer-{ItemId:N}";

    private string ItemPath =>
        $"api/organizations/{OrganizationId:D}/work/boards/{BoardId:D}/items/{ItemId:D}";

    private string CommentsPath => $"{ItemPath}/comments";

    private static string EditFieldId(Guid commentId) => $"comment-edit-{commentId:N}";

    protected override async Task OnParametersSetAsync()
    {
        if (Collaboration is not null)
        {
            if (!ReferenceEquals(Collaboration, _displayed)) Show(Collaboration);
            return;
        }
        var key = (OrganizationId, BoardId, ItemId, UpdateVersion);
        if (_loaded == key) return;
        _loaded = key;
        await ReadThreadAsync();
    }

    private Task ReloadThreadAsync() => OnChanged.HasDelegate ? OnChanged.InvokeAsync() : ReadThreadAsync();

    private async Task ReadThreadAsync()
    {
        var request = ++_request;
        try
        {
            var payload = await Http.GetFromJsonAsync<WorkItemCollaborationResponse>($"{ItemPath}/collaboration");
            if (request != _request) return;
            _error = null;
            Show(payload);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            if (request != _request) return;
            Show(null);
            _error = ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden }
                ? L["WorkItemComments.YouDoNotHaveAccess"] : L["WorkItemDetailsContent.ActivityIsUnavailableOrYour"];
        }
    }

    private void Show(WorkItemCollaborationResponse? payload)
    {
        if (_deleteConfirmId is { } id &&
            _displayed?.Comments.FirstOrDefault(x => x.Id == id)?.Revision != payload?.Comments.FirstOrDefault(x => x.Id == id)?.Revision)
            _deleteConfirmId = null;
        _displayed = payload;
        _comments.Clear();
        _canComment = payload?.CanComment == true;
        _currentOrganizationUserId = payload?.CurrentOrganizationUserId;
        if (payload is null) return;
        _comments.AddRange(payload.Comments.OrderByDescending(x => x.CreatedAt));
        if (_replyTo is not null && !_comments.Any(x => x.Id == _replyTo.Id && x.Revision == _replyTo.Revision))
        {
            _replyTo = null;
            _notice = "The question changed. Select its current version before replying.";
        }
    }

    private void BeginEdit(WorkItemCommentResponse comment)
    {
        _deleteConfirmId = null;
        _editingId = comment.Id;
        _editingRevision = comment.Revision;
        _editDraft = comment.Body;
        _error = null;
    }

    private void CancelEdit()
    {
        _editingId = null;
        _editDraft = string.Empty;
    }

    private async Task AddAsync()
    {
        if (_saving || string.IsNullOrWhiteSpace(_draft)) return;
        _saving = true;
        _notice = string.Empty;
        _error = null;
        try
        {
            var response = await Http.PostAsJsonAsync(
                CommentsPath,
                new AddWorkItemCommentRequest(_draft.Trim(), Guid.NewGuid().ToString("N"))
                { ReplyToCommentId = _replyTo?.Id, ReplyToCommentRevision = _replyTo?.Revision });
            if (!await EnsureAcceptedAsync(response)) return;
            _draft = string.Empty;
            _replyTo = null;
            _notice = L["WorkItemComments.CommentPosted"];
            await ReloadThreadAsync();
        }
        catch (HttpRequestException exception)
        {
            _error = exception.Message;
        }
        finally
        {
            _saving = false;
        }
    }

    private async Task SaveEditAsync()
    {
        if (_busy || _editingId is not { } commentId || string.IsNullOrWhiteSpace(_editDraft)) return;
        var comment = _comments.FirstOrDefault(x => x.Id == commentId);
        if (comment is null) return;
        _busy = true;
        _notice = string.Empty;
        _error = null;
        try
        {
            var response = await Http.PutAsJsonAsync(
                $"{CommentsPath}/{commentId:D}",
                new UpdateWorkItemCommentRequest(
                    _editDraft.Trim(), _editingRevision, Guid.NewGuid().ToString("N")));
            if (!await EnsureAcceptedAsync(response)) return;
            _editingId = null;
            _editDraft = string.Empty;
            _notice = L["WorkItemComments.CommentUpdated"];
            await ReloadThreadAsync();
        }
        catch (HttpRequestException exception)
        {
            _error = exception.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ConfirmDeleteAsync(WorkItemCommentResponse comment)
    {
        if (_busy) return;
        _busy = true;
        _notice = string.Empty;
        _error = null;
        try
        {
            var response = await Http.PostAsJsonAsync(
                $"{CommentsPath}/{comment.Id:D}/delete",
                new DeleteWorkItemCommentRequest(comment.Revision, Guid.NewGuid().ToString("N")));
            if (!await EnsureAcceptedAsync(response)) return;
            _deleteConfirmId = null;
            _notice = L["WorkItemComments.CommentDeleted"];
            await ReloadThreadAsync();
        }
        catch (HttpRequestException exception)
        {
            _error = exception.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task<bool> EnsureAcceptedAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return true;
        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
            await ReloadThreadAsync();
        _error = response.StatusCode switch
        {
            HttpStatusCode.Forbidden => "Only the comment author can change this comment.",
            HttpStatusCode.Conflict =>
                "This comment changed. Reopen the edit to use its latest version.",
            HttpStatusCode.NotFound => "The comment no longer exists on this ticket.",
            _ => await ReadFailureAsync(response)
        };
        return false;
    }

    private static async Task<string> ReadFailureAsync(HttpResponseMessage response)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync();
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String)
                {
                    return message.GetString() ?? body;
                }
                return body;
            }
        }
        catch (JsonException)
        {
            // Fall through to the status-code message when the body is not JSON.
        }
        return $"The comment request failed ({(int)response.StatusCode}).";
    }

    private bool IsMine(WorkItemCommentResponse comment) =>
        _currentOrganizationUserId.HasValue &&
        comment.AuthorKind != AgentAuthorKind &&
        comment.AuthorSubjectId == _currentOrganizationUserId.Value;

    private string Initials(string displayName)
    {
        var parts = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant()
        };
    }

    private static string RelativeTime(DateTimeOffset value)
    {
        var age = DateTimeOffset.UtcNow - value;
        return age.TotalMinutes < 1 ? "Just now" :
            age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago" :
            age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago" :
            $"{(int)age.TotalDays}d ago";
    }
}
