namespace KanbanTasker.Shared.Dto;

public sealed class LegacyKanbanMigrationResult
{
    public bool Success { get; set; }
    public bool FoundLegacyDatabase { get; set; }
    public string SourcePath { get; set; } = string.Empty;
    public string LegacyBackupPath { get; set; } = string.Empty;
    public string NewDatabaseBackupPath { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int BoardsImported { get; set; }
    public int ColumnsImported { get; set; }
    public int TasksImported { get; set; }
    public int RowsSkipped { get; set; }
    public List<string> Warnings { get; set; } = [];

    public string ToSummary()
    {
        if (!Success)
        {
            return string.IsNullOrWhiteSpace(Message) ? "Legacy import failed." : Message;
        }

        return $"Imported {BoardsImported} board(s), {ColumnsImported} column(s), and {TasksImported} task(s).";
    }
}
