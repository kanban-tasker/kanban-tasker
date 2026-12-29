namespace KanbanTasker.Shared.Dto;

public sealed record TagSelectionRequestDto(string Tags);

public sealed record SelectedTagDto(string Name, TaskTagDto? Selected);

public sealed record TagSelectionDto(string CollectionVersion, IReadOnlyList<SelectedTagDto> Items);
