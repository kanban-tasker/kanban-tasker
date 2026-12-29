using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>One initiating owner and adapter retained through a queued board operation.</summary>
public sealed record OwnedBoardMutation(int WorkspaceId, Func<bool> IsCurrent,
    IBoardServices? Local, IClientBoardMutationSession? Cloud, ClientBillingAccountContext? Account)
{
    public void Verify()
    {
        if (!IsCurrent()) throw new OperationCanceledException("The board owner changed.");
    }

    public async Task<RowOpResult<BoardDto>> SaveAsync(BoardDto board)
    {
        Verify();
        RowOpResult<BoardDto> result;
        if (Cloud is not null)
            result = new(await Cloud.SaveOwnedBoardAsync(WorkspaceId, board, Account!, CancellationToken.None)) { Success = true };
        else
            result = await Task.Run(() => { Verify(); return Local!.SaveBoard(board); });
        Verify();
        if (result.Success && (result.Entity is null || result.Entity.Id <= 0 ||
            result.Entity.WorkspaceId != WorkspaceId || board.Id > 0 && result.Entity.Id != board.Id))
            throw new InvalidOperationException("The saved board acknowledgement was incomplete.");
        return result;
    }

    public async Task<RowOpResult> DeleteAsync(int boardId)
    {
        Verify();
        RowOpResult result;
        if (Cloud is not null)
        {
            await Cloud.DeleteOwnedBoardAsync(WorkspaceId, boardId, Account!, CancellationToken.None);
            result = new() { Success = true };
        }
        else
            result = await Task.Run(() => { Verify(); return Local!.DeleteBoard(boardId); });
        Verify();
        return result;
    }
}
