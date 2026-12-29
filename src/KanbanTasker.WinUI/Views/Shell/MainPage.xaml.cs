using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Api.Client;
using KanbanTasker.WinUI.Services;
using KanbanTasker.WinUI.Helpers;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.WinUI.Services.DataMode;
using KanbanTasker.WinUI.Services.Notifications;
using KanbanTasker.WinUI.Views.Dialogs;
using KanbanTasker.Presentation.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.System;
using Windows.UI.ViewManagement;

namespace KanbanTasker.WinUI.Views
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainPage : Page
    {
        public MainViewModel ViewModel => (MainViewModel)DataContext;
        private FlyoutBase ActiveFlyout;
        public AccountPlanViewModel AccountMenu => App.Current.ServiceHost.Services.GetRequiredService<AccountPlanViewModel>();
        private readonly DispatcherTimer _reminderTimer = new();
        private readonly TaskReminderService _taskReminderService;
        private readonly ITaskMutationSignal _taskMutationSignal;
        private readonly IProtocolActivationRouter _protocolActivationRouter;
        private readonly KanbanTasker.Presentation.Services.IBillingCheckoutPresentation _billingCheckoutReturnCoordinator;
        private DispatcherTimer? _paymentRetryTimer;
        private readonly INavigationService _navigationService;
        private readonly IPageTypeResolver _pageTypeResolver;
        private readonly IWorkspaceDataModeService _dataModeService;
        private readonly ICloudPushRegistrationService _cloudPushRegistrationService;
        private readonly IBackendSessionService _backendSessionService;
        private readonly ICloudSessionReconciliationService _cloudSessionReconciliationService;
        private readonly KanbanApiClient _apiClient;
        private readonly ILoggerService _logger;
        private readonly DispatcherTimer _announcementTimer = new();
        private AppAnnouncementDto? _currentAnnouncement;
        private bool _isRefreshingAnnouncements;
        private bool _announcementTimerRequested;
        private bool _isPageLoaded;
        private object? _committedNavigationSelection;

        public MainPage()
        {
            this.InitializeComponent();

            this.DataContext = App.Current.ServiceHost.Services.GetService<MainViewModel>();
            _taskReminderService = App.Current.ServiceHost.Services.GetRequiredService<TaskReminderService>();
            _taskMutationSignal = App.Current.ServiceHost.Services.GetRequiredService<ITaskMutationSignal>();
            _protocolActivationRouter = App.Current.ServiceHost.Services.GetRequiredService<IProtocolActivationRouter>();
            _billingCheckoutReturnCoordinator = App.Current.ServiceHost.Services.GetRequiredService<KanbanTasker.Presentation.Services.IBillingCheckoutPresentation>();
            _dataModeService = App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceDataModeService>();
            _cloudPushRegistrationService = App.Current.ServiceHost.Services.GetRequiredService<ICloudPushRegistrationService>();
            _backendSessionService = App.Current.ServiceHost.Services.GetRequiredService<IBackendSessionService>();
            _cloudSessionReconciliationService = App.Current.ServiceHost.Services.GetRequiredService<ICloudSessionReconciliationService>();
            _apiClient = App.Current.ServiceHost.Services.GetRequiredService<KanbanApiClient>();
            _logger = App.Current.ServiceHost.Services.GetRequiredService<ILoggerService>();
            var clientEnvironment = App.Current.ServiceHost.Services.GetRequiredService<Configuration.ClientEnvironmentOptions>();
            if (clientEnvironment.ShowEnvironmentBadge)
            {
                EnvironmentBadgeText.Text = clientEnvironment.Name;
                EnvironmentBadge.Visibility = Visibility.Visible;
            }

            _navigationService = App.Current.ServiceHost.Services.GetRequiredService<INavigationService>();
            _pageTypeResolver = App.Current.ServiceHost.Services.GetRequiredService<IPageTypeResolver>();
            _navigationService.MainFrame = contentFrame;
            _navigationService.PageKeyNavigated += NavigationService_PageKeyNavigated;
            contentFrame.Navigated += ContentFrame_Navigated;
            _dataModeService.ModeChanged += DataModeService_ModeChanged;
            _backendSessionService.SessionChanged += BackendSessionService_SessionChanged;
            _taskMutationSignal.Changed += TaskMutationSignal_Changed;

            contentFrame.Navigate(typeof(BoardsView));
            Loaded += MainPage_Loaded;
            Unloaded += MainPage_Unloaded;
        }

        private async void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isPageLoaded = true;
            _billingCheckoutReturnCoordinator.ConfirmationProgressChanged -= BillingConfirmationProgressChanged;
            _billingCheckoutReturnCoordinator.ConfirmationProgressChanged += BillingConfirmationProgressChanged;
            UpdateBillingConfirmationProgress();
            try
            {
                if (_dataModeService.IsCloudMode)
                {
                    if (await _cloudSessionReconciliationService.ReconcileAsync() == WorkspaceCatalogState.Available)
                    {
                        await ViewModel.InitializeWorkspacesAsync();
                    }
                }
                else
                {
                    await ViewModel.InitializeWorkspacesAsync();
                }

                if (!_dataModeService.IsCloudMode)
                {
                    StartReminderTimer();
                }
                else
                {
                    await _cloudPushRegistrationService.RegisterOrRefreshAsync();
                    StartAnnouncementTimer();
                    await RefreshAnnouncementsAsync();
                }

                await _protocolActivationRouter.ProcessPendingAsync();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Main page startup failed.");
            }
        }

        private void StartReminderTimer()
        {
            _taskReminderService.SynchronizeScheduledNotifications();
            _reminderTimer.Tick -= ReminderTimer_Tick;
            _reminderTimer.Interval = TimeSpan.FromSeconds(15);
            _reminderTimer.Tick += ReminderTimer_Tick;
            if (!_reminderTimer.IsEnabled)
            {
                _reminderTimer.Start();
            }
        }

        private void StopReminderTimer()
        {
            _reminderTimer.Stop();
            _reminderTimer.Tick -= ReminderTimer_Tick;
        }

        private void MainPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _isPageLoaded = false;
            _billingCheckoutReturnCoordinator.ConfirmationProgressChanged -= BillingConfirmationProgressChanged;
            BillingConfirmationProgressRing.IsActive = false;
            BillingConfirmationBanner.Visibility = Visibility.Collapsed;
            _paymentRetryTimer?.Stop();
            StopReminderTimer();
            StopAnnouncementTimer();
            _navigationService.PageKeyNavigated -= NavigationService_PageKeyNavigated;
            contentFrame.Navigated -= ContentFrame_Navigated;
            _dataModeService.ModeChanged -= DataModeService_ModeChanged;
            _backendSessionService.SessionChanged -= BackendSessionService_SessionChanged;
            _taskMutationSignal.Changed -= TaskMutationSignal_Changed;
        }

        private void BillingConfirmationProgressChanged(object? sender, EventArgs e)
        {
            if (DispatcherQueue.HasThreadAccess) UpdateBillingConfirmationProgress();
            else DispatcherQueue.TryEnqueueObserved(UpdateBillingConfirmationProgress);
        }

        private void UpdateBillingConfirmationProgress()
        {
            if (!_isPageLoaded) return;
            // Read current state on the UI thread; queued notifications must not revive stale progress.
            var confirming = _billingCheckoutReturnCoordinator.IsConfirmingCheckout;
            var pending = _billingCheckoutReturnCoordinator.PendingCheckoutMessage;
            // Account & plan owns the inline recovery action; do not repeat it in the shell.
            // This is presentation only: navigation must not dismiss or clear the pending checkout.
            var showPending = pending is not null &&
                !_billingCheckoutReturnCoordinator.IsPendingCheckoutBannerDismissed &&
                contentFrame.Content is not AccountPlanView;
            BillingConfirmationProgressRing.IsActive = confirming;
            BillingConfirmationProgressRing.Visibility = confirming ? Visibility.Visible : Visibility.Collapsed;
            BillingConfirmationBanner.Visibility = confirming || showPending ? Visibility.Visible : Visibility.Collapsed;
            DismissPaymentStatusButton.Visibility = !confirming && showPending ? Visibility.Visible : Visibility.Collapsed;
            BillingConfirmationText.Text = confirming
                ? "Confirming checkout… Your plan and credits will update once verified."
                : pending ?? string.Empty;
            CheckPaymentStatusButton.Visibility = !confirming && showPending ? Visibility.Visible : Visibility.Collapsed;
            CheckPaymentStatusButton.IsEnabled = _billingCheckoutReturnCoordinator.CanCheckPaymentStatus;
            var waitSeconds = Math.Ceiling(_billingCheckoutReturnCoordinator.PaymentStatusRetryAfter.TotalSeconds);
            CheckPaymentStatusButton.Content = waitSeconds > 0
                ? $"Check payment status ({waitSeconds:N0}s)" : "Check payment status";
            if (showPending && !confirming)
            {
                // Only updates button availability; it never polls the backend.
                if (_paymentRetryTimer is null)
                {
                    _paymentRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    _paymentRetryTimer.Tick += (_, _) => UpdateBillingConfirmationProgress();
                }
                _paymentRetryTimer.Start();
            }
            else _paymentRetryTimer?.Stop();
        }

        private void CheckPaymentStatusButton_Click(object sender, RoutedEventArgs e) =>
            RunOnUiThread(() => _billingCheckoutReturnCoordinator.CheckPaymentStatusAsync(), "Payment status check failed.");

        private void DismissPaymentStatusButton_Click(object sender, RoutedEventArgs e) =>
            _billingCheckoutReturnCoordinator.DismissPendingCheckoutBanner();

        private void DataModeService_ModeChanged(object? sender, EventArgs e)
        {
            RunOnUiThread(HandleDataModeChangedAsync, "Workspace data mode change handling failed.");
        }

        private async Task HandleDataModeChangedAsync()
        {
            if (_dataModeService.IsCloudMode)
            {
                StopReminderTimer();
                _taskReminderService.SynchronizeScheduledNotifications();
                await _cloudPushRegistrationService.RegisterOrRefreshAsync();
                StartAnnouncementTimer();
                await RefreshAnnouncementsAsync();
                return;
            }

            await _cloudPushRegistrationService.UnregisterAsync();
            StopAnnouncementTimer();
            HideAnnouncement();
            StartReminderTimer();
        }

        private void BackendSessionService_SessionChanged(object? sender, BackendSessionChangedEventArgs e)
        {
            if (!_dataModeService.IsCloudMode || e.Reason == BackendSessionChangeReason.TokenRefreshed)
            {
                return;
            }

            RunOnUiThread(
                () => HandleCloudSessionChangedAsync(e.Reason),
                "Cloud session change handling failed.");
        }

        private async Task HandleCloudSessionChangedAsync(BackendSessionChangeReason reason)
        {
            if (reason is BackendSessionChangeReason.SignedOut
                or BackendSessionChangeReason.AccountDeleted
                or BackendSessionChangeReason.Invalidated
                or BackendSessionChangeReason.EnvironmentAccessDenied)
            {
                _cloudSessionReconciliationService.ClearWorkspaceState();
                _cloudPushRegistrationService.ClearLocalRegistrationState();
                StopAnnouncementTimer();
                HideAnnouncement();
                return;
            }

            var state = await _cloudSessionReconciliationService.ReconcileAsync();
            if (state == WorkspaceCatalogState.Available)
            {
                if (contentFrame.Content is WorkspacesView workspacesView)
                {
                    await workspacesView.RefreshCatalogAsync();
                }
                else
                {
                    RefreshCurrentWorkspacePage();
                }
            }

            await _cloudPushRegistrationService.RegisterOrRefreshAsync();
            StartAnnouncementTimer();
            await RefreshAnnouncementsAsync();
        }

        private void RunOnUiThread(Func<Task> action, string errorMessage)
        {
            if (!_isPageLoaded)
            {
                return;
            }

            if (DispatcherQueue.HasThreadAccess)
            {
                _ = RunUiActionAsync(action, errorMessage);
                return;
            }

            if (!DispatcherQueue.TryEnqueueObserved(() => _ = RunUiActionAsync(action, errorMessage)))
            {
                _logger.Debug($"{errorMessage} The UI dispatcher is unavailable.");
            }
        }

        private async Task RunUiActionAsync(Func<Task> action, string errorMessage)
        {
            if (!_isPageLoaded)
            {
                return;
            }

            try
            {
                await action();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, errorMessage);
            }
        }

        private void StartAnnouncementTimer()
        {
            _announcementTimerRequested = true;
            _announcementTimer.Tick -= AnnouncementTimer_Tick;
            _announcementTimer.Interval = TimeSpan.FromMinutes(10);
            _announcementTimer.Tick += AnnouncementTimer_Tick;
            if (!_announcementTimer.IsEnabled)
            {
                _announcementTimer.Start();
            }
        }

        private void StopAnnouncementTimer()
        {
            _announcementTimerRequested = false;
            _announcementTimer.Stop();
            _announcementTimer.Tick -= AnnouncementTimer_Tick;
        }

        private async void AnnouncementTimer_Tick(object? sender, object e)
        {
            _announcementTimer.Stop();
            try
            {
                await RefreshAnnouncementsAsync();
            }
            finally
            {
                if (_announcementTimerRequested && _dataModeService.IsCloudMode)
                {
                    _announcementTimer.Start();
                }
            }
        }

        private async Task RefreshAnnouncementsAsync()
        {
            if (!_dataModeService.IsCloudMode)
            {
                HideAnnouncement();
                return;
            }

            if (_isRefreshingAnnouncements)
            {
                return;
            }

            _isRefreshingAnnouncements = true;
            try
            {
                var announcements = await _apiClient.GetActiveAnnouncementsAsync();
                var announcement = announcements.FirstOrDefault();
                if (announcement == null)
                {
                    HideAnnouncement();
                    return;
                }

                ShowAnnouncement(announcement);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Announcement refresh failed: {ex}");
            }
            finally
            {
                _isRefreshingAnnouncements = false;
            }
        }

        private void ShowAnnouncement(AppAnnouncementDto announcement)
        {
            _currentAnnouncement = announcement;
            AnnouncementInfoBar.Title = string.Empty;
            AnnouncementInfoBar.Message = string.Empty;
            AnnouncementTitleTextBlock.Text = announcement.Title;
            AnnouncementBodyTextBlock.Text = announcement.Body;
            AnnouncementInfoBar.Severity = announcement.Severity switch
            {
                "critical" => InfoBarSeverity.Error,
                "warning" => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Informational
            };
            ApplyAnnouncementVisuals(announcement.Severity);
            AnnouncementInfoBar.IsClosable = announcement.Dismissible;

            if (!string.IsNullOrWhiteSpace(announcement.ActionText) &&
                !string.IsNullOrWhiteSpace(announcement.ActionUrl))
            {
                AnnouncementActionButton.Content = announcement.ActionText;
                AnnouncementActionButton.Visibility = Visibility.Visible;
            }
            else
            {
                AnnouncementActionButton.Content = null;
                AnnouncementActionButton.Visibility = Visibility.Collapsed;
            }

            AnnouncementInfoBar.IsOpen = true;
        }

        private void ApplyAnnouncementVisuals(string severity)
        {
            var (background, border, foreground) = severity switch
            {
                "critical" => (
                    Windows.UI.Color.FromArgb(255, 75, 32, 36),
                    Windows.UI.Color.FromArgb(255, 142, 55, 63),
                    Windows.UI.Color.FromArgb(255, 255, 255, 255)),
                "warning" => (
                    Windows.UI.Color.FromArgb(255, 76, 56, 18),
                    Windows.UI.Color.FromArgb(255, 139, 101, 24),
                    Windows.UI.Color.FromArgb(255, 255, 255, 255)),
                _ => (
                    Windows.UI.Color.FromArgb(255, 24, 58, 73),
                    Windows.UI.Color.FromArgb(255, 46, 107, 132),
                    Windows.UI.Color.FromArgb(255, 255, 255, 255))
            };

            var foregroundBrush = new SolidColorBrush(foreground);
            AnnouncementInfoBar.Opacity = 1;
            AnnouncementInfoBar.Background = new SolidColorBrush(background);
            AnnouncementInfoBar.BorderBrush = new SolidColorBrush(border);
            AnnouncementInfoBar.BorderThickness = new Thickness(1);
            AnnouncementTitleTextBlock.Foreground = foregroundBrush;
            AnnouncementBodyTextBlock.Foreground = foregroundBrush;
        }

        private void HideAnnouncement()
        {
            _currentAnnouncement = null;
            AnnouncementInfoBar.IsOpen = false;
            AnnouncementTitleTextBlock.Text = string.Empty;
            AnnouncementBodyTextBlock.Text = string.Empty;
            AnnouncementActionButton.Content = null;
            AnnouncementActionButton.Visibility = Visibility.Collapsed;
        }

        private async void AnnouncementInfoBar_CloseButtonClick(InfoBar sender, object args)
        {
            var announcement = _currentAnnouncement;
            if (announcement == null || !announcement.Dismissible)
            {
                return;
            }

            HideAnnouncement();
            try
            {
                await _apiClient.DismissAnnouncementAsync(announcement.Id);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Announcement dismissal failed: {ex}");
            }
        }

        private async void AnnouncementActionButton_Click(object sender, RoutedEventArgs e)
        {
            var url = _currentAnnouncement?.ActionUrl;
            if (string.IsNullOrWhiteSpace(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                !IsSafeAnnouncementActionUri(uri))
            {
                _logger.Debug($"Blocked unsafe announcement action URL: {url}");
                return;
            }

            await Launcher.LaunchUriAsync(uri);
        }

        private static bool IsSafeAnnouncementActionUri(Uri uri)
        {
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                   (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(uri.Host, "::1", StringComparison.OrdinalIgnoreCase));
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
        {
            UpdateBillingConfirmationProgress();
            // Dirty editors replay confirmed navigation directly through Frame, and Back does too.
            // Commit their actual destination without changing the frame's existing history.
            foreach (var pageKey in Enum.GetValues<NavigationPageKeys>())
            {
                if (_pageTypeResolver.GetPageType(pageKey) != e.SourcePageType) continue;
                NavigationService_PageKeyNavigated(pageKey);
                return;
            }
        }

        private void NavigationService_PageKeyNavigated(NavigationPageKeys pageKey)
        {
            if (pageKey == NavigationPageKeys.AccountPlanPage)
            {
                kanbanNavView.SelectedItem = _committedNavigationSelection = AccountPlanNavigationItem;
                return;
            }
            if (pageKey is NavigationPageKeys.SettingsPage or NavigationPageKeys.MicrosoftTodoPage)
            {
                kanbanNavView.SelectedItem = _committedNavigationSelection = kanbanNavView.SettingsItem;
                return;
            }

            var tag = pageKey switch
            {
                NavigationPageKeys.HomePage => "Home",
                NavigationPageKeys.WorkspacesPage => "Workspaces",
                NavigationPageKeys.MyPlatePage => "Overview",
                NavigationPageKeys.BoardsPage => "Boards",
                NavigationPageKeys.ListsPage => "Lists",
                NavigationPageKeys.CalendarPage => "Calendar",
                NavigationPageKeys.SchedulerPage => "Scheduler",
                NavigationPageKeys.AiAssistantPage => "AiAssistant",
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(tag))
            {
                kanbanNavView.SelectedItem = _committedNavigationSelection = FindNavigationItemByTag(tag);
            }
        }

        private void ReminderTimer_Tick(object? sender, object e)
        {
            _taskReminderService.SynchronizeScheduledNotifications();
        }

        private void TaskMutationSignal_Changed(object? sender, EventArgs e)
        {
            DispatcherQueue.TryEnqueueObserved(_taskReminderService.SynchronizeScheduledNotifications);
        }

        private void ShowFlyout(object sender, RoutedEventArgs e)
        {
            ActiveFlyout = FlyoutBase.GetAttachedFlyout((FrameworkElement)sender);
            FlyoutBase.ShowAttachedFlyout((FrameworkElement)sender);
        }

        private void ShowDialog(object sender, RoutedEventArgs e)
        {
            // Shows the dialog used for creating/editing a board
            // Hides the EditConfirmationFlyout if user chose to edit board
            if (ActiveFlyout != null)
                ActiveFlyout.Hide();
        }

        private void HideFlyout(object sender, RoutedEventArgs e)
        {
            if (ActiveFlyout == null)
                return;

            ActiveFlyout.Hide();
        }

        //private async void BtnCompactOverlay_Click(object sender, RoutedEventArgs e)
        //{
        //    var view = ApplicationView.GetForCurrentView();

        //    if (view.ViewMode == ApplicationViewMode.Default)
        //    {
        //        btnCompactOverlay.Icon = new SymbolIcon((Symbol)0xE944);
        //        btnOpenTaskCalendar.IsEnabled = false;
        //        await view.TryEnterViewModeAsync(ApplicationViewMode.CompactOverlay);
        //    }
        //    else
        //    {
        //        btnCompactOverlay.Icon = new SymbolIcon((Symbol)0xE8A7);
        //        btnOpenTaskCalendar.IsEnabled = true;
        //        await view.TryEnterViewModeAsync(ApplicationViewMode.Default);
        //    }
        //}

        /// <summary>
        /// Closes all open content dialogs in the Visual Tree
        /// </summary>
        private static void CloseAllOpenPopups()
        {
            var popups = VisualTreeHelper.GetOpenPopups(Window.Current);
            foreach (var popup in popups)
            {
                if (popup.Child is ContentDialog dialog)
                {
                    dialog.Hide();
                }
            }
        }
        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            TitleBarHelper.ExpandViewIntoTitleBar(App.MainWindow, AppTitleBar);
            TitleBarHelper.SetupTitleBar(App.MainWindow);
        }

        private async void kanbanNavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            try
            {
                if (App.Current.ServiceHost.Services.GetRequiredService<AccountPlanViewModel>().IsCloudWorkspaceTransitionRunning)
                    return;
                if (args.InvokedItemContainer?.Tag?.ToString() == "AccountPlan")
                    _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage, AccountPlanSection.Account);
                else if (args.IsSettingsInvoked)
                    _navigationService.NavigateTo(NavigationPageKeys.SettingsPage);
                else
                    await ViewModel.TryNavigateFromTagAsync(args.InvokedItemContainer?.Tag?.ToString());
            }
            finally
            {
                // NavigationView selects the requested item even when Frame.Navigate is canceled.
                // Only successful PageKeyNavigated notifications commit a new selection.
                sender.SelectedItem = _committedNavigationSelection;
                DispatcherQueue.TryEnqueueObserved(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => sender.SelectedItem = _committedNavigationSelection);
            }
        }

        private NavigationViewItem? FindNavigationItemByTag(string tag)
        {
            foreach (var item in kanbanNavView.MenuItems.OfType<NavigationViewItem>())
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
                {
                    return item;
                }
            }

            return null;
        }

        private void WorkspaceSwitcherFlyout_Opened(object sender, object e)
        {
            ViewModel.WorkspaceSwitcherWindowChanged -= WorkspaceSwitcherWindowChanged;
            ViewModel.WorkspaceSwitcherWindowChanged += WorkspaceSwitcherWindowChanged;
            ViewModel.WorkspaceSwitcherWindowChanging -= WorkspaceSwitcherWindowChanging;
            ViewModel.WorkspaceSwitcherWindowChanging += WorkspaceSwitcherWindowChanging;
            ViewModel.PrepareWorkspaceSwitcher();
            DispatcherQueue.TryEnqueueObserved(() =>
            {
                if (ViewModel.ShowWorkspaceSwitcherSearch)
                {
                    WorkspaceSwitcherSearchBox.Focus(FocusState.Programmatic);
                }
                else if (!ViewModel.IsWorkspaceSwitcherEmpty)
                {
                    WorkspaceSwitcherList.Focus(FocusState.Programmatic);
                }
                else
                {
                    WorkspaceSwitcherCreateButton.Focus(FocusState.Programmatic);
                }
            });
        }

        private void WorkspaceSwitcherFlyout_Closed(object sender, object e)
        {
            ViewModel.WorkspaceSwitcherWindowChanged -= WorkspaceSwitcherWindowChanged;
            ViewModel.WorkspaceSwitcherWindowChanging -= WorkspaceSwitcherWindowChanging;
            _switcherRestoreGeneration++;
            ViewModel.CloseWorkspaceSwitcher();
            if (_workspaceSwitcherScroll is not null)
                _workspaceSwitcherScroll.ViewChanged -= WorkspaceSwitcherScroll_ViewChanged;
            _workspaceSwitcherScroll = null;
        }

        private ScrollViewer? _workspaceSwitcherScroll;
        private DiscoveryViewportBookmark? _switcherBookmark;
        private long _switcherUserGeneration;
        private long _switcherRestoreGeneration;
        private long _switcherObservedResetGeneration;
        private bool _switcherRestorePending;

        private void WorkspaceSwitcherList_Loaded(object sender, RoutedEventArgs e)
        {
            if (_workspaceSwitcherScroll is not null)
                _workspaceSwitcherScroll.ViewChanged -= WorkspaceSwitcherScroll_ViewChanged;
            _workspaceSwitcherScroll = FindSwitcherScroll(WorkspaceSwitcherList);
            if (_workspaceSwitcherScroll is null) return;
            _workspaceSwitcherScroll.ViewChanged += WorkspaceSwitcherScroll_ViewChanged;
            IncrementalScroll.SetCommand(WorkspaceSwitcherList, ViewModel.LoadMoreSwitcherWorkspacesCommand);
            IncrementalScroll.SetPreviousCommand(WorkspaceSwitcherList, ViewModel.LoadPreviousSwitcherWorkspacesCommand);
            IncrementalScroll.SetHasError(WorkspaceSwitcherList, ViewModel.WorkspaceSwitcherPages.HasError);
            IncrementalScroll.SetUserIntentObserver(WorkspaceSwitcherList, () =>
            {
                _switcherUserGeneration++;
                _switcherRestorePending = false;
                CaptureSwitcherViewport();
            });
        }

        private void WorkspaceSwitcherScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_switcherRestorePending || sender is not ScrollViewer) return;
            CaptureSwitcherViewport();
        }

        private void WorkspaceSwitcherWindowChanged(object? sender, EventArgs args)
        {
            IncrementalScroll.SetHasError(WorkspaceSwitcherList, ViewModel.WorkspaceSwitcherPages.HasError);
            if (ViewModel.WorkspaceSwitcherItems.Count == 0) { _switcherRestorePending = false; return; }
            var bookmark = _switcherBookmark;
            var target = ViewModel.WorkspaceSwitcherItems.FirstOrDefault(item => item.Id == bookmark?.Id)
                ?? ViewModel.WorkspaceSwitcherItems[0];
            var top = target.Id == bookmark?.Id ? bookmark.Top : 0;
            var publication = ++_switcherRestoreGeneration;
            var intent = _switcherUserGeneration;
            DiscoveryListViewport.Restore(WorkspaceSwitcherList, _workspaceSwitcherScroll, target, top,
                () => publication == _switcherRestoreGeneration && intent == _switcherUserGeneration
                    && ViewModel.WorkspaceSwitcherItems.Contains(target),
                () => { if (publication == _switcherRestoreGeneration) _switcherRestorePending = false; });
        }

        private void WorkspaceSwitcherWindowChanging(object? sender, EventArgs args)
        {
            if (_switcherObservedResetGeneration != ViewModel.WorkspaceSwitcherResetGeneration)
            {
                _switcherObservedResetGeneration = ViewModel.WorkspaceSwitcherResetGeneration;
                _switcherBookmark = null;
            }
            else CaptureSwitcherViewport();
            _switcherRestorePending = true;
        }

        private void CaptureSwitcherViewport()
        {
            if (_workspaceSwitcherScroll is null) return;
            _switcherBookmark = DiscoveryListViewport.Capture<WorkspaceItemViewModel>(WorkspaceSwitcherList.ItemsPanelRoot,
                _workspaceSwitcherScroll, item => item.Id);
            ViewModel.RememberVisibleSwitcherWorkspace(_switcherBookmark?.Id);
        }

        private static ScrollViewer? FindSwitcherScroll(DependencyObject parent)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is ScrollViewer scroll) return scroll;
                var nested = FindSwitcherScroll(child);
                if (nested is not null) return nested;
            }
            return null;
        }

        private async void WorkspaceSwitcherList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not WorkspaceItemViewModel item)
            {
                return;
            }

            WorkspaceSwitcherFlyout.Hide();
            if (item.IsCurrent)
            {
                return;
            }

            await ViewModel.SelectWorkspaceAsync(item.Workspace);
            RefreshCurrentWorkspacePage();
        }

        private async void WorkspaceSwitcherCreateButton_Click(object sender, RoutedEventArgs e)
        {
            WorkspaceSwitcherFlyout.Hide();
            await CreateWorkspaceAsync();
        }

        private void WorkspaceSwitcherManageButton_Click(object sender, RoutedEventArgs e)
        {
            WorkspaceSwitcherFlyout.Hide();
            _navigationService.NavigateTo(NavigationPageKeys.WorkspacesPage);
        }

        private void WorkspaceSwitcherFooter_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var stackActions = e.NewSize.Width < 320;
            Grid.SetColumn(WorkspaceSwitcherCreateButton, 0);
            Grid.SetRow(WorkspaceSwitcherCreateButton, 0);
            Grid.SetColumnSpan(WorkspaceSwitcherCreateButton, stackActions ? 2 : 1);
            Grid.SetColumn(WorkspaceSwitcherManageButton, stackActions ? 0 : 1);
            Grid.SetRow(WorkspaceSwitcherManageButton, stackActions ? 1 : 0);
            Grid.SetColumnSpan(WorkspaceSwitcherManageButton, stackActions ? 2 : 1);
        }

        private async Task CreateWorkspaceAsync()
        {
            var dialog = new WorkspaceEditorDialog(XamlRoot);

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            try
            {
                await ViewModel.CreateWorkspaceAsync(dialog.WorkspaceName, dialog.WorkspaceDescription);
                if (string.Equals(ViewModel.LastWorkspaceOperationErrorCode, "max_workspaces", StringComparison.Ordinal))
                {
                    await ShowWorkspaceLimitDialogAsync(ViewModel.WorkspaceOperationStatus);
                    return;
                }

                RefreshCurrentWorkspacePage();
            }
            catch (CloudWorkspaceAccessRequiredException ex) when (IsWorkspaceLimit(ex))
            {
                await ShowWorkspaceLimitDialogAsync(ex.Message);
            }
        }

        private async Task ShowWorkspaceLimitDialogAsync(string message)
        {
            if (await PlanLimitDialog.ShowAsync(XamlRoot, "Workspace limit reached", message))
            {
                _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage, AccountPlanSection.Plan);
            }
        }

        private static bool IsWorkspaceLimit(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is KanbanApiException { Feature: "max_workspaces" })
                {
                    return true;
                }
            }

            return false;
        }

        private void RefreshCurrentWorkspacePage()
        {
            if (kanbanNavView.SelectedItem is NavigationViewItem selectedItem &&
                selectedItem.Tag is string tag)
            {
                if (string.Equals(tag, "Workspaces", StringComparison.Ordinal))
                {
                    return;
                }

                _ = ViewModel.TryNavigateFromTagAsync(tag);
                return;
            }

            contentFrame.Navigate(typeof(BoardsView));
            kanbanNavView.SelectedItem = FindNavigationItemByTag("Boards");
        }
    }
}
