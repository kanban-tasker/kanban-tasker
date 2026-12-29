using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientAiHistoryReader
{
    Task<AiConversationSummaryDto> GetSummaryAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<PageDto<AiConversationMessageDto>> GetMessagesPageAsync(long conversationId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account,
        long? anchorMessageId = null, long? beforeMessageId = null);

    Task<AiConversationContextDto> GetContextAsync(long conversationId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}
