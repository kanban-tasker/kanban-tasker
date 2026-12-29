using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.WinUI.Services.Lists;
using KanbanTasker.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using KanbanTasker.WinUI.Helpers;

namespace KanbanTasker.WinUI.Views
{
    public sealed partial class HomeView : Page
    {
        private readonly DispatcherTimer _clockTimer = new();
        private readonly IListItemNavigationRequestStore _listItemNavigationRequestStore;
        private readonly INavigationService _navigationService;
        private ScrollViewer? _todayScroll;
        private readonly QueuedViewportRestore _todayRestore = new();
        private AgendaListViewport.TaskViewport? _todayViewport;
        private TaskScheduleViewModel? _loadedOwner;
        private IDisposable? _agendaSummaries;
        private int _loadedGeneration;

        public TaskScheduleViewModel ViewModel => (TaskScheduleViewModel)DataContext;

        public HomeView()
        {
            InitializeComponent();
            SizeChanged += (_, e) =>
            {
                AgendaSplitView.OpenPaneLength = Math.Min(560, Math.Max(0, e.NewSize.Width));
                var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
                PageContentRoot.Padding = new Thickness(inset, 8, inset, 24);
            };
            DataContext = App.Current.ServiceHost.Services.GetRequiredService<TaskScheduleViewModel>();
            IncrementalScroll.SetUserIntentObserver(TodayTasksList, _todayRestore.ObserveUserIntent);
            _listItemNavigationRequestStore = App.Current.ServiceHost.Services.GetRequiredService<IListItemNavigationRequestStore>();
            _navigationService = App.Current.ServiceHost.Services.GetRequiredService<INavigationService>();
            Loaded += HomeView_Loaded;
            Unloaded += HomeView_Unloaded;
        }

        private void TodayHeader_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var stacked = e.NewSize.Width < 640;
            TodayHeader.RowSpacing = stacked ? 12 : 0;
            Grid.SetColumnSpan(TodayHeaderTitle, stacked ? 2 : 1);
            Grid.SetRow(TodayHeaderActions, stacked ? 1 : 0);
            Grid.SetColumn(TodayHeaderActions, stacked ? 0 : 1);
            Grid.SetColumnSpan(TodayHeaderActions, stacked ? 2 : 1);
            TodayHeaderActions.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            TodayHeaderActions.Margin = stacked ? new Thickness(0) : new Thickness(16, 0, 0, 0);
        }

        private async void HomeView_Loaded(object sender, RoutedEventArgs e)
        {
            var generation = ++_loadedGeneration;
            DetachLoadedSubscriptions();
            var owner = ViewModel;
            _loadedOwner = owner;
            owner.ConfigureForTodayView();
            _agendaSummaries = App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Presentation.Services.AgendaChecklistCoordinator>()
                .BindSummaryWindows(owner.TodayPages);
            owner.TodayWindowChanged += TodayWindowChanged;
            _todayScroll = FindTodayScrollViewer(TodayTasksList);
            if (_todayScroll is not null)
            {
                _todayScroll.ViewChanged += TodayScroll_ViewChanged;
            }
            await owner.RefreshAsync();
            if (generation != _loadedGeneration || !IsLoaded || !ReferenceEquals(owner, DataContext))
            {
                return;
            }
            _clockTimer.Interval = TimeSpan.FromSeconds(1);
            _clockTimer.Tick += ClockTimer_Tick;
            _clockTimer.Start();
        }

        private void HomeView_Unloaded(object sender, RoutedEventArgs e)
        {
            ++_loadedGeneration;
            _todayRestore.ObserveUserIntent();
            _todayViewport = null;
            var owner = _loadedOwner;
            DetachLoadedSubscriptions();
            owner?.CancelAgendaReads();
        }

        private void DetachLoadedSubscriptions()
        {
            _agendaSummaries?.Dispose();
            _agendaSummaries = null;
            if (_loadedOwner is not null)
            {
                _loadedOwner.TodayWindowChanged -= TodayWindowChanged;
            }
            _loadedOwner = null;
            if (_todayScroll is not null)
            {
                _todayScroll.ViewChanged -= TodayScroll_ViewChanged;
            }
            _todayScroll = null;
            _clockTimer.Stop();
            _clockTimer.Tick -= ClockTimer_Tick;
        }

        private void TodayScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (_todayScroll is not { } scroll || _todayRestore.IsQueued) return;
            if (AgendaListViewport.CaptureFirstVisibleTask(TodayTasksList, scroll) is { } viewport)
            {
                _todayViewport = viewport;
                ViewModel.CaptureTodayTaskAnchor(viewport.TaskId);
            }
        }

        private static ScrollViewer? FindTodayScrollViewer(DependencyObject parent)
        {
            if (parent is ScrollViewer scroll) return scroll;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
                if (FindTodayScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
            return null;
        }

        private void TodayWindowChanged(object? sender, EventArgs args)
        {
            if (sender is not TaskScheduleViewModel owner || !ReferenceEquals(owner, DataContext)
                || _todayViewport is not { } viewport || owner.VisibleTodayTaskId != viewport.TaskId) return;
            _todayRestore.Queue(callback => TodayTasksList.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!ReferenceEquals(owner, DataContext) || owner.VisibleTodayTaskId != viewport.TaskId) return;
                AgendaListViewport.RestoreTask(TodayTasksList, _todayScroll, viewport);
            });
        }

        private void ClockTimer_Tick(object? sender, object e)
        {
            ViewModel.UpdateClock();
        }

        private async void AddTaskButton_Click(object sender, RoutedEventArgs e)
        {
            await ViewModel.RefreshAsync();
            var dialog = new QuickTaskDialog(ViewModel, XamlRoot);
            await dialog.ShowAsync();
        }

        private void ListDueItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not TaskListItemDto item || item.ListId == 0 || item.Id == 0)
            {
                return;
            }

            _listItemNavigationRequestStore.Set(item.ListId, item.Id);
            _navigationService.NavigateTo(NavigationPageKeys.ListsPage);
        }

        private async void TodayTasksListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is TaskCalendarItem item)
            {
                await ViewModel.OpenTaskAsync(item);
            }
        }
        private async void AgendaTask_Invoked(object? sender, TaskCalendarItem item) => await ViewModel.OpenTaskAsync(item);
    }
}
