using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai;

public interface IAiConversationMutationService
{
    Task<AiConversationExchangeResultDto> SendIncrementalAsync(
        WorkspaceSession session, long conversationId, SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AiConversationExchangeStatusDto> GetExchangeStatusAsync(
        WorkspaceSession session, long conversationId, string clientMessageId,
        CancellationToken cancellationToken = default);
}
