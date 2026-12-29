namespace KanbanTasker.Shared.Dto;

public sealed record ReorderTaskStepsRequestDto(IReadOnlyList<int> OrderedStepIds);
