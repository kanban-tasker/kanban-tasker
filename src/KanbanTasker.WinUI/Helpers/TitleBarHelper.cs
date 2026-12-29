using Microsoft.UI.Xaml;
using Microsoft.UI;
using System;
using WinRT.Interop;
using Microsoft.UI.Windowing;

namespace KanbanTasker.WinUI.Helpers
{
    public static class TitleBarHelper
    {
        public static void ExpandViewIntoTitleBar(Window window, FrameworkElement titleBar)
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);

            if (appWindow != null)
            {
                appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
            }

            // Set the drag regions for the custom title bar (if needed)
            window.SetTitleBar(titleBar);
        }

        public static void SetupTitleBar(Window window)
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);

            if (appWindow != null)
            {
                var titleBar = appWindow.TitleBar;

                // Preserve the native theme palette; only the custom title bar background is transparent.
                titleBar.PreferredTheme = (window.Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark
                    ? TitleBarTheme.Dark : TitleBarTheme.Light;
                titleBar.BackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBar.InactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            }
        }
    }
}
