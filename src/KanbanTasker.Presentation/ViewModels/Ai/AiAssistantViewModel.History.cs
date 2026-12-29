using CommunityToolkit.Mvvm.Input;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private KoraRequestOwner? _historyOwner;
    private int? _historyWorkspaceId;
    private long? _historyConversationId;
    private long _historyGeneration;

    public AiHistoryWindowCollection<AiConversationMessageDto> MessagePages { get; } = new(item => item.Id);
    public IAsyncRelayCommand LoadOlderMessagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshMessagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadNewerMessagesCommand { get; private set; } = null!;
    public bool HasPagedHistory => _historyConversationId is not null;
    public bool ShowMessageHistoryRecovery => MessagePages.NeedsRefresh && !MessagePages.IsLoading && !IsBusy && !IsConversationLoading;
    public bool ShowConversationHistoryRecovery => ConversationPages.NeedsRefresh && !ConversationPages.IsLoading && !IsBusy && !IsConversationLoading;
    public bool IsReconcilingHistory { get; private set; }
    public event Action? HistoryReconciliationStarting;
    public event Action? HistoryReconciliationCompleted;

    private void InitializeHistoryPaging()
    {
        LoadOlderMessagesCommand = new AsyncRelayCommand(LoadOlderMessagesAsync,
            () => !IsBusy && !IsConversationLoading && MessagePages.CanLoadMore);
        RefreshMessagesCommand = new AsyncRelayCommand(RefreshMessagesAsync,
            () => !IsBusy && !IsConversationLoading && !MessagePages.IsLoading);
        LoadNewerMessagesCommand = new AsyncRelayCommand(LoadNewerMessagesAsync,
            () => !IsBusy && !IsConversationLoading && MessagePages.CanLoadPrevious);
        MessagePages.PropertyChanged += (_, _) => NotifyHistoryCommands();
        ConversationPages.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShowConversationHistoryRecovery));
        MessagePages.PropertyChanged += (_, _) => ObserveHistoryAuthority(MessagePages.IsAccessDenied);
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(IsBusy) or nameof(IsConversationLoading)) NotifyHistoryCommands();
        };
    }

    private void NotifyHistoryCommands()
    {
        LoadOlderMessagesCommand.NotifyCanExecuteChanged();
        RefreshMessagesCommand.NotifyCanExecuteChanged();
        LoadNewerMessagesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasPagedHistory));
        OnPropertyChanged(nameof(HasMessagesOrHistory));
        OnPropertyChanged(nameof(HasNoMessages));
        OnPropertyChanged(nameof(MessageWindowStatus));
        OnPropertyChanged(nameof(ShowMessageHistoryRecovery));
        OnPropertyChanged(nameof(ShowConversationHistoryRecovery));
    }

    private bool IsHistoryOwnerCurrent(long generation) => generation == _historyGeneration
        && _historyOwner is { } owner && IsRequestOwnerCurrent(owner)
        && _historyWorkspaceId == _workspaceSelectionService.CurrentWorkspaceId;

    private void ClearHistoryPages()
    {
        ShowInteractionNotice(string.Empty);
        _historyGeneration++;
        _historyOwner = null;
        _historyWorkspaceId = null;
        _historyConversationId = null;
        _acknowledgedExchangeMessages = [];
        _messageVisibleId = null;
        _messageVisibleIds.Clear();
        MessagePages.Clear();
        NotifyHistoryCommands();
    }

    public void CancelHistoryRead() => ClearHistoryPages();

    private async Task SelectPagedConversationAsync(long conversationId, IClientAiHistoryReader history, KoraRequestOwner owner)
    {
        ClearHistoryPages();
        var generation = _historyGeneration;
        _historyOwner = owner;
        _historyWorkspaceId = _workspaceSelectionService.CurrentWorkspaceId;
        _historyConversationId = conversationId;
        ConfigureMessageWindow(conversationId, history, owner, generation);
        AiConversationSummaryDto summary;
        try
        {
            summary = await history.GetSummaryAsync(conversationId, CancellationToken.None, owner.Account);
        }
        catch
        {
            if (generation == _historyGeneration) ClearHistoryPages();
            throw;
        }
        if (!IsHistoryOwnerCurrent(generation)) return;
        CommitRequest(owner, () =>
        {
            _conversationOwners[summary] = owner;
            SelectedConversation = summary;
            Messages.Clear();
            ClearPendingActions();
        });
        RegisterConversationPageOwner(owner);
        await MessagePages.LoadMoreAsync();
        if (!IsHistoryOwnerCurrent(generation)) return;
        PublishHistoryMessages(preserveScroll: false);
        CommitRequest(owner, () =>
        {
            RequestScrollToBottom(disableAnimation: true);
            ResetQuoteForNextPrompt();
            Status = MessagePages.HasError ? "Conversation history could not be loaded. Retry when ready." : "Conversation loaded.";
        });
    }

    private async Task LoadOlderMessagesAsync()
    {
        if (!IsHistoryOwnerCurrent(_historyGeneration)) return;
        await MessagePages.LoadMoreAsync();
        PublishHistoryMessages(preserveScroll: true);
    }

    private async Task RefreshMessagesAsync()
    {
        if (!IsHistoryOwnerCurrent(_historyGeneration)) return;
        await MessagePages.RefreshAsync();
        PublishHistoryMessages(preserveScroll: true);
    }

    private async Task LoadNewerMessagesAsync()
    {
        if (!IsHistoryOwnerCurrent(_historyGeneration)) return;
        await MessagePages.LoadPreviousAsync();
        PublishHistoryMessages(preserveScroll: true);
    }

    private void PublishHistoryMessages(bool preserveScroll)
    {
        var generation = _historyGeneration;
        if (!IsHistoryOwnerCurrent(generation) || _historyOwner is not { } owner || MessagePages.HasError) return;
        CommitRequest(owner, () =>
        {
            if (!IsHistoryOwnerCurrent(generation)) return;
            IsReconcilingHistory = true;
            if (preserveScroll) HistoryReconciliationStarting?.Invoke();
            try { ReconcileHistoryRows(generation); }
            finally
            {
                IsReconcilingHistory = false;
                if (preserveScroll) HistoryReconciliationCompleted?.Invoke();
            }
        });
    }

    private void ReconcileHistoryRows(long generation)
    {
        var rows = MessagePages.Items.Reverse().ToList();
        var represented = rows.Select(item => item.Id).ToHashSet();
        rows.AddRange(_acknowledgedExchangeMessages.Where(item => !represented.Contains(item.Id)));
        for (var index = 0; index < rows.Count; index++)
        {
            if (!IsHistoryOwnerCurrent(generation)) return;
            var message = rows[index];
            var item = Messages.FirstOrDefault(existing => existing.ConversationMessageId == message.Id);
            if (item is null) Messages.Insert(index, new AiChatMessageItem(message));
            else
            {
                item.Apply(message);
                var previous = Messages.IndexOf(item);
                if (previous != index) Messages.Move(previous, index);
            }
        }
        while (Messages.Count > rows.Count) Messages.RemoveAt(Messages.Count - 1);
    }

    private async Task<IReadOnlyList<AiChatMessage>> ReadQuoteHistoryAsync(
        IReadOnlyList<AiChatMessage> legacyMessages, CancellationToken cancellationToken, KoraRequestOwner owner)
    {
        if (!owner.Cloud || SelectedConversation is not { } conversation || _conversationStore is not IClientAiHistoryReader history)
            return legacyMessages;

        var context = await history.GetContextAsync(conversation.Id, cancellationToken, owner.Account);
        VerifyRequestOwner(owner);
        if (context.Conversation.Id != conversation.Id || context.Conversation.WorkspaceId != _workspaceSelectionService.CurrentWorkspaceId)
            throw new OperationCanceledException("The conversation changed while preparing its context.");

        // The server's existing history policy, not the number of displayed pages, determines model context.
        return context.Messages.Select(message => new AiChatMessage(message.Role, message.Content)).ToArray();
    }
}
