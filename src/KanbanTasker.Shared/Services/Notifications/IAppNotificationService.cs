using System;

namespace KanbanTasker.Shared.Services
{
    public interface IAppNotificationService
    {
        /// <summary>
        /// Raised when the user invokes an app notification.
        /// </summary>
        event EventHandler<AppNotificationInvokedEventArgs> NotificationInvoked;

        /// <summary>
        /// Initializes the notification system. Call this once at application startup.
        /// </summary>
        void Initialize();

        /// <summary>
        /// Shows a basic notification with the provided title and message.
        /// </summary>
        /// <param name="title">Notification title text.</param>
        /// <param name="message">Notification body text.</param>
        void ShowNotification(string title, string message);

        /// <summary>
        /// Shows a task reminder that can return to its originating board and task.
        /// </summary>
        void ShowTaskReminderNotification(
            string title,
            string message,
            int? workspaceId,
            int boardId,
            int taskId);

        /// <summary>
        /// Reconciles the Windows-owned task-reminder schedule. Scheduled reminders
        /// remain deliverable when the application process is not running.
        /// </summary>
        void SynchronizeTaskReminderSchedule(
            IReadOnlyCollection<ScheduledTaskReminderNotification> reminders);
    }
}
