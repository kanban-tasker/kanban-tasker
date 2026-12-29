using KanbanTasker.Shared.Services;
using Microsoft.Windows.AppNotifications.Builder;
using Microsoft.Windows.AppNotifications;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace KanbanTasker.Services.WinUI.Notification
{
    public class AppNotificationService : IAppNotificationService
    {
        private const string TaskReminderGroup = "task-reminders";
        private bool _isInitialized;
        private bool _isSupported = true;

        public AppNotificationService()
        {
            _isInitialized = false;

            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
        }

        public event EventHandler<AppNotificationInvokedEventArgs> NotificationInvoked = delegate { };

        private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
        {
            NotificationInvoked.Invoke(this, AppNotificationInvokedEventArgs.Parse(args.Arguments));
        }

        /// <summary>
        /// Initializes the notification system. Call this once when the app starts,
        /// after the Window is created and before showing notifications.
        /// </summary>
        public void Initialize()
        {
            if (_isInitialized)
                return;

            try
            {
                // Registers the application for notifications so it can show and receive them
                AppNotificationManager.Default.Register();
            }
            catch (Exception ex)
            {
                _isSupported = false;
                global::System.Diagnostics.Debug.WriteLine($"App notifications are unavailable: {ex.Message}");
                return;
            }

            _isInitialized = true;
        }

        /// <summary>
        /// Shows a simple notification with a title and message.
        /// </summary>
        public void ShowNotification(string title, string message)
        {
            ShowNotification(new AppNotificationBuilder()
                .AddText(title)
                .AddText(message));
        }

        public void ShowTaskReminderNotification(
            string title,
            string message,
            int? workspaceId,
            int boardId,
            int taskId)
        {
            var builder = new AppNotificationBuilder()
                .AddText(title)
                .AddText(message);

            foreach (var argument in AppNotificationInvokedEventArgs.CreateTaskArguments(
                         workspaceId,
                         boardId,
                         taskId))
            {
                builder.AddArgument(argument.Key, argument.Value);
            }

            ShowNotification(builder);
        }

        public void SynchronizeTaskReminderSchedule(
            IReadOnlyCollection<ScheduledTaskReminderNotification> reminders)
        {
            if (!EnsureInitialized())
            {
                return;
            }

            try
            {
                var notifier = ToastNotificationManager.CreateToastNotifier();
                var desiredByTag = reminders.ToDictionary(reminder => reminder.Tag, StringComparer.Ordinal);
                var scheduledByTag = notifier.GetScheduledToastNotifications()
                    .Where(notification => notification.Group == TaskReminderGroup)
                    .ToDictionary(notification => notification.Tag, StringComparer.Ordinal);

                foreach (var scheduled in scheduledByTag.Values)
                {
                    if (!desiredByTag.TryGetValue(scheduled.Tag, out var desired) ||
                        scheduled.DeliveryTime != desired.DeliveryTime)
                    {
                        notifier.RemoveFromSchedule(scheduled);
                    }
                }

                foreach (var desired in reminders)
                {
                    if (scheduledByTag.TryGetValue(desired.Tag, out var scheduled) &&
                        scheduled.DeliveryTime == desired.DeliveryTime)
                    {
                        continue;
                    }

                    notifier.AddToSchedule(BuildScheduledNotification(desired));
                }
            }
            catch (Exception ex)
            {
                global::System.Diagnostics.Debug.WriteLine($"Task reminder scheduling failed: {ex.Message}");
            }
        }

        private static ScheduledToastNotification BuildScheduledNotification(
            ScheduledTaskReminderNotification reminder)
        {
            var builder = new AppNotificationBuilder()
                .AddText(reminder.Title)
                .AddText(reminder.Message);

            foreach (var argument in AppNotificationInvokedEventArgs.CreateTaskArguments(
                         reminder.WorkspaceId,
                         reminder.BoardId,
                         reminder.TaskId))
            {
                builder.AddArgument(argument.Key, argument.Value);
            }

            var payload = new XmlDocument();
            payload.LoadXml(builder.BuildNotification().Payload);
            return new ScheduledToastNotification(payload, reminder.DeliveryTime)
            {
                Tag = reminder.Tag,
                Group = TaskReminderGroup
            };
        }

        private void ShowNotification(AppNotificationBuilder builder)
        {
            if (!EnsureInitialized())
            {
                return;
            }

            var notification = builder.BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }

        private bool EnsureInitialized()
        {
            if (!_isSupported)
            {
                return false;
            }

            if (!_isInitialized)
            {
                Initialize();
            }

            return _isInitialized;
        }

        public void Unregister()
        {
            if (_isInitialized)
            {
                AppNotificationManager.Default.Unregister();
                _isInitialized = false;
            }
        }
    }
}
