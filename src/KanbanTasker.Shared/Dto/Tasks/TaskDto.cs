namespace KanbanTasker.Shared.Dto
{
    // A data transfer object for a task.
    public class TaskDto
    {
        public int Id { get; set; }
        public int BoardId { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
        public DateTimeOffset? StartAt { get; set; }
        public DateTimeOffset? DueAt { get; set; }
        public DateTimeOffset? EndAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public DateTimeOffset? ArchivedAt { get; set; }
        public string DateCreated { get; set; } = string.Empty;
        public string DueDate { get; set; } = string.Empty;
        public string StartDate { get; set; } = string.Empty;
        public string FinishDate { get; set; } = string.Empty;
        public string TimeDue { get; set; } = string.Empty;
        public string ReminderTime { get; set; } = string.Empty;
        public int ReminderOffsetMinutes { get; set; } = -1;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public long PositionKey { get; set; }
        public string ColorKey { get; set; } = string.Empty;
        public string Tags { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<TagDisplayDto>? TagDisplay { get; set; }
        public bool IsArchived { get; set; }
        public bool IsTitleCollapsed { get; set; }
        /// <summary>Authoritative checklist totals when child collections are loaded separately.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? CollectionStepCount { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? CollectionCompletedStepCount { get; set; }
        public string RecurrenceKind { get; set; } = "None";
        public string RecurrenceBehavior { get; set; } = "RegenerateOnComplete";
        public int RecurrenceInterval { get; set; } = 1;
        public string RecurrenceTargetColumn { get; set; } = string.Empty;
        public int? RecurrenceSourceTaskId { get; set; }

        public virtual BoardDto? Board { get; set; }
        public virtual ICollection<TaskAttachmentDto> Attachments { get; set; } = [];
        public virtual ICollection<TaskStepDto> Steps { get; set; } = [];
        public virtual ICollection<TaskActivityEntryDto> ActivityEntries { get; set; } = [];
        public virtual ICollection<TaskNoteVersionDto> NoteVersions { get; set; } = [];
        public virtual ICollection<TaskDependencyDto> BlockingDependencies { get; set; } = [];
        public virtual ICollection<TaskDependencyDto> BlockedByDependencies { get; set; } = [];
    }
}
