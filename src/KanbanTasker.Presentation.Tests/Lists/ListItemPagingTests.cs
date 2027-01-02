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
    [Fact]
    public async Task PagedCatalogRefreshUpdatesVisibleChipsAndKeepsTagExpansionAndDraft()
    {
        var row = new TaskListItemDto { Id = 1, ListId = 1, Tags = "Design, QA, UX, Ops" };
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([row], null, "v1", 1))
        };
        var catalog = new FakeTagCatalogService(
            new TaskTagDto { Id = 1, Name = "Design", ColorHex = "#22C55E" });
        using var model = CreatePaged(new(), source, out _, catalog);
        await model.InitializeAsync();
        var group = Assert.Single(model.ItemGroups);
        var first = Assert.Single(group.Items);
        Assert.Equal("#22C55E", first.DisplayTagChips[0].ColorHex);
        first.DisplayTagChips[^1].Command!.Execute(null);
        Assert.True(first.AreAllTagsShown);
        model.OpenItemEditor(row);
        model.EditorItemNotes = "Unsubmitted draft";

        catalog.Tags = [new TaskTagDto { Id = 1, Name = "Design", ColorHex = "#EF4444" }];
        await model.RefreshItemPagesCommand.ExecuteAsync(null);

        var refreshed = Assert.Single(Assert.Single(model.ItemGroups).Items);
        Assert.Equal("#EF4444", refreshed.DisplayTagChips[0].ColorHex);
        Assert.Equal("#EF4444", model.EditorItemTagChips[0].ColorHex);
        Assert.Equal("Unsubmitted draft", model.EditorItemNotes);
        Assert.True(refreshed.AreAllTagsShown);

        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Same(refreshed, Assert.Single(Assert.Single(model.ItemGroups).Items));
        refreshed.DisplayTagChips[^1].Command!.Execute(null);
        Assert.False(refreshed.AreAllTagsShown);
    }

    [Fact]
    public async Task RefreshedInlineTagsResolveNewlySavedEditorReferencesWithoutCatalogLookup()
    {
        var row = new TaskListItemDto { Id = 1, ListId = 1, Tags = "", TagDisplay = [] };
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([row], null, "v1", 1))
        };
        var catalog = new FakeTagCatalogService();
        using var model = CreatePaged(new(), source, out _, catalog);
        await model.InitializeAsync();
        model.OpenItemEditor(Assert.Single(model.ItemPages.Items));
        model.EditorItemNotes = "Unsubmitted draft";
        model.ApplyEditorItemTags(["Exact"]);

        row = new TaskListItemDto
        {
            Id = 1, ListId = 1, Tags = "Exact", TagDisplay = [new(5, "Exact", 3, "Exact", "#123456")]
        };
        await model.RefreshItemPagesCommand.ExecuteAsync(null);

        Assert.Equal(0, catalog.ReadCount);
        Assert.Equal("Unsubmitted draft", model.EditorItemNotes);
        Assert.Equal("Exact", model.EditorItemTags);
        Assert.Equal("#123456", Assert.Single(model.EditorItemTagChips).ColorHex);
    }

    [Fact]
    public async Task PagedRefreshUsesFreshInlineColorsWithoutReplacingEditorDraft()
    {
        TaskListItemDto Row(string color) => new()
        {
            Id = 1, ListId = 1, Tags = "Exact", TagDisplay = [new(5, "Exact", 3, "Exact", color)]
        };
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([Row("#123456")], null, "v1", 1))
        };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(Assert.Single(model.ItemPages.Items));
        model.EditorItemNotes = "Unsubmitted draft";
        Assert.Equal("#123456", Assert.Single(model.EditorItemTagChips).ColorHex);

        source.Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([Row("#abcdef")], null, "v2", 1));
        await model.RefreshItemPagesCommand.ExecuteAsync(null);

        Assert.Equal("Unsubmitted draft", model.EditorItemNotes);
        Assert.Equal("#abcdef", Assert.Single(model.EditorItemTagChips).ColorHex);
        Assert.Equal("#abcdef", Assert.Single(Assert.Single(Assert.Single(model.ItemGroups).Items).TagChips).ColorHex);
    }

    [Fact]
    public async Task UnanchoredGroupedWindowRestoresVisualTopNotFirstServerItem()
    {
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>(
                [new() { Id = 1, ListId = 1, DueAt = DateTimeOffset.Now.AddDays(7) },
                 new() { Id = 2, ListId = 1, DueAt = DateTimeOffset.Now.AddDays(-7) }], null, "grouped", 2))
        };
        using var model = CreatePaged(new(), source, out _);
        model.GroupByDueDate = true;
        await model.InitializeAsync();
        Assert.Equal(1, model.ItemPages.Items[0].Id);
        Assert.Equal(2, model.ItemGroups[0].Items[0].Item.Id);
        Assert.Null(model.ListItemViewportAnchorId);
        source.Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>(
            [new() { Id = 1, ListId = 1, DueAt = DateTimeOffset.Now.AddDays(7) }], null, "anchored", 2) { IsAnchoredWindow = true });
        model.RememberVisibleItem(1);
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Equal(1, model.ListItemViewportAnchorId);
    }

    [Fact]
    public async Task ItemRefreshKeepsFixedVisibleWindowAndPreservesEditorDraft()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        await model.LoadMoreItemsCommand.ExecuteAsync(null);
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemNotes = "Unsubmitted draft";
        model.RememberVisibleItem(2);
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Equal(2, source.Anchors.Last());
        model.RememberVisibleItem(1);
        await model.LoadMoreItemsCommand.ExecuteAsync(null);
        Assert.Equal(2, source.Anchors.Last());
        Assert.Equal("Unsubmitted draft", model.EditorItemNotes);
        await model.StartOfItemsCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        model.RememberVisibleItem(1);
        model.SearchQuery = "new query";
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
    }

    [Fact]
    public async Task MissingItemAnchorClearsCardsAndStartOfItemsRecovers()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.RememberVisibleItem(1);
        var original = source.Read;
        source.Read = (_, _) => throw new KanbanTasker.Api.Client.KanbanApiException(
            System.Net.HttpStatusCode.NotFound, "Missing anchor", "paging_resource_not_found");
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Empty(model.ItemGroups);
        Assert.False(model.ShowListItemsEmptyState);
        Assert.True(model.StartOfItemsCommand.CanExecute(null));
        source.Read = original;
        await model.StartOfItemsCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        Assert.Single(model.ItemPages.Items);
    }

    [Fact]
    public async Task CloudItemsAppendBoundedRowsAndPreserveEditorDraft()
    {
        var source = new ItemReader();
        var lists = new FakeListServices();
        using var model = CreatePaged(lists, source, out _);
        await model.InitializeAsync();
        Assert.Single(source.Requests);
        var card = Assert.Single(Assert.Single(model.ItemGroups).Items);
        model.OpenItemEditor(card.Item);
        model.EditorItemNotes = "Unsaved notes";
        await model.LoadMoreItemsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 1, 2 }, Assert.Single(model.ItemGroups).Items.Select(item => item.Item.Id));
        Assert.Contains(model.ItemPages.Items, item => item.Id == card.Item.Id);
        Assert.Equal("Unsaved notes", model.EditorItemNotes);
        await model.PreviousItemsCommand.ExecuteAsync(null);
        Assert.Equal(card.Item.Id, model.ItemPages.Items[0].Id);
        Assert.Equal("Unsaved notes", model.EditorItemNotes);
        Assert.Equal(0, lists.ItemReadCount);
        Assert.Contains("of 2 matching", model.VisibleItemCountText);
    }

    [Fact]
    public async Task CloudItemSearchUsesServerScopeAndCancelsOldQuery()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.SearchQuery = "Outside first page";
        source.Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([new() { Id = 99, ListId = 1 }], null, "search", 1));
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.Equal(99, Assert.Single(Assert.Single(model.ItemGroups).Items).Item.Id);
        Assert.Equal("Outside first page", source.Requests.Last().Query);
    }

    [Fact]
    public async Task CloudItemPageFromPreviousAccountCannotPublish()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        var pending = new TaskCompletionSource<PageDto<TaskListItemDto>>();
        source.Read = (_, _) => pending.Task;
        var read = model.LoadMoreItemsCommand.ExecuteAsync(null);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        pending.SetResult(new([new() { Id = 44, ListId = 1 }], null, "v1"));
        await read;
        Assert.Empty(model.ItemGroups);
        Assert.Null(model.CurrentList);
    }

    [Fact]
    public async Task OneStepMoveUsesServerRevisionWithoutReadingUnloadedNeighbors()
    {
        var source = new ItemReader();
        var lists = new FakeListServices();
        using var model = CreatePaged(lists, source, out _);
        await model.InitializeAsync();
        var first = Assert.Single(model.ItemPages.Items);
        Assert.True(model.ItemPages.HasMore);
        await model.MoveItemAsync(first, 1);
        var move = Assert.Single(source.Moves);
        Assert.Equal((5, 1, first.Id, 1, "v1"), move);
        Assert.Equal(0, lists.ItemReadCount);
        Assert.Equal("Item moved.", model.StatusText);
    }

    [Fact]
    public async Task DelayedStepMoveCannotRefreshReplacementAccount()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        var pending = new TaskCompletionSource<bool>();
        source.Move = () => pending.Task;
        var move = model.MoveItemAsync(Assert.Single(model.ItemPages.Items), 1);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        pending.SetResult(true);
        await move;
        Assert.Single(source.Requests);
        Assert.Empty(model.ItemPages.Items);
        Assert.Null(model.CurrentList);
    }

    private static ListsViewModel CreatePaged(FakeListServices lists, ItemReader reader,
        out WorkspacesViewModelTests.SessionProxy state, FakeTagCatalogService? tags = null)
    {
        reader.LegacyLists = lists;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        return new(lists, new FakeBoardServices(), new FakeWorkspaceSelectionService(), tags ?? new FakeTagCatalogService(), reader, session);
    }

    private sealed class ItemReader : IClientListItemPageReader, IClientListItemPositionService, IClientListItemMutationService, IClientListDetailReader
    {
        public FakeListServices LegacyLists = new();
        public Func<int, int, TaskListItemDto?>? Detail { get; set; }
        public Func<CancellationToken, Task<IReadOnlyList<TaskListDto>>>? PendingLists { get; set; }
        public Func<CancellationToken, Task<TaskListItemDto?>>? PendingItem { get; set; }
        public Task<IReadOnlyList<TaskListDto>> ReadLegacyListsAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            PendingLists?.Invoke(cancellationToken) ?? Task.FromResult<IReadOnlyList<TaskListDto>>(LegacyLists.GetLists(includeItems: false));
        public Task<TaskListItemDto?> ReadItemAsync(int workspaceId, int listId, int itemId, ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            PendingItem?.Invoke(cancellationToken) ?? Task.FromResult(Detail is null ? LegacyLists.GetItem(listId, itemId) : Detail(listId, itemId));
        public int MutationCalls { get; private set; }
        public Task<ListTaskDestination?> ReadFirstTaskDestinationAsync(int workspaceId,
            ClientBillingAccountContext account, CancellationToken cancellationToken) => Task.FromResult<ListTaskDestination?>(new(7, "Open"));
        public Task<TaskDto> CopyItemToTaskAsync(int workspaceId, int listId, int itemId, ListTaskDestination destination,
            ClientBillingAccountContext account, CancellationToken cancellationToken)
        {
            MutationCalls++;
            return Task.FromResult(new TaskDto { Id = 19, BoardId = destination.BoardId });
        }
        public Func<TaskListItemDto, Task<TaskListItemDto>> Save { get; set; } = draft => Task.FromResult(draft);
        public Task<TaskListItemDto> SaveItemAsync(int workspaceId, int listId, TaskListItemDto draft,
            ClientBillingAccountContext account, CancellationToken cancellationToken)
        {
            MutationCalls++;
            Assert.Equal(5, workspaceId);
            Assert.Equal(1, listId);
            Assert.Equal(7, account.AccountId);
            return Save(draft);
        }
        public Task<TaskListItemDto> ToggleItemAsync(int workspaceId, int listId, int itemId, bool completed,
            ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            SaveItemAsync(workspaceId, listId, new() { Id = itemId, ListId = listId, IsCompleted = completed }, account, cancellationToken);
        public async Task ArchiveItemAsync(int workspaceId, int listId, int itemId,
            ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            await SaveItemAsync(workspaceId, listId, new() { Id = itemId, ListId = listId }, account, cancellationToken);
        public async Task ArchiveListAsync(int workspaceId, int listId,
            ClientBillingAccountContext account, CancellationToken cancellationToken) =>
            await SaveItemAsync(workspaceId, listId, new() { ListId = listId }, account, cancellationToken);

        public bool IsCloudMode => true;
        public List<TaskListItemSearchOptions> Requests { get; } = [];
        public List<int?> Anchors { get; } = [];
        public List<(int Workspace, int List, int Item, int Direction, string Version)> Moves { get; } = [];
        public Func<Task<bool>> Move { get; set; } = () => Task.FromResult(true);

        public Task MoveOneStepAsync(int workspaceId, int listId, int itemId, int direction, string collectionVersion,
            ClientBillingAccountContext account, CancellationToken cancellationToken)
        {
            Moves.Add((workspaceId, listId, itemId, direction, collectionVersion));
            return Move();
        }
        public Func<PageRequest, TaskListItemSearchOptions, Task<PageDto<TaskListItemDto>>> Read = (page, _) =>
            Task.FromResult(new PageDto<TaskListItemDto>([new() { Id = page.Cursor is null ? 1 : 2, ListId = 1 }],
                page.Cursor is null ? "next" : null, "v1", 2));

        public Task<PageDto<TaskListItemDto>> ReadAsync(int workspaceId, int listId, TaskListItemSearchOptions filters,
            PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
            int? anchorItemId = null, int? beforeItemId = null)
        {
            Requests.Add(filters);
            Anchors.Add(anchorItemId);
            if (ReadWindow is not null) return ReadWindow(page, anchorItemId, beforeItemId);
            if (beforeItemId.HasValue)
            {
                BeforeItems.Add(beforeItemId.Value);
                return Task.FromResult(new PageDto<TaskListItemDto>([], null, "v1", 2) { IsAnchoredWindow = true });
            }
            return Read(page, filters);
        }

        public List<int> BeforeItems { get; } = [];
        public Func<PageRequest, int?, int?, Task<PageDto<TaskListItemDto>>>? ReadWindow { get; set; }
    }
}
