namespace KanbanTasker.Application.Notifications;

public interface ITaskReminderWakeupScheduler
{
    Task StartAsync(Func<CancellationToken, Task> onWakeup, CancellationToken cancellationToken = default);
    Task RefreshAsync(CancellationToken cancellationToken = default);
    void RequestRefresh();
    Task StopAsync(CancellationToken cancellationToken = default);
}
