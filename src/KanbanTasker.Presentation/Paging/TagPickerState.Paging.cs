using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed partial class TagPickerState
{
    private string? pageQuery;
    private int? visibleTagId;
    private long selectionIntent;
    private Task? operation;
    private bool pendingRefresh;
    private bool authorityUnconfirmed;
    private bool disposed;
    private bool missingAnchorRecovered;
    private long publication;
    private int? refreshPageReads;
    private long refreshBudgetGeneration;

    public int? VisibleTagId => visibleTagId;
    public long WindowGeneration => generation;
    public bool OwnsWindow(long version) => !disposed && version == generation
        && session?.IsCurrent == true && !IsAccessDenied && !authorityUnconfirmed;

    public void CaptureTagAnchor(int id)
    {
        if (OwnsWindow(generation) && Pages.Items.Any(tag => tag.Id == id)) visibleTagId = id;
    }

    public Task RefreshAsync(IClientTagCatalogSession ownedSession, string query)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        query = query.Trim();
        if (ReferenceEquals(session, ownedSession) && pageQuery == query && operation is { IsCompleted: false })
        {
            pendingRefresh = true;
            return operation;
        }
        var sameQuery = ReferenceEquals(session, ownedSession) && pageQuery == query;
        request?.Cancel();
        request?.Dispose();
        request = new();
        generation++;
        session = ownedSession;
        pageQuery = query;
        pendingRefresh = false;
        selectionDenied = false;
        authorityUnconfirmed = false;
        selectionError = string.Empty;
        if (!sameQuery)
        {
            visibleTagId = null;
            selectionVersion = null;
        }
        var version = generation;
        bool Current() => CurrentOwner(version);
        TaskWindowBookmark Bookmark() => new(visibleTagId, new HashSet<int>());
        if (sameQuery) Pages.Rebind(ReadPageAsync, Current, Bookmark);
        else Pages.Reset(ReadPageAsync, Current, Bookmark);
        return RunOperationAsync(() => RefreshCoreAsync(true));
    }

    public Task LoadMoreAsync() => RequestContinuationAsync(false);
    public Task LoadPreviousAsync() => RequestContinuationAsync(true);

    private Task RequestContinuationAsync(bool previous)
    {
        if (session is { IsCurrent: false })
        {
            RetireProtectedRows();
            NotifyState();
            return Task.CompletedTask;
        }
        return (previous ? CanLoadPrevious : CanLoadMore)
            ? RunOperationAsync(() => ContinueAsync(previous)) : Task.CompletedTask;
    }

    private bool CurrentOwner(long version) => !disposed && version == generation
        && session?.IsCurrent == true && request?.IsCancellationRequested == false;

    private async Task RunOperationAsync(Func<Task> read)
    {
        var version = generation;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        operation = completion.Task;
        isLoading = true;
        missingAnchorRecovered = false;
        NotifyState();
        try
        {
            await read();
            while (CurrentOwner(version) && pendingRefresh)
            {
                pendingRefresh = false;
                missingAnchorRecovered = false;
                await RefreshCoreAsync(true);
            }
        }
        catch (OperationCanceledException) when (!CurrentOwner(version)) { }
        catch (Exception exception)
        {
            if (CurrentOwner(version)) HandleReadFailure(exception);
        }
        finally
        {
            if (version == generation)
            {
                if (!CurrentOwner(version) || authorityUnconfirmed || Pages.IsAccessDenied)
                    RetireProtectedRows();
                isLoading = false;
                NotifyState();
            }
            completion.TrySetResult();
        }
    }

    private async Task RefreshCoreAsync(bool allowRebase)
    {
        var version = generation;
        var intent = selectionIntent;
        selectionError = string.Empty;
        var exact = await session!.ReadSelectionAsync(string.Join(',', selectedNames), request!.Token);
        if (!CurrentOwner(version)) return;
        if (intent != selectionIntent)
        {
            pendingRefresh = true;
            return;
        }
        ValidateSelection(exact, session.WorkspaceId);
        selectionVersion = exact.CollectionVersion;
        var anchor = visibleTagId;
        var accepted = publication;
        refreshBudgetGeneration = version;
        refreshPageReads = 0;
        try
        {
            await Pages.RefreshFromAsync(anchor);
        }
        finally
        {
            if (refreshBudgetGeneration == version) refreshPageReads = null;
        }
        if (!CurrentOwner(version)) return;
        if (authorityUnconfirmed || Pages.IsAccessDenied)
        {
            RetireProtectedRows();
            return;
        }
        if (Pages.RequiresRefresh && Pages.ErrorStatusCode == HttpStatusCode.Conflict && allowRebase)
        {
            await RefreshCoreAsync(false);
            return;
        }
        if (Pages.HasError) return;
        if (accepted == publication)
        {
            if (visibleTagId != anchor) pendingRefresh = true;
            else selectionError = "Tags changed while loading. Refresh the tag selection.";
            return;
        }
        if (intent != selectionIntent)
        {
            pendingRefresh = true;
            return;
        }
        selectedTags.Clear();
        foreach (var item in exact.Items)
            if (item.Selected is not null) selectedTags[item.Name] = item.Selected;
        PublishSelection();
    }

    private async Task ContinueAsync(bool previous)
    {
        var version = generation;
        if (previous) await Pages.LoadPreviousAsync();
        else await Pages.LoadMoreAsync();
        if (!CurrentOwner(version)) return;
        if (authorityUnconfirmed || Pages.IsAccessDenied)
        {
            RetireProtectedRows();
            return;
        }
        if (Pages.RequiresRefresh && Pages.ErrorStatusCode == HttpStatusCode.Conflict)
            await RefreshCoreAsync(false);
    }

    private async Task<PageDto<TaskTagDto>> ReadPageAsync(TaskWindowRead read, CancellationToken token)
    {
        var version = generation;
        var owner = session!;
        try
        {
            if (refreshBudgetGeneration == version && refreshPageReads is int reads)
            {
                if (reads >= 6) throw new InvalidDataException("The tag refresh exceeded its bounded page budget.");
                refreshPageReads = reads + 1;
            }
            var page = await owner.ReadPageAsync(pageQuery!, new() { PageSize = 50, Cursor = read.Cursor },
                token, read.AnchorTaskId, read.BeforeTaskId);
            if (!CurrentOwner(version)) throw new OperationCanceledException();
            ValidatePage(page, owner.WorkspaceId, read);
            if (page.CollectionVersion != selectionVersion) throw Changed();
            return page;
        }
        catch (KanbanApiException exception) when (CurrentOwner(version) && !missingAnchorRecovered
            && (read.AnchorTaskId.HasValue || read.BeforeTaskId.HasValue) && exception.StatusCode == HttpStatusCode.NotFound)
        {
            authorityUnconfirmed = true;
            var intent = selectionIntent;
            var proof = await owner.ReadPageAsync(pageQuery!, new() { PageSize = 50 }, token);
            if (!CurrentOwner(version)) throw new OperationCanceledException();
            ValidatePage(proof, owner.WorkspaceId, new(null));
            var exact = await owner.ReadSelectionAsync(string.Join(',', selectedNames), token);
            if (!CurrentOwner(version) || intent != selectionIntent) throw new OperationCanceledException();
            ValidateSelection(exact, owner.WorkspaceId);
            if (proof.CollectionVersion != exact.CollectionVersion || proof.TotalCount is null
                || proof.TotalCount < proof.Items.Count) throw Changed();
            authorityUnconfirmed = false;
            missingAnchorRecovered = true;
            if (visibleTagId == read.AnchorTaskId || visibleTagId == read.BeforeTaskId) visibleTagId = null;
            throw Changed();
        }
    }

    private static void ValidatePage(PageDto<TaskTagDto> page, int workspaceId, TaskWindowRead read)
    {
        if (page.Items.Any(tag => tag.Id <= 0 || tag.WorkspaceId != workspaceId || string.IsNullOrWhiteSpace(tag.Name))
            || page.Items.Count > 50 || string.IsNullOrWhiteSpace(page.CollectionVersion)
            || page.Items.Select(tag => tag.Id).Distinct().Count() != page.Items.Count
            || page.TotalCount < 0 || page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor)
                || page.NextCursor.Length > 4096 || page.Items.Count == 0 || page.NextCursor == read.Cursor)
            || (read.AnchorTaskId.HasValue || read.BeforeTaskId.HasValue) && !page.IsAnchoredWindow
            || read.Cursor is null && read.AnchorTaskId is int anchor && page.Items.FirstOrDefault()?.Id != anchor
            || read.BeforeTaskId is int before && page.Items.Any(tag => tag.Id == before))
            throw new InvalidDataException("The tag read did not match the requested window.");
    }

    private static KanbanApiException Changed() => new(HttpStatusCode.Conflict,
        "Tags changed while loading. Refresh the tag selection.", "paging_collection_changed");

    private void HandleReadFailure(Exception exception)
    {
        selectionError = "Tags could not be loaded. Refresh to try again.";
        if (authorityUnconfirmed || exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized
            or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
            RetireProtectedRows();
    }

    private void RetireProtectedRows()
    {
        selectionDenied = true;
        selectionVersion = null;
        selectionError = "Tag access could not be confirmed. Your selected names are preserved. Retry when available.";
        visibleTagId = null;
        Pages.Clear();
        ClearResolvedSelection();
    }
}
