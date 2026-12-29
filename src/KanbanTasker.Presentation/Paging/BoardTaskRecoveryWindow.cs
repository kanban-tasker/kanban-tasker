using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

/// <summary>A single automatic recovery, selected from previously authorized contiguous rows.</summary>
internal sealed class BoardTaskRecoveryWindow
{
    private readonly int[] _ownedIds;
    private readonly Func<BoardTaskWindowBookmark?> _bookmark;
    private BoardTaskWindowBookmark _plannedBookmark;
    private bool _replanned;
    private bool _publicationRejected;

    public BoardTaskRecoveryWindow(IReadOnlyList<TaskSummaryDto> rows, Func<BoardTaskWindowBookmark?> bookmark,
        bool viewportCentered, int? retainedOrigin = null, int retainedCount = 0)
    {
        _ownedIds = rows.Select(row => row.Id).ToArray();
        _bookmark = bookmark;
        _plannedBookmark = Capture();
        IsViewportCentered = viewportCentered;
        if (viewportCentered) SelectWindow(_plannedBookmark);
        else
        {
            Origin = retainedOrigin;
            RetainedCount = retainedCount;
        }
    }

    public int? Origin { get; private set; }
    public int RetainedCount { get; private set; }
    public bool IsPublished { get; private set; }
    public bool IsViewportCentered { get; }

    public bool Accept(IReadOnlyList<TaskSummaryDto> rows)
    {
        var current = Capture();
        var returned = rows.Select(row => row.Id).ToHashSet();
        IsPublished = ProtectedIds(current).All(returned.Contains);
        _publicationRejected = !IsPublished;
        return IsPublished;
    }

    public bool TryReplan()
    {
        if (!IsViewportCentered || _replanned || !_publicationRejected) return false;
        var latest = Capture();
        if (latest.TaskId == _plannedBookmark.TaskId && latest.PinnedTaskIds.SetEquals(_plannedBookmark.PinnedTaskIds))
            return false;
        _replanned = true;
        SelectWindow(latest);
        _plannedBookmark = latest;
        _publicationRejected = false;
        return true;
    }

    private BoardTaskWindowBookmark Capture()
    {
        var bookmark = _bookmark();
        return new(bookmark?.TaskId, bookmark?.PinnedTaskIds.ToHashSet() ?? []);
    }

    private void SelectWindow(BoardTaskWindowBookmark bookmark)
    {
        var protectedIndices = ProtectedIds(bookmark).Select(id => Array.IndexOf(_ownedIds, id)).ToArray();
        if (protectedIndices.Length == 0 || protectedIndices.Any(index => index < 0))
            throw new InvalidOperationException("The visible task or editor position is no longer retained. Refresh the board.");
        var first = Math.Max(0, protectedIndices.Min() - 8);
        var required = protectedIndices.Max() - first + 1;
        var count = (required + BoardTaskWindowCollection.PageSize - 1) / BoardTaskWindowCollection.PageSize
            * BoardTaskWindowCollection.PageSize;
        if (count > BoardTaskWindowCollection.MaximumRetainedTasks)
            throw new InvalidOperationException("The protected task positions cannot fit in one recovery window. Refresh the board.");
        Origin = _ownedIds[first];
        RetainedCount = count;
    }

    private static IEnumerable<int> ProtectedIds(BoardTaskWindowBookmark bookmark) => bookmark.TaskId is { } visible
        ? bookmark.PinnedTaskIds.Append(visible).Distinct() : bookmark.PinnedTaskIds;
}
