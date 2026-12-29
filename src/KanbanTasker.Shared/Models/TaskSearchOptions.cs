namespace KanbanTasker.Shared.Models
{
    public sealed class TaskSearchOptions
    {
        [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
        public string Query { get; set; } = string.Empty;
        public int? BoardId { get; set; }
        [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
        public string Column { get; set; } = string.Empty;
        /// <summary>Paged routes only: normalized key returned by board column discovery; requires BoardId and cannot accompany Column.</summary>
        public string? ColumnGroup { get; set; }
        /// <summary>Paged React grouping: exact configured category, with unknown categories in the true first column.</summary>
        public int? EffectiveColumnId { get; set; }
        [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
        public string Priority { get; set; } = string.Empty;
        public bool IncludeArchived { get; set; }
        /// <summary>Paged routes only: active, archived or all; omission preserves IncludeArchived.</summary>
        public string? Archive { get; set; }
        /// <summary>Paged routes only: manual, priority, due-date or title.</summary>
        [System.ComponentModel.DataAnnotations.DisplayFormat(ConvertEmptyStringToNull = false)]
        public string Sort { get; set; } = "manual";
        public string? TimeZoneId { get; set; }
        /// <summary>Paged routes only: start an explicit window at this authorized, matching task.</summary>
        public int? AnchorTaskId { get; set; }
        /// <summary>Paged tasks only: read the nearest preceding tasks, excluding this authorized matching task. Items retain normal display order; continuation proceeds toward earlier tasks.</summary>
        public int? BeforeTaskId { get; set; }
        public DateTimeOffset? From { get; set; }
        public DateTimeOffset? To { get; set; }
    }
}
