using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using KanbanTasker.Shared.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using WinRT.Interop;
using KanbanTasker.WinUI.Helpers;

namespace KanbanTasker.WinUI.Views
{
    public sealed partial class TaskCalendarView : Page
    {
        private const double StackedCalendarLayoutBreakpoint = 820;

        private readonly DispatcherTimer _clockTimer = new();
        private AppWindowPresenterKind? _previousPresenterKind;
        private bool? _isStackedCalendarLayout;
        private ScrollViewer? _todayScroll;
        private ScrollViewer? _dateScroll;
        private readonly QueuedViewportRestore _todayRestore = new();
        private readonly QueuedViewportRestore _dateRestore = new();
        private AgendaListViewport.TaskViewport? _todayViewport;
        private AgendaListViewport.TaskViewport? _dateViewport;

        public TaskScheduleViewModel ViewModel => (TaskScheduleViewModel)DataContext;

        public TaskCalendarView()
        {
            InitializeComponent();
            SizeChanged += (_, e) =>
            {
                AgendaSplitView.OpenPaneLength = Math.Min(560, Math.Max(0, e.NewSize.Width));
                var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
                CalendarRootGrid.Padding = new Thickness(inset, 8, inset, 24);
            };
            DataContext = App.Current.ServiceHost.Services.GetRequiredService<TaskScheduleViewModel>();
            IncrementalScroll.SetUserIntentObserver(TodayTasksListView, _todayRestore.ObserveUserIntent);
            IncrementalScroll.SetUserIntentObserver(SelectedDateTasksListView, _dateRestore.ObserveUserIntent);
            Loaded += TaskCalendarView_Loaded;
            Unloaded += TaskCalendarView_Unloaded;
        }

        private async void TaskCalendarView_Loaded(object sender, RoutedEventArgs e)
        {
            _agendaSummaries?.Dispose();
            _agendaSummaries = App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Presentation.Services.AgendaChecklistCoordinator>()
                .BindSummaryWindows(ViewModel.TodayPages, ViewModel.DatePages);
            ViewModel.TodayWindowChanged += TodayWindowChanged;
            ViewModel.DateWindowChanged += DateWindowChanged;
            _todayScroll = FindTaskScrollViewer(TodayTasksListView);
            _dateScroll = FindTaskScrollViewer(SelectedDateTasksListView);
            if (_todayScroll is not null) _todayScroll.ViewChanged += CalendarBodyScroller_ViewChanged;
            if (_dateScroll is not null) _dateScroll.ViewChanged += CalendarBodyScroller_ViewChanged;
            await ViewModel.RefreshAsync();
            TaskDatePicker.SelectedDates.Clear();
            TaskDatePicker.SelectedDates.Add(ViewModel.SelectedDate);
            var settings = App.Current.ServiceHost.Services.GetService<ISettingsService>();
            if (settings?.Get("OpenCalendarFullScreen", false) == true)
            {
                SetFullScreen(true);
            }

            _clockTimer.Interval = TimeSpan.FromSeconds(1);
            _clockTimer.Tick += ClockTimer_Tick;
            _clockTimer.Start();

            if (CalendarBodyScroller.ActualWidth > 0)
            {
                ApplyCalendarBodyLayout(CalendarBodyScroller.ActualWidth);
            }
        }

        private void TaskCalendarView_Unloaded(object sender, RoutedEventArgs e)
        {
            _agendaSummaries?.Dispose();
            _agendaSummaries = null;
            _todayRestore.ObserveUserIntent();
            _dateRestore.ObserveUserIntent();
            _todayViewport = _dateViewport = null;
            if (_todayScroll is not null) _todayScroll.ViewChanged -= CalendarBodyScroller_ViewChanged;
            if (_dateScroll is not null) _dateScroll.ViewChanged -= CalendarBodyScroller_ViewChanged;
            ViewModel.TodayWindowChanged -= TodayWindowChanged;
            ViewModel.DateWindowChanged -= DateWindowChanged;
            ViewModel.CancelAgendaReads();
            _clockTimer.Stop();
            _clockTimer.Tick -= ClockTimer_Tick;
            if (_previousPresenterKind != null)
            {
                SetFullScreen(false);
            }
        }

        private IDisposable? _agendaSummaries;

        private void ClockTimer_Tick(object? sender, object e)
        {
            ViewModel.UpdateClock();
        }

        private void CalendarView_SelectedDatesChanged(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
        {
            if (args.AddedDates.Count > 0)
            {
                ViewModel.SelectedDate = args.AddedDates[0];
            }
        }

        private void CalendarBodyScroller_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyCalendarBodyLayout(e.NewSize.Width);
        }

        private void CalendarBodyScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (!_todayRestore.IsQueued && _todayScroll is { } todayScroll
                && AgendaListViewport.CaptureFirstVisibleTask(TodayTasksListView, todayScroll) is { } today)
            {
                _todayViewport = today;
                ViewModel.CaptureTodayTaskAnchor(today.TaskId);
            }
            if (!_dateRestore.IsQueued && _dateScroll is { } dateScroll
                && AgendaListViewport.CaptureFirstVisibleTask(SelectedDateTasksListView, dateScroll) is { } date)
            {
                _dateViewport = date;
                ViewModel.CaptureDateTaskAnchor(date.TaskId);
            }
        }

