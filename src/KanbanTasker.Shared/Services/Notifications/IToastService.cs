using KanbanTasker.Shared.Dto;
using System;

namespace KanbanTasker.Shared.Services
{
    /// <summary>
    /// Interface to work with Windows 10 toast notifications.
    /// </summary>
    public interface IToastService
    {
        void ScheduleToast(TaskDto taskDto, DateTimeOffset scheduledTime, DateTimeOffset dueDate);
        void RemoveScheduledToast(string tag);
        void ShowToastNotification(string title, string text);
    }
}
