using KanbanTasker.DataAccess;
using KanbanTasker.Services.LaunchExperience;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Services.Maintenance;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Enums;
using KanbanTasker.WinUI.Views;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using WinRT.Interop;

namespace KanbanTasker.WinUI;

public partial class App : Microsoft.UI.Xaml.Application
{
    public App()
    {
#if CRASH_DIAGNOSTICS_PROTOTYPE
        DiagnosticsPrototype.PrototypeBootstrap.InitializeApplication();
#else
        Diagnostics.DesktopDiagnostics.InitializeApplication();
#endif
        InitializeComponent();
        UnhandledException += Application_UnhandledException;

        ServiceHost = ServiceConfiguration.BuildServiceHost();
        ServiceHost.Services.GetRequiredService<Services.BackendApiAccessTokenProvider>()
            .AccountDeletionRecoveryRequested += QueueDeletionRecovery;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        var notificationService = ServiceHost.Services.GetRequiredService<IAppNotificationService>();
        notificationService.NotificationInvoked += AppNotificationService_NotificationInvoked;
        notificationService.Initialize();
        Program.RegisterRedirectedActivationHandler(AppInstance_Activated);
    }

    public IHost ServiceHost { get; }

    public new static App Current => (App)Microsoft.UI.Xaml.Application.Current;

    public static Window? MainWindow { get; private set; }

    public static bool IsMainWindowActive { get; private set; }

    private readonly CancellationTokenSource _startupNavigation = new();
    private bool _startupPromptsQueued;
    private Task? _startupPromptsTask;
    private int _pendingRedirectedActivation;
    private bool _initialProtocolActivationQueued;
    private readonly object _notificationActivationGate = new();
    private AppNotificationInvokedEventArgs? _pendingNotificationActivation;
    private int _applicationInitialized;
    private ClientAccountDeletionOwner? _pendingDeletionRecovery;

    private void DeferStartupPromptsForNavigation()
    {
        _startupNavigation.Cancel();
        ServiceHost.Services.GetRequiredService<ReleaseNotesExperienceService>().DeferForNavigation();
    }

    private void QueueDeletionRecovery(ClientAccountDeletionOwner owner)
    {
        DeferStartupPromptsForNavigation();
        Interlocked.Exchange(ref _pendingDeletionRecovery, owner);
        if (MainWindow is not null && Volatile.Read(ref _applicationInitialized) != 0)
            MainWindow.DispatcherQueue.TryEnqueueObserved(ProcessDeletionRecovery);
    }

    private void ProcessDeletionRecovery()
    {
        var owner = Interlocked.Exchange(ref _pendingDeletionRecovery, null);
        if (owner is null) return;
        var session = ServiceHost.Services.GetRequiredService<IBackendSessionService>();
        try
        {
            session.CommitAccountState(owner.AccountId, owner.AuthenticationGeneration, () =>
                ServiceHost.Services.GetRequiredService<INavigationService>().NavigateTo(
                    NavigationPageKeys.AccountPlanPage, new AccountPlanNavigationRequest(AccountPlanSection.Account,
                        RefreshAccount: true, RecoverDeletion: true)));
        }
        catch (OperationCanceledException) { }
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var initialActivation = AppInstance.GetCurrent().GetActivatedEventArgs();
        QueueProtocolActivation(initialActivation);
        QueueAppNotificationActivation(initialActivation, "cold start");
        MainWindow = new MainWindow();
        MainWindow.Activated += MainWindow_Activated;
        if (MainWindow is KanbanTasker.WinUI.MainWindow mainWindow)
        {
            mainWindow.ApplyConfiguredInitialPlacement();
            mainWindow.RestoreAndActivate();
        }
        else
        {
            MainWindow.Activate();
        }

        await InitializeApplication();
        Interlocked.Exchange(ref _applicationInitialized, 1);
        ProcessDeletionRecovery();
        ProcessPendingNotificationActivation();
        if (_initialProtocolActivationQueued || Interlocked.Exchange(ref _pendingRedirectedActivation, 0) == 1)
        {
            var coordinator = ServiceHost.Services.GetRequiredService<IProtocolActivationRouter>();
            await ProcessRedirectedActivationAsync(coordinator);
        }
    }

