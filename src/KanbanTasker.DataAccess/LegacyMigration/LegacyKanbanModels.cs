namespace KanbanTasker.DataAccess.LegacyMigration;

internal sealed class LegacyKanbanDatabase
{
    public List<LegacyBoard> Boards { get; } = [];
    public List<LegacyColumn> Columns { get; } = [];
    public List<LegacyTask> Tasks { get; } = [];
}

internal sealed class LegacyBoard
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

internal sealed class LegacyColumn
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public string ColumnName { get; set; } = string.Empty;
    public int Position { get; set; }
    public int MaxTaskLimit { get; set; }
}

internal sealed class LegacyTask
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public string DateCreated { get; set; } = string.Empty;
    public string DueDate { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string FinishDate { get; set; } = string.Empty;
    public string TimeDue { get; set; } = string.Empty;
    public string ReminderTime { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int ColumnIndex { get; set; }
    public string ColorKey { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
}
