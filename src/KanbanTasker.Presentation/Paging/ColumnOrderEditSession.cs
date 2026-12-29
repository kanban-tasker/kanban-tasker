using System.Collections.ObjectModel;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Paging;

/// <summary>Draft-only column order. Cancel never writes; Save submits bounded server-resolved moves.</summary>
public sealed class ColumnOrderEditSession : IDisposable
{
    private readonly Func<bool> _isOwnerCurrent;
    private readonly List<DraftMove> _moves = [];
    private readonly Func<BoardColumnWindowRead, CancellationToken, Task<PageDto<BoardColumnSummaryDto>>> _read;
    private int? _viewportId;
    private bool _hasCapturedViewport;
    private BoardColumnSummaryDto? _selected;
    private bool _moveLimitReached;
    private string? _revision;
    private bool _disposed;

    public ColumnOrderEditSession(IClientBoardTaskPageReader reader, int workspaceId, int boardId,
        ClientBillingAccountContext account, Func<bool> isOwnerCurrent)
    {
        _isOwnerCurrent = isOwnerCurrent;
        if (reader is not IClientEffectiveBoardPageReader effective)
            throw new InvalidOperationException("This backend requires reversible configured-column reads.");
        _read = async (seek, cancellationToken) =>
        {
            var page = await effective.ReadEffectiveBoardColumnsPageAsync(workspaceId, boardId,
                new TaskSearchOptions { BoardId = boardId }, new PageRequest { Cursor = seek.Cursor, PageSize = 50 },
                seek.AnchorColumnId, seek.BeforeColumnId, cancellationToken, account);
            if (page.Items.Any(column => column.BoardId != boardId || column.Id <= 0))
                throw new InvalidOperationException("The column page does not match this board.");
            return page;
        };
        ResetWindow(null);
    }

    public const int MaximumDraftMoves = 100;
    public const int MaximumRetainedColumns = BoardColumnWindowCollection.MaximumRetainedColumns + MaximumDraftMoves + 1;
    public BoardColumnWindowCollection Pages { get; } = new();
    public ObservableCollection<BoardColumnSummaryDto> Columns { get; } = [];
    public string Error { get; private set; } = string.Empty;
    public bool HasChanges => _moves.Count > 0;
    public BoardColumnSummaryDto? SelectedColumn => _selected;
    public int? VisibleColumnId => _viewportId;
    public bool CanLoadMore => Pages.CanLoadMore && string.IsNullOrEmpty(Error);
    public bool CanLoadPrevious => Pages.CanLoadPrevious && string.IsNullOrEmpty(Error);
    public bool CanSave => _revision is not null && _revision == Pages.CollectionVersion
        && !Pages.IsLoading && !Pages.HasError && string.IsNullOrEmpty(Error) && !_disposed && _isOwnerCurrent();
    public string StatusMessage => _moveLimitReached ? "Save these changes before moving more columns." : string.Empty;

    public bool SelectColumn(BoardColumnSummaryDto column)
    {
        if (_disposed || !_isOwnerCurrent() || !Columns.Contains(column) || !CanSave) return false;
        if (_selected?.Id == column.Id) return true;
        _selected = column;
        PublishColumns();
        return true;
    }

    private void ResetWindow(int? anchor)
    {
        _viewportId = anchor;
        _hasCapturedViewport = false;
        Pages.ResetBounded(_read, () => !_disposed && _isOwnerCurrent(),
            () => new(_viewportId, new HashSet<int>()), anchor);
    }

    public void CaptureViewport(int columnId)
    {
        if (_disposed || !_isOwnerCurrent() || !Pages.Items.Any(column => column.Id == columnId)) return;
        _viewportId = columnId;
        _hasCapturedViewport = true;
    }

    public async Task LoadMoreAsync()
    {
        VerifyOwner();
        if (!CanLoadMore) return;
        if (!_hasCapturedViewport) _viewportId = Pages.Items.LastOrDefault()?.Id;
        await Pages.LoadMoreAsync();
        CompleteRead();
    }

    public async Task LoadPreviousAsync()
    {
        VerifyOwner();
        if (!CanLoadPrevious) return;
        if (!_hasCapturedViewport) _viewportId = Pages.Items.FirstOrDefault()?.Id;
        await Pages.LoadPreviousAsync();
        CompleteRead();
    }

    public Task LoadBeginningAsync() => LoadAroundAsync(null);

    public async Task LoadAroundAsync(int? anchor)
    {
        VerifyOwner();
        ResetWindow(anchor);
        await Pages.LoadMoreAsync();
        CompleteRead();
    }

    public async Task RetryAsync()
    {
        VerifyOwner();
        await Pages.RefreshAsync();
        CompleteRead();
    }

    private void CompleteRead()
    {
        VerifyOwner();
        if (Pages.HasError)
        {
            Error = Pages.Error;
            return;
        }
        if (_revision is not null && _revision != Pages.CollectionVersion)
        {
            Error = "The board changed. Close and reopen column management before saving.";
            return;
        }
        _revision ??= Pages.CollectionVersion;
        Error = string.Empty;
        PublishColumns();
    }

