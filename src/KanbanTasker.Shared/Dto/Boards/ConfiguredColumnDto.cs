namespace KanbanTasker.Shared.Dto;

/// <summary>A configured destination, never an inferred orphan task-category group.</summary>
public sealed record ConfiguredColumnDto(int Id, int BoardId, string Name, int Position, ColumnDto? Details = null);

public sealed record ConfiguredColumnSelectionDto(ConfiguredColumnDto? Selected, string DefaultCategory,
    string CollectionVersion = "legacy", ConfiguredColumnDto? FirstConfiguredColumn = null);