        private void TodayWindowChanged(object? sender, EventArgs args)
        {
            if (sender is not TaskScheduleViewModel owner || !ReferenceEquals(owner, DataContext)
                || _todayViewport is not { } viewport || owner.VisibleTodayTaskId != viewport.TaskId) return;
            _todayRestore.Queue(callback => TodayTasksListView.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!ReferenceEquals(owner, DataContext) || owner.VisibleTodayTaskId != viewport.TaskId) return;
                AgendaListViewport.RestoreTask(TodayTasksListView, _todayScroll, viewport);
            });
        }

        private void DateWindowChanged(object? sender, EventArgs args)
        {
            if (sender is not TaskScheduleViewModel owner || !ReferenceEquals(owner, DataContext)
                || _dateViewport is not { } viewport || owner.VisibleDateTaskId != viewport.TaskId) return;
            _dateRestore.Queue(callback => SelectedDateTasksListView.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!ReferenceEquals(owner, DataContext) || owner.VisibleDateTaskId != viewport.TaskId) return;
                AgendaListViewport.RestoreTask(SelectedDateTasksListView, _dateScroll, viewport);
            });
        }

        private static ScrollViewer? FindTaskScrollViewer(DependencyObject node)
        {
            if (node is ScrollViewer scroll) return scroll;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                if (FindTaskScrollViewer(VisualTreeHelper.GetChild(node, index)) is { } child) return child;
            return null;
        }

        private void ApplyCalendarBodyLayout(double availableWidth)
        {
            var useStackedLayout = availableWidth < StackedCalendarLayoutBreakpoint;
            if (_isStackedCalendarLayout == useStackedLayout)
            {
                return;
            }

            _isStackedCalendarLayout = useStackedLayout;

            CalendarBodyGrid.ColumnSpacing = useStackedLayout ? 0 : 20;
            CalendarBodyLeftColumn.Width = useStackedLayout
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(360);
            CalendarBodyRightColumn.Width = useStackedLayout
                ? new GridLength(0)
                : new GridLength(1, GridUnitType.Star);

            ApplyCalendarHeaderLayout(useStackedLayout);

            Grid.SetRow(CalendarLeftColumn, 0);
            Grid.SetColumn(CalendarLeftColumn, 0);
            Grid.SetRowSpan(CalendarLeftColumn, 1);

            Grid.SetRow(SelectedDayCard, useStackedLayout ? 1 : 0);
            Grid.SetColumn(SelectedDayCard, useStackedLayout ? 0 : 1);
            Grid.SetRowSpan(SelectedDayCard, useStackedLayout ? 1 : 2);
        }

        private void ApplyCalendarHeaderLayout(bool useStackedLayout)
        {
            Grid.SetColumnSpan(CalendarHeaderTitle, useStackedLayout ? 2 : 1);
            Grid.SetRow(CalendarHeaderActions, useStackedLayout ? 1 : 0);
            Grid.SetColumn(CalendarHeaderActions, useStackedLayout ? 0 : 1);
            Grid.SetColumnSpan(CalendarHeaderActions, useStackedLayout ? 2 : 1);
            CalendarHeaderActions.HorizontalAlignment = useStackedLayout ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            CalendarHeaderActions.Margin = useStackedLayout ? new Thickness(0) : new Thickness(16, 0, 0, 0);
        }

        private async void AddTaskButton_Click(object sender, RoutedEventArgs e)
        {
            await ViewModel.RefreshAsync();
            var dialog = new QuickTaskDialog(ViewModel, XamlRoot, ViewModel.SelectedDate);
            await dialog.ShowAsync();
        }

        private async void TodayTasksListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is TaskCalendarItem item)
            {
                await ViewModel.OpenTaskAsync(item);
            }
        }

        private async void SelectedDateTasksListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is TaskCalendarItem item)
            {
                await ViewModel.OpenTaskAsync(item);
            }
        }

        private void FullScreenToggle_Click(object sender, RoutedEventArgs e)
        {
            SetFullScreen(FullScreenToggle.IsChecked == true);
        }

        private void SetFullScreen(bool isFullScreen)
        {
            if (App.MainWindow == null)
            {
                return;
            }

            var appWindow = GetAppWindow();
            if (isFullScreen)
            {
                _previousPresenterKind ??= appWindow.Presenter.Kind;
                appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                FullScreenToggle.IsChecked = true;
            }
            else
            {
                appWindow.SetPresenter(_previousPresenterKind ?? AppWindowPresenterKind.Default);
                _previousPresenterKind = null;
                FullScreenToggle.IsChecked = false;
            }
        }

        private static AppWindow GetAppWindow()
        {
            var windowId = Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(App.MainWindow));
            return AppWindow.GetFromWindowId(windowId);
        }
        private async void AgendaTask_Invoked(object? sender, TaskCalendarItem item) => await ViewModel.OpenTaskAsync(item);
    }
}
