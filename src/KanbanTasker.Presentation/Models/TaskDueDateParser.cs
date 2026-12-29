using KanbanTasker.Shared.Dto;
using System;

namespace KanbanTasker.Presentation.Models
{
    public static class TaskDueDateParser
    {
        public static DateTimeOffset? BuildDueAt(TaskDto task)
        {
            if (task.DueAt != null)
            {
                return task.DueAt;
            }

            if (!DateTimeOffset.TryParse(task.DueDate, out var dueDate))
            {
                return null;
            }

            if (TimeSpan.TryParse(task.TimeDue, out var time))
            {
                return new DateTimeOffset(
                    dueDate.Year,
                    dueDate.Month,
                    dueDate.Day,
                    time.Hours,
                    time.Minutes,
                    time.Seconds,
                    dueDate.Offset);
            }

            if (DateTimeOffset.TryParse(task.TimeDue, out var dueTime))
            {
                return new DateTimeOffset(
                    dueDate.Year,
                    dueDate.Month,
                    dueDate.Day,
                    dueTime.Hour,
                    dueTime.Minute,
                    dueTime.Second,
                    dueDate.Offset);
            }

            return dueDate;
        }
    }
}
