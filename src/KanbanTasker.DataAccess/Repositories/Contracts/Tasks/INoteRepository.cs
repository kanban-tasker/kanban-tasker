using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface INoteRepository
{
    int GetNextVersion(int taskId);
    TaskNoteVersionDto Add(TaskNoteVersionDto noteVersion);
    List<TaskNoteVersionDto> GetByTask(int taskId);
}
