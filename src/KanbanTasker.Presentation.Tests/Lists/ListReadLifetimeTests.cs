using System.Reflection;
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialLocalLinkYieldsOnlyToAnExplicitListChoice(bool chooseAnotherList)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 20, ListId = 2, Title = "Linked item" });
        lists.Lists.Add(new() { Id = 2, Name = "Linked list" });
        lists.Lists.Add(new() { Id = 3, Name = "Manual choice" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        lists.BeforeItems = () =>
        {
            lists.BeforeItems = null;
            started.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        };

        var link = model.InitializeForItemAsync(2, 20);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, model.CurrentList?.Id);
            if (chooseAnotherList) model.CurrentList = model.Lists.Single(list => list.Id == 3);
        }
        finally { release.Set(); }

        var selected = await link.WaitAsync(TimeSpan.FromSeconds(5));
        if (chooseAnotherList)
        {
            Assert.Null(selected);
            Assert.Equal(3, model.CurrentList?.Id);
            Assert.False(model.IsEditorOpen);
            return;
        }

        Assert.NotNull(selected);
        Assert.True(model.TryOpenItemEditor(selected));
        Assert.Equal(2, model.CurrentList?.Id);
        Assert.Equal("Linked item", model.EditorItemTitle);
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("edited")]
    [InlineData("filter")]
    [InlineData("editor")]
    public async Task HiddenLocalLinkRechecksTheDetailAndOwnerBeforeOpening(string change)
    {
        var lists = DispatchProxy.Create<IListServices, HiddenItemReader>();
        using var model = new ListsViewModel(lists, new FakeBoardServices(), new FakeWorkspaceSelectionService(), new FakeTagCatalogService())
        {
            SearchQuery = "Unrelated search"
        };
        await model.InitializeAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        ((HiddenItemReader)lists).ReadAgain = () =>
        {
            started.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            return change == "archived" ? null : new TaskListItemDto { Id = 10, ListId = 1, Title = "Current" };
        };
        var pending = model.SelectListItemForOpenAsync(1, 10);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "filter") model.SearchQuery = "Different search";
        if (change == "editor") model.OpenNewListEditor();
        release.Set();
        var selected = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "edited")
        {
            Assert.NotNull(selected);
            Assert.True(model.TryOpenItemEditor(selected));
            Assert.Equal("Current", model.EditorItemTitle);
        }
        else Assert.Null(selected);
        Assert.Equal(change == "archived", model.HasLoadError);
    }

    public class HiddenItemReader : DispatchProxy
    {
        private int _reads;
        public Func<TaskListItemDto?> ReadAgain { get; set; } = () => null;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IListServices.GetLists) => new List<TaskListDto> { new() { Id = 1, Name = "List" } },
            nameof(IListServices.GetItems) => new List<TaskListItemDto>(),
            nameof(IListServices.GetItem) => ++_reads == 1
                ? new TaskListItemDto { Id = 10, ListId = 1, Title = "Original" }
                : ReadAgain(),
            _ => throw new NotSupportedException()
        };
    }

    [Theory]
    [InlineData("group")]
    [InlineData("filter")]
    [InlineData("reselect")]
    public async Task LinkedLocalItemWaitsForTheCurrentReadOnlyForTheSameSelectionAndFilter(string change)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 10, ListId = 1, Title = "Original" });
        lists.Lists.Add(new() { Id = 2, Name = "Other" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        lists.BeforeItems = () =>
        {
            lists.BeforeItems = null;
            started.SetResult();
            Assert.True(releaseFirst.Wait(TimeSpan.FromSeconds(10)));
        };
        var link = model.SelectListItemForOpenAsync(1, 10);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lists.SaveItem(new TaskListItemDto { Id = 10, ListId = 1, Title = "Updated", UpdatedAt = DateTimeOffset.UtcNow });
        if (change == "reselect")
        {
            model.CurrentList = model.Lists.Single(list => list.Id == 2);
            model.CurrentList = model.Lists.Single(list => list.Id == 1);
        }
        else if (change == "filter") model.SearchQuery = "Other";
        else model.GroupByDueDate = !model.GroupByDueDate;
        releaseFirst.Set();
        var selection = await link.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "group") Assert.Equal("Updated", selection?.Item.Title);
        else Assert.Null(selection);
    }

    [Fact]
    public async Task LinkedLocalEditorUsesTheUpdatedItemFromTheFinalRead()
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 10, ListId = 1, Title = "Original" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        lists.BeforeItems = () => lists.SaveItem(new TaskListItemDto
        {
            Id = 10, ListId = 1, Title = "Updated", Notes = "Revised", UpdatedAt = DateTimeOffset.UtcNow
        });
        var selection = await model.SelectListItemForOpenAsync(1, 10);
        Assert.NotNull(selection);
        Assert.True(model.TryOpenItemEditor(selection));
        Assert.Equal("Updated", model.EditorItemTitle);
        Assert.Equal("Revised", model.EditorItemNotes);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("account")]
    [InlineData("editor")]
    [InlineData("unload")]
    public async Task InitialItemLinkOnlyOpensForItsOriginalVisit(string change)
    {
        var pending = new TaskCompletionSource<IReadOnlyList<TaskListDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lists = new FakeListServices(new TaskListItemDto { Id = 1, ListId = 1 });
        var reader = new ItemReader { PendingLists = _ => pending.Task };
        using var model = CreatePaged(lists, reader, out var session);
        var selection = model.InitializeForItemAsync(1, 1);
        Assert.False(selection.IsCompleted);

        if (change == "account") ReplaceListAccount(session);
        if (change == "editor") model.OpenNewListEditor();
        if (change == "unload") model.Dispose();
        reader.PendingLists = null;
        pending.SetResult(lists.GetLists(includeItems: false));

        var selected = await selection.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "unchanged")
        {
            Assert.NotNull(selected);
            Assert.True(model.TryOpenItemEditor(selected));
            Assert.True(model.IsItemEditor);
        }
        else
        {
            Assert.Null(selected);
            Assert.Equal(change == "editor", model.IsEditorOpen);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnloadDiscardsLateLocalReads(bool loadingLists)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        void Pause()
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
        }
        var lists = new FakeListServices(new TaskListItemDto { Id = 10, ListId = 1, Title = "Draft" });
        if (loadingLists) lists.BeforeLists = Pause;
        else lists.BeforeItems = Pause;
        var subject = CreateSubject(lists, new FakeTagCatalogService());
        var loading = subject.InitializeAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        subject.Dispose();
        release.Set();
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        if (loadingLists) Assert.Empty(subject.Lists);
        Assert.Empty(subject.ItemGroups);
        Assert.Equal(0, subject.VisibleItemCount);
        Assert.False(subject.IsBusy);
        Assert.False(subject.IsLoading);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnloadCancelsCloudReadsWithoutFailingNavigation(bool loadingLists)
    {
        var reader = new ItemReader();
        var subject = CreatePaged(new(), reader, out _);
        if (!loadingLists) await subject.InitializeAsync();
        var lists = new TaskCompletionSource<IReadOnlyList<TaskListDto>>();
        var detail = new TaskCompletionSource<TaskListItemDto?>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.PendingLists = token => { entered.SetResult(); return lists.Task.WaitAsync(token); };
        reader.PendingItem = token => { entered.SetResult(); return detail.Task.WaitAsync(token); };

        var selection = subject.SelectListItemForOpenAsync(1, 10);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        subject.Dispose();
        Assert.Null(await selection.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(subject.IsBusy);
        Assert.False(subject.IsLoading);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("legacy")]
    [InlineData("selection")]
    public async Task DisposeCancelsTagReadsAndDiscardsLateColors(string stage)
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Release", Tags = "Design" };
        var lists = new FakeListServices(item);
        var catalog = new DelayedTagCatalog();
        var subject = new ListsViewModel(lists, new FakeBoardServices(), new FakeWorkspaceSelectionService(), catalog);
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);
        Assert.Equal("#22C55E", Assert.Single(subject.EditorItemTagChips).ColorHex);
        var itemReads = lists.ItemReadCount;

        catalog.DelayAt = stage;
        var refresh = subject.RefreshTagCatalogAsync();
        await catalog.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(catalog.PendingToken.IsCancellationRequested);
        subject.Dispose();
        catalog.Release.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(catalog.PendingToken.IsCancellationRequested);
        Assert.Equal(stage == "open" ? 1 : 2, catalog.ColorReads);
        Assert.Equal(stage == "selection", catalog.SessionDisposed);
        Assert.Equal(itemReads, lists.ItemReadCount);
        Assert.Equal("#22C55E", Assert.Single(subject.EditorItemTagChips).ColorHex);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("selection")]
    public async Task DisposedListDoesNotPublishACompletedPageOrTagRead(string stage)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        var catalog = new DelayedTagCatalog();
        var reader = new ItemReader();
        var subject = new ListsViewModel(reader.LegacyLists, new FakeBoardServices(),
            new FakeWorkspaceSelectionService(), catalog, reader, session);
        await subject.InitializeAsync();
        catalog.DelayAt = stage;
        reader.Read = async (_, _) =>
        {
            await catalog.DelayAsync("page", default);
            return new PageDto<TaskListItemDto>([new() { Id = 2, ListId = 1, Tags = "Design" }], null, "v2", 1);
        };

        var refresh = subject.RefreshItemPagesCommand.ExecuteAsync(null);
        await catalog.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        subject.Dispose();
        var commitsAfterDisposal = 0;
        state.BeforeCommit = () => commitsAfterDisposal++;
        catalog.Release.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, commitsAfterDisposal);
        Assert.Empty(subject.ItemPages.Items);
    }

    [Theory]
    [InlineData("boards", 0)]
    [InlineData("columns", 0)]
    [InlineData("copy", 1)]
    public async Task DisposeStopsDestinationLookupButLetsStartedCopyFinish(string stage, int expectedCopies)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        void Pause()
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
        }

        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item) { BeforeConvert = stage == "copy" ? Pause : null };
        var boards = new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }],
            Columns = [new ColumnDto { ColumnName = "Backlog" }],
            BeforeRead = stage == "boards" ? Pause : null,
            BeforeColumns = stage == "columns" ? Pause : null
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), boards);
        await subject.InitializeAsync();
        var originalStatus = subject.StatusText;
        var copy = subject.ConvertItemToTaskAsync(item);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        subject.Dispose();
        release.Set();
        await copy.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(expectedCopies, lists.CopyCount);
        Assert.Equal(originalStatus, subject.StatusText);
        Assert.False(subject.IsBusy);
    }

    private sealed class DelayedTagCatalog : IWorkspaceTagCatalogService, IClientTagCatalogSessionFactory, IClientTagCatalogSession
    {
        public string? DelayAt { get; set; }
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken PendingToken { get; private set; }
        public int ColorReads { get; private set; }
        public int WorkspaceId => 5;
        public bool SessionDisposed { get; private set; }
        public bool IsCurrent => !SessionDisposed;
        public void Dispose() => SessionDisposed = true;

        public Task DelayAsync(string stage, CancellationToken cancellationToken)
        {
            if (DelayAt != stage) return Task.CompletedTask;
            PendingToken = cancellationToken;
            Blocked.SetResult();
            // Simulate a backend that completes even after cancellation.
            return Release.Task;
        }

        public async Task<IClientTagCatalogSession?> OpenTagSessionAsync(int workspaceId, CancellationToken cancellationToken = default)
        {
            await DelayAsync("open", cancellationToken);
            return DelayAt == "selection" ? this : null;
        }

        public async Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default)
        {
            ColorReads++;
            await DelayAsync("legacy", cancellationToken);
            return [new TaskTagDto { Id = 1, Name = "Design", ColorHex = DelayAt is null ? "#22C55E" : "#EF4444" }];
        }

        public async Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken cancellationToken)
        {
            ColorReads++;
            await DelayAsync("selection", cancellationToken);
            var tag = new TaskTagDto { Id = 1, WorkspaceId = WorkspaceId, Name = names, ColorHex = "#EF4444" };
            return new("v1", [new SelectedTagDto(names, tag)]);
        }

        public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken cancellationToken,
            int? anchorTagId = null, int? beforeTagId = null) => throw new NotSupportedException();
        public Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(int tagId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
