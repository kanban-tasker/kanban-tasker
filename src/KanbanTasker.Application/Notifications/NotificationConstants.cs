namespace KanbanTasker.Application.Notifications;

public static class NotificationConstants
{
    public const string ProviderWebPush = "web_push";
    public const string ProviderApns = "apns";
    public const string ProviderWns = "wns";
    public const string ProviderFcm = "fcm";

    public const string EndpointStatusActive = "active";
    public const string EndpointStatusDisabled = "disabled";

    public const string ReminderStatusScheduled = "scheduled";
    public const string ReminderStatusSuspendedWorkspace = "suspended_workspace";
    public const string ReminderStatusProcessing = "processing";
    public const string ReminderStatusDelivered = "delivered";
    public const string ReminderStatusCanceled = "canceled";
    public const string ReminderStatusFailed = "failed";
    public const string ReminderStatusSkipped = "skipped";
    public const string ReminderStatusExpired = "expired";

    public const string ReminderErrorWorkspaceArchived = "workspace_archived";
    public const string ReminderErrorWorkspaceArchivedDuringProcessing = "workspace_archived_during_processing";
    public const string ReminderErrorWorkspaceRestoreExpired = "workspace_restore_expired";
    public const string ReminderErrorWorkspaceRestoreIneligible = "workspace_restore_ineligible";
    public const string ReminderErrorDeliveryExpired = "reminder_delivery_expired";

    public const string AttemptOutcomeDelivered = "delivered";
    public const string AttemptOutcomeSkipped = "skipped";
    public const string AttemptOutcomePermanentFailure = "permanent_failure";
    public const string AttemptOutcomeRejected = "rejected";
    public const string AttemptOutcomeTransientFailure = "transient_failure";
    public const string AttemptOutcomeExpired = "expired";
}
