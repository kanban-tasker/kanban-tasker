using KanbanTasker.Presentation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Devices.Input;

namespace KanbanTasker.WinUI.Controls;

public sealed partial class AgendaTaskRow : UserControl
{
    private readonly AgendaChecklistCoordinator _coordinator = App.Current.ServiceHost.Services.GetRequiredService<AgendaChecklistCoordinator>();
    private readonly AgendaDisplayPreferences _preferences = App.Current.ServiceHost.Services.GetRequiredService<AgendaDisplayPreferences>();
    private readonly ISettingsService _settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
    private AgendaChecklistState? _state;
    private TaskCalendarItem? _boundItem;
    private bool _observing, _expanded, _tagsExpanded, _visible;
    private readonly DispatcherTimer _loadingDelay = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private bool _showLoading;
    private string _announcement = "";
    private long _viewportInput;
    private static readonly double StepHitSize = PointerDevice.GetPointerDevices().Any(device => device.PointerDeviceType == PointerDeviceType.Touch) ? 44 : 32;
    private readonly Dictionary<int, (StackPanel Row, CheckBox Check, TextBlock Text)> _stepRows = [];
    public event EventHandler<TaskCalendarItem>? TaskInvoked;
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(nameof(Item), typeof(TaskCalendarItem), typeof(AgendaTaskRow),
        new PropertyMetadata(null, (sender, _) => ((AgendaTaskRow)sender).BindItem()));
    public TaskCalendarItem? Item { get => (TaskCalendarItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public static readonly DependencyProperty AgendaPageProperty = DependencyProperty.Register(nameof(AgendaPage), typeof(AgendaDisplayPage), typeof(AgendaTaskRow), new PropertyMetadata(AgendaDisplayPage.Overview));
    public AgendaDisplayPage AgendaPage { get => (AgendaDisplayPage)GetValue(AgendaPageProperty); set => SetValue(AgendaPageProperty, value); }
    private bool Detailed => _preferences.Read(AgendaPage) == AgendaDisplayMode.Detailed;

    public AgendaTaskRow()
    {
        InitializeComponent();
        _loadingDelay.Tick += (_, _) => { _loadingDelay.Stop(); _showLoading = true; RenderChecklist(); };
        Loaded += (_, _) => { _settings.SettingChanged += SettingsChanged; BindItem(); };
        Unloaded += (_, _) => { _settings.SettingChanged -= SettingsChanged; Detach(); VisualStateManager.GoToState(this, "Normal", false); };
        EffectiveViewportChanged += (sender, e) =>
        {
            _visible = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0;
            _ = UiTask.ObserveAsync(UpdateObservationAsync());
        };
        StepsScroll.ViewChanged += (_, _) => CaptureStep();
        PointerWheelChanged += (_, _) => _viewportInput++;
        PointerPressed += (_, _) => _viewportInput++;
        KeyDown += (_, _) => _viewportInput++;
        SizeChanged += (_, _) => { RenderLayout(); RenderTags(); RenderChecklist(); };
        ActualThemeChanged += (_, _) => RenderDue();
    }
    private void SettingsChanged(object? sender, string key)
    { if (key == AgendaDisplayPreferences.Key(AgendaPage)) { _ = UiTask.ObserveAsync(UpdateObservationAsync()); Render(); } }
    private void BindItem()
    {
        Detach(); _expanded = _tagsExpanded = false;
        if (!IsLoaded || Item is null) return;
        _state = _coordinator.Get(Item);
        _boundItem = Item;
        _boundItem.PropertyChanged += ItemChanged;
        _state.PropertyChanged += StateChanged;
        _ = UiTask.ObserveAsync(UpdateObservationAsync()); Render();
    }
    private void Detach()
    {
        _loadingDelay.Stop();
        _showLoading = false;
        _announcement = "";
        if (_boundItem is not null) _boundItem.PropertyChanged -= ItemChanged;
        _boundItem = null;
        if (_state is not null) { _state.PropertyChanged -= StateChanged; if (_observing) _coordinator.Release(_state, _expanded); _coordinator.Detach(_state); }
        _state = null; _observing = false;
    }
    private async Task UpdateObservationAsync()
    {
        if (_state is null) return;
        var shouldObserve = IsLoaded && _visible && Detailed && _state.Total > 0;
        if (_observing == shouldObserve) return;
        _observing = shouldObserve;
        if (shouldObserve) await _state.ObserveAsync(_expanded);
        else _coordinator.Release(_state, _expanded);
    }
    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // One state notification updates all bound fields; avoid rebuilding the visual rows eight times.
        if (e.PropertyName == nameof(AgendaChecklistState.Window)) RenderChecklist();
    }
    private void ItemChanged(object? sender, PropertyChangedEventArgs e) => RenderDue();
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void Render()
    {
        if (Item is not { } item) return;
        TitleText.Text = item.Title; TitleText.MaxLines = Detailed ? 2 : 1;
        PriorityBar.Background = (Brush)new Converters.Text.StringToColorConverter().Convert(item.Priority, typeof(Brush), null!, "");
        AutomationProperties.SetName(TitleButton, $"Open task: {item.Title}");
        DescriptionText.Text = item.Description;
        DescriptionText.Visibility = Show(Detailed && !string.IsNullOrWhiteSpace(item.Description));
        ContextText.Text = $"{item.ContextName} · {item.Column}";
        RenderDue();
        PriorityText.Text = item.Priority;
        PriorityBadge.Visibility = Show(item.HasPriority);
        RenderLayout(); RenderTags(); RenderChecklist();
    }
    private void ContentDetails_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ContextText.MaxWidth = Math.Max(40, e.NewSize.Width);
        RenderTags();
    }
    private void RenderLayout()
    {
        var sideDate = !Detailed && Item?.DueAt.HasValue == true && ActualWidth >= 650;
        Grid.SetColumnSpan(ContentDetails, sideDate ? 1 : 2);
        Grid.SetRow(FooterPanel, sideDate ? 0 : 2);
        Grid.SetRowSpan(FooterPanel, sideDate ? 3 : 1);
        Grid.SetColumn(FooterPanel, sideDate ? 1 : 0);
        Grid.SetColumnSpan(FooterPanel, sideDate ? 1 : 2);
        FooterPanel.Margin = sideDate ? new Thickness(24, 0, 0, 0) : new Thickness(0, 4, 0, 0);
        FooterPanel.VerticalAlignment = sideDate ? VerticalAlignment.Center : VerticalAlignment.Top;
        // Reserve equal space above and below the date when priority occupies the top-right.
        DuePanel.Margin = sideDate && Item?.HasPriority == true ? new Thickness(0, 28, 0, 28) : new Thickness(0);
        DuePanel.MaxWidth = sideDate ? 240 : Math.Max(40, ActualWidth - 52);
        DueText.TextAlignment = DueStatusText.TextAlignment = sideDate ? Microsoft.UI.Xaml.TextAlignment.Right : Microsoft.UI.Xaml.TextAlignment.Left;
        ContextText.TextWrapping = Detailed ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ContextText.TextTrimming = TextTrimming.CharacterEllipsis;
    }
    private void RenderDue()
    {
        if (Item is not { } item) return;
        DueText.Text = item.DueAt.HasValue ? item.DueText : "";
        DuePanel.Visibility = Show(item.DueAt.HasValue);
        var status = item.GetDueStatus(DateTimeOffset.Now);
        DueStatusText.Text = status.Label;
        DueStatusText.Visibility = Show(DueStatusText.Text.Length > 0);
        DueStatusText.Style = DueText.Style = (Style)App.Current.Resources[status.IsOverdue
            ? "CriticalTextStyle" : "SecondaryTextStyle"];
    }
    private void RenderChecklist()
    {
        if (_state is not { } state) return;
        ProgressText.Text = $"Checklist · {state.Completed}/{state.Total}";
        ProgressBadge.Visibility = Show(Detailed && state.Total > 0);
        CompactProgressText.Text = $"{state.Completed}/{state.Total} steps complete";
        CompactProgressGroup.Visibility = Show(!Detailed && state.Total > 0);
        AutomationProperties.SetName(CompactProgressText, state.Progress);
        AutomationProperties.SetName(ProgressText, state.Progress);
        ToolTipService.SetToolTip(ProgressBadge, state.Progress);
        FooterPanel.Visibility = Show(Item?.DueAt.HasValue == true);
        StepsScroll.Visibility = Show(Detailed && state.Total > 0);
        var steps = Detailed ? (_expanded ? state.Window.Items.ToArray() : state.Preview.ToArray()) : [];
        var keys = steps.Select(step => step.Id).ToHashSet();
        foreach (var id in _stepRows.Keys.Where(id => !keys.Contains(id)).ToArray()) { StepsPanel.Children.Remove(_stepRows[id].Row); _stepRows.Remove(id); }
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (!_stepRows.TryGetValue(step.Id, out var row))
            {
                var check = new CheckBox { MinWidth = StepHitSize, MinHeight = StepHitSize, Width = StepHitSize, Padding = new Thickness(0), Tag = step.Id };
                check.Click += Step_Click;
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                panel.Children.Add(check); panel.Children.Add(text);
                row = (panel, check, text); _stepRows.Add(step.Id, row);
                StepsPanel.Children.Insert(i, panel);
            }
            var currentIndex = StepsPanel.Children.IndexOf(row.Row);
            if (currentIndex != i)
            {
                StepsPanel.Children.RemoveAt(currentIndex);
                StepsPanel.Children.Insert(i, row.Row);
            }
            row.Check.IsChecked = step.IsComplete;
            // Keep keyboard focus during a pending save; Step_Click still rejects further mutations.
            row.Check.IsEnabled = state.CanToggle || state.IsPending;
            AutomationProperties.SetHelpText(row.Check, state.IsPending ? "Saving step" : "");
            AutomationProperties.SetName(row.Check, $"{(step.IsComplete ? "Mark incomplete" : "Complete")}: {step.Title}");
            row.Text.Text = step.Title; row.Text.Opacity = step.IsComplete ? .65 : 1;
            row.Text.MaxWidth = Math.Max(60, ActualWidth - 100);
        }
        RenderChecklistStatus(state);
        RetryButton.Visibility = Show(Detailed && (state.Window.HasError || state.Status.Length > 0 && !state.IsPending));
        RetryButton.IsEnabled = !state.IsPending && !state.Window.IsLoading;
        ExpandButton.Visibility = Show(Detailed && state.Total > 3);
        ExpandButton.Content = _expanded ? "Show less" : $"+{Math.Max(0, state.Total - 3)} more";
        AutomationProperties.SetName(ExpandButton, _expanded ? "Show fewer checklist steps" : $"Show {Math.Max(0, state.Total - 3)} more checklist steps");
        PreviousButton.Visibility = Show(Detailed && _expanded && state.Window.HasEarlierResults);
        NextButton.Visibility = Show(Detailed && _expanded && state.Window.HasMore);
        PreviousButton.IsEnabled = NextButton.IsEnabled = !state.IsPending && !state.IsUncertain && !state.Window.IsLoading;
        ChecklistActions.Visibility = Show(ExpandButton.Visibility == Visibility.Visible || RetryButton.Visibility == Visibility.Visible);
        ChecklistPaging.Visibility = Show(PreviousButton.Visibility == Visibility.Visible || NextButton.Visibility == Visibility.Visible);
    }
    private void RenderChecklistStatus(AgendaChecklistState state)
    {
        var initialLoading = Detailed && state.Window.IsLoading && state.Window.Items.Count == 0;
        if (!initialLoading) { _loadingDelay.Stop(); _showLoading = false; }
        else if (!_showLoading && !_loadingDelay.IsEnabled) _loadingDelay.Start();

        // Fast reads and saves keep the row still. Errors remain visible and slow initial reads get feedback.
        var error = state.IsPending ? "" : state.Status;
        StatusText.Text = error.Length > 0 ? error : _showLoading ? "Loading steps…" : "";
        StatusText.Visibility = Show(Detailed && StatusText.Text.Length > 0);
        var announcement = state.IsPending ? "Saving step" : error;
        if (announcement == _announcement) return;
        _announcement = announcement;
        if (!Detailed || announcement.Length == 0) return;
        var peer = FrameworkElementAutomationPeer.FromElement(this) ?? new FrameworkElementAutomationPeer(this);
        peer.RaiseNotificationEvent(AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent, announcement, "AgendaChecklist");
    }
    private async void Step_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: int id } check || _state is not { } state) return;
        if (!state.CanToggle)
        {
            check.IsChecked = (state.Window.Items.FirstOrDefault(step => step.Id == id)
                ?? state.Preview.FirstOrDefault(step => step.Id == id))?.IsComplete == true;
            return;
        }
        await state.ToggleAsync(id, check.IsChecked == true);
    }
    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        for (var node = e.OriginalSource as DependencyObject; node is not null && node != this; node = VisualTreeHelper.GetParent(node))
            if (node is ButtonBase) return;
        OpenTask();
    }
    private void CardSurface_PointerEntered(object sender, PointerRoutedEventArgs e) => VisualStateManager.GoToState(this, "PointerOver", false);
    private void CardSurface_PointerExited(object sender, PointerRoutedEventArgs e) => VisualStateManager.GoToState(this, "Normal", false);
    private void Title_Click(object sender, RoutedEventArgs e) {  OpenTask(); }
    private void OpenTask() { if (Item is { } item) TaskInvoked?.Invoke(this, item); }
    private async void Expand_Click(object sender, RoutedEventArgs e) {  _expanded = !_expanded; if (_state is { } state) await state.SetExpandedAsync(_expanded); RenderChecklist(); }
    private async void Retry_Click(object sender, RoutedEventArgs e) {  if (_state is { } state) await state.RefreshAsync(); }
    private async void Next_Click(object sender, RoutedEventArgs e) => await PageStepsAsync(false);
    private async void Previous_Click(object sender, RoutedEventArgs e) => await PageStepsAsync(true);
    private async Task PageStepsAsync(bool previous)
    {
        CaptureStep();
        if (_state is not { } state) return;
        var id = state.VisibleStepId;
        var input = _viewportInput;
        var offset = id is int key && _stepRows.TryGetValue(key, out var row)
            ? row.Row.TransformToVisual(StepsScroll).TransformPoint(new Point()).Y : 0;
        await state.MoreAsync(previous);
        DispatcherQueue.TryEnqueueObserved(() =>
        {
            if (!IsLoaded || _state != state || input != _viewportInput || id is not int key
                || !_stepRows.TryGetValue(key, out var retained)) return;
            StepsPanel.UpdateLayout();
            var delta = retained.Row.TransformToVisual(StepsScroll).TransformPoint(new Point()).Y - offset;
            StepsScroll.ChangeView(null, StepsScroll.VerticalOffset + delta, null, true);
        });
    }
    private void CaptureStep()
    {
        if (_state is null || !_expanded) return;
        foreach (var pair in _stepRows)
            if (pair.Value.Row.TransformToVisual(StepsScroll).TransformPoint(new Point()).Y + pair.Value.Row.ActualHeight > 0)
            { _state.VisibleStepId = pair.Key; break; }
    }
    private void Tags_Click(object sender, RoutedEventArgs e) {  _tagsExpanded = !_tagsExpanded; RenderTags(); }
    private void RenderTags()
    {
        TagsPanel.Children.Clear();
        var tags = (Item?.Task.Tags ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var width = Math.Max(80, ContentDetails.ActualWidth > 0 ? ContentDetails.ActualWidth : ActualWidth - 48);
        var maximumRows = Detailed ? _tagsExpanded ? 50 : 2 : 1;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        TagsPanel.Children.Add(line);
        var remaining = width - 48;
        var shown = 0;
        foreach (var tag in tags.Take(50))
        {
            var metadata = Item?.Task.TagDisplay?.FirstOrDefault(entry => entry.RawName == tag && entry.WorkspaceId == Item.WorkspaceId);
            var label = new TextBlock { Text = metadata?.Name ?? tag, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(30, Math.Min(220, width - 78)) };
            var color = metadata?.ColorHex ?? ListItemCard.FallbackTagColorHex;
            label.Foreground = (Brush)new Converters.HexColorToBrushConverter().Convert(AgendaTagContrast.Foreground(color), typeof(Brush), null!, "");
            var chip = new Border { Child = label, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(10),
                Background = (Brush)new Converters.HexColorToBrushConverter().Convert(color, typeof(Brush), null!, "") };
            chip.Measure(new Size(width - 48, double.PositiveInfinity));
            var needed = chip.DesiredSize.Width + 4;
            if (needed > remaining && line.Children.Count > 0)
            {
                if (TagsPanel.Children.Count >= maximumRows) break;
                line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                TagsPanel.Children.Add(line); remaining = width - 48;
            }
            line.Children.Add(chip); remaining -= needed; shown++;
        }
        if (shown < tags.Length) line.Children.Add(new TextBlock { Text = $"+{tags.Length - shown}", VerticalAlignment = VerticalAlignment.Center });
        TagsPanel.Visibility = Show(tags.Length > 0);
        TagsScroll.Visibility = Show(tags.Length > 0);
        TagsButton.Visibility = Show(Detailed && (_tagsExpanded || shown < tags.Length)); TagsButton.Content = _tagsExpanded ? "Show fewer tags" : "Show tags";
    }
}
