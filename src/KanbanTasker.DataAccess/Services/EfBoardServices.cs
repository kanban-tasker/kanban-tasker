using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.Services;

public sealed class EfBoardServices(
    IBoardRepository boardRepository,
    IColumnRepository columnRepository,
    ITaskRepository taskRepository) : IBoardServices
{
    public IBoardServices ForWorkspace(int workspaceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        var capturedWorkspace = new FixedWorkspaceContext(workspaceId);
        if (boardRepository is not Repositories.Ef.EfBoardRepository boards
            || taskRepository is not Repositories.Ef.EfTaskRepository tasks)
            throw new InvalidOperationException("The board repository does not support a captured local workspace.");

        return new EfBoardServices(boards.ForWorkspace(capturedWorkspace), columnRepository,
            tasks.ForWorkspace(capturedWorkspace));
    }

    public List<BoardDto> GetBoards() => boardRepository.GetBoards(includeActiveTasks: false);

    public RowOpResult<BoardDto> SaveBoard(BoardDto board)
    {
        var result = ValidateBoard(new RowOpResult<BoardDto>(board));
        if (!result.Success)
        {
            return result;
        }

        if (board.Id == 0)
        {
            var saved = boardRepository.Add(board);
            result.Entity = saved;
            columnRepository.AddRange(KanbanDatabaseInitializer.CreateDefaultColumns(saved.Id));
        }
        else
        {
            if (!boardRepository.Update(board))
            {
                result.Success = false;
                result.ErrorMessage = "Board not found.";
                return result;
            }
        }

        result.Success = true;
        return result;
    }

    public RowOpResult DeleteBoard(int boardId)
    {
        if (!boardRepository.Delete(boardId))
        {
            return new RowOpResult { Success = false, ErrorMessage = "Board not found." };
        }

        return new RowOpResult { Success = true };
    }

    public RowOpResult DeleteBoards(IReadOnlyList<int> boardIds)
    {
        boardRepository.DeleteMany(boardIds);
        return new RowOpResult { Success = true };
    }

    public RowOpResult<BoardDto> ValidateBoard(RowOpResult<BoardDto> result)
    {
        var input = BoardInputPolicy.Validate(result.Entity.Name, result.Entity.Notes);
        if (!input.IsValid)
        {
            result.Success = false;
            result.ErrorCode = input.ErrorCode;
            result.ErrorMessage = input.ErrorMessage;
            return result;
        }

        result.Entity.Name = input.Name;
        result.Entity.Notes = input.Description;
        if (result.Entity.CreatedAt == default)
        {
            result.Entity.CreatedAt = DateTimeOffset.Now;
        }

        result.Success = true;
        return result;
    }

    public RowOpResult CreateColumns(int boardId)
    {
        if (!columnRepository.AnyForBoard(boardId))
        {
            columnRepository.AddRange(KanbanDatabaseInitializer.CreateDefaultColumns(boardId));
        }

        return new RowOpResult { Success = true };
    }

    public List<ColumnDto> GetColumns(int boardId)
    {
        var columns = columnRepository.GetByBoard(boardId);

        if (columns.Count != 0)
        {
            return columns;
        }

        columnRepository.AddRange(KanbanDatabaseInitializer.CreateDefaultColumns(boardId));
        return columnRepository.GetByBoard(boardId);
    }

    public RowOpResult<ColumnDto> SaveColumn(ColumnDto column)
    {
        column.ColumnName = NormalizeColumnName(column.ColumnName);
        column.MaxTaskLimit = Math.Max(0, column.MaxTaskLimit);
        column.Width = Math.Clamp(column.Width <= 0 ? 260 : column.Width, 180, 520);
        column.ColorHex ??= string.Empty;
        if (!columnRepository.Update(column))
        {
            return new RowOpResult<ColumnDto>(column) { Success = false, ErrorMessage = "Column not found." };
        }

        return new RowOpResult<ColumnDto>(column) { Success = true };
    }

    public ColumnDto CreateColumn(ColumnDto column)
    {
        column.ColumnName = NormalizeColumnName(column.ColumnName);
        column.MaxTaskLimit = Math.Max(0, column.MaxTaskLimit);
        column.Width = Math.Clamp(column.Width <= 0 ? 260 : column.Width, 180, 520);
        column.ColorHex ??= string.Empty;
        var lastPosition = columnRepository.GetLastPosition(column.BoardId);
        column.Position = (lastPosition ?? -1) + 1;
        return columnRepository.Add(column);
    }

    public RowOpResult DeleteColumn(ColumnDto column)
    {
        if (!columnRepository.Delete(column.Id, column.BoardId))
        {
            return new RowOpResult { Success = false, ErrorMessage = "Column not found." };
        }

        taskRepository.DeleteByColumn(column.BoardId, column.ColumnName);
        columnRepository.Reindex(column.BoardId);
        return new RowOpResult { Success = true };
    }

    public RowOpResult UpdateColumnIndex(ColumnDto column)
    {
        if (!columnRepository.Update(column))
        {
            return new RowOpResult { Success = false, ErrorMessage = "Column not found." };
        }

        return new RowOpResult { Success = true };
    }

    public RowOpResult ReorderColumns(int boardId, IReadOnlyList<int> orderedColumnIds)
    {
        columnRepository.Reorder(boardId, orderedColumnIds);
        return new RowOpResult { Success = true };
    }

    private static string NormalizeColumnName(string name)
    {
        var normalized = string.IsNullOrWhiteSpace(name) ? "New Column" : name.Trim();
        return normalized.Length > 48 ? normalized[..48] : normalized;
    }
}
