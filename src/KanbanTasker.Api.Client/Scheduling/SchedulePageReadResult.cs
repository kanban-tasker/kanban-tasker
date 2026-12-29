using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed record SchedulePageReadResult(
    PageDto<ScheduleOccurrenceDto>? Page,
    ScheduleProjectionStatusDto? Preparation,
    TimeSpan? RetryAfter);
