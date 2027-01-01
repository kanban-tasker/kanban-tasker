using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavingAnItemDoesNotCloseTheSameCardReopenedDuringRefresh(bool editTitle)
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 10, ListId = 1, Title = "Original" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        var original = Assert.Single(Assert.Single(model.ItemGroups).Items).Item;
        model.OpenItemEditor(original);
        model.EditorItemTitle = "Saved title";
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        lists.BeforeItems = () =>
        {
            refreshing.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        };
        var save = model.SaveEditorAsync();
        try
        {
            await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(original, Assert.Single(Assert.Single(model.ItemGroups).Items).Item);
            Assert.True(model.OpenItemEditorCommand.CanExecute(original));
            model.OpenItemEditorCommand.Execute(original);
            Assert.False(model.OpenItemEditorCommand.CanExecute(original));
            Assert.Equal("Saved title", model.EditorItemTitle);
            if (editTitle) model.EditorItemTitle = "New draft";
            model.EditorItemNotes = "New notes";
        }
        finally { release.Set(); }
        await save.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(model.IsEditorOpen);
        Assert.True(model.EditorInputsEnabled);
        Assert.Equal(editTitle ? "New draft" : "Saved title", model.EditorItemTitle);
        Assert.Equal("Saved title", lists.GetItem(1, 10)!.Title);
        Assert.Equal(1, lists.SaveCount);
        lists.BeforeItems = null;
        await model.SaveEditorAsync();
        Assert.Equal(editTitle ? "New draft" : "Saved title", lists.GetItem(1, 10)!.Title);
        Assert.Equal("New notes", lists.GetItem(1, 10)!.Notes);
        Assert.Equal(2, lists.SaveCount);
    }

    [Fact]
    public async Task SupersedingFilterCannotMakeAStaleCardEditableWhileTheNewReadIsPending()
    {
        var lists = new FakeListServices(new TaskListItemDto { Id = 10, ListId = 1, Title = "Original" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        var original = Assert.Single(Assert.Single(model.ItemGroups).Items).Item;
        model.OpenItemEditor(original);
        model.EditorItemTitle = "Saved";
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var reads = 0;
        lists.BeforeItems = () =>
        {
            var saving = Interlocked.Increment(ref reads) == 1;
            (saving ? first : second).TrySetResult();
            Assert.True((saving ? releaseFirst : releaseSecond).Wait(TimeSpan.FromSeconds(10)));
        };
        var save = model.SaveEditorAsync();
        try
        {
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            model.ShowCompleted = !model.ShowCompleted;
            await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            releaseFirst.Set();
            await save.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(model.IsBusy);
            Assert.False(model.OpenItemEditorCommand.CanExecute(original));
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
        }
        await model.RefreshAsync();
        Assert.False(model.OpenItemEditorCommand.CanExecute(original));
        Assert.True(model.OpenItemEditorCommand.CanExecute(lists.GetItem(1, 10)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovingEitherCardDoesNotInvalidateTheSortOrderOfAnOpenDraft(bool moveNeighbor)
    {
        var first = new TaskListItemDto { Id = 10, ListId = 1, Title = "First" };
        var second = new TaskListItemDto { Id = 11, ListId = 1, Title = "Second", SortOrder = 1 };
        var lists = new FakeListServices(first, second);
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        model.OpenItemEditor(first);
        model.EditorItemNotes = "Unsaved";
        await model.MoveItemAsync(moveNeighbor ? second : first, moveNeighbor ? -1 : 1);
        Assert.Equal(0, lists.ReorderCount);
        Assert.Equal("Unsaved", model.EditorItemNotes);
        model.CloseEditor();
        await model.MoveItemAsync(first, 1);
        Assert.Equal(1, lists.ReorderCount);
    }

    [Fact]
    public async Task ReplacedCloudPageCannotEditTheEarlierCardAfterSave()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var row = model.ItemPages.Items[0];
        model.OpenItemEditor(row);
        model.EditorItemTitle = "Saved";
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        source.Read = async (_, _) =>
        {
            var saving = Interlocked.Increment(ref reads) == 1;
            (saving ? first : second).TrySetResult();
            await (saving ? releaseFirst : releaseSecond).Task;
            return new([new() { Id = row.Id, ListId = row.ListId, Title = "Saved" }], null, "v2", 1);
        };
        var save = model.SaveEditorAsync();
        try
        {
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
            model.ShowCompleted = !model.ShowCompleted;
            await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            releaseFirst.TrySetResult();
            await save.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(model.IsBusy);
            Assert.False(model.OpenItemEditorCommand.CanExecute(row));
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
        }
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.True(model.OpenItemEditorCommand.CanExecute(Assert.Single(model.ItemPages.Items)));
    }

    [Fact]
    public async Task ReopenedCloudItemUsesTheServerReceiptUntilItsPageArrives()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var row = model.ItemPages.Items[0];
        model.OpenItemEditor(row);
        model.EditorItemTitle = "First draft";
        var saved = new TaskListItemDto { Id = row.Id, ListId = row.ListId, Title = "Server title", Tags = "Reviewed" };
        source.Save = _ => Task.FromResult(saved);
        var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = async (_, _) =>
        {
            refresh.TrySetResult();
            await release.Task;
            return new([saved], null, "v2", 1);
        };
        var saving = model.SaveEditorAsync();
        try
        {
            await refresh.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // A replacement row with the same ID must never be seeded from the older receipt.
            model.OpenItemEditor(new TaskListItemDto { Id = row.Id, ListId = row.ListId, Title = "Updated elsewhere" });
            Assert.False(model.EditorInputsEnabled);
            model.OpenItemEditor(row);
            Assert.Equal(saved.Title, model.EditorItemTitle);
            Assert.Equal(saved.Tags, model.EditorItemTags);
            model.EditorItemNotes = "Notes only";
        }
        finally { release.TrySetResult(); }
        await saving;
        Assert.True(model.IsEditorOpen);
        TaskListItemDto? second = null;
        source.Save = draft => Task.FromResult(second = draft);
        await model.SaveEditorAsync();
        Assert.NotNull(second);
        Assert.Equal(saved.Title, second.Title);
        Assert.Equal("Notes only", second.Notes);
        Assert.Equal(saved.Tags, second.Tags);
        Assert.Equal(2, source.MutationCalls);
    }

    [Fact]
    public async Task ReopeningACardBeforeAcknowledgmentCannotReplaceThePendingSave()
    {
        var pending = new TaskCompletionSource<TaskListItemDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ItemReader { Save = _ => pending.Task };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var row = model.ItemPages.Items[0];
        model.OpenItemEditor(row);
        model.EditorItemTitle = "Pending";
        var saving = model.SaveEditorAsync();
        try
        {
            Assert.False(model.OpenItemEditorCommand.CanExecute(row));
            Assert.False(model.CloseEditorCommand.CanExecute(null));
            Assert.False(model.OpenNewItemEditorCommand.CanExecute(null));
            Assert.False(model.TryOpenItemEditor(new(row, model.CaptureInteractionContext())));
            model.OpenItemEditor(row);
            Assert.False(model.EditorInputsEnabled);
            Assert.Equal("Pending", model.EditorItemTitle);
        }
        finally { pending.SetResult(new() { Id = row.Id, ListId = row.ListId, Title = "Pending" }); }
        await saving;
        Assert.False(model.IsEditorOpen);
        Assert.False(model.OpenItemEditorCommand.CanExecute(row));
        Assert.True(model.OpenItemEditorCommand.CanExecute(model.ItemPages.Items[0]));
        Assert.True(model.OpenNewItemEditorCommand.CanExecute(null));
        Assert.True(model.CloseEditorCommand.CanExecute(null));
    }

    [Fact]
    public async Task CardCommandsCannotInvalidateAnOpenDraftButEditorArchiveRemainsAvailable()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var row = model.ItemPages.Items[0];
        model.OpenItemEditor(row);
        model.EditorItemNotes = "Keep editing";
        await model.ToggleItemAsync(row, true);
        Assert.Equal(ListMutationOutcome.Rejected, await model.ArchiveItemAsync(row));
        Assert.Equal(0, source.MutationCalls);
        Assert.Equal("Keep editing", model.EditorItemNotes);
        await model.ArchiveEditorAsync();
        Assert.False(model.IsEditorOpen);
        Assert.Equal(1, source.MutationCalls);
    }

    [Theory]
    [InlineData("quick add")]
    [InlineData("next title")]
    [InlineData("retyped title")]
    [InlineData("item editor")]
    [InlineData("replacement editor")]
    [InlineData("quick away")]
    [InlineData("quick away with new title")]
    [InlineData("editor away")]
    [InlineData("another workspace")]
    [InlineData("unload")]
    public async Task LocalItemSaveAfterReselectionAcknowledgesOnlyTheOriginalDraft(string scenario)
    {
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var lists = new FakeListServices
        {
            AfterItemSave = () =>
            {
                committed.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        lists.Lists.Add(new() { Id = 2, Name = "Second" });
        var workspace = new FakeWorkspaceSelectionService();
        using var model = new KanbanTasker.Presentation.ViewModels.ListsViewModel(
            lists, new FakeBoardServices(), workspace, new FakeTagCatalogService());
        await model.InitializeAsync();
        var editor = scenario is "item editor" or "replacement editor" or "editor away";
        var away = scenario is "quick away" or "editor away" or "quick away with new title";
        if (editor)
        {
            model.OpenNewItemEditor();
            model.EditorItemTitle = "Send invitation";
        }
        else model.NewItemTitle = "Send invitation";
        var save = editor ? model.SaveEditorAsync() : model.AddItemAsync();
        try
        {
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(!editor, model.EditorInputsEnabled);
            Assert.False(model.CloseEditorCommand.CanExecute(null));
            Assert.False(model.OpenNewItemEditorCommand.CanExecute(null));
            model.CurrentList = model.Lists[1];
            if (!away) model.CurrentList = model.Lists[0];
            else model.StatusText = "Other list";
            if (scenario == "another workspace") workspace.Workspaces[0] = new() { Id = 7, Name = "Other workspace" };
            if (scenario is "next title" or "quick away with new title") model.NewItemTitle = "Order lunch";
            if (scenario == "retyped title")
            {
                model.NewItemTitle = string.Empty;
                model.NewItemTitle = "Send invitation";
            }
            if (scenario == "replacement editor")
            {
                model.OpenNewItemEditor();
                model.EditorItemTitle = "Order lunch";
            }
            if (scenario == "unload") model.Dispose();
        }
        finally { release.Set(); }
        await save.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(away ? 2 : 1, model.CurrentList?.Id);
        Assert.True(model.EditorInputsEnabled);
        Assert.Equal(scenario == "replacement editor", model.IsEditorOpen);
        if (scenario == "replacement editor") Assert.Equal("Order lunch", model.EditorItemTitle);
        if (scenario is "next title" or "quick away with new title") Assert.Equal("Order lunch", model.NewItemTitle);
        if (scenario is "unload" or "another workspace" or "retyped title")
            Assert.Equal("Send invitation", model.NewItemTitle);
        if (away)
        {
            Assert.Equal("Other list", model.StatusText);
            model.CurrentList = model.Lists[0];
        }
        if (scenario is "quick add" or "quick away" or "editor away")
        {
            Assert.Empty(model.NewItemTitle);
            Assert.False(model.AddItemCommand.CanExecute(null));
            await model.AddItemAsync();
            await model.SaveEditorAsync();
        }
        Assert.Equal(1, lists.SaveCount);
    }

    [Theory]
    [InlineData("rejection")]
    [InlineData("replacement")]
    [InlineData("close")]
    public async Task LocalEditorSaveLocksOnlyItsOwnInputsUntilCompletion(string scenario)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var lists = new FakeListServices
        {
            SaveListOverride = draft =>
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                return new(draft) { Success = false, ErrorMessage = "Duplicate name" };
            }
        };
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        model.OpenNewListEditor();
        var states = new List<bool>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.EditorInputsEnabled)) states.Add(model.EditorInputsEnabled);
        };
        var save = model.SaveEditorAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(model.EditorInputsEnabled);
            if (scenario == "replacement") model.OpenNewItemEditor();
            if (scenario == "close") model.CloseEditor();
            Assert.Equal(scenario != "rejection", model.EditorInputsEnabled);
        }
        finally { release.Set(); }
        await save.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.EditorInputsEnabled);
        Assert.Equal([false, true], states);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalListSaveAfterSelectionKeepsTheNewChoiceAndAnyReplacementEditor(bool replaceEditor)
    {
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var lists = new FakeListServices
        {
            SaveListOverride = draft =>
            {
                committed.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                return new(new TaskListDto { Id = 3, Name = draft.Name }) { Success = true };
            }
        };
        lists.Lists.Add(new() { Id = 2, Name = "Second" });
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        model.OpenNewListEditor();
        model.EditorListName = "Invitations";
        var save = model.SaveEditorAsync();
        try
        {
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            model.CurrentList = model.Lists[1];
            if (replaceEditor)
            {
                model.OpenNewListEditor();
                model.EditorListName = "Catering";
            }
        }
        finally { release.Set(); }
        await save.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, model.CurrentList?.Id);
        Assert.Equal(replaceEditor, model.IsEditorOpen);
        if (replaceEditor) Assert.Equal("Catering", model.EditorListName);
        else Assert.Contains(model.Lists, list => list.Id == 3 && list.Name == "Invitations");
        Assert.Equal(1, lists.ListSaveCount);
    }

    [Fact]
    public async Task AcknowledgedItemCreationSurvivesSearchChangeWithoutDuplicateRetry()
    {
        var pending = new TaskCompletionSource<TaskListItemDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ItemReader { Save = _ => pending.Task };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenNewItemEditor();
        model.EditorItemTitle = "One new item";
        var save = model.SaveEditorAsync();
        model.SearchQuery = "Different filter";
        model.ShowCompleted = true;
        pending.SetResult(new() { Id = 99, ListId = 1, Title = "One new item" });
        await save;
        await model.SaveEditorAsync();
        Assert.Equal(1, source.MutationCalls);
        Assert.False(model.IsEditorOpen);
        Assert.False(model.HasUncertainMutation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgedListCreationIgnoresFilterButPreservesReplacementEditor(bool replaceEditor)
    {
        var pending = new TaskCompletionSource<TaskListDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new CatalogReader { Save = _ => pending.Task };
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenNewListEditor();
        model.EditorListName = "Original new list";
        var save = model.SaveEditorAsync();
        var selection = model.CaptureInteractionContext();
        Assert.False(await model.SelectCatalogListAsync(model.CurrentList!.Id));
        Assert.True(model.IsInteractionCurrent(selection));
        model.CatalogQuery = "Different catalog filter";
        if (replaceEditor)
        {
            model.OpenNewListEditor();
            model.EditorListName = "Replacement draft";
        }
        pending.SetResult(new() { Id = 99, WorkspaceId = 5, Name = "Original new list" });
        await save;
        Assert.Single(source.Saves);
        Assert.Equal(replaceEditor, model.IsEditorOpen);
        if (replaceEditor) Assert.Equal("Replacement draft", model.EditorListName);
        else
        {
            await model.SaveEditorAsync();
            Assert.Single(source.Saves);
            Assert.Equal(99, model.CurrentList!.Id);
        }
        Assert.False(model.HasUncertainMutation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncertainLocalListSaveKeepsDraftAndCannotBlindlyResubmit(bool missingAcknowledgment)
    {
        var lists = new FakeListServices
        {
            SaveListOverride = _ => missingAcknowledgment
                ? new(null!) { Success = true }
                : throw new IOException("Committed but acknowledgment was lost.")
        };
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        model.OpenNewListEditor();
        model.EditorListName = "Keep new-list draft";
        model.EditorListNotes = "Complete unsaved notes";
        await model.SaveEditorAsync();
        await model.SaveEditorAsync();
        Assert.Equal(1, lists.ListSaveCount);
        Assert.True(model.HasUncertainMutation);
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Keep new-list draft", model.EditorListName);
        Assert.Equal("Complete unsaved notes", model.EditorListNotes);
        Assert.False(model.SaveEditorCommand.CanExecute(null));
    }

    [Fact]
    public async Task LocalReorderUsesCapturedScopeForBothReadAndWrite()
    {
        var item = new TaskListItemDto { Id = 1, ListId = 1 };
        var local = new FakeListServices(item, new() { Id = 2, ListId = 1 });
        var router = new FakeListServices { CapturedService = local };
        using var model = CreateSubject(router, new FakeTagCatalogService());
        await model.InitializeAsync();
        var initialReads = local.ItemReadCount;
        await model.MoveItemAsync(item, 1);
        Assert.Equal(1, local.ReorderCount);
        Assert.Equal(initialReads + 2, local.ItemReadCount); // Mutation neighbors and the post-save refresh both use the captured scope.
        Assert.Equal(0, router.ReorderCount);
    }

    [Fact]
    public async Task LostMoveAcknowledgmentRequiresInspectionBeforeAnotherRelativeMove()
    {
        var source = new ItemReader { Move = () => throw new HttpRequestException("lost response") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var item = model.ItemPages.Items[0];
        await model.MoveItemAsync(item, 1);
        await model.MoveItemAsync(item, 1);
        Assert.True(model.HasUncertainMutation);
        Assert.Single(source.Moves);
        Assert.Contains("may have completed", model.StatusText);
        model.AcknowledgeMutationCommand.Execute(null);
        Assert.Single(source.Moves);
    }

    [Fact]
    public async Task UntouchedRepeatedTimeRetainsExactStoredInstantWhileEditedRepeatedTimeKeepsDraft()
    {
        var instant = new DateTimeOffset(2026, 11, 1, 1, 30, 27, TimeSpan.FromHours(-4)).AddTicks(1234);
        var item = new TaskListItemDto { Id = 1, ListId = 1, Title = "Existing", DueAt = instant };
        var lists = new FakeListServices(item);
        using var model = new KanbanTasker.Presentation.ViewModels.ListsViewModel(lists, new FakeBoardServices(),
            new FakeWorkspaceSelectionService(), new FakeTagCatalogService(),
            editorTimeZone: TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
        await model.InitializeAsync();
        model.OpenItemEditor(item);
        model.EditorItemTitle = "Title-only edit";
        await model.SaveEditorAsync();
        Assert.Equal(1, lists.SaveCount);
        Assert.Equal(instant, lists.GetItem(1, 1)!.DueAt);
        Assert.Equal(instant.Offset, lists.GetItem(1, 1)!.DueAt!.Value.Offset);
        model.OpenItemEditor(lists.GetItem(1, 1));
        model.EditorItemDueTime = new(1, 45, 0);
        await model.SaveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.Equal(1, lists.SaveCount);
        Assert.Contains("occurs twice", model.StatusText);
        Assert.Equal(new TimeSpan(1, 45, 0), model.EditorItemDueTime);
        model.EditorItemDueTime = new(2, 30, 0);
        await model.SaveEditorAsync();
        Assert.False(model.IsEditorOpen);
        Assert.Equal(2, lists.SaveCount);
        Assert.Equal(TimeSpan.FromHours(-5), lists.GetItem(1, 1)!.DueAt!.Value.Offset);
    }

    [Fact]
    public async Task LocalMutationUsesCapturedServiceRatherThanAmbientRouter()
    {
        var local = new FakeListServices();
        var router = new FakeListServices { CapturedService = local };
        using var model = CreateSubject(router, new FakeTagCatalogService());
        await model.InitializeAsync();
        var result = await model.SaveItemAsync(new() { Id = 1, ListId = 1, Title = "Local draft" });
        Assert.Equal(ListMutationOutcome.Applied, result);
        Assert.Equal(1, local.SaveCount);
        Assert.Equal(0, router.SaveCount);
    }

    [Fact]
    public async Task EditorCannotDispatchIntoAReplacementWorkspace()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        model.OpenNewItemEditor();
        model.EditorItemTitle = "Old owner draft";
        // Even without the notification being delivered, the origin must reject the new identity.
        session.Id = 99;
        session.Generation++;
        await model.SaveEditorAsync();
        Assert.Equal(0, source.MutationCalls);
        Assert.Equal("Old owner draft", model.EditorItemTitle);
    }

    [Fact]
    public async Task FailedItemSaveKeepsEditorAndUnsavedText()
    {
        var source = new ItemReader { Save = _ => throw new KanbanApiException(HttpStatusCode.BadRequest, "Invalid title") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemTitle = "Keep this draft";
        await model.SaveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Keep this draft", model.EditorItemTitle);
        Assert.False(model.HasUncertainMutation);
        Assert.Equal(1, source.MutationCalls);
    }

    [Fact]
    public async Task LostSaveResponseKeepsDraftAndRequiresExplicitResultCheckBeforeResubmission()
    {
        var source = new ItemReader { Save = _ => throw new HttpRequestException("lost response") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemTitle = "Keep this draft";
        await model.SaveEditorAsync();
        await model.SaveEditorAsync();
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.True(model.IsEditorOpen);
        Assert.True(model.HasUncertainMutation);
        Assert.False(model.SaveEditorCommand.CanExecute(null));
        Assert.Equal(1, source.MutationCalls);
        model.AcknowledgeMutationCommand.Execute(null);
        Assert.False(model.HasUncertainMutation);
        Assert.True(model.SaveEditorCommand.CanExecute(null));
        Assert.Equal(1, source.MutationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldAccountMutationCannotPublishSuccessOrDenial(bool denied)
    {
        var pending = new TaskCompletionSource<TaskListItemDto>();
        var source = new ItemReader { Save = _ => pending.Task };
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        var item = model.ItemPages.Items[0];
        var save = model.SaveItemAsync(item);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        var replacementStatus = model.StatusText;
        if (denied) pending.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "old denial"));
        else pending.SetResult(item);
        Assert.Equal(ListMutationOutcome.OwnershipChanged, await save);
        Assert.Equal(replacementStatus, model.StatusText);
        Assert.Empty(model.ItemPages.Items);
        Assert.False(model.HasUncertainMutation);
        Assert.Single(source.Requests);
    }

    [Fact]
    public async Task FailedArchiveDoesNotCloseItemEditor()
    {
        var source = new ItemReader { Save = _ => throw new KanbanApiException(HttpStatusCode.Forbidden, "not allowed") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        await model.ArchiveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.False(model.HasUncertainMutation);
    }
}
