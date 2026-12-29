using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAiConversationReadRepository
{
    Task<AiConversationSummaryDto> ReadSummaryAsync(int accountId, int workspaceId, long conversationId, CancellationToken cancellationToken);

    Task<AiConversationContextDto> ReadContextAsync(int accountId, int workspaceId, long conversationId, CancellationToken cancellationToken);
}
