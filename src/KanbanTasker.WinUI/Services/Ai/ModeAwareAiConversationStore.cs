using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Models;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed class ModeAwareAiConversationStore(
    LocalAiConversationStore local,
    RemoteAiConversationStore remote,
    IWorkspaceDataModeService dataMode) : IClientAiConversationStore, IClientPagedAiConversationStore, IClientAiHistoryReader, IClientAiExchangeStore
{
    private IClientAiConversationStore Current => dataMode.IsCloudMode ? remote : local;

    public bool ShowsCreditMetadata => Current.ShowsCreditMetadata;

    public Task<bool> SupportsExchangesAsync(CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        RequireRemoteExchanges(account).SupportsExchangesAsync(cancellationToken, account);

    public Task<AiConversationExchangeResultDto> SendExchangeAsync(long conversationId,
        SendAiConversationMessageRequestDto request, CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        RequireRemoteExchanges(account).SendExchangeAsync(conversationId, request, cancellationToken, account);

    public Task<AiConversationExchangeStatusDto> GetExchangeStatusAsync(long conversationId, string clientMessageId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        RequireRemoteExchanges(account).GetExchangeStatusAsync(conversationId, clientMessageId, cancellationToken, account);

    private IClientAiExchangeStore RequireRemoteExchanges(ClientBillingAccountContext account) =>
        ForAccount(account, WorkspaceDataMode.Cloud) as IClientAiExchangeStore
        ?? throw new System.InvalidOperationException("Cloud exchange recovery is not available in local mode.");

    public Task<AiConversationSummaryDto> GetSummaryAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        RequireRemoteHistory(account).GetSummaryAsync(conversationId, cancellationToken, account);

    public Task<PageDto<AiConversationMessageDto>> GetMessagesPageAsync(long conversationId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account,
        long? anchorMessageId = null, long? beforeMessageId = null) =>
        RequireRemoteHistory(account).GetMessagesPageAsync(conversationId, page, cancellationToken, account,
            anchorMessageId, beforeMessageId);

    public Task<AiConversationContextDto> GetContextAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        RequireRemoteHistory(account).GetContextAsync(conversationId, cancellationToken, account);

    private IClientAiHistoryReader RequireRemoteHistory(ClientBillingAccountContext account)
    {
        var store = ForAccount(account, WorkspaceDataMode.Cloud);
        return store as IClientAiHistoryReader ?? throw new System.InvalidOperationException("Cloud history is not available in local mode.");
    }

    public async Task<PageDto<AiConversationSummaryDto>> ListPageAsync(
        PageRequest page, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null,
        long? anchorConversationId = null, long? beforeConversationId = null)
    {
        var store = ForAccount(account, mode);
        if (ReferenceEquals(store, remote))
            return await remote.ListPageAsync(page, cancellationToken, account, mode, anchorConversationId, beforeConversationId);

        if (page.Cursor is not null) throw new System.InvalidOperationException("Local history does not use cloud cursors.");
        var items = await local.ListAsync(cancellationToken, account, mode);
        if (!ReferenceEquals(ForAccount(account, mode), local)) throw new System.OperationCanceledException();
        return new(items, null, "local", items.Count);
    }

    public Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).ListAsync(cancellationToken, account);

    public Task<AiConversationDetailDto> CreateAsync(int? boardId, string? title = null, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).CreateAsync(boardId, title, cancellationToken, account);

    public Task<AiConversationDetailDto> GetAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).GetAsync(conversationId, cancellationToken, account);

    public Task DeleteAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).DeleteAsync(conversationId, cancellationToken, account);

    public Task DeleteCloudHistoryAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).DeleteCloudHistoryAsync(cancellationToken, account);

    public Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        long conversationId,
        string content,
        string clientMessageId,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).SendMessageAsync(conversationId, content, clientMessageId, boardId, contextMessages, cancellationToken, account);

    private IClientAiConversationStore ForAccount(ClientBillingAccountContext? account, WorkspaceDataMode? mode)
    {
        var currentMode = dataMode.CurrentMode;
        var requestedMode = mode ?? (account is not null ? WorkspaceDataMode.Cloud : currentMode);
        if (requestedMode != currentMode || account is not null && requestedMode != WorkspaceDataMode.Cloud)
            throw new System.OperationCanceledException("The workspace data mode changed during the Kora request.");
        // Select once from the initiating mode, never re-read the ambient mode for dispatch.
        return requestedMode == WorkspaceDataMode.Cloud ? remote : local;
    }

    public Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForAccount(account, mode).ExecuteActionAsync(conversationId, actionId, cancellationToken, account);
}
