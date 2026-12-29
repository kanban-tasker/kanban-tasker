namespace KanbanTasker.Shared.Dto;

public sealed class ScheduleOccurrenceSeekQuery
{
    public long? AnchorOccurrenceOrdinal { get; set; }
    public long? BeforeOccurrenceOrdinal { get; set; }
    public string? CollectionVersion { get; set; }
}
