using KanbanTasker.Shared.Base;

namespace KanbanTasker.Presentation.Models;

public sealed class KanbanStepPreview : Observable
{
    private bool _isComplete;

    public int Id { get; init; }

    public int TaskId { get; init; }

    public string Title { get; init; } = string.Empty;

    public bool IsComplete
    {
        get => _isComplete;
        set => SetProperty(ref _isComplete, value);
    }

    public int Position { get; init; }
}
