using System;

namespace KanbanTasker.WinUI.Services.Notifications;

public sealed class TaskMutationSignal : ITaskMutationSignal
{
    public event EventHandler Changed = delegate { };

    public void Notify() => Changed.Invoke(this, EventArgs.Empty);
}
