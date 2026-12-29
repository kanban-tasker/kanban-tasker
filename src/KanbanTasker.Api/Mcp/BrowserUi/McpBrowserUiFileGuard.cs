using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KanbanTasker.Api.Mcp.BrowserUi;

internal static class McpBrowserUiFileGuard
{
    public static bool IsRegularSingleLink(SafeFileHandle handle, long length)
    {
        if (OperatingSystem.IsWindows())
            return GetFileType(handle) == 1 && GetFileInformationByHandle(handle, out var windows) &&
                windows.NumberOfLinks == 1 && (windows.FileAttributes & 0x410) == 0 &&
                ((ulong)windows.FileSizeHigh << 32 | windows.FileSizeLow) == (ulong)length;
        if (OperatingSystem.IsLinux())
            return Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 0x205, out var linux) == 0 &&
                (linux.Mask & 0x205) == 0x205 && (linux.Mode & 0xF000) == 0x8000 &&
                linux.LinkCount == 1 && linux.Size == (ulong)length;
        return false;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInfo info);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out LinuxFileInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInfo
    {
        public uint FileAttributes, CreationTimeLow, CreationTimeHigh, LastAccessTimeLow, LastAccessTimeHigh,
            LastWriteTimeLow, LastWriteTimeHigh, VolumeSerialNumber, FileSizeHigh, FileSizeLow,
            NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    // statx has a stable 256-byte Linux UAPI layout, independent of libc's struct stat.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileInfo
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint LinkCount;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(40)] public ulong Size;
    }
}
