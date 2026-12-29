using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services
{
    /// <summary>
    /// Interface for a service that interacts with boards and columns.
    /// </summary>
    public interface IBoardServices
    {
        RowOpResult<BoardDto> SaveBoard(BoardDto board);
        RowOpResult DeleteBoard(int boardId);
        RowOpResult DeleteBoards(IReadOnlyList<int> boardIds);
        List<BoardDto> GetBoards();
        RowOpResult<BoardDto> ValidateBoard(RowOpResult<BoardDto> result);
        RowOpResult CreateColumns(int boardId);
        RowOpResult<ColumnDto> SaveColumn(ColumnDto column);
        List<ColumnDto> GetColumns(int boardId);
        ColumnDto CreateColumn(ColumnDto column);
        RowOpResult DeleteColumn(ColumnDto column);
        RowOpResult UpdateColumnIndex(ColumnDto column);
        RowOpResult ReorderColumns(int boardId, IReadOnlyList<int> orderedColumnIds);
    }
}
