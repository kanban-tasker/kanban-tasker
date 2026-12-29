using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace KanbanTasker.WinUI.Services.SystemTray;

// Owns native resources on the main window's UI thread. Never replaces WinUI's WndProc.
internal sealed class WindowsSystemTrayIcon : ISystemTrayIcon
{
    private const uint CallbackMessage = 0x8000 + 174;
    private const nuint SubclassId = 174;
    private const uint NimAdd = 0, NimDelete = 2, NimSetFocus = 3, NimSetVersion = 4;
    private const uint NinSelect = 0x400, NinKeySelect = 0x401, WmContextMenu = 0x7b, WmNcDestroy = 0x82;
    // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_GUID | NIF_SHOWTIP
    private const uint IconFlags = 0x01 | 0x02 | 0x04 | 0x20 | 0x80;
    private readonly IntPtr _window;
    private readonly SubclassProc _callback;
    private readonly uint _taskbarCreated;
    private NotifyIconData _data;
    private IntPtr _icon;
    private bool _attached;
    private bool _visible;
    private bool _disposed;
    public bool IsSessionEnding { get; private set; }

    public event Action? OpenRequested;
    public event Action? ExitRequested;
    public event Action? Unavailable;

    public WindowsSystemTrayIcon(IntPtr window, string identity)
    {
        _window = window;
        _callback = WindowMessage;
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _attached = _taskbarCreated != 0 && SetWindowSubclass(_window, _callback, SubclassId, 0);
        _data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = window, Id = 1,
            Flags = IconFlags, Callback = CallbackMessage, Tip = "Kanban Tasker",
            Info = string.Empty, InfoTitle = string.Empty,
            Guid = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16))
        };
    }

    public bool TryShow()
    {
        if (_disposed || IsSessionEnding) return false;
        if (_visible) return true;
        if (!_attached)
        {
            _attached = _taskbarCreated != 0 && SetWindowSubclass(_window, _callback, SubclassId, 0);
            if (!_attached) return false;
        }
        if (_icon == IntPtr.Zero)
        {
            _icon = LoadImageW(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "SystemTray.ico"),
                1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10);
            if (_icon == IntPtr.Zero) return false;
        }
        _data.Icon = _icon;
        _data.Version = 4;
        if (!Shell_NotifyIconW(NimAdd, ref _data)) return false;
        if (!Shell_NotifyIconW(NimSetVersion, ref _data))
        {
            Shell_NotifyIconW(NimDelete, ref _data);
            return false;
        }
        _visible = true;
        return true;
    }

    public void Remove()
    {
        if (!_visible) return;
        _visible = false;
        Shell_NotifyIconW(NimDelete, ref _data);
    }

    private IntPtr WindowMessage(IntPtr window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            if (message == 0x11) IsSessionEnding = true; // WM_QUERYENDSESSION, including Restart Manager updates
            else if (message == 0x16) IsSessionEnding = wParam != 0; // WM_ENDSESSION; reset when canceled
            else if (message == _taskbarCreated && _visible)
            {
                _visible = false;
                if (!TryShow()) Unavailable?.Invoke();
            }
            else if (message == CallbackMessage && _visible)
            {
                var notification = (uint)(lParam.ToInt64() & 0xffff);
                if (notification == NinSelect || notification == NinKeySelect) OpenRequested?.Invoke();
                else if (notification == WmContextMenu) ShowMenu(wParam);
                return IntPtr.Zero;
            }
            else if (message == WmNcDestroy) Dispose();
        }
        catch (Exception ex)
        {
            // Exceptions must never escape a reverse P/Invoke callback.
            Debug.WriteLine($"System tray callback failed: {ex}");
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowMenu(nuint coordinates)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        uint command;
        try
        {
            if (!AppendMenuW(menu, 0, 1, "Open Kanban Tasker") || !AppendMenuW(menu, 0, 2, "Exit")) return;
            SetForegroundWindow(_window);
            var x = unchecked((short)(coordinates & 0xffff));
            var y = unchecked((short)((coordinates >> 16) & 0xffff));
            command = TrackPopupMenuEx(menu, 0x100 | 0x02, x, y, _window, IntPtr.Zero);
            PostMessageW(_window, 0, 0, 0);
            if (_visible) Shell_NotifyIconW(NimSetFocus, ref _data);
        }
        finally { DestroyMenu(menu); }
        if (command == 1) OpenRequested?.Invoke();
        else if (command == 2) ExitRequested?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Remove();
        _disposed = true;
        if (_attached) RemoveWindowSubclass(_window, _callback, SubclassId);
        _attached = false;
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProc(IntPtr window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr window, uint message, nuint wParam, nint lParam);
}
