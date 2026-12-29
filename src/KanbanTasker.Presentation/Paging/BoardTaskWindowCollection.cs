using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record BoardTaskWindowRead(string? Cursor, int? AnchorTaskId = null, int? BeforeTaskId = null);
public sealed record BoardTaskWindowBookmark(int? TaskId, IReadOnlySet<int> PinnedTaskIds);

/// <summary>Board-facing adapter for the shared reversible task window.</summary>
public sealed class BoardTaskWindowCollection : ReversibleTaskWindowCollection<TaskSummaryDto>
{
    public BoardTaskWindowCollection() : base(row => row.Id) { }

    public void Reset(Func<BoardTaskWindowRead, CancellationToken, Task<PageDto<TaskSummaryDto>>> read,
        Func<bool> owner, Func<BoardTaskWindowBookmark?> bookmark, int? origin = null, int retainedCount = 0) =>
        base.Reset((query, token) => read(new(query.Cursor, query.AnchorTaskId, query.BeforeTaskId), token),
            owner, () => bookmark() is { } captured ? new(captured.TaskId, captured.PinnedTaskIds) : null,
            origin, retainedCount);
}
