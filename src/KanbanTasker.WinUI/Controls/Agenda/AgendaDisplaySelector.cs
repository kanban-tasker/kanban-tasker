using System;
using System.Collections.Generic;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KanbanTasker.WinUI.Controls;

public sealed class AgendaDisplaySelector : ComboBox
{
    private readonly AgendaDisplayPreferences _preferences = App.Current.ServiceHost.Services.GetRequiredService<AgendaDisplayPreferences>();
    private readonly ISettingsService _settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
    private bool _updating;
    public static readonly DependencyProperty AgendaPageProperty = DependencyProperty.Register(nameof(AgendaPage), typeof(AgendaDisplayPage),
        typeof(AgendaDisplaySelector), new PropertyMetadata(AgendaDisplayPage.Overview, (sender, _) => ((AgendaDisplaySelector)sender).Update()));
    public AgendaDisplayPage AgendaPage { get => (AgendaDisplayPage)GetValue(AgendaPageProperty); set => SetValue(AgendaPageProperty, value); }
    public AgendaDisplaySelector()
    {
        ItemsSource = new[] { AgendaDisplayMode.Compact, AgendaDisplayMode.Detailed };
        MinWidth = 140;
        Header = "View";
        Loaded += (_, _) => { _settings.SettingChanged += Changed; Update(); };
        Unloaded += (_, _) => _settings.SettingChanged -= Changed;
        SelectionChanged += (_, _) =>
        {
            if (_updating || SelectedItem is not AgendaDisplayMode mode) return;
            DependencyObject root = this;
            while (VisualTreeHelper.GetParent(root) is { } parent && root is not Page) root = parent;
            var anchors = new List<(ListView List, ScrollViewer Scroll, AgendaListViewport.TaskViewport Anchor)>();
            foreach (var list in Descendants<ListView>(root))
                foreach (var scroll in Descendants<ScrollViewer>(list))
                    if (AgendaListViewport.CaptureFirstVisibleTask(list, scroll) is { } anchor) { anchors.Add((list, scroll, anchor)); break; }
            _preferences.Write(AgendaPage, mode);
            DispatcherQueue.TryEnqueueObserved(() => { foreach (var entry in anchors) AgendaListViewport.RestoreTask(entry.List, entry.Scroll, entry.Anchor); });
        };
    }
    private void Changed(object? sender, string key) { if (key == AgendaDisplayPreferences.Key(AgendaPage)) Update(); }
    private void Update()
    {
        _updating = true;
        SelectedItem = _preferences.Read(AgendaPage);
        AutomationProperties.SetName(this, $"{AgendaPage} task view");
        _updating = false;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
