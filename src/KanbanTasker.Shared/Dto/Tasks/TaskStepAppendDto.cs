namespace KanbanTasker.Shared.Dto;

public sealed record TaskStepAppendRequestDto(string Title, string CollectionVersion);

public sealed record TaskStepAppendResultDto(TaskStepDto Step, string CollectionVersion);
