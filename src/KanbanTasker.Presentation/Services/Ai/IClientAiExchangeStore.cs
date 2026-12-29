using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientAiExchangeStore
{
    Task<bool> SupportsExchangesAsync(CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<AiConversationExchangeResultDto> SendExchangeAsync(long conversationId,
        SendAiConversationMessageRequestDto request, CancellationToken cancellationToken,
        ClientBillingAccountContext account);

    Task<AiConversationExchangeStatusDto> GetExchangeStatusAsync(long conversationId,
        string clientMessageId, CancellationToken cancellationToken, ClientBillingAccountContext account);
}
