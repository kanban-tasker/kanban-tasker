using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Models;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using KanbanTasker.WinUI.Helpers;

namespace KanbanTasker.WinUI.Views
{
    public sealed partial class MyPlateView : Page
    {
        private ScrollViewer? _taskScroll;
        private readonly DispatcherTimer _clockTimer = new() { Interval = System.TimeSpan.FromSeconds(30) };
        private System.IDisposable? _agendaSummaries;
        private readonly QueuedViewportRestore _taskRestore = new();
        private AgendaListViewport.TaskViewport? _taskViewport;
        public MyPlateView()
        {
            InitializeComponent();
            SizeChanged += (_, e) =>
            {
                AgendaSplitView.OpenPaneLength = System.Math.Min(560, System.Math.Max(0, e.NewSize.Width));
                var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
                PageContentRoot.Padding = new Thickness(inset, 8, inset, 24);
            };
            DataContext = App.Current.ServiceHost.Services.GetRequiredService<MyPlateViewModel>();
            _clockTimer.Tick += (_, _) => ((MyPlateViewModel)DataContext).UpdateTimeStatus();
            IncrementalScroll.SetUserIntentObserver(TasksList, _taskRestore.ObserveUserIntent);
            Loaded += MyPlateView_Loaded;
            Unloaded += MyPlateView_Unloaded;
        }

        private async void MyPlateView_Loaded(object sender, RoutedEventArgs e)
        {
            // Start before the asynchronous load so an unloaded page cannot restart its clock.
            _clockTimer.Start();
            _agendaSummaries?.Dispose();
            _agendaSummaries = App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Presentation.Services.AgendaChecklistCoordinator>()
                .BindSummaryWindows(((MyPlateViewModel)DataContext).TaskPages);
            ((MyPlateViewModel)DataContext).TaskWindowChanged += TaskWindowChanged;
            _taskScroll = FindScrollViewer(TasksList);
            if (_taskScroll is not null)
            {
                _taskScroll.ViewChanged += TaskScroll_ViewChanged;
            }
            if (((MyPlateViewModel)DataContext).LoadedCommand is IAsyncRelayCommand command)
            {
                await command.ExecuteAsync(null);
            }
        }

        private void MyPlateView_Unloaded(object sender, RoutedEventArgs e)
        {
            _clockTimer.Stop();
            _agendaSummaries?.Dispose();
            _agendaSummaries = null;
            _taskRestore.ObserveUserIntent();
            _taskViewport = null;
            ((MyPlateViewModel)DataContext).TaskWindowChanged -= TaskWindowChanged;
            if (_taskScroll is not null) _taskScroll.ViewChanged -= TaskScroll_ViewChanged;
            ((MyPlateViewModel)DataContext).CancelAgendaReads();
        }

        private void TaskScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_taskScroll is null || _taskRestore.IsQueued) return;
            if (AgendaListViewport.CaptureFirstVisibleTask(TasksList, _taskScroll) is { } viewport)
            {
                _taskViewport = viewport;
                ((MyPlateViewModel)DataContext).CaptureVisibleTask(viewport.TaskId);
            }
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject node)
        {
            if (node is ScrollViewer scroll) return scroll;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            {
                var child = FindScrollViewer(VisualTreeHelper.GetChild(node, index));
                if (child is not null) return child;
            }
            return null;
        }

        private void TaskWindowChanged(object? sender, System.EventArgs args)
        {
            if (sender is not MyPlateViewModel owner || !ReferenceEquals(owner, DataContext)
                || _taskViewport is not { } viewport || owner.VisibleTaskId != viewport.TaskId) return;
            _taskRestore.Queue(callback => TasksList.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            {
                if (!ReferenceEquals(owner, DataContext) || owner.VisibleTaskId != viewport.TaskId) return;
                AgendaListViewport.RestoreTask(TasksList, _taskScroll, viewport);
            });
        }

        private async void TasksListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is TaskCalendarItem item)
            {
                await ((MyPlateViewModel)DataContext).OpenTaskAsync(item);
            }
        }
        private async void AgendaTask_Invoked(object? sender, TaskCalendarItem item) => await ((MyPlateViewModel)DataContext).OpenTaskAsync(item);
    }
}
