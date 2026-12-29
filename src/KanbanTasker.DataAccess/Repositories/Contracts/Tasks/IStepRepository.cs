using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IStepRepository
{
    TaskStepDto Add(TaskStepDto step);
    bool Update(TaskStepDto step);
    TaskStepDto? SetCompletion(int workspaceId, int taskId, int stepId, bool isComplete) =>
        throw new NotSupportedException("Safe checklist completion is unavailable.");
    bool Delete(int id, out int taskId);
    List<TaskStepDto> GetByTask(int taskId);
    int CountByTask(int taskId);
    void Reindex(int taskId);
}
