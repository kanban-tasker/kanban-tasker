namespace KanbanTasker.Shared.Dto;

public sealed record ReorderListItemsRequest(IReadOnlyList<int> OrderedItemIds);

public sealed record ToggleListItemRequest(bool IsCompleted);

public sealed record ConvertListItemToTaskRequest(
    int BoardId,
    string? ColumnName,
    int? ExpectedColumnId = null,
    Guid? OperationId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool UseDefaultColumnWhenEmpty = false);

public sealed record ListItemConversionStatusDto(
    Guid OperationId,
    string Outcome,
    int? TaskId = null,
    DateTimeOffset? CompletedAt = null,
    DateTimeOffset? ExpiresAt = null);

public sealed record ConvertTaskToListItemRequest(int TaskId);
