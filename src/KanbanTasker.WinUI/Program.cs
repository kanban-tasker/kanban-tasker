using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace KanbanTasker.WinUI;

public static class Program
{
    private const string MainInstanceKey = "community-main";
    private const uint Infinite = 0xFFFFFFFF;
    private const int SwRestore = 9;
    private static readonly object ActivationLock = new();
    private static readonly Queue<AppActivationArguments> PendingActivations = new();
    private static EventHandler<AppActivationArguments>? _redirectedActivationHandler;

    public static void RegisterRedirectedActivationHandler(EventHandler<AppActivationArguments> handler)
    {
        AppActivationArguments[] pending;
        lock (ActivationLock)
        {
            _redirectedActivationHandler += handler;
            pending = PendingActivations.ToArray();
            PendingActivations.Clear();
        }

        foreach (var activation in pending)
        {
            handler(null, activation);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (RedirectToPrimaryInstanceIfNeeded())
        {
            return 0;
        }

#if CRASH_DIAGNOSTICS_PROTOTYPE
        DiagnosticsPrototype.PrototypeBootstrap.InitializeProcess();
#else
        Diagnostics.DesktopDiagnostics.InitializeProcess(enabled: false);
#endif

        Microsoft.UI.Xaml.Application.Start(initializationCallbackParams =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            Diagnostics.DesktopDiagnostics.RunStartupCallback(() => _ = new App());
        });
        return 0;
    }

    private static bool RedirectToPrimaryInstanceIfNeeded()
    {
        var current = AppInstance.GetCurrent();
        var primary = AppInstance.FindOrRegisterForKey(MainInstanceKey);
        if (primary.IsCurrent)
        {
            primary.Activated += OnRedirectedActivation;
            return false;
        }

        var activation = current.GetActivatedEventArgs();
        RedirectActivationToPrimary(activation, primary);
        return true;
    }

    private static void OnRedirectedActivation(object? sender, AppActivationArguments args)
    {
        EventHandler<AppActivationArguments>? handler;
        lock (ActivationLock)
        {
            handler = _redirectedActivationHandler;
            if (handler is null)
            {
                PendingActivations.Enqueue(args);
                return;
            }
        }

        handler(sender, args);
    }

    private static void RedirectActivationToPrimary(AppActivationArguments activation, AppInstance primary)
    {
        AllowSetForegroundWindow(primary.ProcessId);
        var completed = CreateEvent(IntPtr.Zero, true, false, null);
        if (completed == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The activation-redirection event could not be created.");
        }

        Exception? redirectException = null;
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await primary.RedirectActivationToAsync(activation);
                }
                catch (Exception ex)
                {
                    redirectException = ex;
                }
                finally
                {
                    SetEvent(completed);
                }
            });
            _ = CoWaitForMultipleObjects(0, Infinite, 1, [completed], out _);
            if (redirectException is not null)
            {
                throw new InvalidOperationException("Activation could not be redirected to the primary application instance.", redirectException);
            }

            RestorePrimaryWindow(primary.ProcessId);
        }
        finally
        {
            if (completed != IntPtr.Zero)
            {
                CloseHandle(completed);
            }
        }
    }

    private static void RestorePrimaryWindow(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            process.Refresh();
            var windowHandle = process.MainWindowHandle;
            if (windowHandle == IntPtr.Zero)
            {
                return;
            }

            if (IsIconic(windowHandle))
            {
                ShowWindowAsync(windowHandle, SwRestore);
            }

            SetForegroundWindow(windowHandle);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The primary window could not be restored after activation redirection. {ex.Message}");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(
        IntPtr eventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool manualReset,
        [MarshalAs(UnmanagedType.Bool)] bool initialState,
        string? name);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr eventHandle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern uint CoWaitForMultipleObjects(
        uint flags,
        uint timeoutMilliseconds,
        ulong handleCount,
        IntPtr[] handles,
        out uint index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr windowHandle, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);
}
