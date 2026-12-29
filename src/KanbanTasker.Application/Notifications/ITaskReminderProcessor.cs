namespace KanbanTasker.Application.Notifications;

public interface ITaskReminderProcessor
{
    Task<int> ProcessDueAsync(CancellationToken cancellationToken = default);
    Task<DateTime?> GetNextWakeupAsync(CancellationToken cancellationToken = default);
}
