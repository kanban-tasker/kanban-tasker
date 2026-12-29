using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record BoardDestinationChoice(int Id, string Name);

/// <summary>A short-lived, owner-fenced selection window. It never dispatches a mutation.</summary>
public sealed class BoardDestinationPicker(
    Func<string, TaskWindowRead, CancellationToken, Task<PageDto<BoardDestinationChoice>>> read,
    Func<bool> isCurrent) : IDisposable
{
    private bool _disposed;
    private int? _visibleId;
    private string? _selectionVersion;
    public ReversibleTaskWindowCollection<BoardDestinationChoice> Results { get; } = new(choice => choice.Id);
    public BoardDestinationChoice? SelectedChoice { get; private set; }
    public bool IsCurrent => !_disposed && isCurrent();
    public Task SearchAsync(string query)
    {
        var normalized = query.Trim();
        _visibleId = null;
        Results.Reset((page, cancellation) => read(normalized, page, cancellation), () => IsCurrent,
            () => new(_visibleId, new HashSet<int>()));
        return Results.LoadMoreAsync();
    }

    public bool CanSelect(BoardDestinationChoice choice) => IsCurrent && !Results.HasError && !Results.IsLoading
        && (Results.Items.Contains(choice) || SelectedChoice == choice && _selectionVersion == Results.CollectionVersion);

    public bool TrySelect(BoardDestinationChoice choice)
    {
        if (!CanSelect(choice)) return false;
        SelectedChoice = choice;
        _selectionVersion = Results.CollectionVersion;
        return true;
    }

    public Task LoadMoreAsync()
    {
        _visibleId = Results.Items.LastOrDefault()?.Id;
        return Results.LoadMoreAsync();
    }

    public Task LoadPreviousAsync()
    {
        _visibleId = Results.Items.FirstOrDefault()?.Id;
        return Results.LoadPreviousAsync();
    }

    public Task LoadBeginningAsync()
    {
        _visibleId = null;
        return Results.RefreshFromAsync(null, refillRetained: false);
    }

    public void Dispose()
    {
        _disposed = true;
        SelectedChoice = null;
        Results.Dispose();
    }
}
