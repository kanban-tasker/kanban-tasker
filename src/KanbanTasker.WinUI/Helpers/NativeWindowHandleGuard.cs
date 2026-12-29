using System;

namespace KanbanTasker.WinUI.Helpers;

internal static class NativeWindowHandleGuard
{
    internal static bool CanUse(
        IntPtr windowHandle,
        bool windowIsClosed,
        Func<IntPtr, bool> isWindow)
    {
        ArgumentNullException.ThrowIfNull(isWindow);

        return !windowIsClosed &&
            windowHandle != IntPtr.Zero &&
            isWindow(windowHandle);
    }
}
