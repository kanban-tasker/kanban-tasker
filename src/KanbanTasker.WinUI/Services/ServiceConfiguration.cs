using KanbanTasker.DataAccess;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.LegacyMigration;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Services.Logging;
using KanbanTasker.Services.LaunchExperience;
using KanbanTasker.Services.MicrosoftTodo;
using KanbanTasker.Services.OneDrive;
using KanbanTasker.Services.WinUI.Navigation;
using KanbanTasker.Services.WinUI.Notification;
using KanbanTasker.Services.WinUI.Settings;
using KanbanTasker.Services.WinUI.System;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services;
using KanbanTasker.WinUI.Services.AccountDeletion;
using KanbanTasker.WinUI.Services.Agenda;
using KanbanTasker.WinUI.Services.Ai;
using KanbanTasker.WinUI.Services.Backend;
using KanbanTasker.WinUI.Services.Auth;
using KanbanTasker.WinUI.Services.Billing;
using KanbanTasker.WinUI.Services.CloudUpgrade;
using KanbanTasker.WinUI.Services.DataMode;
using KanbanTasker.WinUI.Services.Lists;
using KanbanTasker.WinUI.Services.MicrosoftTodo;
using KanbanTasker.WinUI.Services.Notifications;
using KanbanTasker.WinUI.Services.Workspaces;
using KanbanTasker.WinUI.Services.OneDrive;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Services;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.IO;

namespace KanbanTasker.WinUI;

public static class ServiceConfiguration
{
    public static IHost BuildServiceHost()
    {
#if CRASH_DIAGNOSTICS_PROTOTYPE
        var environmentName = Environments.Development;
#elif STAGING
        var environmentName = Environments.Staging;
#elif DEBUG
        var environmentName = Environments.Development;
#else
        var environmentName = Environments.Production;
#endif
#if MULTI_INSTANCE_ACCEPTANCE
        if (Windows.ApplicationModel.Package.Current.Id.Name != "KanbanTasker.MultiInstanceAcceptance")
        {
            throw new InvalidOperationException("Local acceptance requires its isolated registered package.");
        }
#endif
#if CRASH_DIAGNOSTICS_PROTOTYPE
        DiagnosticsPrototype.PrototypeBootstrap.AssertIsolatedPackage();
#endif
        var builder = new HostBuilder()
            .UseEnvironment(environmentName)
            .ConfigureAppConfiguration((hostContext, config) =>
            {
                config.SetBasePath(AppContext.BaseDirectory);
                config.AddJsonFile("Configuration/appsettings.json", optional: false, reloadOnChange: false);
                var localSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KanbanTaskerCommunity", "appsettings.Local.json");
                config.AddJsonFile(localSettings, optional: true, reloadOnChange: false);
            })
            .ConfigureServices((hostContext, services) =>
            {
                ConfigureServices(
                    services,
                    hostContext.Configuration,
                    hostContext.HostingEnvironment.EnvironmentName);
            })
            .UseConsoleLifetime();

        return builder.Build();
    }

