using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IColumnRepository
{
    List<ColumnDto> GetByBoard(int boardId);
    ColumnDto? Get(int id, int boardId);
    ColumnDto Add(ColumnDto column);
    bool Update(ColumnDto column);
    bool Delete(int id, int boardId);
    int DeleteByBoards(IReadOnlyList<int> boardIds);
    bool AnyForBoard(int boardId);
    int? GetLastPosition(int boardId);
    void Reorder(int boardId, IReadOnlyList<int> orderedColumnIds);
    string? FindFutureOrFirstColumn(int boardId);
    void Reindex(int boardId);
    void AddRange(IEnumerable<ColumnDto> columns);
}
