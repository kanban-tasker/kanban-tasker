using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using CommunityToolkit.Mvvm.Input;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class WorkspaceTagsViewModel
{
    private readonly ReversibleTaskWindowCollection<TaskTagDto> _tagPages = new(tag => tag.Id);
    private IClientTagCatalogSession? _pagedSession;
    private bool _profileResolved;
    private bool _scopeUnavailable;
    private bool _tagAuthorityUnconfirmed;
    private long _scopeGeneration;
    private long _queryGeneration;
    private long _tagReadOperation;
    private string? _pageQuery;
    private int? _visibleTagId;
    private IAsyncRelayCommand? _loadMoreTagsCommand;
    private IAsyncRelayCommand? _loadPreviousTagsCommand;
    public event EventHandler? TagWindowChanged;
    public long TagWindowGeneration => _queryGeneration;
    public IAsyncRelayCommand LoadMoreTagsCommand => _loadMoreTagsCommand ??= new AsyncRelayCommand(LoadMoreAsync, () => CanLoadMore);
    public IAsyncRelayCommand LoadPreviousTagsCommand => _loadPreviousTagsCommand ??= new AsyncRelayCommand(LoadPreviousAsync, () => CanLoadPrevious);

    public bool UsesPaging => _pagedSession is not null;
    public bool CanLoadMore => UsesPaging && !_scopeUnavailable && !IsBusy && _tagPages.CanLoadMore;
    public bool CanLoadPrevious => UsesPaging && !_scopeUnavailable && !IsBusy && _tagPages.CanLoadPrevious;
    public bool HasEarlierTags => UsesPaging && _tagPages.HasEarlierResults;
    public bool HasTagReadError => _tagPages.HasError;
    public string PageCountText => _tagPages.TotalCount is long total ? $"{VisibleTags.Count:N0} of {total:N0} matching tags" : string.Empty;
    private bool CanEditCurrentScope => !_scopeUnavailable && (_pagedSession?.IsCurrent ?? true);

    private void ResetPagedScope()
    {
        _scopeGeneration++;
        _queryGeneration++;
        _pageQuery = null;
        _visibleTagId = null;
        _pagedSession?.Dispose();
        _pagedSession = null;
        _profileResolved = false;
        _scopeUnavailable = false;
        _tagAuthorityUnconfirmed = false;
        IsSaving = false;
        IsLoading = false;
        _tagPages.Clear();
        VisibleTags.Clear();
        _catalog.Clear();
        ClearSelection();
    }

    private async Task<bool> TryLoadPagesAsync(CancellationToken cancellationToken)
    {
        if (catalogService is not IClientTagCatalogSessionFactory factory) return false;
        if (_profileResolved && _pagedSession is null) return false;
        var scope = _scopeGeneration;
        IsLoading = true;
        try
        {
            if (!_profileResolved)
            {
                var session = await factory.OpenTagSessionAsync(WorkspaceId, cancellationToken);
                if (scope != _scopeGeneration) { session?.Dispose(); return true; }
                _pagedSession = session;
                _profileResolved = true;
            }
            if (_pagedSession is null) return false;
            await RefreshPagesAsync();
        }
        catch
        {
            if (scope == _scopeGeneration)
            {
                _scopeUnavailable = true;
                VisibleTags.Clear();
                ErrorMessage = "Workspace tags could not be loaded. Retry when this workspace is available.";
                CanRetryLoad = true;
            }
        }
        finally
        {
            if (scope == _scopeGeneration) { IsLoading = false; NotifyPageState(); }
        }
        return true;
    }

    public async Task RefreshPagesAsync()
    {
        if (_pagedSession is not { } session) return;
        var scope = _scopeGeneration;
        var query = ++_queryGeneration;
        _tagReadOperation++;
        var text = SearchText.Trim();
        bool Current() => scope == _scopeGeneration && query == _queryGeneration && session.IsCurrent;
        IsLoading = true;
        var recoveredMissingAnchorOperation = -1L;
        async Task<PageDto<TaskTagDto>> Read(TaskWindowRead window, CancellationToken token)
        {
            try
            {
                var page = await session.ReadPageAsync(text, new() { Cursor = window.Cursor,
                    PageSize = ReversibleTaskWindowCollection<TaskTagDto>.PageSize }, token, window.AnchorTaskId, window.BeforeTaskId);
                if (Current() && _tagAuthorityUnconfirmed)
                {
                    ValidateTagAuthorityProof(page);
                    _tagAuthorityUnconfirmed = false;
                }
                return page;
            }
            catch (KanbanTasker.Api.Client.KanbanApiException exception) when (Current()
                && recoveredMissingAnchorOperation != _tagReadOperation
                && (window.AnchorTaskId.HasValue || window.BeforeTaskId.HasValue)
                && exception.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // A missing row is not proof that the workspace is gone. Only an
                // authorized same-query read can permit a bounded rebase.
                _tagAuthorityUnconfirmed = true;
                var proof = await session.ReadPageAsync(text, new() { PageSize = ReversibleTaskWindowCollection<TaskTagDto>.PageSize }, token);
                if (!Current()) throw new OperationCanceledException();
                ValidateTagAuthorityProof(proof);
                _tagAuthorityUnconfirmed = false;
                recoveredMissingAnchorOperation = _tagReadOperation;
                if (_visibleTagId == window.AnchorTaskId || _visibleTagId == window.BeforeTaskId) _visibleTagId = null;
                throw new KanbanTasker.Api.Client.KanbanApiException(System.Net.HttpStatusCode.Conflict,
                    "The tag position changed.", code: "paging_collection_changed");
            }
        }
        TaskWindowBookmark Bookmark() => new(_visibleTagId, new HashSet<int>());
        if (_pageQuery == text)
        {
            _tagPages.Rebind(Read, Current, Bookmark);
            await _tagPages.RefreshFromAsync(_visibleTagId);
        }
        else
        {
            _pageQuery = text;
            _visibleTagId = null;
            _tagPages.Reset(Read, Current, Bookmark);
            await _tagPages.LoadMoreAsync();
        }
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        await RecoverChangedTagWindowAsync();
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        _scopeUnavailable = !session.IsCurrent || _tagAuthorityUnconfirmed || _tagPages.IsAccessDenied;
        PublishPages();
        IsLoading = false;
        NotifyPageState();
    }

    public async Task LoadMoreAsync()
    {
        if (!CanLoadMore) return;
        _tagReadOperation++;
        var scope = _scopeGeneration;
        var query = _queryGeneration;
        IsLoading = true;
        await _tagPages.LoadMoreAsync();
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        await RecoverChangedTagWindowAsync();
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        _scopeUnavailable = _pagedSession?.IsCurrent != true || _tagAuthorityUnconfirmed || _tagPages.IsAccessDenied;
        PublishPages();
        IsLoading = false;
        NotifyPageState();
    }

    public async Task LoadPreviousAsync()
    {
        if (!CanLoadPrevious) return;
        _tagReadOperation++;
        var scope = _scopeGeneration;
        var query = _queryGeneration;
        IsLoading = true;
        await _tagPages.LoadPreviousAsync();
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        await RecoverChangedTagWindowAsync();
        if (scope != _scopeGeneration || query != _queryGeneration) return;
        _scopeUnavailable = _pagedSession?.IsCurrent != true || _tagAuthorityUnconfirmed || _tagPages.IsAccessDenied;
        PublishPages();
        IsLoading = false;
        NotifyPageState();
    }

    private Task RecoverChangedTagWindowAsync() => _pagedSession?.IsCurrent == true
        && _tagPages.RequiresRefresh && _tagPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict
        ? _tagPages.RefreshFromAsync(_visibleTagId, refillRetained: false) : Task.CompletedTask;

    private void ValidateTagAuthorityProof(PageDto<TaskTagDto> page)
    {
        if (string.IsNullOrWhiteSpace(page.CollectionVersion) || page.TotalCount is null
            || page.TotalCount < page.Items.Count || page.Items.Count > ReversibleTaskWindowCollection<TaskTagDto>.PageSize
            || page.Items.Any(tag => tag.Id <= 0 || tag.WorkspaceId != WorkspaceId)
            || page.Items.Select(tag => tag.Id).Distinct().Count() != page.Items.Count
            || page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor)
                || page.NextCursor.Length > 4096 || page.Items.Count == 0))
            throw new InvalidOperationException("Tag access confirmation did not match the requested catalog.");
    }

    public bool OwnsTagWindow(long generation) => generation == _queryGeneration
        && !_scopeUnavailable && _pagedSession?.IsCurrent == true;

    public int? VisibleTagId => _visibleTagId;

    public void CaptureTagAnchor(int tagId)
    {
        if (OwnsTagWindow(_queryGeneration) && _tagPages.Items.Any(tag => tag.Id == tagId)) _visibleTagId = tagId;
    }

    private void PublishPages()
    {
        if (_scopeUnavailable) VisibleTags.Clear();
        else
        {
            for (var index = 0; index < _tagPages.Items.Count; index++)
            {
                var tag = _tagPages.Items[index];
                var old = VisibleTags.FirstOrDefault(item => item.Id == tag.Id);
                var oldIndex = old is null ? -1 : VisibleTags.IndexOf(old);
                if (oldIndex >= 0 && oldIndex != index) VisibleTags.Move(oldIndex, index);
                if (index < VisibleTags.Count) VisibleTags[index] = tag;
                else VisibleTags.Add(tag);
            }
            while (VisibleTags.Count > _tagPages.Items.Count) VisibleTags.RemoveAt(VisibleTags.Count - 1);
        }
        ErrorMessage = _tagAuthorityUnconfirmed ? "Tag access could not be confirmed. Your editor draft is preserved. Retry when this workspace is available."
            : _scopeUnavailable ? "This tag workspace is no longer available. Your editor draft is preserved."
            : _tagPages.Error;
        CanRetryLoad = _scopeUnavailable || _tagPages.HasError;
        OnPropertyChanged(nameof(HasVisibleTags));
        TagWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<WorkspaceTagSaveOutcome> SavePagedAsync(string name, CancellationToken cancellationToken)
    {
        if (IsBusy || _pagedSession is not { IsCurrent: true } session) return WorkspaceTagSaveOutcome.Failed;
        var scope = _scopeGeneration;
        var selection = _editorSelectionGeneration;
        var editor = _editorGeneration;
        var id = SelectedTag?.Id ?? 0;
        var draft = new TaskTagDto { Id = id, WorkspaceId = WorkspaceId, Name = name, ColorHex = DraftColorHex };
        IsSaving = true;
        try
        {
            var saved = await session.SaveAsync(draft, cancellationToken);
            if (scope != _scopeGeneration || !session.IsCurrent) return WorkspaceTagSaveOutcome.Failed;
            AcknowledgeSavedEditor(saved, selection, editor);
            RetireMutationAnchor(id);
            catalogChangedNotifier.NotifyChanged(WorkspaceId);
            await RefreshPagesAsync();
            if (scope != _scopeGeneration || !session.IsCurrent) return WorkspaceTagSaveOutcome.Failed;
            return id > 0 ? WorkspaceTagSaveOutcome.Updated : WorkspaceTagSaveOutcome.Created;
        }
        catch (Exception exception)
        {
            if (scope == _scopeGeneration)
            {
                InvalidateDeniedMutation(exception, session);
                ErrorMessage = "The tag save could not be confirmed. Refresh before retrying; your draft is preserved.";
            }
            return WorkspaceTagSaveOutcome.Failed;
        }
        finally { if (scope == _scopeGeneration) IsSaving = false; }
    }

    private async Task<bool> DeletePagedAsync(CancellationToken cancellationToken)
    {
        if (!CanDelete || _pagedSession is not { IsCurrent: true } session) return false;
        var scope = _scopeGeneration;
        var selection = _editorSelectionGeneration;
        var editor = _editorGeneration;
        var id = SelectedTag!.Id;
        IsSaving = true;
        try
        {
            await session.DeleteAsync(id, cancellationToken);
            if (scope != _scopeGeneration || !session.IsCurrent) return false;
            AcknowledgeDeletedEditor(selection, editor);
            RetireMutationAnchor(id);
            _tagPages.ApplyReceiptProjection(_tagPages.Items.Where(tag => tag.Id != id).ToArray(), -1, false, false);
            PublishPages();
            catalogChangedNotifier.NotifyChanged(WorkspaceId);
            await RefreshPagesAsync();
            return scope == _scopeGeneration && session.IsCurrent;
        }
        catch (Exception exception)
        {
            if (scope == _scopeGeneration)
            {
                InvalidateDeniedMutation(exception, session);
                ErrorMessage = "The tag deletion could not be confirmed. Refresh before retrying.";
            }
            return false;
        }
        finally { if (scope == _scopeGeneration) IsSaving = false; }
    }

    private void RetireMutationAnchor(int id)
    {
        if (_visibleTagId != id) return;
        var index = _tagPages.Items.ToList().FindIndex(tag => tag.Id == id);
        _visibleTagId = _tagPages.Items.Skip(index + 1).FirstOrDefault(tag => tag.Id != id)?.Id
            ?? _tagPages.Items.Take(Math.Max(0, index)).LastOrDefault()?.Id;
    }

    private void InvalidateDeniedMutation(Exception exception, IClientTagCatalogSession session)
    {
        if (session.IsCurrent && exception is not KanbanTasker.Api.Client.KanbanApiException
            { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                or System.Net.HttpStatusCode.PaymentRequired or System.Net.HttpStatusCode.NotFound }) return;
        _scopeUnavailable = true;
        _tagPages.Clear();
        VisibleTags.Clear();
        CanRetryLoad = true;
        OnPropertyChanged(nameof(HasVisibleTags));
        NotifyPageState();
    }

    private void NotifyPageState()
    {
        OnPropertyChanged(nameof(UsesPaging));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(CanLoadPrevious));
        OnPropertyChanged(nameof(HasEarlierTags));
        OnPropertyChanged(nameof(HasTagReadError));
        _loadMoreTagsCommand?.NotifyCanExecuteChanged();
        _loadPreviousTagsCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(PageCountText));
        NotifyOperationChanged();
    }

    public void Dispose()
    {
        ResetPagedScope();
        _tagPages.Dispose();
    }

    public void Suspend() => ResetPagedScope();
}
