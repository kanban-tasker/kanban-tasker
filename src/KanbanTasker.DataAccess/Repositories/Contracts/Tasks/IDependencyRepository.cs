using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IDependencyRepository
{
    bool Exists(int blockingTaskId, int blockedTaskId);
    TaskDependencyDto Add(TaskDependencyDto dependency);
    bool Delete(int id);
    List<TaskDependencyDto> GetByTask(int taskId);
}
