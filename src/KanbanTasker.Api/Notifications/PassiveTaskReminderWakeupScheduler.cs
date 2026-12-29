using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Notifications;

public sealed class PassiveTaskReminderWakeupScheduler : ITaskReminderWakeupScheduler
{
    public Task StartAsync(
        Func<CancellationToken, Task> onWakeup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onWakeup);
        return Task.CompletedTask;
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void RequestRefresh()
    {
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
