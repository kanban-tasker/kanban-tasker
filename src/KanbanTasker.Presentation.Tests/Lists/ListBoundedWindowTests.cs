using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Fact]
    public async Task NewSearchImmediatelyClearsOldRowsCountsAndBookmarksButKeepsDraft()
    {
        using var model = CreatePaged(new(), new(), out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemNotes = "Keep my draft";
        model.SearchQuery = "New owner query";
        Assert.Empty(model.ItemGroups);
        Assert.Empty(model.ItemPages.Items);
        Assert.Null(model.ItemPages.TotalCount);
        Assert.False(model.LoadMoreItemsCommand.CanExecute(null));
        Assert.Equal("Keep my draft", model.EditorItemNotes);
    }

    [Fact]
    public async Task NewCatalogSearchImmediatelyClearsOldSummaryRowsAndCounts()
    {
        using var model = CreateCatalogModel(new(), new(), out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Keep list draft";
        model.CatalogQuery = "Other lists";
        Assert.Empty(model.CatalogPages.Items);
        Assert.Null(model.CatalogPages.TotalCount);
        Assert.False(model.LoadMoreListsCommand.CanExecute(null));
        Assert.Equal("Keep list draft", model.EditorListNotes);
        Assert.Equal(1, model.CurrentList!.Id);
    }

    [Fact]
    public async Task ItemWindowsTraverseSixHundredRowsAndSaveOffWindowCompleteDraft()
    {
        var source = new ItemReader();
        var notes = new string('n', 4000);
        source.Read = (page, _) =>
        {
            var offset = page.Cursor is null ? 0 : int.Parse(page.Cursor);
            var rows = Enumerable.Range(offset + 1, 50).Select(id => new TaskListItemDto
            {
                Id = id, ListId = 1, Title = $"Item {id}", Notes = notes, SortOrder = id,
                RecurrenceKind = "Weekly", RecurrenceInterval = 3, RecurrenceSourceItemId = 17
            }).ToArray();
            return Task.FromResult(new PageDto<TaskListItemDto>(rows, offset < 550 ? (offset + 50).ToString() : null,
                "v1", offset == 0 ? 600 : null));
        };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemTitle = "Off-window draft";
        for (var index = 1; index < 12; index++)
        {
            model.RememberVisibleItem(model.ItemPages.Items[^1].Id);
            await model.LoadMoreItemsCommand.ExecuteAsync(null);
            var retained = Math.Min((index + 1) * 50, ReversibleTaskWindowCollection<TaskListItemDto>.MaximumRetainedTasks);
            Assert.Equal(retained, model.ItemPages.Items.Count);
            Assert.Equal(retained, model.ItemGroups.Sum(group => group.Items.Count));
            Assert.Equal(Math.Max(1, (index + 1) * 50 - retained + 1), model.ItemPages.Items[0].Id);
            Assert.Contains("of 600 matching items", model.VisibleItemCountText);
            Assert.Equal("Off-window draft", model.EditorItemTitle);
        }
        Assert.False(model.LoadMoreItemsCommand.CanExecute(null));
        TaskListItemDto? saved = null;
        source.Save = draft => { saved = draft; return Task.FromResult(draft); };
        await model.SaveEditorAsync();
        Assert.NotNull(saved);
        Assert.Equal(1, saved.Id);
        Assert.Equal(notes, saved.Notes);
        Assert.Equal("Off-window draft", saved.Title);
        Assert.Equal("Weekly", saved.RecurrenceKind);
        Assert.Equal(3, saved.RecurrenceInterval);
        Assert.Equal(17, saved.RecurrenceSourceItemId);
    }

    [Fact]
    public async Task EarlierItemReadUsesRealIdAndRetainsTheCurrentRows()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.RememberVisibleItem(1);
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        await model.LoadMoreItemsCommand.ExecuteAsync(null);
        model.RememberVisibleItem(2);
        await model.PreviousItemsCommand.ExecuteAsync(null);
        Assert.Equal(1, source.BeforeItems.Last());
        Assert.Equal(new[] { 1, 2 }, model.ItemPages.Items.Select(item => item.Id));
        Assert.False(model.PreviousItemsCommand.CanExecute(null));
    }

    [Fact]
    public async Task EarlierCatalogReadKeepsSelectedListAndDraft()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Keep outside catalog";
        model.RememberVisibleList(1);
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        await model.LoadMoreListsCommand.ExecuteAsync(null);
        Assert.Equal(1, model.CurrentCatalogEntry!.Id);
        Assert.Equal(1, model.CurrentList!.Id);
        model.RememberVisibleList(2);
        await model.PreviousListsCommand.ExecuteAsync(null);
        Assert.Equal(1, source.BeforeLists.Last());
        Assert.Equal(new[] { 1, 2 }, model.CatalogPages.Items.Select(list => list.Id));
        Assert.Equal("Keep outside catalog", model.EditorListNotes);
        Assert.Equal(1, model.CurrentList.Id);
    }

    [Fact]
    public async Task CompleteLegacyItemsRemainVisibleAboveModernWindowBound()
    {
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>(Enumerable.Range(1, 300)
                .Select(id => new TaskListItemDto { Id = id, ListId = 1, Title = $"Item {id}" }).ToArray(), null, "legacy", 300))
        };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        Assert.Equal(300, model.VisibleItemCount);
        Assert.True(model.ItemPages.IsComplete);
        Assert.False(model.PreviousItemsCommand.CanExecute(null));
        Assert.False(model.LoadMoreItemsCommand.CanExecute(null));
    }

    [Fact]
    public async Task BoundedWindowPreservesManualOrderWithinExistingDueBuckets()
    {
        var yesterday = DateTimeOffset.Now.AddDays(-1);
        var source = new ItemReader
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskListItemDto>([
                new() { Id = 1, ListId = 1, DueAt = yesterday, SortOrder = 20 },
                new() { Id = 2, ListId = 1, DueAt = yesterday, SortOrder = 10 },
                new() { Id = 3, ListId = 1, SortOrder = 0 }
            ], null, "v1", 3))
        };
        using var model = CreatePaged(new(), source, out _);
        model.GroupByDueDate = true;
        await model.InitializeAsync();
        Assert.Equal(new[] { 2, 1 }, model.ItemGroups[0].Items.Select(card => card.Item.Id));
        Assert.Equal(3, model.ItemGroups[1].Items[0].Item.Id);
        Assert.True(model.ItemPages.Items.Count <= BoundedPageCollection<TaskListItemDto, int>.MaximumRetainedRows);
    }
}
