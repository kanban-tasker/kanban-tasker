using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Tests;

internal sealed class NoOpTaskReminderWakeupScheduler : ITaskReminderWakeupScheduler
{
    public Task StartAsync(Func<CancellationToken, Task> onWakeup, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void RequestRefresh()
    {
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
