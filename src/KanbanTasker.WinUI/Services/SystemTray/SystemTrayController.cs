using System;

namespace KanbanTasker.WinUI.Services.SystemTray;

// UI-thread owned. The icon must exist before the window can disappear.
internal sealed class SystemTrayController : IDisposable
{
    private readonly ISystemTrayIcon _icon;
    private readonly Action _hide;
    private readonly Action _restore;
    private readonly Action _exit;
    private bool _disposed;
    private bool _exiting;
    public bool IsHidden { get; private set; }
    public bool IsExiting => _exiting;

    public SystemTrayController(ISystemTrayIcon icon, Action hide, Action restore, Action exit)
    {
        _icon = icon;
        _hide = hide;
        _restore = restore;
        _exit = exit;
        icon.OpenRequested += Restore;
        icon.ExitRequested += Exit;
        icon.Unavailable += Restore;
    }

    public void OnMinimized(bool enabled) => TryHide(enabled);

    public bool OnClosing(bool enabled) => TryHide(enabled);

    public void OnWindowActivated(bool isClosed, bool isVisible, bool isMinimized,
        Action repairPlacement, Action rememberPlacement)
    {
        // Evaluate current window state when queued work runs, before any native repair.
        if (_disposed || isClosed || !isVisible || isMinimized) return;
        repairPlacement();
        OnRestored();
        rememberPlacement();
    }

    private bool TryHide(bool enabled)
    {
        if (_disposed || _exiting || _icon.IsSessionEnding || !enabled) return false;
        if (IsHidden) return true;
        if (!_icon.TryShow()) return false;
        IsHidden = true;
        try
        {
            _hide();
            return true;
        }
        catch
        {
            OnRestored();
            _restore();
            return false;
        }
    }

    public void OnRestored()
    {
        IsHidden = false;
        _icon.Remove();
    }

    public void Restore()
    {
        if (_disposed || !IsHidden) return;
        OnRestored();
        _restore();
    }

    private void Exit()
    {
        if (_disposed) return;
        _exiting = true;
        OnRestored();
        _exit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsHidden = false;
        _icon.OpenRequested -= Restore;
        _icon.ExitRequested -= Exit;
        _icon.Unavailable -= Restore;
        _icon.Dispose();
    }
}
