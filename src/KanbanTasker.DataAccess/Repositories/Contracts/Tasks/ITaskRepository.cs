using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ITaskRepository
{
    List<TaskDto> GetAll(bool includeDetails);
    List<TaskDto> Search(TaskSearchOptions options, bool includeDetails);
    TaskDto? Get(int id, bool includeDetails);
    TaskDto Add(TaskDto task);
    bool Update(TaskDto task);
    bool Delete(int id);
    int CountActiveInColumn(int boardId, string category);
    long GetNextPositionKey(int boardId, string category);
    int DeleteByColumn(int boardId, string category);
    void UpdateColumnData(int id, string category, long positionKey);
    void UpdatePositionKey(int id, long positionKey);
    void UpdateColumnName(int id, string category);
}
