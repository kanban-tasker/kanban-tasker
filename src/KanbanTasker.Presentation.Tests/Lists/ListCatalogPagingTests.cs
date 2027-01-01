using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Theory]
    [InlineData("archived")]
    [InlineData("edited")]
    [InlineData("denied")]
    [InlineData("switched")]
    public async Task OffPageLinkRechecksTheOwnedDetailAfterRefresh(string change)
    {
        var original = new TaskListItemDto { Id = 27, ListId = 99, Title = "Original" };
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(new(original), reader, out _);
        await model.InitializeAsync();
        var reads = 0;
        reader.ReadItems = () => Task.FromResult(new PageDto<TaskListItemDto>(
            [new() { Id = 28, ListId = 99 }], "next", "v2", 2));
        reader.ReadDetail = () =>
        {
            if (++reads == 1) return Task.FromResult<TaskListItemDto?>(original);
            if (change == "switched") model.OpenNewListEditor();
            if (change == "denied")
                return Task.FromException<TaskListItemDto?>(new KanbanApiException(HttpStatusCode.Forbidden, "private detail"));
            return Task.FromResult<TaskListItemDto?>(change == "archived" ? null :
                new TaskListItemDto { Id = 27, ListId = 99, Title = "Updated" });
        };

        var selection = await model.SelectListItemForOpenAsync(99, 27);

        Assert.Equal(2, reads);
        if (change == "edited") Assert.Equal("Updated", selection?.Item.Title);
        else Assert.Null(selection);
        Assert.Equal(change is "denied" or "archived", model.HasLoadError);
        Assert.DoesNotContain("private detail", model.LoadErrorMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    public async Task InitialItemLinkOpensWithPopulatedCatalog(int listId)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = listId, Title = "Linked item" });
        using var model = CreateCatalogModel(lists, new(), out _);
        var selected = await model.InitializeForItemAsync(listId, 27);
        Assert.True(model.UsesCatalogPaging);
        Assert.Equal(1, Assert.Single(model.CatalogPages.Items).Id);
        Assert.NotNull(selected);
        Assert.True(model.TryOpenItemEditor(selected));
        Assert.Equal(listId, model.CurrentList!.Id);
        Assert.Equal("Linked item", model.EditorItemTitle);
        Assert.False(model.TryOpenItemEditor(selected));
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("deleted")]
    [InlineData("unavailable")]
    [InlineData("offline")]
    [InlineData("environment")]
    [InlineData("timeout")]
    [InlineData("wrong list")]
    public async Task LinkedItemReadFailureIsRecoverable(string scenario)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99 });
        const string diagnostic = "private diagnostic";
        Exception failure = scenario switch
        {
            "forbidden" => new KanbanApiException(HttpStatusCode.Forbidden, diagnostic),
            "deleted" => new KanbanApiException(HttpStatusCode.NotFound, diagnostic),
            "unavailable" => new KanbanApiException(HttpStatusCode.ServiceUnavailable, diagnostic),
            "offline" => new KanbanApiUnavailableException(diagnostic),
            "environment" => new CloudEnvironmentAccessDeniedException(new InvalidOperationException(diagnostic)),
            "timeout" => new TaskCanceledException(diagnostic),
            "wrong list" => new InvalidOperationException(diagnostic),
            _ => throw new ArgumentException(nameof(scenario))
        };
        var reader = new CatalogReader { ReadDetail = () => Task.FromException<TaskListItemDto?>(failure) };
        using var model = CreateCatalogModel(lists, reader, out _);
        Assert.Null(await model.InitializeForItemAsync(99, 27));
        Assert.True(model.HasLoadError);
        Assert.DoesNotContain(diagnostic, model.LoadErrorMessage);
        Assert.False(model.IsEditorOpen);
        var error = model.LoadErrorMessage;
        reader.ReadDetail = null;
        await model.RefreshAsync();
        Assert.NotNull(await model.SelectListItemForOpenAsync(99, 27));
        Assert.False(model.HasLoadError);
        Assert.NotEqual(error, model.StatusText);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("editor")]
    [InlineData("unload")]
    public async Task LateLinkedItemFailureDoesNotChangeNewerState(string change)
    {
        var pending = new TaskCompletionSource<TaskListItemDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new CatalogReader { ReadDetail = () => pending.Task };
        using var model = CreateCatalogModel(new(), reader, out var session);
        var link = model.InitializeForItemAsync(99, 27);
        Assert.False(link.IsCompleted);
        switch (change)
        {
            case "account": session.Generation++; break;
            case "editor":
                model.OpenNewListEditor();
                model.EditorListNotes = "Unsaved";
                break;
            case "unload": model.Dispose(); break;
        }
        var status = model.StatusText;
        pending.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "private diagnostic"));
        Assert.Null(await link.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(model.HasLoadError);
        Assert.Equal(status, model.StatusText);
        if (change == "editor") Assert.Equal("Unsaved", model.EditorListNotes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkedListTimeoutShowsErrorWithoutLegacyFallback(bool duringDiscovery)
    {
        var lists = new FakeListServices();
        var timeout = new TaskCanceledException("Timed out");
        var reader = new CatalogReader
        {
            CapabilityError = duringDiscovery ? timeout : null,
            Metadata = id => id == 99 ? Task.FromException<TaskListMetadataDto>(timeout)
                : Task.FromResult(CatalogReader.Detail(id))
        };
        using var model = CreateCatalogModel(lists, reader, out _);
        Assert.Null(await model.InitializeForItemAsync(99, 27));
        Assert.True(model.HasLoadError);
        Assert.Equal(0, lists.CatalogReadCount);
        Assert.Equal(duringDiscovery, model.ShowNoListSelectedState);
        reader.CapabilityError = null;
        await model.RefreshAsync();
        Assert.False(model.HasLoadError);
        Assert.NotNull(model.CurrentList);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkedItemCannotOpenAfterAccessIsLostDuringFinalRefresh(bool completed)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99, IsCompleted = completed });
        var refresh = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(lists, reader, out _);
        await model.InitializeAsync();
        model.ShowCompleted = false;
        reader.ReadDetail = () =>
        {
            reader.ReadItems = () => refresh.Task;
            return Task.FromResult(lists.GetItem(99, 27));
        };
        var link = model.SelectListItemForOpenAsync(99, 27);
        refresh.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "private diagnostic"));
        Assert.Null(await link.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(model.ItemPages.IsAccessDenied);
        Assert.False(model.IsEditorOpen);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("older page")]
    [InlineData("removed")]
    [InlineData("outside window")]
    public async Task LinkedEditorUsesTheCurrentRowAfterAReplacementRead(string change)
    {
        var original = new TaskListItemDto
        {
            Id = 27, ListId = 99, Title = "Original", UpdatedAt = DateTimeOffset.UnixEpoch
        };
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(new(original), reader, out _);
        await model.InitializeAsync();
        var first = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ReadItems = () => Task.FromResult(new PageDto<TaskListItemDto>([original], null, "v1", 1));
        reader.ReadDetail = () =>
        {
            reader.ReadItems = () => first.Task;
            return Task.FromResult<TaskListItemDto?>(original);
        };
        var link = model.SelectListItemForOpenAsync(99, 27);
        Assert.True(model.ItemPages.IsLoading);
        var refreshed = new TaskListItemDto
        {
            Id = 27, ListId = 99, Title = "Changed", Notes = "Revised", Tags = "Design",
            UpdatedAt = DateTimeOffset.UnixEpoch.AddMinutes(change == "older page" ? -1 : 1)
        };
        reader.ReadItems = () => Task.FromResult(change switch
        {
            "removed" => new PageDto<TaskListItemDto>([], null, "v2", 0),
            "outside window" => new([new() { Id = 28, ListId = 99 }], "next", "v2", 2),
            _ => new([refreshed], null, "v2", 1)
        });
        await model.RefreshTagCatalogAsync();
        first.SetResult(new([original], null, "superseded", 1));
        var selection = await link.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "removed")
        {
            Assert.Null(selection);
            Assert.True(model.HasLoadError);
            return;
        }
        Assert.NotNull(selection);
        Assert.True(model.TryOpenItemEditor(selection));
        var expected = change == "edited" ? refreshed : original;
        Assert.Equal(expected.Title, model.EditorItemTitle);
        Assert.Equal(expected.Notes, model.EditorItemNotes);
        Assert.Equal(expected.Tags, model.EditorItemTags);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task LinkedItemWaitsForReplacementRefreshBeforeOpening(bool completed, bool allowed, bool clearPage)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99, IsCompleted = completed });
        var first = new TaskCompletionSource<PageDto<TaskListItemDto>>();
        var next = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(lists, reader, out _);
        await model.InitializeAsync();
        reader.ReadDetail = () =>
        {
            reader.ReadItems = () => first.Task;
            return Task.FromResult(lists.GetItem(99, 27));
        };
        var link = model.SelectListItemForOpenAsync(99, 27);
        Assert.True(model.ItemPages.IsLoading);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ReadItems = () =>
        {
            started.TrySetResult();
            return next.Task;
        };
        var replacement = model.RefreshTagCatalogAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        first.SetResult(new([], null, "superseded", 0));
        Assert.False(link.IsCompleted);
        // A search edit clears the page during debounce, even when its trimmed text is unchanged.
        if (clearPage) model.ItemPages.Clear();
        if (allowed)
            next.SetResult(new([], null, "current", 0));
        else
            next.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "denied"));
        await replacement.WaitAsync(TimeSpan.FromSeconds(5));
        var selection = await link.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(!allowed, model.ItemPages.IsAccessDenied);
        if (allowed && !clearPage)
        {
            Assert.NotNull(selection);
            Assert.True(model.TryOpenItemEditor(selection));
        }
        else Assert.Null(selection);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkedItemCannotOverrideANewerFilterOnFirstPage(bool search)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99 });
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(lists, reader, out _);
        await model.InitializeAsync();
        var first = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ReadItems = () => first.Task;
        var link = model.SelectListItemForOpenAsync(99, 27);
        Assert.True(model.ItemPages.IsLoading);
        reader.ReadItems = null;
        if (search) model.SearchQuery = "new filter";
        else model.ShowCompleted = !model.ShowCompleted;
        first.SetResult(new([], null, "superseded", 0));
        Assert.Null(await link.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(model.IsEditorOpen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitialItemLinkDoesNotReplaceANewerCatalogChoice(bool openDraft)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99 });
        var source = new CatalogReader();
        using var model = CreateCatalogModel(lists, source, out _);
        var pending = new TaskCompletionSource<PageDto<TaskListSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.ReadWindow = (_, _, _) => pending.Task;
        var selection = model.InitializeForItemAsync(99, 27);
        Assert.False(selection.IsCompleted);
        Assert.True(model.UsesCatalogPaging);
        if (openDraft)
        {
            model.OpenNewListEditor();
            model.EditorListNotes = "Unsaved";
        }
        else
        {
            Assert.True(await model.SelectCatalogListAsync(2));
        }
        pending.SetResult(new([new(1, 5, "First", "", "#0C66E4", "List", 1, DateTimeOffset.UtcNow, null, null, 1, 0)],
            null, "v1", 1));
        Assert.Null(await selection.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(openDraft, model.IsEditorOpen);
        if (openDraft) Assert.Equal("Unsaved", model.EditorListNotes);
        else Assert.Equal(2, model.CurrentList!.Id);
    }

    [Fact]
    public async Task InitialItemLinkDefersToASelectionWhoseMetadataIsStillPending()
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99 });
        var first = new TaskCompletionSource<TaskListMetadataDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manual = new TaskCompletionSource<TaskListMetadataDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new Queue<Task<TaskListMetadataDto>>([first.Task, manual.Task]);
        var source = new CatalogReader
        {
            Metadata = id => id == 1 ? reads.Dequeue() : Task.FromResult(CatalogReader.Detail(id))
        };
        using var model = CreateCatalogModel(lists, source, out _);
        var link = model.InitializeForItemAsync(99, 27);
        Assert.False(link.IsCompleted);
        var requested = model.SelectCatalogListAsync(1);
        Assert.False(requested.IsCompleted);
        first.SetResult(CatalogReader.Detail(1));
        var opened = await link.WaitAsync(TimeSpan.FromSeconds(5));
        manual.SetResult(CatalogReader.Detail(1));
        Assert.True(await requested.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(opened);
        Assert.Equal(1, model.CurrentList!.Id);
        Assert.DoesNotContain(99, source.MetadataReads);
    }

    [Fact]
    public async Task OpeningLinkedListDoesNotReplaceDraftStartedWhileLoadingItsItems()
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 27, ListId = 99 });
        var source = new CatalogReader();
        using var model = CreateCatalogModel(lists, source, out _);
        await model.InitializeAsync();
        var pending = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.ReadItems = () => pending.Task;
        var selection = model.SelectListItemForOpenAsync(99, 27);
        Assert.False(selection.IsCompleted);
        Assert.Equal(99, model.CurrentList!.Id);
        model.OpenNewItemEditor();
        model.EditorItemTitle = "My draft";
        pending.SetResult(new([], null, "items", 0));
        Assert.Null(await selection.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(model.IsEditorOpen);
        Assert.Equal("My draft", model.EditorItemTitle);
    }

    [Fact]
    public async Task CatalogAnchorsRetainVisibleWindowAndDoNotReplaceEditorDraft()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Unsaved notes";
        model.RememberVisibleList(1);
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        model.RememberVisibleList(99);
        await model.LoadMoreListsCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        Assert.Equal("Unsaved notes", model.EditorListNotes);
        await model.StartOfListsCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        model.RememberVisibleList(1);
        model.CatalogQuery = "new query";
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
    }
    [Fact]
    public async Task CatalogPagesKeepSummariesSeparateAndHydrateOnlySelectedList()
    {
        var source = new CatalogReader();
        var lists = new FakeListServices();
        using var model = CreateCatalogModel(lists, source, out _);
        await model.InitializeAsync();
        Assert.True(model.UsesCatalogPaging);
        Assert.Single(model.CatalogPages.Items);
        Assert.Equal([1], source.MetadataReads);
        Assert.Equal(4000, model.CurrentList!.Notes.Length);
        Assert.Equal(0, lists.CatalogReadCount);
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Unsaved draft";
        await model.LoadMoreListsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 1, 2 }, model.CatalogPages.Items.Select(list => list.Id));
        Assert.Single(source.MetadataReads);
        Assert.Single(model.Lists);
        Assert.Equal("Unsaved draft", model.EditorListNotes);
        Assert.Contains("of 2 matching lists", model.CatalogCountText);
    }

    [Fact]
    public async Task CatalogSelectionCanOpenAnIdOutsideLoadedPage()
    {
        using var model = CreateCatalogModel(new(), new(), out _);
        await model.InitializeAsync();
        Assert.True(await model.SelectCatalogListAsync(99));
        Assert.Equal(99, model.CurrentList!.Id);
        Assert.Equal(4000, model.SelectedListNotes.Length);
        Assert.DoesNotContain(model.CatalogPages.Items, row => row.Id == 99);
    }

    [Fact]
    public async Task CatalogSearchUsesServerAndKeepsSelectedListDraft()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Unsaved";
        model.CatalogQuery = "Beyond first page";
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        Assert.Equal("Beyond first page", source.Filters.Last().Query);
        Assert.Equal("active", source.Filters.Last().Archive);
        Assert.Equal("Unsaved", model.EditorListNotes);
        Assert.Equal(1, model.CurrentList!.Id);
    }

    [Fact]
    public async Task CatalogLateSelectionCannotReplaceNewerSelection()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        var delayed = new TaskCompletionSource<TaskListMetadataDto>();
        source.Metadata = id => id == 2 ? delayed.Task : Task.FromResult(CatalogReader.Detail(id));
        var first = model.SelectCatalogListAsync(2);
        Assert.True(await model.SelectCatalogListAsync(3));
        delayed.SetResult(CatalogReader.Detail(2));
        Assert.False(await first);
        Assert.Equal(3, model.CurrentList!.Id);
    }

    [Fact]
    public async Task CatalogLateSelectionCannotPublishAfterSignOut()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out var session);
        await model.InitializeAsync();
        var delayed = new TaskCompletionSource<TaskListMetadataDto>();
        source.Metadata = _ => delayed.Task;
        var read = model.SelectCatalogListAsync(2);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        delayed.SetResult(CatalogReader.Detail(2));
        Assert.False(await read);
        Assert.Null(model.CurrentList);
        Assert.Empty(model.CatalogPages.Items);
    }

    [Fact]
    public async Task ExplicitOlderBackendRetainsLegacyDiscovery()
    {
        var lists = new FakeListServices();
        using var model = CreateCatalogModel(lists, new() { Supported = false }, out _);
        await model.InitializeAsync();
        Assert.False(model.UsesCatalogPaging);
        Assert.Equal(1, lists.CatalogReadCount);
        Assert.Empty(model.CatalogPages.Items);
    }

    [Fact]
    public async Task CatalogCapabilityFailureDoesNotFallBackToUnboundedLegacy()
    {
        var lists = new FakeListServices();
        using var model = CreateCatalogModel(lists, new() { CapabilityError = new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable") }, out _);
        await model.InitializeAsync();
        Assert.True(model.HasLoadError);
        Assert.Equal(0, lists.CatalogReadCount);
        Assert.Null(model.CurrentList);
    }

    [Fact]
    public async Task CloudCreateUsesOwnedWriterInsteadOfLoadedCatalogOrdering()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        await model.CreateListAsync();
        var saved = Assert.Single(source.Saves);
        Assert.Equal(5, saved.Workspace);
        Assert.Equal(7, saved.Account.AccountId);
        Assert.Equal(0, saved.Draft.Id);
        Assert.Equal(0, saved.Draft.SortOrder);
    }

    [Fact]
    public async Task LateCloudCreateCannotPublishIntoReplacementAccount()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out var session);
        await model.InitializeAsync();
        var delayed = new TaskCompletionSource<TaskListDto>();
        source.Save = _ => delayed.Task;
        var save = model.CreateListAsync();
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        delayed.SetResult(new() { Id = 101, WorkspaceId = 5, Name = "Old account list" });
        await save;
        Assert.Null(model.CurrentList);
        Assert.Empty(model.Lists);
        Assert.Empty(model.CatalogPages.Items);
    }

    [Fact]
    public async Task AccountChangeAtCommitCannotPublishSuccessfulListWrite()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out var session);
        await model.InitializeAsync();
        session.BeforeCommit = () =>
        {
            session.BeforeCommit = null;
            session.Id = 99;
            session.Generation++;
            session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        };
        await model.CreateListAsync();
        Assert.Single(source.Saves);
        Assert.Null(model.CurrentList);
        Assert.Empty(model.Lists);
        Assert.Empty(model.CatalogPages.Items);
    }

    private static ListsViewModel CreateCatalogModel(FakeListServices lists, CatalogReader reader,
        out WorkspacesViewModelTests.SessionProxy state)
    {
        reader.LegacyLists = lists;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        return new(lists, new FakeBoardServices(), new FakeWorkspaceSelectionService(), new FakeTagCatalogService(), reader, session);
    }

    private sealed class CatalogReader : IClientListItemPageReader, IClientListCatalogReader, IClientListMutationService, IClientListDetailReader
    {
        public FakeListServices LegacyLists = new();
        public Task<IReadOnlyList<TaskListDto>> ReadLegacyListsAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaskListDto>>(LegacyLists.GetLists(includeItems: false));
        public Func<Task<TaskListItemDto?>>? ReadDetail { get; set; }
        public Task<TaskListItemDto?> ReadItemAsync(int workspaceId, int listId, int itemId, ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            ReadDetail?.Invoke() ?? Task.FromResult(LegacyLists.GetItem(listId, itemId));
        public bool IsCloudMode => true;
        public bool Supported { get; init; } = true;
        public Exception? CapabilityError { get; set; }
        public List<int> MetadataReads { get; } = [];
        public List<DiscoveryPageFilters> Filters { get; } = [];
        public List<int?> Anchors { get; } = [];
        public Func<int, Task<TaskListMetadataDto>> Metadata { get; set; } = id => Task.FromResult(Detail(id));
        public List<(int Workspace, TaskListDto Draft, ClientBillingAccountContext Account)> Saves { get; } = [];
        public Func<TaskListDto, Task<TaskListDto>> Save { get; set; } = draft => Task.FromResult(new TaskListDto
        {
            Id = 101, WorkspaceId = 5, Name = draft.Name, Notes = draft.Notes, SortOrder = 101
        });

        public Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list, ClientBillingAccountContext account,
            CancellationToken cancellationToken)
        {
            Saves.Add((workspaceId, list, account));
            return Save(list);
        }

        public Task<bool> SupportsCatalogAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            CapabilityError is null ? Task.FromResult(Supported) : Task.FromException<bool>(CapabilityError);

        public Task<PageDto<TaskListSummaryDto>> ReadCatalogAsync(int workspaceId, DiscoveryPageFilters filters,
            PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
            int? anchorListId = null, int? beforeListId = null)
        {
            Filters.Add(filters);
            Anchors.Add(anchorListId);
            if (ReadWindow is not null) return ReadWindow(page, anchorListId, beforeListId);
            if (beforeListId.HasValue)
            {
                BeforeLists.Add(beforeListId.Value);
                return Task.FromResult(new PageDto<TaskListSummaryDto>([], null, "v1", 2) { IsAnchoredWindow = true });
            }
            var id = page.Cursor is null ? 1 : 2;
            return Task.FromResult(new PageDto<TaskListSummaryDto>([
                new(id, workspaceId, $"List {id}", "Truncated preview", "#0C66E4", "List", id, DateTimeOffset.UtcNow, null, null, 200, 30)
            ], page.Cursor is null ? "next" : null, "v1", 2));
        }

        public Task<TaskListMetadataDto> ReadMetadataAsync(int workspaceId, int listId, ClientBillingAccountContext account,
            CancellationToken cancellationToken)
        {
            MetadataReads.Add(listId);
            return Metadata(listId);
        }

        public static TaskListMetadataDto Detail(int id) =>
            new(id, 5, $"List {id}", new string('n', 4000), "#0C66E4", "List", id, DateTimeOffset.UtcNow, null, null);

        public List<int> BeforeLists { get; } = [];
        public Func<PageRequest, int?, int?, Task<PageDto<TaskListSummaryDto>>>? ReadWindow { get; set; }
        public Func<Task<PageDto<TaskListItemDto>>>? ReadItems { get; set; }

        public Task<PageDto<TaskListItemDto>> ReadAsync(int workspaceId, int listId, TaskListItemSearchOptions filters,
            PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
            int? anchorItemId = null, int? beforeItemId = null) =>
            ReadItems?.Invoke() ?? Task.FromResult(new PageDto<TaskListItemDto>([], null, "items", 0));
    }
}
