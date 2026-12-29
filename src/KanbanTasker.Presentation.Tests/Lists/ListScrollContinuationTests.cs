using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Fact]
    public async Task ItemScrollTraversesOneThousandRowsBothWaysWithinTheRetentionBound()
    {
        var source = new ItemReader();
        source.ReadWindow = (page, anchor, before) => Task.FromResult(ReadScrollPage(page, anchor, before,
            id => new TaskListItemDto { Id = id, ListId = 1, Title = $"Item {id}", SortOrder = id }));
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemNotes = "Preserve an off-window draft";
        var seen = new HashSet<int>(model.ItemPages.Items.Select(item => item.Id));

        for (var gesture = 0; model.LoadMoreItemsCommand.CanExecute(null); gesture++)
        {
            Assert.True(gesture < 30);
            model.RememberVisibleItem(model.ItemPages.Items[^1].Id);
            await model.LoadMoreItemsCommand.ExecuteAsync(null);
            Assert.False(model.ItemPages.HasError);
            Assert.InRange(model.ItemPages.Items.Count, 1, ReversibleTaskWindowCollection<TaskListItemDto>.MaximumRetainedTasks);
            seen.UnionWith(model.ItemPages.Items.Select(item => item.Id));
        }

        Assert.Equal(1000, seen.Count);
        Assert.Equal(1000, model.ItemPages.Items[^1].Id);
        Assert.DoesNotContain(model.ItemPages.Items, item => item.Id == 1);
        Assert.Equal("Preserve an off-window draft", model.EditorItemNotes);
        seen.Clear();
        seen.UnionWith(model.ItemPages.Items.Select(item => item.Id));

        for (var gesture = 0; model.PreviousItemsCommand.CanExecute(null); gesture++)
        {
            Assert.True(gesture < 30);
            model.RememberVisibleItem(model.ItemPages.Items[0].Id);
            await model.PreviousItemsCommand.ExecuteAsync(null);
            Assert.False(model.ItemPages.HasError);
            Assert.InRange(model.ItemPages.Items.Count, 1, ReversibleTaskWindowCollection<TaskListItemDto>.MaximumRetainedTasks);
            seen.UnionWith(model.ItemPages.Items.Select(item => item.Id));
        }

        Assert.Equal(1000, seen.Count);
        Assert.Equal(1, model.ItemPages.Items[0].Id);
        Assert.Equal("Preserve an off-window draft", model.EditorItemNotes);
    }

    [Fact]
    public async Task CatalogScrollTraversesOneThousandListsWithoutHydratingTheirDetails()
    {
        var source = new CatalogReader();
        source.ReadWindow = (page, anchor, before) => Task.FromResult(ReadScrollPage(page, anchor, before,
            id => new TaskListSummaryDto(id, 5, $"List {id}", "Preview", "#123456", "List", id,
                DateTimeOffset.UtcNow, null, null, 1, 0)));
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Keep selected list draft";
        var seen = new HashSet<int>(model.CatalogPages.Items.Select(list => list.Id));

        for (var gesture = 0; model.LoadMoreListsCommand.CanExecute(null); gesture++)
        {
            Assert.True(gesture < 30);
            model.RememberVisibleList(model.CatalogPages.Items[^1].Id);
            await model.LoadMoreListsCommand.ExecuteAsync(null);
            Assert.False(model.CatalogPages.HasError);
            Assert.InRange(model.CatalogPages.Items.Count, 1, ReversibleTaskWindowCollection<TaskListSummaryDto>.MaximumRetainedTasks);
            seen.UnionWith(model.CatalogPages.Items.Select(list => list.Id));
        }

        Assert.Equal(1000, seen.Count);
        Assert.Equal(1000, model.CatalogPages.Items[^1].Id);
        Assert.Null(model.CurrentCatalogEntry);
        Assert.Equal(1, model.CurrentList!.Id);
        seen.Clear();
        seen.UnionWith(model.CatalogPages.Items.Select(list => list.Id));

        for (var gesture = 0; model.PreviousListsCommand.CanExecute(null); gesture++)
        {
            Assert.True(gesture < 30);
            model.RememberVisibleList(model.CatalogPages.Items[0].Id);
            await model.PreviousListsCommand.ExecuteAsync(null);
            Assert.False(model.CatalogPages.HasError);
            Assert.InRange(model.CatalogPages.Items.Count, 1, ReversibleTaskWindowCollection<TaskListSummaryDto>.MaximumRetainedTasks);
            seen.UnionWith(model.CatalogPages.Items.Select(list => list.Id));
        }

        Assert.Equal(1000, seen.Count);
        Assert.Equal(1, model.CatalogPages.Items[0].Id);
        Assert.Equal(new[] { 1 }, source.MetadataReads);
        Assert.Equal("Keep selected list draft", model.EditorListNotes);
    }

    [Fact]
    public async Task ExplicitItemRetryCanRecoverAMissingAnchorWithoutAStartButton()
    {
        var source = new ItemReader();
        source.ReadWindow = (_, anchor, _) => anchor.HasValue
            ? Task.FromException<PageDto<TaskListItemDto>>(new KanbanApiException(HttpStatusCode.NotFound,
                "The anchor was deleted", "paging_resource_not_found"))
            : Task.FromResult(new PageDto<TaskListItemDto>([new() { Id = 1, ListId = 1 }], null, "v1", 1));
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.RememberVisibleItem(1);
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.True(model.ItemPages.IsAccessDenied);
        Assert.Empty(model.ItemPages.Items);

        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.False(model.ItemPages.HasError);
        Assert.Equal(1, Assert.Single(model.ItemPages.Items).Id);
    }

    private static PageDto<T> ReadScrollPage<T>(PageRequest request, int? anchor, int? before, Func<int, T> row)
    {
        const int count = 1000;
        const int pageSize = ReversibleTaskWindowCollection<TaskListItemDto>.PageSize;
        var end = before.HasValue ? before.Value - 1 : count;
        var start = before.HasValue ? Math.Max(0, end - pageSize)
            : request.Cursor is not null ? int.Parse(request.Cursor) : (anchor ?? 1) - 1;
        var length = Math.Min(pageSize, end - start);
        var items = Enumerable.Range(start + 1, length).Select(row).ToArray();
        var next = before.HasValue ? start > 0 : start + length < count;

        return new(items, next ? (start + length).ToString() : null, "scroll-v1", count)
        {
            IsAnchoredWindow = anchor.HasValue || before.HasValue
        };
    }

    [Fact]
    public async Task EmptySearchExplainsMatchingResultsWithoutLosingTheSelectedDraft()
    {
        var source = new CatalogReader();
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Keep this draft";
        source.ReadWindow = (_, _, _) => Task.FromResult(new PageDto<TaskListSummaryDto>([], null, "empty", 0));

        model.CatalogQuery = "No match";
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        Assert.True(model.ShowListsEmptyState);
        Assert.Equal("No matching lists", model.ListsEmptyTitle);
        Assert.Equal("Try another search.", model.ListsEmptyDescription);
        Assert.Equal(1, model.CurrentList!.Id);
        Assert.Equal("Keep this draft", model.EditorListNotes);

        model.CatalogQuery = string.Empty;
        await model.RefreshListCatalogCommand.ExecuteAsync(null);
        Assert.Equal("No lists yet", model.ListsEmptyTitle);
    }
}
