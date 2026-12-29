namespace KanbanTasker.Application.Paging;

public sealed class TagCatalogOptions
{
    public const string SectionName = "Paging:TagCatalog";

    public int PollSeconds { get; set; } = 5;
    public int WorkspacesPerCycle { get; set; } = 4;
    public int SourceRowsPerBatch { get; set; } = 50;
    public int MaximumAttempts { get; set; } = 5;

    public bool IsValid() => PollSeconds is >= 1 and <= 300 && WorkspacesPerCycle is >= 1 and <= 32
        && SourceRowsPerBatch is >= 1 and <= 200 && MaximumAttempts is >= 1 and <= 10;
}
