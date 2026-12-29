using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView
{
    private BoardViewModel? _taskColumnPickerOwner;
    private PresentationTask? _taskColumnPickerDraft;
    private ConfiguredColumnPicker? _taskColumnPicker;
    private ReversibleListViewport? _taskColumnViewport;
    private AsyncRelayCommand? _taskColumnMore;
    private AsyncRelayCommand? _taskColumnPrevious;
    private bool _taskColumnWasLoading;
    private string _taskColumnLastError = string.Empty;

    private BoardViewModel? GetLocalTaskColumnOwner(BoardViewModel owner, bool usesTaskPages)
    {
        // Unloading alone must not leave a legacy two-way binding attached to a cloud draft.
        return usesTaskPages ? null : owner;
    }

    private async void TaskColumnFlyout_Opened(object sender, object args)
    {
        DetachTaskColumnPicker();

        var owner = ViewModel;

        if (!owner.IsPaneOpen)
            return;

        var picker = new ConfiguredColumnPicker();
        _taskColumnPickerOwner = owner;
        _taskColumnPickerDraft = owner.CurrentTask;
        _taskColumnPicker = picker;
        owner.PropertyChanged += TaskColumnOwner_PropertyChanged;
        picker.PropertyChanged += TaskColumnPicker_PropertyChanged;
        picker.WindowChanged += TaskColumnPicker_WindowChanged;
        TaskColumnChoices.ItemsSource = picker.Window.Items;
        _taskColumnMore = new(() => picker.LoadMoreAsync(), () => OwnsTaskColumnPicker() && picker.CanLoadMore);
        _taskColumnPrevious = new(() => picker.LoadPreviousAsync(), () => OwnsTaskColumnPicker() && picker.CanLoadPrevious);
        IncrementalScroll.SetCommand(TaskColumnChoices, _taskColumnMore);
        IncrementalScroll.SetPreviousCommand(TaskColumnChoices, _taskColumnPrevious);
        _taskColumnViewport = new(TaskColumnChoices, row => (row as ConfiguredColumnDto)?.Id,
            () => picker.VisibleColumnId, picker.CaptureViewport, OwnsTaskColumnPicker);
        _taskColumnViewport.Loaded();
        TaskColumnChoices.Focus(FocusState.Programmatic);

        var initialFocus = TaskColumnChoices.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        await ReadTaskColumnsAsync(owner, picker);

        if (OwnsTaskColumnPicker() && ReferenceEquals(_taskColumnPicker, picker))
            FocusCurrentTaskColumn(picker, initialFocus);
    }

    private async Task ReadTaskColumnsAsync(BoardViewModel owner, ConfiguredColumnPicker picker)
    {
        await owner.InitializeTaskColumnPickerAsync(picker);

        if (ReferenceEquals(_taskColumnPicker, picker))
            UpdateTaskColumnPickerState();
    }

    private void FocusCurrentTaskColumn(ConfiguredColumnPicker picker, object? initialFocus)
    {
        if (picker.Window.Items.Count == 0 || TaskColumnChoices.XamlRoot is null
            || !ReferenceEquals(FocusManager.GetFocusedElement(TaskColumnChoices.XamlRoot), initialFocus))
            return;

        var target = picker.Window.Items.FirstOrDefault(row => row.Id == picker.SelectedColumn?.Id) ?? picker.Window.Items[0];
        TaskColumnChoices.ScrollIntoView(target);
        TaskColumnChoices.UpdateLayout();

        if (TaskColumnChoices.ContainerFromItem(target) is ListViewItem row)
            row.Focus(FocusState.Programmatic);
    }

    private bool OwnsTaskColumnPicker() => _taskColumnPickerOwner is { IsPaneOpen: true } owner
        && ReferenceEquals(ViewModel, owner) && ReferenceEquals(owner.CurrentTask, _taskColumnPickerDraft);

    private void TaskColumnPicker_WindowChanged(object? sender, EventArgs args)
    {
        if (_taskColumnPicker is not { } picker)
            return;

        var generation = picker.WindowGeneration;
        _taskColumnViewport?.WindowChanged(() => ReferenceEquals(_taskColumnPicker, picker) && picker.OwnsWindow(generation));
    }

    private void TaskColumnPicker_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _taskColumnPicker))
            UpdateTaskColumnPickerState();
    }

    private void UpdateTaskColumnPickerState()
    {
        var picker = _taskColumnPicker;
        var isLoading = picker?.IsLoading == true;
        var error = picker?.Error ?? string.Empty;
        var loadingStarted = isLoading && !_taskColumnWasLoading;
        var errorChanged = error.Length > 0 && error != _taskColumnLastError;
        _taskColumnWasLoading = isLoading;
        _taskColumnLastError = error;

        TaskColumnLoading.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        TaskColumnError.Text = error;
        TaskColumnErrorPanel.Visibility = error.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        TaskColumnRetry.IsEnabled = picker?.IsLoading == false && OwnsTaskColumnPicker();
        IncrementalScroll.SetHasError(TaskColumnChoices, !string.IsNullOrEmpty(picker?.Error));
        _taskColumnMore?.NotifyCanExecuteChanged();
        _taskColumnPrevious?.NotifyCanExecuteChanged();

        // LiveSetting declares priority; the event announces the updated, visible status.
        if (loadingStarted)
            AnnounceTaskColumnStatus(picker, TaskColumnLoading);

        if (errorChanged)
            AnnounceTaskColumnStatus(picker, TaskColumnError);
    }

    private void AnnounceTaskColumnStatus(ConfiguredColumnPicker? picker, TextBlock status)
    {
        if (picker is null || !ReferenceEquals(_taskColumnPicker, picker) || !OwnsTaskColumnPicker()
            || !status.IsLoaded || status.XamlRoot is null || status.Visibility != Visibility.Visible
            || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            return;

        var peer = FrameworkElementAutomationPeer.FromElement(status)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(status);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void TaskColumnRetry_Click(object sender, RoutedEventArgs args)
    {
        if (OwnsTaskColumnPicker() && _taskColumnPicker is { IsLoading: false } picker)
            await ReadTaskColumnsAsync(_taskColumnPickerOwner!, picker);
    }

    private void TaskColumnOwner_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!OwnsTaskColumnPicker())
            TaskColumnFlyout.Hide();
    }

    private void TaskColumnChoices_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (!OwnsTaskColumnPicker() || args.ClickedItem is not ConfiguredColumnDto row
            || _taskColumnPicker?.TrySelect(row) != true)
            return;

        // Browsing or replacing a bounded page never changes the unsaved selection.
        _taskColumnPickerDraft!.Category = row.Name;
        TaskColumnFlyout.Hide();
    }

    private void TaskColumnFlyout_Closed(object sender, object args) => DetachTaskColumnPicker();

    private void TaskColumnChoices_Unloaded(object sender, RoutedEventArgs args) => DetachTaskColumnPicker();

    private void DetachTaskColumnPicker()
    {
        _taskColumnViewport?.Unloaded();
        _taskColumnViewport = null;

        if (_taskColumnPickerOwner is { } owner)
            owner.PropertyChanged -= TaskColumnOwner_PropertyChanged;

        if (_taskColumnPicker is { } picker)
        {
            picker.PropertyChanged -= TaskColumnPicker_PropertyChanged;
            picker.WindowChanged -= TaskColumnPicker_WindowChanged;
            picker.Dispose();
        }

        if (TaskColumnChoices is { } choices)
        {
            IncrementalScroll.SetCommand(choices, null);
            IncrementalScroll.SetPreviousCommand(choices, null);
            choices.ItemsSource = null;
        }

        _taskColumnPicker = null;
        _taskColumnPickerOwner = null;
        _taskColumnPickerDraft = null;
        _taskColumnMore = null;
        _taskColumnPrevious = null;
        _taskColumnWasLoading = false;
        _taskColumnLastError = string.Empty;
    }
}
