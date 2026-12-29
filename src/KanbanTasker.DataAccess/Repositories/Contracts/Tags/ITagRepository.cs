using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ITagRepository
{
    List<TaskTagDto> GetAll(int? workspaceId = null);
    TaskTagDto Save(TaskTagDto tag);
    void Delete(int id, bool removeFromTasks);
    List<TaskTagDto> UpsertNames(IEnumerable<string> names, int? workspaceId = null);
}
