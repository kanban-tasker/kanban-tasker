using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.BillingEvents;
using KanbanTasker.Api.Email;
using KanbanTasker.Api.Feedback;
using KanbanTasker.Api.Notifications;
using KanbanTasker.Api.Workspaces;
using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Hosting;

public static class KanbanBackgroundServiceRegistration
{
    public static IServiceCollection AddKanbanBackgroundProcessing(
        this IServiceCollection services,
        HostingModeState hostingMode,
        bool isTesting,
        RuntimeProfile? runtimeProfile = null, bool enableReceiptMaintenance = false)
    {
        services.AddSingleton(hostingMode);
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IWorkerScheduleRepository,
            KanbanTasker.DataAccess.Repositories.Ef.EfWorkerScheduleRepository>();
        services.AddScoped<KanbanTasker.Application.Workers.WorkerSweepCoordinator>();
        services.AddSingleton<KanbanTasker.Application.Workers.IWorkerShutdown, WorkerShutdown>();
        if (!hostingMode.IsActive || runtimeProfile?.StartsWorkers == false)
        {
            services.AddSingleton<ITaskReminderWakeupScheduler, PassiveTaskReminderWakeupScheduler>();
            return services;
        }

        if (enableReceiptMaintenance && runtimeProfile?.DatabaseProvider == KanbanTasker.DataAccess.Configuration.KanbanDatabaseProvider.Postgres)
        {
            services.AddSingleton<KanbanTasker.DataAccess.Mcp.McpReceiptCapacity>();
            services.AddHostedService<KanbanTasker.Api.Mcp.McpReceiptMaintenanceWorker>();
        }

        services.AddHostedService<AttachmentStorageCorsStartupService>();
        services.AddHostedService<AttachmentUploadCleanupService>();
        services.AddHostedService<AttachmentBlobDeletionCleanupService>();
        services.AddHostedService<WorkspaceLifecycleBackgroundService>();
        if (runtimeProfile?.SharedState.Provider == SharedStateProvider.Postgres)
        {
            services.AddSingleton(provider => new KanbanTasker.DataAccess.SharedState.PostgresSharedStateRetention(
                provider.GetRequiredService<KanbanTasker.DataAccess.SharedState.PostgresSharedStateConnection>(),
                provider.GetRequiredService<KanbanTasker.DataAccess.SharedState.PostgresSharedStateOptions>(),
                provider.GetRequiredService<IHostEnvironment>().EnvironmentName));
            services.AddHostedService<KanbanTasker.Api.SharedState.PostgresSharedStateCleanupService>();
        }
        services.AddSingleton<ITaskReminderWakeupScheduler, InMemoryTaskReminderWakeupScheduler>();

        if (!isTesting)
        {
            services.AddHostedService<EmailOutboxBackgroundService>();
            services.AddHostedService<BillingInboxRecoveryService>();
            services.AddHostedService<KanbanTasker.Api.Ai.AiAccountingRecoveryService>();
            services.AddHostedService<KanbanTasker.Api.Auth.AccountDeletionRecoveryService>();
            services.AddHostedService<KanbanTasker.Api.Paging.ScheduleProjectionBackgroundService>();
            services.AddHostedService<KanbanTasker.Api.Paging.TagCatalogBackgroundService>();
            services.AddHostedService<KanbanTasker.Api.Paging.ListItemTagProjectionBackgroundService>();
            services.AddHostedService<FeedbackScreenshotCleanupService>();
            services.AddHostedService<FeedbackSupportEmailRecoveryService>();
            services.AddHostedService<TaskReminderBackgroundService>();
        }

        return services;
    }
}
