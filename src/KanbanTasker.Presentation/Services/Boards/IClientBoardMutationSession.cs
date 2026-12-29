using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientBoardMutationSession
{
    Task<BoardDto> SaveOwnedBoardAsync(int workspaceId, BoardDto board,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task DeleteOwnedBoardAsync(int workspaceId, int boardId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
