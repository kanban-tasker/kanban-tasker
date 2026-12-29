using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface INotificationRepository
{
    TaskNotificationDto? GetByKey(string notificationKey);
    TaskNotificationDto Add(TaskNotificationDto notification);
}
