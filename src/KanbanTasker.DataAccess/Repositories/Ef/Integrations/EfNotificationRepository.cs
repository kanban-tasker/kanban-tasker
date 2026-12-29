using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfNotificationRepository(IDbContextFactory<KanbanDbContext> dbContextFactory) : INotificationRepository
{
    public TaskNotificationDto? GetByKey(string notificationKey)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.Notifications.AsNoTracking().SingleOrDefault(item => item.NotificationKey == notificationKey)?.ToDto();
    }

    public TaskNotificationDto Add(TaskNotificationDto notification)
    {
        using var db = dbContextFactory.CreateDbContext();
        var entity = notification.ToEntity();
        db.Notifications.Add(entity);
        db.SaveChanges();
        return entity.ToDto();
    }
}