    private static async void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        IsMainWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (!IsMainWindowActive)
        {
            return;
        }

        try
        {
            var coordinator = Current.ServiceHost.Services.GetRequiredService<IProtocolActivationRouter>();
            await coordinator.ProcessAppActivatedAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"App activation processing failed: {ex.Message}");
        }
    }

    private void AppInstance_Activated(object? sender, AppActivationArguments args)
    {
        if (QueueAppNotificationActivation(args, "redirected activation"))
        {
            return;
        }

        var coordinator = ServiceHost.Services.GetRequiredService<IProtocolActivationRouter>();
        var logger = ServiceHost.Services.GetService<ILoggerService>();
        if (TryGetProtocolUri(args, out var uri))
        {
            DeferStartupPromptsForNavigation();
            coordinator.QueueActivationUri(uri);
        }

        Interlocked.Exchange(ref _pendingRedirectedActivation, 1);
        if (MainWindow is not null)
        {
            var enqueued = MainWindow.DispatcherQueue.TryEnqueueObserved(() => _ = ProcessRedirectedActivationAsync(coordinator));
            logger?.Info($"Redirected activation received. Kind={args.Kind}; WindowRestoreQueued={enqueued}.");
            return;
        }

        logger?.Info($"Redirected activation received before the main window was ready. Kind={args.Kind}.");
    }

    private void AppNotificationService_NotificationInvoked(object? sender, AppNotificationInvokedEventArgs args)
    {
        QueueAppNotificationActivation(args, "notification manager");
    }

    private bool QueueAppNotificationActivation(AppActivationArguments args, string source)
    {
        if (args.Kind != ExtendedActivationKind.AppNotification
            || args.Data is not AppNotificationActivatedEventArgs notificationArgs)
        {
            return false;
        }

        QueueAppNotificationActivation(
            AppNotificationInvokedEventArgs.Parse(notificationArgs.Arguments),
            source);
        return true;
    }

    private void QueueAppNotificationActivation(AppNotificationInvokedEventArgs args, string source)
    {
        DeferStartupPromptsForNavigation();
        lock (_notificationActivationGate)
        {
            _pendingNotificationActivation = args;
        }

        if (MainWindow is null || Volatile.Read(ref _applicationInitialized) == 0)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Info(
                $"App notification activation queued before application initialization completed. Source={source}.");
            return;
        }

        var enqueued = MainWindow.DispatcherQueue.TryEnqueueObserved(ProcessPendingNotificationActivation);
        ServiceHost.Services.GetService<ILoggerService>()?.Info(
            $"App notification activation received. Source={source}; WindowRestoreQueued={enqueued}.");
    }

    private void ProcessPendingNotificationActivation()
    {
        AppNotificationInvokedEventArgs? activation;
        lock (_notificationActivationGate)
        {
            activation = _pendingNotificationActivation;
            _pendingNotificationActivation = null;
        }

        if (activation is null)
        {
            return;
        }

        var logger = ServiceHost.Services.GetService<ILoggerService>();
        logger?.Info($"Processing app notification activation. HasTaskTarget={activation.HasTaskTarget}.");
        RestoreMainWindow();
        if (!activation.HasTaskTarget)
        {
            return;
        }

        var navigationService = ServiceHost.Services.GetRequiredService<INavigationService>();
        navigationService.NavigateTo(
            NavigationPageKeys.BoardsPage,
            new BoardNavigationRequest(
                activation.WorkspaceId,
                activation.BoardId!.Value,
                activation.TaskId,
                NotifyWhenTargetUnavailable: true));
        logger?.Info("App notification task navigation queued.");
    }

    private static void RestoreMainWindow()
    {
        if (MainWindow is KanbanTasker.WinUI.MainWindow mainWindow)
        {
            mainWindow.RestoreAndActivate();
            return;
        }

        MainWindow?.Activate();
    }

    private async Task ProcessRedirectedActivationAsync(IProtocolActivationRouter coordinator)
    {
        Interlocked.Exchange(ref _pendingRedirectedActivation, 0);
        _initialProtocolActivationQueued = false;
        try
        {
            if (MainWindow is KanbanTasker.WinUI.MainWindow mainWindow)
            {
                mainWindow.RestoreAndActivate();
            }
            else
            {
                MainWindow?.Activate();
            }

            await coordinator.ProcessPendingAsync();
        }
        catch (Exception ex)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Error($"Redirected app activation failed: {ex}");
        }
    }

    private void QueueProtocolActivation(AppActivationArguments args)
    {
        if (TryGetProtocolUri(args, out var uri))
        {
            DeferStartupPromptsForNavigation();
            ServiceHost.Services.GetRequiredService<IProtocolActivationRouter>().QueueActivationUri(uri);
            _initialProtocolActivationQueued = true;
        }
    }

    private static bool TryGetProtocolUri(AppActivationArguments args, out Uri uri)
    {
        if (args.Kind == ExtendedActivationKind.Protocol
            && args.Data is IProtocolActivatedEventArgs protocolArgs)
        {
            uri = protocolArgs.Uri;
            return true;
        }

        uri = default!;
        return false;
    }

    private void CurrentDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        LogException(UnhandledExceptionSource.AppDomain, e.ExceptionObject as Exception, fatal: true);
    }

    private void Application_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        LogException(UnhandledExceptionSource.Xaml, e.Exception, fatal: true);
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogException(UnhandledExceptionSource.UnobservedTask, e.Exception, fatal: false);
        e.SetObserved();
    }

    private void LogException(UnhandledExceptionSource source, Exception? exception, bool fatal)
    {
        UnhandledExceptionDiagnostic.Write(source, exception, diagnostic =>
        {
            var logger = ServiceHost.Services.GetService<ILoggerService>();
            if (logger is null) { Debug.WriteLine(diagnostic); return; }
            if (fatal) logger.Fatal(diagnostic);
            else logger.Error(diagnostic);
        }, diagnostic => Debug.WriteLine(diagnostic));
    }

    private async Task InitializeApplication()
    {
        var windowHandleService = ServiceHost.Services.GetRequiredService<IWindowHandleService>();
        windowHandleService.SetWindowHandle(WindowNative.GetWindowHandle(MainWindow));

        ConfigureLogger();
        var restoreOutcome = await ApplyPendingRestore();
        InitializeDatabase();
        await ProcessLocalFileDeletionQueueBestEffortAsync();
        InitializeNotifications();
        if (restoreOutcome.Status == BackupRestoreStatus.Failed)
        {
            ServiceHost.Services.GetService<IAppNotificationService>()?.ShowNotification(
                "Backup was not restored",
                restoreOutcome.Message);
        }
#if CRASH_DIAGNOSTICS_PROTOTYPE
        DiagnosticsPrototype.PrototypeBootstrap.Ready(MainWindow!);
        if (DiagnosticsPrototype.PrototypeBootstrap.Scenario.Action == "product") QueueStartupPrompts();
#else
        QueueStartupPrompts();
#endif
    }

    private async Task ProcessLocalFileDeletionQueueBestEffortAsync()
    {
        var logger = ServiceHost.Services.GetRequiredService<ILoggerService>();
        await BestEffortMaintenanceRunner.RunAsync(
            cancellationToken => ServiceHost.Services
                .GetRequiredService<Services.Workspaces.LocalFileDeletionProcessor>()
                .ProcessAsync(cancellationToken),
            logger,
            "Local attachment cleanup could not run during startup. Startup will continue.");
    }

    private void ConfigureLogger()
    {
        var logger = ServiceHost.Services.GetService<ILoggerService>();
        logger?.Info("Starting KanbanTasker.WinUI...");
    }

    private void InitializeDatabase()
    {
        var dbInitializer = ServiceHost.Services.GetRequiredService<KanbanDatabaseInitializer>();
        dbInitializer.Initialize();
    }

    private void QueueStartupPrompts()
    {
        if (_startupPromptsQueued)
        {
            return;
        }

        if (MainWindow?.Content is not FrameworkElement root)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Warn(
                "Startup prompts were not queued because the main window content is not available.");
            return;
        }

        _startupPromptsQueued = true;
        if (root.XamlRoot is not null)
        {
            _ = EnsureStartupPromptsAsync(root.XamlRoot);
            return;
        }

        root.Loaded += OnStartupPromptRootLoaded;
    }

    private async void OnStartupPromptRootLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement root)
        {
            return;
        }

        root.Loaded -= OnStartupPromptRootLoaded;
        if (root.XamlRoot is null)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Warn(
                "Startup prompts were skipped because XamlRoot was not available after the main view loaded.");
            return;
        }

        await EnsureStartupPromptsAsync(root.XamlRoot);
    }

    private Task EnsureStartupPromptsAsync(XamlRoot xamlRoot) =>
        _startupPromptsTask ??= RunStartupPromptsAsync(xamlRoot);

    private async Task RunStartupPromptsAsync(XamlRoot xamlRoot)
    {
        var logger = ServiceHost.Services.GetService<ILoggerService>();
        try
        {
            await RunStartupPromptsCoreAsync(xamlRoot, logger);
        }
        catch (Exception ex)
        {
            logger?.Error(ex, "Startup prompts failed safely.");
        }
        if (MainWindow?.Content is not FrameworkElement root || await Diagnostics.LocalDiagnosticsUi.ShowPendingAsync(root))
            return;
    }

    private async Task RunStartupPromptsCoreAsync(XamlRoot xamlRoot, ILoggerService? logger)
    {
        var firstRunExperience = ServiceHost.Services.GetRequiredService<FirstRunExperienceService>();
        var shouldShowWelcome = firstRunExperience.ShouldShowWelcome(hasImportableLegacyDatabase: false);
        var releaseNotes = ServiceHost.Services.GetRequiredService<Services.LaunchExperience.ReleaseNotesDialogService>();
        ServiceHost.Services.GetRequiredService<ReleaseNotesExperienceService>()
            .InitializeLaunch(releaseNotes.InstalledVersion, isFreshInstallation: shouldShowWelcome);

        if (shouldShowWelcome)
        {
            try
            {
                var dialog = new FirstRunDialog
                {
                    XamlRoot = xamlRoot
                };
                await dialog.ShowAsync();
                firstRunExperience.MarkWelcomeCompleted();
            }
            catch (Exception ex)
            {
                logger?.Warn(
                    $"The first-run welcome could not be shown and will be retried on a later launch. {ex.GetType().Name}");
            }
        }

        await releaseNotes.ShowAsync(xamlRoot, automatically: true);
    }



    private async Task RefreshLocalWorkspaceStateAfterLegacyImportAsync()
    {
        try
        {
            var workspaceSelectionService = ServiceHost.Services.GetRequiredService<IWorkspaceSelectionService>();
            await workspaceSelectionService.InitializeAsync(force: true);
            ServiceHost.Services
                .GetRequiredService<ILocalWorkspaceDataRefreshNotifier>()
                .NotifyLocalWorkspaceDataChanged();
        }
        catch (Exception ex)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Warn(
                $"Legacy import completed, but local workspace refresh failed. Restart Kanban Tasker if boards do not appear. {ex.Message}");
        }
    }

    private async Task<BackupRestoreOutcome> ApplyPendingRestore()
    {
        var backupPackageService = ServiceHost.Services.GetService<IBackupPackageService>();
        if (backupPackageService == null)
        {
            return new BackupRestoreOutcome(BackupRestoreStatus.None, "Backup restore is not configured.");
        }

        var outcome = await backupPackageService.ApplyPendingRestoreAsync();
        if (outcome.Status == BackupRestoreStatus.Applied)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Info("Applied pending OneDrive restore package.");
        }
        else if (outcome.Status == BackupRestoreStatus.Failed)
        {
            ServiceHost.Services.GetService<ILoggerService>()?.Error(
                $"Pending OneDrive restore was quarantined and not applied. {outcome.Message}");
        }

        return outcome;
    }

    private void InitializeNotifications()
    {
        var notificationService = ServiceHost.Services.GetService<IAppNotificationService>();
        notificationService?.Initialize();
    }
}

