using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Helpers;
using KanbanTasker.WinUI.Services.SystemTray;
using KanbanTasker.WinUI.Views;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Graphics;
using WinRT.Interop;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace KanbanTasker.WinUI
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private const int MinimumRestoredWidth = 320;
        private const int MinimumRestoredHeight = 240;
        private const int DefaultRestoredWidth = 1280;
        private const int DefaultRestoredHeight = 800;
        private const int MinimizedSentinelThreshold = -30000;
        private const string WindowMaximizedSetting = "WindowMaximized";
        private readonly AppWindow _appWindow;
        private readonly ISettingsService _windowSettings;
        private readonly Services.WindowAppearance _appearance;
        private readonly SystemTrayController _systemTray;
        private RectInt32? _lastRestoredPlacement;
        private bool _lastNonMinimizedStateWasMaximized;
        private bool _restoreMaximizedOnNextActivation;
        private bool _isClosed;

        public MainWindow()
        {
            this.InitializeComponent();

            Content = new MainPage();
            _appWindow = GetAppWindow();
            _windowSettings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
            _appearance = new Services.WindowAppearance(this, _windowSettings);
            _systemTray = new SystemTrayController(
                new WindowsSystemTrayIcon(WindowNative.GetWindowHandle(this), Windows.ApplicationModel.Package.Current.Id.Name),
                () => _appWindow.Hide(), RestoreAndActivate, Close);
            _windowSettings.SettingChanged += WindowSettingChanged;
            RestorePlacement();
            RememberWindowPlacement(updatePresentationState: false);
            _appWindow.Changed += AppWindow_Changed;
            _appWindow.Closing += AppWindow_Closing;
            Activated += MainWindow_Activated;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            _isClosed = true;
            _appearance.Dispose();
            _windowSettings.SettingChanged -= WindowSettingChanged;
            _systemTray.Dispose();
            _appWindow.Changed -= AppWindow_Changed;
            _appWindow.Closing -= AppWindow_Closing;
            Activated -= MainWindow_Activated;
            if (!ShouldRestoreWindowPlacement())
            {
                return;
            }

            if (_lastRestoredPlacement is not RectInt32 placement)
            {
                return;
            }

            var settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
            settings.Set("WindowX", placement.X);
            settings.Set("WindowY", placement.Y);
            settings.Set("WindowWidth", placement.Width);
            settings.Set("WindowHeight", placement.Height);
            settings.Set(WindowMaximizedSetting, _lastNonMinimizedStateWasMaximized);
        }

        private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (!_isClosed)
            {
                RememberWindowPlacement();
                if (_appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                    _systemTray.OnMinimized(_windowSettings.Get("MinimizeToSystemTray", false));
            }
        }

        private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (!args.Cancel && !_isClosed)
                args.Cancel = _systemTray.OnClosing(_windowSettings.Get("CloseToSystemTray", false));
        }

        private void WindowSettingChanged(object? sender, string key)
        {
            if (key != "MinimizeToSystemTray" && key != "CloseToSystemTray") return;
            DispatcherQueue.TryEnqueueObserved(() =>
            {
                if (!_isClosed && !_windowSettings.Get("MinimizeToSystemTray", false)
                    && !_windowSettings.Get("CloseToSystemTray", false)) _systemTray.Restore();
            });
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                return;
            }

            DispatcherQueue.TryEnqueueObserved(() =>
            {
                if (_isClosed) return;
                _systemTray.OnWindowActivated(_isClosed, _appWindow.IsVisible,
                    _appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized },
                    EnsureCurrentPlacementIsVisible, () => RememberWindowPlacement());
            });
        }

        private void RememberWindowPlacement(bool updatePresentationState = true)
        {
            // Hide/close transitions must not replace the last user-visible placement.
            if (_systemTray.IsHidden || _systemTray.IsExiting) return;
            if (!TryGetUsableWindowHandle(out _))
            {
                return;
            }

            if (_appWindow.Presenter is not OverlappedPresenter presenter)
            {
                return;
            }

            if (presenter.State == OverlappedPresenterState.Maximized)
            {
                if (updatePresentationState)
                {
                    _lastNonMinimizedStateWasMaximized = true;
                }

                return;
            }

            if (presenter.State != OverlappedPresenterState.Restored)
            {
                // A minimized window keeps the state it should return to. Never persist
                // Windows' minimized sentinel rectangle as a normal placement.
                return;
            }

            if (updatePresentationState)
            {
                _lastNonMinimizedStateWasMaximized = false;
            }

            var placement = new RectInt32(
                _appWindow.Position.X,
                _appWindow.Position.Y,
                _appWindow.Size.Width,
                _appWindow.Size.Height);
            if (IsRestorablePlacement(placement))
            {
                _lastRestoredPlacement = placement;
            }
        }

        public void RestoreAndActivate()
        {
            if (!TryGetUsableWindowHandle(out var hwnd))
            {
                return;
            }

            _systemTray.OnRestored();

            var shouldMaximize = _restoreMaximizedOnNextActivation || _lastNonMinimizedStateWasMaximized;
            RepairNativePlacementIfNeeded(hwnd);
            ShowWindow(hwnd, SW_RESTORE);

            if (_appWindow.Presenter is OverlappedPresenter overlappedPresenter)
            {
                if (shouldMaximize)
                {
                    overlappedPresenter.Maximize();
                }
                else if (overlappedPresenter.State == OverlappedPresenterState.Minimized)
                {
                    overlappedPresenter.Restore(true);
                }
                else
                {
                    _appWindow.Show(true);
                }
            }
            else
            {
                Activate();
            }

            _restoreMaximizedOnNextActivation = false;
            EnsureCurrentPlacementIsVisible();
            Activate();
            RepairNativePlacementIfNeeded(hwnd);
            SetForegroundWindow(hwnd);
        }

        private void RestorePlacement()
        {
            var configuration = App.Current.ServiceHost.Services.GetService<IConfiguration>();
            if (configuration?.GetValue("ResetWindowPlacement", false) == true)
            {
                return;
            }

            if (!ShouldRestoreWindowPlacement())
            {
                return;
            }

            var settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
            var shouldMaximize = settings.Get(WindowMaximizedSetting, false);
            var width = settings.Get("WindowWidth", 0);
            var height = settings.Get("WindowHeight", 0);
            if (width <= 0 || height <= 0)
            {
                EnsureCurrentPlacementIsVisible();
                SetRestoredPresentationState(shouldMaximize);
                return;
            }

            var placement = new RectInt32(
                settings.Get("WindowX", _appWindow.Position.X),
                settings.Get("WindowY", _appWindow.Position.Y),
                width,
                height);
            if (!IsRestorablePlacement(placement))
            {
                settings.Set("WindowWidth", 0);
                settings.Set("WindowHeight", 0);
                ResetToDefaultWorkArea();
                SetRestoredPresentationState(shouldMaximize);
                return;
            }

            _appWindow.MoveAndResize(placement);
            _lastRestoredPlacement = placement;
            SetRestoredPresentationState(shouldMaximize);
        }

        private void SetRestoredPresentationState(bool shouldMaximize)
        {
            _restoreMaximizedOnNextActivation = shouldMaximize;
            _lastNonMinimizedStateWasMaximized = shouldMaximize;
        }

        private void EnsureCurrentPlacementIsVisible()
        {
            if (!TryGetUsableWindowHandle(out var hwnd))
            {
                return;
            }

            if (RepairNativePlacementIfNeeded(hwnd))
            {
                return;
            }

            var current = new RectInt32(
                _appWindow.Position.X,
                _appWindow.Position.Y,
                _appWindow.Size.Width,
                _appWindow.Size.Height);
            if (!IsRestorablePlacement(current))
            {
                ResetToDefaultWorkArea();
            }
        }

        internal void ApplyConfiguredInitialPlacement()
        {
            var configuration = App.Current.ServiceHost.Services.GetService<IConfiguration>();
            if (configuration?.GetValue("ResetWindowPlacement", false) == true)
            {
                ResetToPrimaryWorkArea();
            }
        }

        private void ResetToPrimaryWorkArea()
        {
            var displayArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            _appWindow.MoveAndResize(displayArea.WorkArea);
        }

        private void ResetToDefaultWorkArea()
        {
            var placement = CreateDefaultPlacement();
            if (TryGetUsableWindowHandle(out var hwnd) && ApplyNativePlacement(hwnd, placement))
            {
                _lastRestoredPlacement = placement;
            }
        }

        private RectInt32 CreateDefaultPlacement()
        {
            var displayArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var workArea = displayArea.WorkArea;
            var width = Math.Min(DefaultRestoredWidth, workArea.Width);
            var height = Math.Min(DefaultRestoredHeight, workArea.Height);
            return new RectInt32(
                workArea.X + ((workArea.Width - width) / 2),
                workArea.Y + ((workArea.Height - height) / 2),
                width,
                height);
        }

        private bool RepairNativePlacementIfNeeded(IntPtr hwnd)
        {
            if (!NativeWindowHandleGuard.CanUse(hwnd, _isClosed, IsWindow))
            {
                return false;
            }

            var nativePlacement = new WindowPlacement
            {
                Length = Marshal.SizeOf<WindowPlacement>()
            };
            if (!GetWindowPlacement(hwnd, ref nativePlacement))
            {
                return false;
            }

            var normalPlacement = ToRectInt32(nativePlacement.NormalPosition);
            var currentPlacement = GetCurrentNativePlacement(hwnd);
            var normalPlacementIsValid = IsRestorablePlacement(normalPlacement);
            var currentPlacementIsValid = currentPlacement is RectInt32 current && IsRestorablePlacement(current);
            if (IsIconic(hwnd) && normalPlacementIsValid)
            {
                _lastRestoredPlacement = normalPlacement;
                return false;
            }

            if (normalPlacementIsValid && currentPlacementIsValid)
            {
                _lastRestoredPlacement = normalPlacement;
                return false;
            }

            var fallback = normalPlacementIsValid ? normalPlacement : CreateDefaultPlacement();
            App.Current.ServiceHost.Services.GetService<ILoggerService>()?.Info(
                $"Repairing invalid WinUI window placement. NativeNormalValid={normalPlacementIsValid}; " +
                $"NativeCurrentValid={currentPlacementIsValid}; IsMinimized={IsIconic(hwnd)}.");
            if (!ApplyNativePlacement(hwnd, fallback, nativePlacement))
            {
                return false;
            }

            _lastRestoredPlacement = fallback;
            return true;
        }

        private static RectInt32? GetCurrentNativePlacement(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var rect))
            {
                return null;
            }

            return ToRectInt32(rect);
        }

        private bool ApplyNativePlacement(
            IntPtr hwnd,
            RectInt32 placement,
            WindowPlacement? existingPlacement = null)
        {
            if (!NativeWindowHandleGuard.CanUse(hwnd, _isClosed, IsWindow))
            {
                return false;
            }

            var nativePlacement = existingPlacement ?? new WindowPlacement
            {
                Length = Marshal.SizeOf<WindowPlacement>()
            };
            if (existingPlacement is null && !GetWindowPlacement(hwnd, ref nativePlacement))
            {
                return false;
            }

            nativePlacement.Flags = 0;
            nativePlacement.ShowCommand = SW_SHOWNORMAL;
            nativePlacement.NormalPosition = new NativeRect
            {
                Left = placement.X,
                Top = placement.Y,
                Right = placement.X + placement.Width,
                Bottom = placement.Y + placement.Height
            };
            var placementUpdated = SetWindowPlacement(hwnd, ref nativePlacement);
            var positionUpdated = SetWindowPos(
                hwnd,
                IntPtr.Zero,
                placement.X,
                placement.Y,
                placement.Width,
                placement.Height,
                SWP_NOACTIVATE | SWP_NOZORDER);
            return placementUpdated || positionUpdated;
        }

        private bool TryGetUsableWindowHandle(out IntPtr hwnd)
        {
            if (_isClosed)
            {
                hwnd = IntPtr.Zero;
                return false;
            }

            hwnd = WindowNative.GetWindowHandle(this);
            return NativeWindowHandleGuard.CanUse(hwnd, _isClosed, IsWindow);
        }

        private static RectInt32 ToRectInt32(NativeRect rect) =>
            new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

        private static bool IsRestorablePlacement(RectInt32 placement)
        {
            if (placement.Width < MinimumRestoredWidth || placement.Height < MinimumRestoredHeight ||
                placement.X <= MinimizedSentinelThreshold || placement.Y <= MinimizedSentinelThreshold)
            {
                return false;
            }

            var nativeRect = new NativeRect
            {
                Left = placement.X,
                Top = placement.Y,
                Right = placement.X + placement.Width,
                Bottom = placement.Y + placement.Height
            };
            return MonitorFromRect(ref nativeRect, MONITOR_DEFAULTTONULL) != IntPtr.Zero;
        }

        private bool ShouldRestoreWindowPlacement()
        {
            var services = App.Current.ServiceHost.Services;
            var configuration = services.GetService<IConfiguration>();
            if (configuration?.GetValue("RestoreWindowPlacement", true) != true)
            {
                return false;
            }

            var settings = services.GetService<ISettingsService>();
            return settings?.Get("RestoreWindowPlacement", true) == true;
        }

        private AppWindow GetAppWindow()
        {
            var windowId = Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(this));
            return AppWindow.GetFromWindowId(windowId);
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr insertAfter,
            int x,
            int y,
            int width,
            int height,
            uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacement
        {
            public int Length;
            public int Flags;
            public int ShowCommand;
            public NativePoint MinPosition;
            public NativePoint MaxPosition;
            public NativeRect NormalPosition;
        }

        private const int SW_SHOWNORMAL = 1;
        private const int SW_RESTORE = 9;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint MONITOR_DEFAULTTONULL = 0;
    }
}
