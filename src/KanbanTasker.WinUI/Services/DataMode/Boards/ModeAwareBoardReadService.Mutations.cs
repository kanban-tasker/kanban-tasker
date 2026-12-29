using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class ModeAwareBoardReadService : IClientBoardMutationSession
{
    public async Task<BoardDto> SaveOwnedBoardAsync(int workspaceId, BoardDto board,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        var result = await cloud.SaveOwnedBoardAsync(workspaceId, board, account, cancellationToken);
        RequireCloud();
        return result;
    }

    public async Task DeleteOwnedBoardAsync(int workspaceId, int boardId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        await cloud.DeleteOwnedBoardAsync(workspaceId, boardId, account, cancellationToken);
        RequireCloud();
    }
}
