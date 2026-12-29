using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ITaskActivityRepository
{
    TaskActivityEntryDto Add(TaskActivityEntryDto entry);
    bool Update(TaskActivityEntryDto entry);
    bool Delete(int id);
    List<TaskActivityEntryDto> GetByTask(int taskId);
}
