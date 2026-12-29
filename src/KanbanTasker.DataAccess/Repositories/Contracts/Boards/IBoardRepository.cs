using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IBoardRepository
{
    List<BoardDto> GetBoards(bool includeActiveTasks);
    BoardDto? GetBoard(int boardId);
    BoardDto Add(BoardDto board);
    bool Update(BoardDto board);
    bool Delete(int boardId);
    int DeleteMany(IReadOnlyList<int> boardIds);
    bool Any();
}
