using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai;

public interface IAiConversationService
{
    Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(WorkspaceSession session, CancellationToken cancellationToken = default);

    Task<AiConversationDetailDto> CreateAsync(
        WorkspaceSession session,
        CreateAiConversationRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AiConversationDetailDto> GetAsync(
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        WorkspaceSession session,
        long conversationId,
        CancellationToken cancellationToken = default);

    Task DeleteAllForUserAsync(
        int userProfileId,
        CancellationToken cancellationToken = default);

    Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        WorkspaceSession session,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        WorkspaceSession session,
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default);
}
