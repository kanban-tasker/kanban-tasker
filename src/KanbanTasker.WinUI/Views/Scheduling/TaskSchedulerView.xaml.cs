using KanbanTasker.WinUI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Views;

public sealed partial class TaskSchedulerView : Page
{
    public TaskSchedulerView()
    {
        InitializeComponent();
        _zoneTimer.Tick += async (_, _) =>
        {
            System.TimeZoneInfo.ClearCachedData();
            await ViewModel.RefreshTimeZoneAsync();
        };
        SizeChanged += (_, e) =>
        {
            var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
            PageContentRoot.Padding = new Thickness(inset, 8, inset, 24);
            SchedulerFilters.MaxWidth = System.Math.Max(0, e.NewSize.Width - inset * 2);
            SchedulerSplitView.OpenPaneLength = System.Math.Min(560, e.NewSize.Width);
        };
        DataContext = App.Current.ServiceHost.Services.GetRequiredService<TaskSchedulerViewModel>();
        Loaded += TaskSchedulerView_Loaded;
        Unloaded += TaskSchedulerView_Unloaded;
    }

    public TaskSchedulerViewModel ViewModel => (TaskSchedulerViewModel)DataContext;

    private async void TaskSchedulerView_Loaded(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is { } window) window.Activated += SchedulerWindowActivated;
        _zoneTimer.Start();
        await ViewModel.InitializeAsync();
    }

    private void TaskSchedulerView_Unloaded(object sender, RoutedEventArgs e)
    {
        _zoneTimer.Stop();
        if (App.MainWindow is { } window) window.Activated -= SchedulerWindowActivated;
        ViewModel.Deactivate();
    }

    private readonly DispatcherTimer _zoneTimer = new() { Interval = System.TimeSpan.FromMinutes(1) };

    private async void SchedulerWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) return;
        System.TimeZoneInfo.ClearCachedData();
        await ViewModel.RefreshTimeZoneAsync();
    }

}
