using System;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService : IClientBoardMutationSession
{
    public async Task<BoardDto> SaveOwnedBoardAsync(int workspaceId, BoardDto board,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        if (board.WorkspaceId is int actual && actual != workspaceId)
        {
            throw new InvalidOperationException("The board belongs to another workspace.");
        }

        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.SaveBoardAsync(workspaceId, board, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result is null || result.Id <= 0 || result.WorkspaceId != workspaceId || board.Id > 0 && result.Id != board.Id)
        {
            throw new InvalidOperationException("The saved board acknowledgement was incomplete.");
        }

        return result;
    }

    public async Task DeleteOwnedBoardAsync(int workspaceId, int boardId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DeleteBoardAsync(workspaceId, boardId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }
}
