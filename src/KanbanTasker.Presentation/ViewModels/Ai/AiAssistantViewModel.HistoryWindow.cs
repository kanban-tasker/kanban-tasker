using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private long _historyAuthorityGeneration;
    private long _conversationAuthorityGeneration;
    private long _conversationWindowGeneration;
    private bool _historyAuthorityDenied;
    private long? _conversationVisibleId;
    private long? _messageVisibleId;
    private readonly HashSet<long> _conversationVisibleIds = [];
    private readonly HashSet<long> _messageVisibleIds = [];
    private IReadOnlyList<AiConversationMessageDto> _acknowledgedExchangeMessages = [];

    public event Action? ConversationWindowChanging;
    public event Action? ConversationWindowChanged;
    public long ConversationWindowGeneration => _conversationWindowGeneration;
    public long MessageWindowGeneration => _historyGeneration;
    public long? VisibleConversationId => _conversationVisibleId;
    public long? VisibleMessageId => _messageVisibleId;
    public bool OwnsConversationWindow(long generation) => generation == _conversationWindowGeneration
        && !_historyAuthorityDenied && _conversationPageOwner is { } owner && IsRequestOwnerCurrent(owner);
    public bool OwnsMessageWindow(long generation) => !_historyAuthorityDenied && IsHistoryOwnerCurrent(generation);
    private string _retainedConversationCount = string.Empty;
    public string ConversationWindowStatus => ConversationPages.TotalCount is { } total
        ? $"{Conversations.Count:N0} retained of {total:N0} chats"
        : !ConversationPages.IsAccessDenied && _conversationPageOwner is { } owner
            && IsConversationPageOwner(owner) && IsRequestOwnerCurrent(owner)
            ? _retainedConversationCount : string.Empty;
    public string MessageWindowStatus => MessagePages.TotalCount is { } total
        ? $"{MessagePages.Items.Count:N0} retained of {total:N0} messages" : string.Empty;

    public void ObserveConversationViewport(long? first, IReadOnlySet<long> visible, long generation)
    {
        if (!OwnsConversationWindow(generation)) return;
        _conversationVisibleId = first;
        _conversationVisibleIds.Clear();
        _conversationVisibleIds.UnionWith(visible.Intersect(Conversations.Select(item => item.Id)));
    }

    public void ObserveMessageViewport(long? first, IReadOnlySet<long> visible, long generation)
    {
        if (!OwnsMessageWindow(generation) || !HasPagedHistory) return;
        _messageVisibleId = first;
        _messageVisibleIds.Clear();
        _messageVisibleIds.UnionWith(visible.Intersect(MessagePages.Items.Select(item => item.Id)));
    }

    private AiHistoryBookmark CaptureConversationBookmark() => new(_conversationVisibleId, _conversationVisibleIds.ToHashSet());
    private AiHistoryBookmark CaptureMessageBookmark() => new(_messageVisibleId, _messageVisibleIds.ToHashSet());

    private async Task ConfirmConversationAuthorityAsync(KoraRequestOwner owner, CancellationToken token)
    {
        if (_conversationStore is not IClientPagedAiConversationStore paged)
            throw new InvalidOperationException("Cloud Kora requires canonical history.");
        VerifyRequestOwner(owner);
        var page = await paged.ListPageAsync(new() { PageSize = 50 }, token, owner.Account, WorkspaceDataMode.Cloud);
        VerifyRequestOwner(owner);
        if (page.Items.Count > 50 || page.TotalCount is null || page.TotalCount < page.Items.Count
            || string.IsNullOrWhiteSpace(page.CollectionVersion))
            throw new InvalidOperationException("Kora history authority was not confirmed.");
    }

    private void ObserveHistoryAuthority(bool denied)
    {
        if (!denied || _historyAuthorityDenied) return;
        _historyAuthorityDenied = true;
        _retainedConversationCount = string.Empty;
        _historyAuthorityGeneration++;
        _historyGeneration++;
        _historyOwner = null;
        _historyConversationId = null;
        ConversationPages.RetireAuthority();
        MessagePages.RetireAuthority();
        Messages.Clear();
        SelectedConversation = null;
        _conversationOwners.Clear();
        _acknowledgedExchangeMessages = [];
        _conversationVisibleIds.Clear();
        _messageVisibleIds.Clear();
        _conversationVisibleId = _messageVisibleId = null;
        ClearPendingActions();
        RefreshInputCommands();
    }

    private void ConfigureMessageWindow(long conversationId, IClientAiHistoryReader history, KoraRequestOwner owner, long generation)
    {
        var authority = _historyAuthorityGeneration;
        MessagePages.Reset((read, token) => history.GetMessagesPageAsync(conversationId,
            new() { PageSize = 50, Cursor = read.Cursor }, token, owner.Account, read.AnchorId, read.BeforeId),
            () => authority == _historyAuthorityGeneration && IsHistoryOwnerCurrent(generation), CaptureMessageBookmark,
            async token =>
            {
                var summary = await history.GetSummaryAsync(conversationId, token, owner.Account);
                if (summary.Id != conversationId || summary.WorkspaceId != _historyWorkspaceId)
                    throw new InvalidOperationException("Kora history authority was not confirmed.");
            });
    }

    private void RememberExchangeMessages(AiConversationExchangeResultDto result, KoraRequestOwner owner)
    {
        _acknowledgedExchangeMessages = [result.UserMessage, result.AssistantMessage];
        if (_historyConversationId != result.Conversation.Id && _conversationStore is IClientAiHistoryReader history)
        {
            ClearHistoryPages();
            _acknowledgedExchangeMessages = [result.UserMessage, result.AssistantMessage];
            _historyOwner = owner;
            _historyWorkspaceId = owner.WorkspaceId;
            _historyConversationId = result.Conversation.Id;
            ConfigureMessageWindow(result.Conversation.Id, history, owner, _historyGeneration);
        }
        MessagePages.InvalidateAfterWrite();
        PublishHistoryMessages(preserveScroll: true);
        RegisterConversationPageOwner(owner);
    }
}
