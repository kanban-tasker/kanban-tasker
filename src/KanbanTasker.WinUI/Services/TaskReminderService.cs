using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.DataAccess.Services;
using System;
using System.Linq;

namespace KanbanTasker.WinUI.Services
{
    public sealed class TaskReminderService(
        IBoardServices boardServices,
        ITaskServices taskServices,
        IAppNotificationService appNotificationService,
        ISettingsService settingsService,
        IWorkspaceDataModeService dataModeService,
        IWorkspaceContext workspaceContext,
        EfWorkspaceServices localWorkspaceServices)
    {
        private const int MaximumScheduledReminders = 4096;

        public void SynchronizeScheduledNotifications()
        {
            if (!settingsService.Get("EnableDueNotifications", true) ||
                dataModeService.IsCloudMode ||
                workspaceContext.CurrentWorkspaceId is not { } workspaceId ||
                localWorkspaceServices.GetWorkspace(workspaceId) is null)
            {
                appNotificationService.SynchronizeTaskReminderSchedule([]);
                return;
            }

            var now = DateTimeOffset.Now;
            var boardNames = boardServices.GetBoards().ToDictionary(board => board.Id, board => board.Name);
            var reminders = taskServices.GetTasks()
                .Where(task => !task.IsArchived)
                .Select(task => new TaskCalendarItem(
                    task,
                    boardNames.TryGetValue(task.BoardId, out var boardName) ? boardName : "Unknown board"))
                .Select(item => new
                {
                    Item = item,
                    NotifyAt = GetNotifyAt(item)
                })
                .Where(candidate => candidate.NotifyAt > now)
                .OrderBy(candidate => candidate.NotifyAt)
                .Take(MaximumScheduledReminders)
                .Select(candidate => new ScheduledTaskReminderNotification(
                    candidate.Item.Task.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    $"Task due: {candidate.Item.Title}",
                    $"{candidate.Item.BoardName} • {candidate.Item.DueText}",
                    candidate.NotifyAt!.Value,
                    candidate.Item.WorkspaceId,
                    candidate.Item.Task.BoardId,
                    candidate.Item.Task.Id))
                .ToList();

            appNotificationService.SynchronizeTaskReminderSchedule(reminders);
        }

        private static DateTimeOffset? GetNotifyAt(TaskCalendarItem item)
        {
            if (item.DueAt == null || item.Task.ReminderOffsetMinutes < 0)
            {
                return null;
            }

            return item.DueAt.Value.AddMinutes(-item.Task.ReminderOffsetMinutes);
        }
    }
}
