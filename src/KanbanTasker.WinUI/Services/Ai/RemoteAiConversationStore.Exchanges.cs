using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class RemoteAiConversationStore
{
    public Task<bool> SupportsExchangesAsync(CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ExchangeRequestAsync(account, cancellationToken, async (_, token) =>
        {
            var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
            if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("ai-exchanges"))
                throw new InvalidOperationException("This backend does not support bounded Kora exchanges.");

            return true;
        });

    public Task<AiConversationExchangeResultDto> SendExchangeAsync(long conversationId,
        SendAiConversationMessageRequestDto request, CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ExchangeRequestAsync(account, cancellationToken, (workspace, token) =>
            apiClient.SendAiConversationMessageIncrementalAsync(workspace, conversationId, request, cancellationToken, token));

    public Task<AiConversationExchangeStatusDto> GetExchangeStatusAsync(long conversationId, string clientMessageId,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ExchangeRequestAsync(account, cancellationToken, (workspace, token) =>
            apiClient.GetAiConversationExchangeStatusAsync(workspace, conversationId, clientMessageId, cancellationToken, token));

    private async Task<T> ExchangeRequestAsync<T>(ClientBillingAccountContext account, CancellationToken cancellationToken,
        Func<int, string, Task<T>> request)
    {
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        var result = await request(workspaceId, token);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        return result;
    }
}
