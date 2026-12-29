using System;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace KanbanTasker.WinUI.Services;

/// <summary>Applies native WinUI themes without replacing Mica or Windows accent resources.</summary>
internal sealed class WindowAppearance : IDisposable
{
    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly ISettingsService _settings;
    private bool _disposed;

    public WindowAppearance(Window window, ISettingsService settings)
    {
        _window = window;
        _root = (FrameworkElement)window.Content;
        _settings = settings;
        _settings.SettingChanged += OnSettingChanged;
        _root.ActualThemeChanged += OnActualThemeChanged;
        Apply();
    }

    private void OnSettingChanged(object? sender, string key)
    {
        if (key != AppearancePreferences.SettingKey) return;
        if (_window.DispatcherQueue.HasThreadAccess) Apply();
        else _window.DispatcherQueue.TryEnqueueObserved(Apply);
    }

    private void Apply()
    {
        if (_disposed) return;
        _root.RequestedTheme = new AppearancePreferences(_settings).Read() switch
        {
            AppAppearance.Light => ElementTheme.Light,
            AppAppearance.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdateTitleBar();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => UpdateTitleBar();

    private void UpdateTitleBar()
    {
        // Use the native caption palette, including inactive and high-contrast states.
        _window.AppWindow.TitleBar.PreferredTheme = _root.ActualTheme == ElementTheme.Dark
            ? TitleBarTheme.Dark : TitleBarTheme.Light;
    }

    public void Dispose()
    {
        _disposed = true;
        _settings.SettingChanged -= OnSettingChanged;
        _root.ActualThemeChanged -= OnActualThemeChanged;
    }
}