    public async Task<bool> MoveAsync(int columnId, int direction)
    {
        VerifyOwner();
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (_moves.Count >= MaximumDraftMoves)
        {
            _moveLimitReached = true;
            return false;
        }
        var selected = Columns.FirstOrDefault(column => column.Id == columnId);
        if (selected is null) return false;
        _selected = selected;
        var anchor = _moves.LastOrDefault(move => move.Column.Id == columnId)?.NeighborId ?? columnId;
        if (!Pages.Items.Any(column => column.Id == anchor)) await LoadAroundAsync(anchor);
        VerifyOwner();
        if (!CanSave) return false;
        var nodes = BuildOrderNodes();
        var neighbor = FindNeighbor(nodes, columnId, direction);
        if (neighbor?.Id == EndBoundary && CanLoadMore) await LoadMoreAsync();
        else if (neighbor?.Id == StartBoundary && CanLoadPrevious) await LoadPreviousAsync();
        else if (neighbor is { Column: null } && neighbor.Id > 0) await LoadAroundAsync(neighbor.Id);
        VerifyOwner();
        if (!CanSave) return false;
        neighbor = FindNeighbor(BuildOrderNodes(), columnId, direction);
        if (neighbor?.Column is not { } adjacent) return false;
        _moves.Add(new(selected, adjacent.Id, adjacent.Position, new(columnId, Direction: direction)));
        PublishColumns();
        return true;
    }

    private const int StartBoundary = int.MinValue;
    private const int EndBoundary = int.MinValue + 1;
    private sealed record DraftMove(BoardColumnSummaryDto Column, int NeighborId, int NeighborPosition, ColumnOrderIntentDto Intent);
    private sealed record OrderNode(int Id, int Position, BoardColumnSummaryDto? Column);

    private List<OrderNode> BuildOrderNodes()
    {
        var known = Pages.Items.Concat(_moves.Select(move => move.Column))
            .Concat(_selected is { } selection ? new[] { selection } : []).GroupBy(column => column.Id)
            .ToDictionary(group => group.Key, group => new OrderNode(group.Key, group.First().Position, group.First()));
        foreach (var move in _moves)
            known.TryAdd(move.NeighborId, new(move.NeighborId, move.NeighborPosition, null));
        var nodes = known.Values.OrderBy(node => node.Position).ThenBy(node => node.Id).ToList();
        if (Pages.Items.Count > 0)
        {
            nodes.Insert(nodes.FindIndex(node => node.Id == Pages.Items[0].Id), new(StartBoundary, 0, null));
            nodes.Insert(nodes.FindIndex(node => node.Id == Pages.Items[^1].Id) + 1, new(EndBoundary, 0, null));
        }
        // Stable server interval markers do not move with a draft row. A boundary
        // swap can leave or enter this interval without retaining an earlier page.
        foreach (var move in _moves)
        {
            var node = nodes.First(candidate => candidate.Id == move.Column.Id);
            nodes.Remove(node);
            var adjacent = nodes.FindIndex(candidate => candidate.Id == move.NeighborId);
            nodes.Insert(adjacent + (move.Intent.Direction > 0 ? 1 : 0), node);
        }
        return nodes;
    }

    private static OrderNode? FindNeighbor(List<OrderNode> nodes, int id, int direction)
    {
        var index = nodes.FindIndex(node => node.Id == id);
        var next = index + direction;
        return index >= 0 && next >= 0 && next < nodes.Count ? nodes[next] : null;
    }

    private void PublishColumns()
    {
        if (Pages.Items.Count == 0) return;
        var nodes = BuildOrderNodes();
        var start = nodes.FindIndex(node => node.Id == StartBoundary);
        var end = nodes.FindIndex(node => node.Id == EndBoundary);
        var rows = nodes.Skip(start + 1).Take(Math.Max(0, end - start - 1))
            .Where(node => node.Column is not null).Select(node => node.Column!).ToList();
        if (_selected is not null && rows.All(row => row.Id != _selected.Id))
        {
            if (nodes.FindIndex(node => node.Id == _selected.Id) < start) rows.Insert(0, _selected);
            else rows.Add(_selected);
        }
        if (rows.Count > MaximumRetainedColumns) throw new InvalidOperationException("The column draft window exceeded its bound.");
        var ids = rows.Select(row => row.Id).ToHashSet();
        for (var index = Columns.Count - 1; index >= 0; index--)
            if (!ids.Contains(Columns[index].Id)) Columns.RemoveAt(index);
        for (var index = 0; index < rows.Count; index++)
        {
            var existing = Columns.ToList().FindIndex(column => column.Id == rows[index].Id);
            if (existing < 0) Columns.Insert(index, rows[index]);
            else
            {
                if (existing != index) Columns.Move(existing, index);
                if (Columns[index] != rows[index]) Columns[index] = rows[index];
            }
        }
    }

    public ColumnOrderRequestDto BuildRequest()
    {
        var revision = RequireRevision();
        if (_moves.Count == 0) throw new InvalidOperationException("There are no column order changes to save.");
        return new(revision, _moves.Select(move => move.Intent).ToArray());
    }

    public string RequireRevision()
    {
        VerifyOwner();
        if (!CanSave)
            throw new InvalidOperationException("Refresh column management before saving.");
        return _revision!;
    }

    private void VerifyOwner()
    {
        if (_disposed || !_isOwnerCurrent()) throw new OperationCanceledException("The board owner changed.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Pages.Dispose();
        _moves.Clear();
        Columns.Clear();
        _selected = null;
        _revision = null;
    }
}
