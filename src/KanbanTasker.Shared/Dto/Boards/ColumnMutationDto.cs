namespace KanbanTasker.Shared.Dto;

/// <summary>Scalar column edit. New columns append on the server; existing positions are preserved.</summary>
public sealed record ColumnWriteRequestDto(ColumnDto Column, string CollectionVersion);

/// <summary>Moves within the complete configured-column order, never a loaded-page index.</summary>
public sealed record ColumnPositionRequestDto(string CollectionVersion, int? BeforeColumnId = null,
    int? AfterColumnId = null, int? Direction = null);

public sealed record ColumnDeleteRequestDto(string CollectionVersion, bool DeleteTasks);

public sealed record ColumnOrderIntentDto(int ColumnId, int? BeforeColumnId = null, int? AfterColumnId = null, int? Direction = null);

/// <summary>Bounded, atomic Save order transaction for a paged column editor.</summary>
public sealed record ColumnOrderRequestDto(string CollectionVersion, IReadOnlyList<ColumnOrderIntentDto> Moves);

public sealed record ColumnMutationResultDto(ColumnDto? Column, string CollectionVersion);
