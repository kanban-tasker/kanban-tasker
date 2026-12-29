using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Base;
using System;

namespace KanbanTasker.Presentation.Models
{
    public sealed class TaskCalendarItem : Observable
    {
        public TaskCalendarItem(TaskDto task, string boardName, string workspaceName = "")
        {
            Task = task;
            BoardName = boardName;
            WorkspaceName = workspaceName;
            WorkspaceId = task is AgendaTaskDto agendaTask
                ? agendaTask.WorkspaceId
                : task.Board?.WorkspaceId;
            DueAt = TaskDueDateParser.BuildDueAt(task);
        }

        public TaskDto Task { get; }

        public string BoardName { get; }

        public string WorkspaceName { get; }

        public int? WorkspaceId { get; }

        public string ContextName => string.IsNullOrWhiteSpace(WorkspaceName)
            ? BoardName
            : $"{WorkspaceName} - {BoardName}";

        public DateTimeOffset? DueAt { get; }

        public DateTime? CalendarDate => TaskDatePresentation.ForEditor(DueAt, Task.StartAt, Task.EndAt)?.Date;

        public string Title => string.IsNullOrWhiteSpace(Task.Title) ? "Untitled task" : Task.Title;

        public string Description => Task.Description;

        public string Priority => string.IsNullOrWhiteSpace(Task.ColorKey) ? "None" : Task.ColorKey;

        public bool HasPriority => Task.ColorKey is "Critical" or "High" or "Medium" or "Low";

        public string Column => Task is AgendaTaskDto agendaTask && !string.IsNullOrWhiteSpace(agendaTask.ColumnName)
            ? agendaTask.ColumnName
            : Task.Category;

        public string DueText => DueAt is null ? "No due date"
            : TaskDatePresentation.Format(DueAt, Task.StartAt, Task.EndAt, "d", "g");

        private bool IsAllDay => TaskDatePresentation.IsDateOnly(DueAt, Task.StartAt, Task.EndAt);

        public bool IsOverdue => GetDueStatus(DateTimeOffset.Now).IsOverdue;

        public (string Label, bool IsOverdue) GetDueStatus(DateTimeOffset localNow)
        {
            if (DueAt is not { } dueAt || Task.FinishedAt != null || Task.IsArchived || Task.ArchivedAt != null)
                return (string.Empty, false);

            return IsAllDay
                ? AgendaDueStatus.ForDate(dueAt, localNow)
                : (AgendaDueStatus.Format(dueAt, localNow, inactive: false), dueAt < localNow);
        }

        public void UpdateTimeStatus()
        {
            OnPropertyChanged(nameof(IsOverdue));
            OnPropertyChanged(nameof(TimeRemaining));
        }

        public string TimeRemaining
        {
            get
            {
                if (DueAt == null)
                {
                    return "No due time";
                }

                if (Task.FinishedAt != null) return "Completed";
                if (Task.IsArchived || Task.ArchivedAt != null) return "Archived";
                if (IsAllDay) return GetDueStatus(DateTimeOffset.Now).Label;

                var remaining = DueAt.Value - DateTimeOffset.Now;
                if (remaining <= TimeSpan.Zero)
                {
                    return "Overdue";
                }

                if (remaining.TotalDays >= 1)
                {
                    return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
                }

                return $"{remaining.Hours}h {remaining.Minutes}m";
            }
        }

    }
}
