using System;

namespace KanbanTasker.WinUI.Services.SystemTray;

internal interface ISystemTrayIcon : IDisposable
{
    event Action? OpenRequested;
    event Action? ExitRequested;
    event Action? Unavailable;
    bool IsSessionEnding { get; }
    bool TryShow();
    void Remove();
}
