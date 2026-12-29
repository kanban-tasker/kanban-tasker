using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;
using System.ComponentModel;
using KanbanTasker.WinUI.Helpers;

namespace KanbanTasker.WinUI.Views;

public sealed partial class QuickTaskDialog : ContentDialog
{
    private int _columnLoadVersion;
    private bool _initialized;
    private bool _closed;
    private bool _saving;
    private bool _boardFlyoutOpen;
    private ReversibleListViewport? _boardViewport;

    public QuickTaskDialog(TaskScheduleViewModel viewModel, XamlRoot xamlRoot, DateTimeOffset? defaultDueDate = null)
    {
        ViewModel = viewModel;
        InitializeComponent();
        XamlRoot = xamlRoot;
        DueDatePicker.Date = defaultDueDate ?? DateTimeOffset.Now;
        DueTimePicker.Time = DateTimeOffset.Now.TimeOfDay;
        IsPrimaryButtonEnabled = false;
        Loaded += Dialog_Loaded;
        PrimaryButtonClick += Dialog_PrimaryButtonClick;
        Closing += (_, args) => args.Cancel = _saving;
        ViewModel.QuickColumnPicker.PropertyChanged += ColumnStateChanged;
        ViewModel.PropertyChanged += BoardStateChanged;
        ViewModel.QuickBoardWindowChanged += BoardWindowChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _columnLoadVersion++;
            _boardViewport?.Unloaded();
            ViewModel.PropertyChanged -= BoardStateChanged;
            ViewModel.QuickBoardWindowChanged -= BoardWindowChanged;
            ViewModel.QuickColumnPicker.PropertyChanged -= ColumnStateChanged;
            ViewModel.CancelQuickBoardReads();
        };
    }

    public TaskScheduleViewModel ViewModel { get; }
    private bool CanCreate() => !_closed && ViewModel.QuickColumnPicker.SelectedName is { } name
        && (!ViewModel.UsesAgendaPaging || ViewModel.CanUseQuickBoard && ViewModel.QuickColumnPicker.CanUseSelection(name));
    private void BoardStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_closed) return;
        BoardSelectionLabel.Text = ViewModel.SelectedQuickBoard?.Name ?? "Choose a board";
        IncrementalScroll.SetHasError(QuickBoardRows, !string.IsNullOrEmpty(ViewModel.QuickBoardError));
        if (!_saving) IsPrimaryButtonEnabled = CanCreate();
    }

    private void BoardWindowChanged(object? sender, EventArgs args)
    {
        var generation = ViewModel.QuickBoardWindowGeneration;
        _boardViewport?.WindowChanged(() => !_closed && ViewModel.OwnsQuickBoardWindow(generation));
    }

    private void QuickBoardRows_Loaded(object sender, RoutedEventArgs args)
    {
        _boardViewport ??= new(QuickBoardRows, row => (row as AgendaBoardSummaryDto)?.Id,
            () => ViewModel.VisibleQuickBoardId, ViewModel.CaptureQuickBoardAnchor,
            () => !_closed && _boardFlyoutOpen && ViewModel.OwnsQuickBoardWindow(ViewModel.QuickBoardWindowGeneration));
        _boardViewport.Loaded();
    }
    private void QuickBoardRows_Unloaded(object sender, RoutedEventArgs args) => _boardViewport?.Unloaded();
    private void BoardChoicesFlyout_Opened(object? sender, object args) => _boardFlyoutOpen = true;
    private void BoardChoicesFlyout_Closed(object? sender, object args) => _boardFlyoutOpen = false;

    private async void QuickBoardRows_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (_closed || _saving || args.ClickedItem is not AgendaBoardSummaryDto row) return;
        if (!await ViewModel.SelectQuickBoardAsync(row) || _closed) return;
        BoardChoicesFlyout.Hide();
        await RefreshColumnsAsync();
    }
    private void ColumnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (!_saving) IsPrimaryButtonEnabled = CanCreate();
    }
    private async void CloudColumnPicker_RefreshRequested(object? sender, EventArgs args)
    {
        if (!_saving && !_closed) await RefreshColumnsAsync(CloudColumnPicker.Query);
    }

    private async void Dialog_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        QuickBoardsMore.Visibility = ViewModel.UsesAgendaPaging ? Visibility.Visible : Visibility.Collapsed;
        BoardPicker.Visibility = ViewModel.UsesAgendaPaging ? Visibility.Collapsed : Visibility.Visible;
        CloudBoardPicker.Visibility = ViewModel.UsesAgendaPaging ? Visibility.Visible : Visibility.Collapsed;
        QuickColumnsMore.Visibility = Visibility.Collapsed;
        ColumnSearch.Visibility = Visibility.Collapsed;
        ColumnPicker.Visibility = ViewModel.UsesAgendaPaging ? Visibility.Collapsed : Visibility.Visible;
        CloudColumnPicker.Visibility = ViewModel.UsesAgendaPaging ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.HasLoadError)
        {
            ShowStatus(ViewModel.LoadErrorMessage, InfoBarSeverity.Error);
            return;
        }
        await ViewModel.RefreshQuickBoardsAsync();
        if (_closed) return;
        if (!ViewModel.UsesAgendaPaging) BoardPicker.SelectedIndex = ViewModel.QuickBoards.Count > 0 ? 0 : -1;
        _initialized = true;
        await RefreshColumnsAsync();
    }

    private async void BoardPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized) await RefreshColumnsAsync();
    }

    private void ColumnPicker_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        // The collapsed local picker must not clear a proved hosted selection.
        if (_closed || ViewModel.UsesAgendaPaging) return;
        ViewModel.QuickColumnPicker.SelectedName = ColumnPicker.SelectedItem as string;
    }

    private async Task RefreshColumnsAsync(string query = "")
    {
        var version = ++_columnLoadVersion;
        IsPrimaryButtonEnabled = false;
        ColumnPicker.IsEnabled = false;
        var board = ViewModel.UsesAgendaPaging ? ViewModel.SelectedQuickBoard : BoardPicker.SelectedItem as AgendaBoardSummaryDto;
        if (board is null)
        {
            if (!string.IsNullOrEmpty(ViewModel.QuickBoardError))
                ShowStatus(ViewModel.QuickBoardError, InfoBarSeverity.Error);
            else ShowStatus("Choose a board before adding a task.", InfoBarSeverity.Informational);
            return;
        }

        ShowStatus("Loading columns…", InfoBarSeverity.Informational);
        try
        {
            await ViewModel.RefreshQuickColumnsAsync(board, query);
            if (_closed || version != _columnLoadVersion) return;
            if (!ViewModel.UsesAgendaPaging)
                ColumnPicker.SelectedItem = ViewModel.QuickColumnPicker.SelectedName;
            ColumnPicker.IsEnabled = true;
            IsPrimaryButtonEnabled = CanCreate();
            DialogStatus.IsOpen = false;
        }
        catch (Exception ex)
        {
            if (!_closed && version == _columnLoadVersion)
                ShowStatus($"Columns could not load. {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var board = ViewModel.UsesAgendaPaging ? ViewModel.SelectedQuickBoard : BoardPicker.SelectedItem as AgendaBoardSummaryDto;
        if (_saving || board is null
            || ViewModel.QuickColumnPicker.SelectedName is not { } column || !CanCreate()) return;
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            ShowStatus("Enter a task title.", InfoBarSeverity.Informational);
            TitleBox.Focus(FocusState.Programmatic);
            return;
        }

        var deferral = args.GetDeferral();
        _saving = true;
        SetFormEnabled(false);
        IsPrimaryButtonEnabled = false;
        ShowStatus("Creating task…", InfoBarSeverity.Informational);
        try
        {
            args.Cancel = !await ViewModel.AddTaskAsync(
                board, column,
                TitleBox.Text, DescriptionBox.Text,
                PriorityPicker.SelectedItem?.ToString() ?? "None",
                DueDatePicker.Date, DueTimePicker.Time,
                ReminderPicker.SelectedItem?.ToString() ?? "None");
            if (args.Cancel) ShowStatus("Task could not be created. Please try again.", InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            if (!_closed) ShowStatus($"Task could not be created. {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _saving = false;
            if (!_closed)
            {
                SetFormEnabled(true);
                IsPrimaryButtonEnabled = CanCreate();
            }
            deferral.Complete();
        }
    }

    private void SetFormEnabled(bool enabled)
    {
        QuickColumnsMore.IsHitTestVisible = enabled;
        CloudColumnPicker.IsEnabled = enabled;
        BoardSelectionButton.IsEnabled = enabled;
        foreach (var control in new Control[] { BoardSearch, BoardPicker, ColumnPicker, ColumnSearch, TitleBox, DescriptionBox, PriorityPicker, DueDatePicker, DueTimePicker, ReminderPicker })
            control.IsEnabled = enabled;
    }

    private async void ColumnSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!_saving && !_closed) await RefreshColumnsAsync(sender.Text);
    }

    private async void MoreColumns_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _closed) return;
        await ViewModel.QuickColumnPicker.LoadMoreAsync();
        if (!_closed) IsPrimaryButtonEnabled = ViewModel.QuickColumnPicker.SelectedName is not null;
    }

    private async void RefreshColumns_Click(object sender, RoutedEventArgs e)
    {
        if (!_saving && !_closed) await RefreshColumnsAsync(ColumnSearch.Text);
    }

    private async void BoardSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_saving || _closed) return;
        IsPrimaryButtonEnabled = false;
        await ViewModel.RefreshQuickBoardsAsync(sender.Text);
        if (_closed) return;
        if (!ViewModel.UsesAgendaPaging) BoardPicker.SelectedIndex = ViewModel.QuickBoards.Count > 0 ? 0 : -1;
        await RefreshColumnsAsync();
    }
    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        DialogStatus.Message = message;
        DialogStatus.Severity = severity;
        DialogStatus.IsOpen = true;
    }
}
