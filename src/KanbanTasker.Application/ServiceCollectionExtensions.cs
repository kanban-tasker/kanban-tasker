using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Agenda;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Announcements;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Lists;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Security;
using KanbanTasker.Application.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KanbanTasker.Application;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKanbanApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<UserActivityOptions>();
        services.AddOptions<WorkspaceLifecycleOptions>();
        services.AddSingleton<IUserActivityTracker, UserActivityTracker>();
        services.AddScoped<IStoreReviewUserResolver, StoreReviewUserResolver>();
        services.AddScoped<IWorkspaceProvisioningService, WorkspaceProvisioningService>();
        services.AddScoped<IWorkspaceBootstrapService, WorkspaceProvisioningService>();
        services.AddScoped<IWorkspaceAccessService, WorkspaceAccessService>();
        services.AddScoped<IWorkspaceOwnerAuthorizationService, WorkspaceOwnerAuthorizationService>();
        services.AddScoped<IWorkspaceLifecycleService, WorkspaceLifecycleService>();
        services.AddScoped<IWorkspacePackageExportService, WorkspacePackageExportService>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IWorkspaceExportAttemptRepository, KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceExportAttemptRepository>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IWorkspaceExportArtifactRepository, KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceExportArtifactRepository>();
        services.AddScoped<WorkspaceExportArtifactPublisher>();
        services.AddScoped<WorkspaceExportArtifactRecovery>();
        services.TryAddSingleton<IWorkspaceExportArtifactStorage, UnavailableWorkspaceExportArtifactStorage>();
        services.AddScoped<IWorkspaceImportService, WorkspaceImportService>();
        services.AddScoped<IWorkspaceImportAttachmentPreflight, WorkspaceImportAttachmentPreflight>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IWorkspaceImportBatchWriter, KanbanTasker.DataAccess.Repositories.Ef.PostgresWorkspaceImportBatchWriter>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IWorkspaceImportRepository, KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceImportRepository>();
        services.AddScoped<IWorkspaceExportService, WorkspaceExportService>();
        services.AddOptions<AttachmentOptions>();
        services.AddScoped<IAttachmentStorageUsageService, AttachmentStorageUsageService>();
        services.AddScoped<ITaskAttachmentService, TaskAttachmentService>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAttachmentBlobDeletionRepository, KanbanTasker.DataAccess.Repositories.Ef.EfAttachmentBlobDeletionRepository>();
        services.AddScoped<IAttachmentBlobDeletionQueue, AttachmentBlobDeletionQueue>();
        services.TryAddSingleton<IAttachmentStorage, NullAttachmentStorage>();
        services.AddOptions<NotificationOptions>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddOptions<AppAnnouncementOptions>();
        services.AddScoped<IAppAnnouncementService, AppAnnouncementService>();
        services.AddOptions<FeedbackOptions>();
        services.TryAddSingleton<IFeedbackImageProcessor, UnavailableFeedbackImageProcessor>();
        services.AddScoped<IFeedbackSubmissionWorkflow, FeedbackSubmissionWorkflow>();
        services.AddScoped<IUserFeedbackService, UserFeedbackService>();
        services.AddScoped<ITaskReminderJobService, TaskReminderJobService>();
        services.AddScoped<ITaskReminderProcessor, TaskReminderProcessor>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.ITaskReminderAttemptRepository, KanbanTasker.DataAccess.Repositories.Ef.EfTaskReminderAttemptRepository>();
        services.AddScoped<IAppleTokenRevocationService, NoOpAppleTokenRevocationService>();
        services.AddOptions<EmailOptions>();
        services.AddScoped<ITransactionalEmailOutbox, TransactionalEmailOutbox>();
        services.AddScoped<IAccountSecurityAuditWriter, AccountSecurityAuditWriter>();
        services.TryAddSingleton<IAccountSecurityRequestContextAccessor, EmptyAccountSecurityRequestContextAccessor>();
        services.AddScoped<AccountDeletionService>();
        services.AddSingleton<IBillingGateway, NullBillingGateway>();
        services.AddScoped<IBillingAiCreditSnapshotSource, BillingAiCreditSnapshotSource>();
        services.AddScoped<IBillingAiCreditSnapshotService, BillingAiCreditSnapshotService>();
        services.AddScoped<IBillingFeatureGate, BillingFeatureGate>();
        services.AddScoped<BillingUsageGate>();
        services.AddScoped<IBillingUsageGate>(provider => provider.GetRequiredService<BillingUsageGate>());
        services.AddScoped<IDurableBillingUsageGate>(provider => provider.GetRequiredService<BillingUsageGate>());
        services.AddSingleton<IAiUsageEstimator, TiktokenAiUsageEstimator>();
        services.AddScoped<IWorkspaceKanbanService, WorkspaceKanbanService>();
        services.AddScoped<TaskSaveWorkflow>();
        services.AddScoped<ITaskSaveWorkflow>(provider => provider.GetRequiredService<TaskSaveWorkflow>());
        services.AddScoped<IWorkspaceListService, WorkspaceListService>();
        services.AddScoped<ListItemConversionRetention>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IListItemConversionReceiptRetention,
            KanbanTasker.DataAccess.Repositories.Ef.EfListItemConversionReceiptRetention>();
        services.AddScoped<IAiToolCatalog, KanbanAiToolCatalog>();
        services.AddScoped<AiToolReadService>();
        services.AddScoped<IAiToolExecutor, KanbanAiToolExecutor>();
        services.AddScoped<IAiAssistantService, AiAssistantService>();
        services.AddScoped<AiConversationService>();
        services.AddScoped<AiAccountingRecoveryProcessor>();
        services.AddScoped<IAiDirectChatService, AiDirectChatService>();
        services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAiDirectChatRepository, KanbanTasker.DataAccess.Repositories.Ef.EfAiDirectChatRepository>();
        services.AddScoped<IAiConversationService>(provider => provider.GetRequiredService<AiConversationService>());
        services.AddScoped<IAiConversationMutationService>(provider => provider.GetRequiredService<AiConversationService>());
        return services;
    }
}
