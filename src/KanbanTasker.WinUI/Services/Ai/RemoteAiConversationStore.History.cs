using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class RemoteAiConversationStore
{
    public Task<AiConversationSummaryDto> GetSummaryAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ReadHistoryAsync<AiConversationSummaryDto>(account, cancellationToken,
            (workspace, token) => apiClient.GetAiConversationSummaryAsync(workspace, conversationId, cancellationToken, token),
            validate: (result, workspace) => RequireSummaryScope(result, conversationId, workspace));

    public Task<PageDto<AiConversationMessageDto>> GetMessagesPageAsync(long conversationId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account,
        long? anchorMessageId = null, long? beforeMessageId = null) =>
        ReadHistoryAsync<PageDto<AiConversationMessageDto>>(account, cancellationToken,
            (workspace, token) => apiClient.GetAiMessagesPageAsync(workspace, conversationId, page, cancellationToken, token,
                anchorMessageId, beforeMessageId),
            anchorMessageId.HasValue ? "ai-message-anchors" : beforeMessageId.HasValue ? "ai-message-before-anchors" : null,
            (result, _) => RequireMessageScope(result, conversationId));

    public Task<AiConversationContextDto> GetContextAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ReadHistoryAsync<AiConversationContextDto>(account, cancellationToken,
            (workspace, token) => apiClient.GetAiConversationContextAsync(workspace, conversationId, cancellationToken, token));

    private async Task<T> ReadHistoryAsync<T>(ClientBillingAccountContext account, CancellationToken cancellationToken,
        Func<int, string, Task<T>> read, string? requiredSeek = null, Action<T, int>? validate = null)
    {
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("ai-messages")
            || requiredSeek is not null && !capabilities.Collections.Contains(requiredSeek))
            throw new InvalidOperationException("This backend does not support the required message paging contract.");

        var result = await read(workspaceId, token);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        validate?.Invoke(result, workspaceId);
        return result;
    }

    private static void RequireSummaryScope(AiConversationSummaryDto result, long conversationId, int workspaceId)
    {
        if (result.Id != conversationId || result.WorkspaceId != workspaceId)
            throw new InvalidOperationException("Kora returned a conversation outside the requested scope.");
    }

    private static void RequireMessageScope(PageDto<AiConversationMessageDto> result, long conversationId)
    {
        if (result.Items.Any(row => row.ConversationId != conversationId))
            throw new InvalidOperationException("Kora returned messages outside the requested conversation.");
    }
}
