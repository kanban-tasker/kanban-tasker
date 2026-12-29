using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAttachmentRepository
{
    TaskAttachmentDto Add(TaskAttachmentDto attachment);
    bool Delete(int id);
    List<TaskAttachmentDto> GetByTask(int taskId);
}
