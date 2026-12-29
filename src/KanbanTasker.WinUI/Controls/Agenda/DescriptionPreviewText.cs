using System;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Controls;

/// <summary>Local presentation preference; changing the clamp never reloads task data.</summary>
public static class DescriptionPreviewText
{
    public static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached("Scope", typeof(string),
        typeof(DescriptionPreviewText), new PropertyMetadata(null, ScopeChanged));
    public static string GetScope(DependencyObject target) => (string)target.GetValue(ScopeProperty);
    public static void SetScope(DependencyObject target, string value) => target.SetValue(ScopeProperty, value);
    private static void ScopeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not TextBlock text || !Enum.TryParse<DescriptionPreviewScope>(args.NewValue as string, out var scope)) return;
        var settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
        void Update() => text.MaxLines = new DescriptionPreviewPreferences(settings).Read(scope);
        void Changed(object? _, string key) { if (key == DescriptionPreviewPreferences.Key(scope)) Update(); }
        text.Loaded += (_, _) => { settings.SettingChanged -= Changed; settings.SettingChanged += Changed; Update(); };
        text.Unloaded += (_, _) => settings.SettingChanged -= Changed;
        Update();
    }
}
