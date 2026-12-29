using System.Collections.ObjectModel;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Base;
using CommunityToolkit.Mvvm.Input;

namespace KanbanTasker.Presentation.Models.KanbanBoard;

public sealed class KanbanBoardColumn : Observable
{
    private bool _isCollapsed;
    private bool _isDragOver;
    private long? _serverCount;
    private bool _isLoading;
    private bool _hasMore;
    private bool _requiresRefresh;
    private string _pagingError = string.Empty;
    private bool _isPagingErrorShared;
    private long _viewportRestoreVersion;
    private bool _isTaskReadAdmitted;
    private bool _isTaskWindowCurrent = true;
    private bool _isKeyboardFocusPinned;

    public bool HasMeasuredTaskViewport { get; private set; }
    public bool IsTaskReadAdmitted => _isTaskReadAdmitted;
    public bool IsTaskWindowCurrent
    {
        get => _isTaskWindowCurrent;
        internal set => SetProperty(ref _isTaskWindowCurrent, value);
    }

    public void SetTaskReadAdmission(bool admitted)
    {
        HasMeasuredTaskViewport = true;
        SetProperty(ref _isTaskReadAdmitted, admitted, nameof(IsTaskReadAdmitted));
    }

    internal void ResetTaskReadAdmission()
    {
        HasMeasuredTaskViewport = false;
        SetProperty(ref _isTaskReadAdmitted, false, nameof(IsTaskReadAdmitted));
    }

    public bool IsViewportAnchor { get; set; }
    public double HorizontalViewportOffset { get; set; }
    public bool IsKeyboardFocusPinned
    {
        get => _isKeyboardFocusPinned;
        set
        {
            if (SetProperty(ref _isKeyboardFocusPinned, value))
            {
                OnPropertyChanged(nameof(IsInteractionPinned));
            }
        }
    }
    public bool IsDragPinned { get; set; }
    public bool IsInteractionPinned => IsKeyboardFocusPinned || IsDragPinned;
    public bool IsReadOnlyUnassigned { get; set; }
    public bool UsesBoundedHeaderWindow { get; set; }
    public string AddActionText => IsReadOnlyUnassigned ? "Create a column to organize these tasks" : "Add task to this column";
    public int? ViewportTaskId { get; set; }
    public double ViewportTaskOffset { get; set; }
    public long ViewportRestoreVersion => _viewportRestoreVersion;
    public bool IsViewportRestorePending { get; set; }

    public void RequestViewportRestore()
    {
        IsViewportRestorePending = true;
        _viewportRestoreVersion++;
        OnPropertyChanged(nameof(ViewportRestoreVersion));
    }

    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Position { get; set; }

    public int MaxTaskLimit { get; set; }

    public ObservableCollection<KanbanTaskCard> Cards { get; } = [];

    public long TotalCount => _serverCount ?? Cards.Count;
    public bool IsPaged => _serverCount.HasValue;
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }
    public bool HasMore { get => _hasMore; private set => SetProperty(ref _hasMore, value); }
    public bool RequiresRefresh { get => _requiresRefresh; private set => SetProperty(ref _requiresRefresh, value); }
    public string PagingError { get => _pagingError; private set => SetProperty(ref _pagingError, value); }
    public bool HasPagingError => !string.IsNullOrEmpty(PagingError);
    public bool HasVisiblePagingError => HasPagingError && !_isPagingErrorShared;
    public bool HasPagingStatus => IsLoading || HasVisiblePagingError;
    public string PagingActionText => HasPagingError ? "Refresh board" : "Load more tasks";
    public string PagingSummary => IsPaged ? $"Showing {Cards.Count:N0} of {TotalCount:N0} tasks" : string.Empty;
    public IAsyncRelayCommand? LoadMoreCommand { get; set; }
    public IAsyncRelayCommand? LoadPreviousCommand { get; set; }
    public IAsyncRelayCommand? RefreshCommand { get; set; }

    public void SharePagingErrorWithBoard(bool shared)
    {
        if (_isPagingErrorShared == shared) return;
        _isPagingErrorShared = shared;
        OnPropertyChanged(nameof(HasVisiblePagingError));
        OnPropertyChanged(nameof(HasPagingStatus));
    }

    public void UpdatePaging(long count, bool isLoading, bool hasMore, bool requiresRefresh, string error)
    {
        _serverCount = count;
        IsLoading = isLoading;
        HasMore = hasMore;
        RequiresRefresh = requiresRefresh;
        PagingError = error;
        OnPropertyChanged(nameof(IsPaged));
        OnPropertyChanged(nameof(HasPagingError));
        OnPropertyChanged(nameof(HasVisiblePagingError));
        OnPropertyChanged(nameof(HasPagingStatus));
        OnPropertyChanged(nameof(PagingActionText));
        OnPropertyChanged(nameof(LoadMoreCommand));
        OnPropertyChanged(nameof(LoadPreviousCommand));
        OnPropertyChanged(nameof(RefreshCommand));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(MaxText));
        NotifyCountsChanged();
    }

    public bool HasMaxTaskLimit => MaxTaskLimit > 0;

    public string CountText => $"{TotalCount} {(TotalCount == 1 ? "item" : "items")}";

    public string CollapsedText => $"{Name} ({TotalCount})";

    public string MaxText => HasMaxTaskLimit ? $"Max - {MaxTaskLimit}" : "No max";

    public bool IsOverLimit => HasMaxTaskLimit && TotalCount > MaxTaskLimit;

    public bool HasNoCards => TotalCount == 0;

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set => SetProperty(ref _isCollapsed, value);
    }

    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetProperty(ref _isDragOver, value);
    }

    public void NotifyCountsChanged()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CollapsedText));
        OnPropertyChanged(nameof(IsOverLimit));
        OnPropertyChanged(nameof(HasNoCards));
        OnPropertyChanged(nameof(PagingSummary));
    }
}
