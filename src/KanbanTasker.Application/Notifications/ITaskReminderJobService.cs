using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Application.Notifications;

public interface ITaskReminderJobService
{
    Task RecalculateForTaskAsync(
        KanbanDbContext db,
        TaskEntity task,
        int userProfileId,
        int workspaceId,
        CancellationToken cancellationToken = default);

    Task CancelForTaskAsync(
        KanbanDbContext db,
        int taskId,
        CancellationToken cancellationToken = default);

    Task<int> SuspendForWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken = default);

    Task ResumeForWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken = default);
}
