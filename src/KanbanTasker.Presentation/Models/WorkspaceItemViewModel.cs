using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

public sealed class WorkspaceItemViewModel : Observable
{
    private bool _isCurrent;

    public WorkspaceItemViewModel(WorkspaceDto workspace, bool isCurrent)
    {
        Workspace = workspace;
        _isCurrent = isCurrent;
    }

    public WorkspaceDto Workspace { get; }
    public int Id => Workspace.Id;
    public string Name => Workspace.Name;
    public string Description => string.IsNullOrWhiteSpace(Workspace.Description) ? "No description" : Workspace.Description;
    public int BoardCount => Workspace.BoardCount;
    public int ListCount => Workspace.ListCount;
    public bool IsArchived => Workspace.ArchivedAt is not null;
    public bool IsOwner => string.Equals(Workspace.Role, "Owner", StringComparison.OrdinalIgnoreCase);
    public bool CanMakeCurrent => !IsArchived && !IsCurrent;
    public bool CanEdit => IsOwner && !IsArchived;
    public bool CanRestore => IsOwner && IsArchived;
    public string CountSummary => $"{BoardCount} {(BoardCount == 1 ? "board" : "boards")} · {ListCount} {(ListCount == 1 ? "list" : "lists")}";
    public string ArchivedSummary => Workspace.ArchivedAt is { } archivedAt
        ? $"Archived {archivedAt.ToLocalTime():MMM d, yyyy}"
        : string.Empty;

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (SetProperty(ref _isCurrent, value))
            {
                OnPropertyChanged(nameof(CanMakeCurrent));
            }
        }
    }
}
