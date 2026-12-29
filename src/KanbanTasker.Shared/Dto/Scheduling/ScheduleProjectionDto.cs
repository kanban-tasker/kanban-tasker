namespace KanbanTasker.Shared.Dto;

public sealed record ScheduleProjectionStatusDto(
    Guid ProjectionId,
    string Status,
    string StatusUrl,
    int ProcessedTaskCount,
    long OccurrenceCount,
    string? Code,
    DateTimeOffset ExpiresAt);
