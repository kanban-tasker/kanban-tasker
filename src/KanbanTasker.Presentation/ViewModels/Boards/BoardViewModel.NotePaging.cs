using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private int? _notePageTaskId;
    private Func<bool>? _notePageIsCurrent;
    private Action<Action>? _notePageCommit;
    private int? _visibleNoteId;
    private string? _noteWindowVersion;
    private int? _noteWindowFirstId;
    public event EventHandler? NoteWindowChanged;
    public ReversibleTaskWindowCollection<TaskNoteVersionDto> NotePages { get; } = new(note => note.Id);
    public int? VisibleNoteId => _visibleNoteId;
    public IAsyncRelayCommand LoadOlderNotesCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadNewerNotesCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshNotePagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfNotesCommand { get; private set; } = null!;
    public bool UsesNotePaging => UsesActivityPaging && _cloudPageReader is IClientTaskHistoryPageReader;
    public string NoteResultSummary => NotePages.TotalCount is long count
        ? $"Showing {NotePages.Items.Count:N0} of {count:N0} note versions" : string.Empty;

    private void InitializeNotePaging()
    {
        LoadOlderNotesCommand = new AsyncRelayCommand(LoadOlderNotesAsync, () => NotePages.CanLoadMore);
        LoadNewerNotesCommand = new AsyncRelayCommand(LoadNewerNotesAsync, () => NotePages.CanLoadPrevious);
        RefreshNotePagesCommand = new AsyncRelayCommand(RefreshPagedNotesAsync, () => !NotePages.IsLoading);
        StartOfNotesCommand = new AsyncRelayCommand(async () =>
        {
            _visibleNoteId = null;
            await NotePages.RefreshFromAsync(null, refillRetained: false);
            PublishNotePages(refresh: true);
        }, () => !NotePages.IsLoading);
        NotePages.PropertyChanged += (_, _) =>
        {
            LoadOlderNotesCommand.NotifyCanExecuteChanged();
            LoadNewerNotesCommand.NotifyCanExecuteChanged();
            RefreshNotePagesCommand.NotifyCanExecuteChanged();
            StartOfNotesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(NoteResultSummary));
        };
    }

    private bool IsNotePageCurrent(int taskId) => UsesNotePaging && _notePageIsCurrent?.Invoke() == true
        && CurrentTask.ID == taskId && IsPaneOpen;

    private void ResetNotePages(int taskId)
    {
        _notePageTaskId = taskId;
        _visibleNoteId = null;
        _noteWindowVersion = null;
        _noteWindowFirstId = null;
        var reader = (IClientTaskHistoryPageReader)_cloudPageReader!;
        var workspaceId = _pageWorkspaceId;
        var account = _pageAccount!;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var editor = CurrentTask;
        var generation = _taskEditGeneration;
        _notePageCommit = commit;
        _notePageIsCurrent = () => ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true
            && ReferenceEquals(editor, CurrentTask) && generation == _taskEditGeneration;
        NotePages.Reset((window, token) => reader.ReadNoteHistoryPageAsync(workspaceId, taskId,
            new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<TaskNoteVersionDto>.PageSize },
            token, account, window.AnchorTaskId, window.BeforeTaskId),
            () => IsNotePageCurrent(taskId), () => new(_visibleNoteId, new HashSet<int>()));
    }

    private async Task LoadFirstNotePageAsync(int taskId)
    {
        if (!UsesNotePaging || taskId <= 0) return;
        ResetNotePages(taskId);
        await LoadOlderNotesAsync();
    }

    private async Task LoadOlderNotesAsync()
    {
        await NotePages.LoadMoreAsync();
        await RecoverChangedNoteWindowAsync();
        PublishNotePages();
    }

    private async Task LoadNewerNotesAsync()
    {
        await NotePages.LoadPreviousAsync();
        await RecoverChangedNoteWindowAsync();
        PublishNotePages();
    }

    private async Task RefreshPagedNotesAsync()
    {
        if (!UsesNotePaging || CurrentTask.ID <= 0) return;
        if (_notePageTaskId != CurrentTask.ID) ResetNotePages(CurrentTask.ID);
        await NotePages.RefreshFromAsync(_visibleNoteId
            ?? (NotePages.HasEarlierResults ? NotePages.Items.FirstOrDefault()?.Id : null));
        await RecoverChangedNoteWindowAsync();
        PublishNotePages(refresh: true);
    }

    private Task RecoverChangedNoteWindowAsync() =>
        IsNotePageCurrent(CurrentTask.ID) && NotePages.RequiresRefresh
            && NotePages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict
        ? NotePages.RefreshFromAsync(_visibleNoteId, refillRetained: false)
        : Task.CompletedTask;

    private void PublishNotePages(bool refresh = false)
    {
        if (_notePageTaskId is not int taskId || !IsNotePageCurrent(taskId)) return;
        try
        {
            _notePageCommit!(() =>
            {
                if (!IsNotePageCurrent(taskId)) throw new OperationCanceledException();
                for (var index = 0; index < NotePages.Items.Count; index++)
                {
                    var note = NotePages.Items[index];
                    var old = CurrentTaskNoteVersions.FirstOrDefault(item => item.Id == note.Id);
                    var oldIndex = old is null ? -1 : CurrentTaskNoteVersions.IndexOf(old);
                    if (oldIndex >= 0 && oldIndex != index) CurrentTaskNoteVersions.Move(oldIndex, index);
                    if (index < CurrentTaskNoteVersions.Count) CurrentTaskNoteVersions[index] = note;
                    else CurrentTaskNoteVersions.Add(note);
                }
                while (CurrentTaskNoteVersions.Count > NotePages.Items.Count)
                    CurrentTaskNoteVersions.RemoveAt(CurrentTaskNoteVersions.Count - 1);
                var firstId = NotePages.Items.FirstOrDefault()?.Id;
                var changed = _noteWindowVersion != NotePages.CollectionVersion || _noteWindowFirstId != firstId;
                _noteWindowVersion = NotePages.CollectionVersion;
                _noteWindowFirstId = firstId;
                if (refresh || changed) NoteWindowChanged?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (OperationCanceledException) when (!IsNotePageCurrent(taskId)) { NotePages.Clear(); }
    }

    public void CaptureNoteAnchor(int noteId)
    {
        if (!IsNotePageCurrent(CurrentTask.ID)) return;
        if (NotePages.Items.Any(item => item.Id == noteId)) _visibleNoteId = noteId;
    }

    public bool OwnsNoteWindow(int taskId) => IsNotePageCurrent(taskId);
}