    private static void ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration,
        string hostEnvironmentName)
    {
        services.AddSingleton<ILoggerService, NLogService>();
#if MULTI_INSTANCE_ACCEPTANCE
        const bool localAcceptancePackage = true;
#else
        const bool localAcceptancePackage = false;
#endif
        var clientEnvironment = ClientEnvironmentOptions.CreateAndValidate(configuration, hostEnvironmentName, localAcceptancePackage);
        services.AddSingleton(clientEnvironment);
        services.AddSingleton<ILocalDataPathService, LocalDataPathService>();
        services.Configure<BoardOptions>(configuration.GetSection("Board"));

        services.AddDbContextFactory<KanbanDbContext>(options =>
        {
            var databaseType = configuration["DatabaseType"] ?? "SQLite";
            if (databaseType.Equals("SqlServer", StringComparison.OrdinalIgnoreCase) ||
                databaseType.Equals("MSSQL", StringComparison.OrdinalIgnoreCase))
            {
                var connectionString = configuration.GetConnectionString("SqlServer");
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException("SqlServer selected, but ConnectionStrings:SqlServer is empty.");
                }

                options.UseSqlServer(connectionString, sql =>
                    sql.MigrationsAssembly("KanbanTasker.DataAccess.Migrations.SqlServer"));
            }
            else
            {
                var connectionString = configuration.GetConnectionString("SQLite");
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    connectionString = "Data Source=%LOCALAPPDATA%\\KanbanTaskerCommunity\\kanban-tasker.db";
                }

                options.UseSqlite(ExpandConnectionString(connectionString), sqlite =>
                    sqlite.MigrationsAssembly("KanbanTasker.DataAccess.Migrations.Sqlite"));
            }
        });

        services.AddSingleton<KanbanDatabaseInitializer>();
        services.AddSingleton<ILegacyKanbanMigrationService, LegacyKanbanMigrationService>();
        services.AddSingleton<IBoardRepository, EfBoardRepository>();
        services.AddSingleton<IColumnRepository, EfColumnRepository>();
        services.AddSingleton<ITaskRepository, EfTaskRepository>();
        services.AddSingleton<ITagRepository, EfTagRepository>();
        services.AddSingleton<IAttachmentRepository, EfAttachmentRepository>();
        services.AddSingleton<INotificationRepository, EfNotificationRepository>();
        services.AddSingleton<INoteRepository, EfNoteRepository>();
        services.AddSingleton<IStepRepository, EfStepRepository>();
        services.AddSingleton<ITaskActivityRepository, EfTaskActivityRepository>();
        services.AddSingleton<IDependencyRepository, EfDependencyRepository>();
        services.AddSingleton<IMicrosoftTodoCacheRepository, EfMicrosoftTodoCacheRepository>();
        services.AddSingleton<IWindowHandleService, WindowHandleService>();
        services.AddSingleton<UserSettingsService>();
        services.AddSingleton<ISettingsService>(provider => new ScopedSettingsService(
            provider.GetRequiredService<UserSettingsService>(),
            provider.GetRequiredService<ClientEnvironmentOptions>()));
        services.AddSingleton<FirstRunExperienceService>();
        services.AddSingleton<ReleaseNotesExperienceService>();
        services.AddSingleton<Services.LaunchExperience.ReleaseNotesDialogService>();
        services.AddSingleton<IAppNotificationService, AppNotificationService>();
        services.AddSingleton<ITaskMutationSignal, TaskMutationSignal>();
        services.AddSingleton<TaskReminderService>();
        services.AddSingleton<ICloudPushRegistrationService, WindowsCloudPushRegistrationService>();
        services.AddHttpClient<IOneDriveBackupService, OneDriveBackupService>((serviceProvider, client) =>
        {
            var graphTimeoutSeconds = Math.Clamp(
                serviceProvider.GetRequiredService<IConfiguration>().GetValue("Graph:OneDriveBackupTimeoutSeconds", 600),
                60,
                1800);
            client.Timeout = TimeSpan.FromSeconds(graphTimeoutSeconds);
        });
        services.AddSingleton<IMicrosoftTodoGraphTokenProvider, WinUiMicrosoftTodoGraphTokenProvider>();
        services.AddHttpClient<IMicrosoftTodoGraphClient, MicrosoftTodoGraphClient>();
        services.AddSingleton<IMicrosoftTodoGraphService, MicrosoftTodoGraphService>();
        services.AddSingleton<IGraphAuthService, GraphAuthService>();
        services.AddSingleton<BackendApiAccessTokenProvider>();
        services.AddSingleton<IApiAccessTokenProvider>(serviceProvider => serviceProvider.GetRequiredService<BackendApiAccessTokenProvider>());
        services.AddSingleton<IBackendSessionService>(serviceProvider => serviceProvider.GetRequiredService<BackendApiAccessTokenProvider>());
        services.AddSingleton<IClientAccountDeletionSessionControl>(serviceProvider => serviceProvider.GetRequiredService<BackendApiAccessTokenProvider>());
            services.AddSingleton<IClientAccountDeletionReceiptStore, ProtectedAccountDeletionReceiptStore>();
        services.AddSingleton<IClientAccountDeletionService, ClientAccountDeletionService>();
        services.AddSingleton<ClientAccountDeletionObserver>();
        services.AddKanbanApiClient(options =>
        {
            options.BaseUrl = BackendAddressResolver.Resolve(
                configuration["Backend:BaseUrl"],
                configuration.GetValue("Backend:UseHttpsForLocalApi", false));
            options.TimeoutSeconds = configuration.GetValue("Backend:TimeoutSeconds", 10);
            options.AiTimeoutSeconds = configuration.GetValue("Backend:AiTimeoutSeconds", 120);
        });
        services.AddHttpClient<IBackendAvailabilityService, BackendAvailabilityService>();

        services.AddSingleton<IWorkspaceDataModeService, WorkspaceDataModeService>();
        services.AddSingleton<EfWorkspaceServices>();
        services.AddSingleton<EfBoardServices>();
        services.AddSingleton<EfTaskServices>();
        services.AddSingleton<EfListServices>();
        services.AddSingleton<EfTagServices>();
        services.AddSingleton<LocalAgendaService>();
        services.AddSingleton<LocalAgendaChecklistSessionFactory>();
        services.AddSingleton<IAgendaChecklistSessionFactory, AgendaChecklistSessionFactory>();
        services.AddSingleton<AgendaChecklistCoordinator>();
        services.AddSingleton<AgendaDisplayPreferences>();
        services.AddSingleton<RemoteWorkspaceServices>();
        services.AddSingleton<RemoteBoardServices>();
        services.AddSingleton<RemoteTaskServices>();
        services.AddSingleton<RemoteListServices>();
        services.AddSingleton<RemoteTagServices>();
        services.AddSingleton<LocalWorkspaceTagCatalogService>();
        services.AddSingleton<RemoteWorkspaceTagCatalogService>();
        services.AddSingleton<IWorkspaceTagCatalogService, ModeAwareWorkspaceTagCatalogService>();
        services.AddSingleton<IWorkspaceTagCatalogChangedNotifier, WorkspaceTagCatalogChangedNotifier>();
        services.AddSingleton<RemoteAgendaService>();
        services.AddSingleton<LocalBoardReadService>();
        services.AddSingleton<RemoteBoardReadService>();
        services.AddSingleton<LocalWorkspaceSelectionDataSource>();
        services.AddSingleton<RemoteWorkspaceSelectionDataSource>();
        services.AddSingleton<ICloudWorkspaceDiscoveryService>(provider => provider.GetRequiredService<RemoteWorkspaceSelectionDataSource>());
        services.AddSingleton<IWorkspaceSelectionDataSource, ModeAwareWorkspaceSelectionDataSource>();
        services.AddSingleton<IWorkspaceServices, ModeAwareWorkspaceServices>();
        services.AddSingleton<IBoardServices, ModeAwareBoardServices>();
        services.AddSingleton<IBoardReadService, ModeAwareBoardReadService>();
        services.AddSingleton<ITaskServices, ModeAwareTaskServices>();
        services.AddSingleton<IListServices, ModeAwareListServices>();
        services.AddSingleton<IClientListItemPageReader, RemoteListItemPageReader>();
        services.AddSingleton<ITagServices, ModeAwareTagServices>();
        services.AddSingleton<IAgendaService, ModeAwareAgendaService>();

        services.AddSingleton<IWorkspaceSelectionService, WorkspaceSelectionService>();
        services.AddSingleton<IWorkspaceContext>(provider => provider.GetRequiredService<IWorkspaceSelectionService>());
        services.AddSingleton<ICloudSessionReconciliationService, CloudSessionReconciliationService>();
        services.AddSingleton<ILocalOpenAiCredentialService, LocalOpenAiCredentialService>();
        services.AddSingleton<IBillingBrowserLauncher, BillingBrowserLauncher>();
        services.AddSingleton<BillingReturnAttemptStore>();
        services.AddSingleton<BillingReadCooldownStore>();
        services.AddSingleton<IClientBillingService, WinUiBillingService>();
        services.AddSingleton<BillingCheckoutReturnCoordinator>();
        services.AddSingleton<IBillingCheckoutReturnCoordinator>(sp => sp.GetRequiredService<BillingCheckoutReturnCoordinator>());
        services.AddSingleton<IBillingCheckoutPresentation>(sp => sp.GetRequiredService<BillingCheckoutReturnCoordinator>());
        services.AddSingleton<IExternalAuthReturnCoordinator, ExternalAuthReturnCoordinator>();
        services.AddSingleton<IMicrosoftTodoReturnCoordinator, MicrosoftTodoReturnCoordinator>();
        services.AddSingleton<IProtocolActivationRouter, ProtocolActivationRouter>();
        services.AddSingleton<IAiProvider, LocalByokAiProvider>();
        services.AddSingleton<IAiToolCatalog, LocalKanbanAiToolCatalog>();
        services.AddSingleton<LocalKanbanAiToolExecutor>();
        services.AddSingleton<IAiToolExecutor>(provider => provider.GetRequiredService<LocalKanbanAiToolExecutor>());
        services.AddSingleton<IAiAssistantService, LocalAiAssistantService>();
        services.AddSingleton<IAiWorkspaceContextProvider, AiWorkspaceContextProvider>();
        services.AddSingleton<ITaskActivityRefreshNotifier, TaskActivityRefreshNotifier>();
        services.AddSingleton<ILocalWorkspaceDataRefreshNotifier, LocalWorkspaceDataRefreshNotifier>();
        services.AddSingleton(provider => (IRecentTaskActivityContextStore)provider.GetRequiredService<ITaskActivityRefreshNotifier>());
        services.AddSingleton<LocalAiConversationStore>();
        services.AddSingleton<RemoteAiConversationStore>();
        services.AddSingleton<IClientAiConversationStore, ModeAwareAiConversationStore>();
        services.AddSingleton<LocalWorkspaceExportService>();
        services.AddSingleton<LocalFileDeletionProcessor>();
        services.AddSingleton<LocalWorkspaceImportService>();
        services.AddSingleton<ILocalToCloudMigrationService, LocalToCloudMigrationService>();
        services.AddSingleton<ICloudToLocalOffboardingService, CloudToLocalOffboardingService>();

        services.AddSingleton<IMicrosoftTodoSyncService, MicrosoftTodoSyncService>();
        services.AddSingleton<IListItemNavigationRequestStore, ListItemNavigationRequestStore>();
        services.AddSingleton(new BackupPackagePaths(
            clientEnvironment.ExpandedDataRoot,
            Path.Combine(Path.GetTempPath(), $"KanbanTaskerBackup-{clientEnvironment.Name}"),
            Path.Combine(clientEnvironment.ExpandedDataRoot, "Restore")));
        services.AddSingleton<ILocalBackupSnapshotProvider, WinUiLocalBackupSnapshotProvider>();
        services.AddSingleton<IBackupPackageService, BackupPackageService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IPageTypeResolver, PageTypeResolver>();

        services.AddTransient<MainViewModel>();
        services.AddTransient<WorkspacesViewModel>();
        services.AddTransient<WorkspaceTagsViewModel>();
        services.AddTransient<BoardsViewModel>();
        services.AddTransient<ListsViewModel>();
        services.AddTransient<TaskScheduleViewModel>();
        services.AddTransient<TaskSchedulerViewModel>();
        services.AddTransient<MyPlateViewModel>();
        services.AddTransient<AgendaTaskEditorViewModel>();
        services.AddTransient<MicrosoftTodoViewModel>();
        services.AddTransient<AiAssistantViewModel>();
        services.AddSingleton<AccountPlanViewModel>();
        services.AddSingleton<SettingsViewModel>();
    }

    private static string ExpandConnectionString(string connectionString)
    {
        var expanded = Environment.ExpandEnvironmentVariables(connectionString);
        const string dataSourcePrefix = "Data Source=";
        if (expanded.StartsWith(dataSourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var path = expanded[dataSourcePrefix.Length..];
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        return expanded;
    }
}
