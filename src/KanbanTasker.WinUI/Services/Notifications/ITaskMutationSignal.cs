using System;

namespace KanbanTasker.WinUI.Services.Notifications;

public interface ITaskMutationSignal
{
    event EventHandler Changed;

    void Notify();
}
