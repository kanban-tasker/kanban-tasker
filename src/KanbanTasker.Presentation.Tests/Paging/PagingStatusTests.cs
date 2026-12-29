using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class PagingStatusTests
{
    [Theory]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(50, "next")]
    public async Task IdleListsDoNotExposeDiagnosticFooters(int count, string? next)
    {
        using var pages = new IncrementalPageCollection<int, int>(value => value);
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>(Enumerable.Range(0, count).ToArray(), next, "v1", count)));
        await pages.LoadMoreAsync();
        Assert.False(pages.HasStatus);
    }

    [Fact]
    public async Task LoadingErrorAndAnchoredRecoveryRemainDiscoverable()
    {
        using var pages = new IncrementalPageCollection<int, int>(value => value);
        var pending = new TaskCompletionSource<PageDto<int>>();
        var changes = new List<string?>();
        pages.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        pages.Reset((_, _) => pending.Task);
        var reading = pages.LoadMoreAsync();
        Assert.True(pages.HasStatus);
        pending.SetException(new HttpRequestException("Unavailable"));
        await reading;
        Assert.True(pages.HasError);
        Assert.True(pages.HasStatus);
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>([1], null, "v2", 20, IsAnchoredWindow: true)));
        await pages.LoadMoreAsync();
        Assert.True(pages.HasStatus);
        Assert.Contains(nameof(pages.HasStatus), changes);
        pages.Clear();
        Assert.False(pages.HasStatus);
    }

    [Fact]
    public async Task AnAnchorAtTheBeginningDoesNotWarnWhenTheWholeCollectionIsPresent()
    {
        using var pages = new IncrementalPageCollection<int, int>(value => value);
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>([1], null, "v1", 1, IsAnchoredWindow: true)));
        await pages.LoadMoreAsync();
        Assert.True(pages.IsAnchoredWindow);
        Assert.False(pages.HasEarlierResults);
        Assert.False(pages.HasStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(500)]
    public void IdleColumnsUseHeaderCountWithoutADiagnosticFooter(long count)
    {
        var column = new KanbanBoardColumn();
        column.UpdatePaging(count, false, count > 50, false, "");
        Assert.False(column.HasPagingStatus);
        column.UpdatePaging(count, true, true, false, "");
        Assert.True(column.HasPagingStatus);
        column.UpdatePaging(count, false, true, true, "Refresh this board.");
        Assert.True(column.HasPagingStatus);
    }
}
