namespace KanbanTasker.Application.Paging;

public sealed class ListItemTagProjectionOptions
{
    public const string SectionName = "Paging:ListItemTags";

    public int PollSeconds { get; set; } = 5;
    public int ListsPerCycle { get; set; } = 4;
    public int SourceRowsPerBatch { get; set; } = 50;
    public int MaximumAttempts { get; set; } = 5;
    public int MaximumRetryAgeHours { get; set; } = 168;

    public bool IsValid() => PollSeconds is >= 1 and <= 300 && ListsPerCycle is >= 1 and <= 32
        && SourceRowsPerBatch is >= 1 and <= 200 && MaximumAttempts is >= 1 and <= 10
        && MaximumRetryAgeHours is >= 1 and <= 168;
}
