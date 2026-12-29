using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardDestinationPickerTests
{
    [Fact]
    public async Task SearchAndContinuationRemainBoundedAndPreserveGlobalCount()
    {
        var calls = new List<(string Query, string? Cursor)>();
        using var picker = new BoardDestinationPicker((query, page, _) =>
        {
            var cursor = page.Cursor;
            calls.Add((query, cursor));
            return Task.FromResult(new PageDto<BoardDestinationChoice>([new(cursor is null ? 1 : 2, "Destination")],
                cursor is null ? "next" : null, "v1", cursor is null ? 250 : null));
        }, () => true);
        await picker.SearchAsync("  Complete search  ");
        Assert.Single(picker.Results.Items);
        Assert.Equal(250, picker.Results.TotalCount);
        await picker.Results.LoadMoreAsync();
        Assert.Equal(new[] { ("Complete search", (string?)null), ("Complete search", "next") }, calls);
        Assert.True(picker.CanSelect(picker.Results.Items[1]));
    }

    [Fact]
    public async Task LateResultFromOldOwnerCannotBecomeASelection()
    {
        var pending = new TaskCompletionSource<PageDto<BoardDestinationChoice>>();
        var current = true;
        using var picker = new BoardDestinationPicker((_, _, _) => pending.Task, () => current);
        var read = picker.SearchAsync("");
        current = false;
        pending.SetResult(new([new(1, "Old account")], null, "v1", 1));
        await read;
        Assert.Empty(picker.Results.Items);
        Assert.False(picker.CanSelect(new(1, "Old account")));
    }

    [Fact]
    public async Task ThousandDestinationsRemainReachableInBothDirectionsWithOneIndependentSelection()
    {
        var requests = new List<TaskWindowRead>();
        using var picker = new BoardDestinationPicker((query, page, _) =>
        {
            Assert.Equal("Full server search", query);
            requests.Add(page);
            var start = page.BeforeTaskId is int before ? Math.Max(0, before - 51)
                : page.Cursor is not null ? int.Parse(page.Cursor)
                : page.AnchorTaskId is int anchor ? anchor - 1 : 0;
            var rows = Enumerable.Range(start + 1, Math.Min(50, 1000 - start))
                .Select(id => new BoardDestinationChoice(id, $"Destination {id}")).ToArray();
            var next = page.BeforeTaskId.HasValue ? start > 0 ? start.ToString() : null
                : start + rows.Length < 1000 ? (start + rows.Length).ToString() : null;
            return Task.FromResult(new PageDto<BoardDestinationChoice>(rows, next, "v1", 1000,
                IsAnchoredWindow: page.AnchorTaskId.HasValue || page.BeforeTaskId.HasValue));
        }, () => true);

        await picker.SearchAsync(" Full server search ");
        var selected = picker.Results.Items[0];
        Assert.True(picker.TrySelect(selected));
        var reached = picker.Results.Items.Select(row => row.Id).ToHashSet();
        while (picker.Results.CanLoadMore)
        {
            await picker.LoadMoreAsync();
            Assert.InRange(picker.Results.Items.Count, 1, 300);
            reached.UnionWith(picker.Results.Items.Select(row => row.Id));
        }
        Assert.Equal(1000, reached.Count);
        Assert.Equal(1000, picker.Results.TotalCount);
        Assert.Equal(1000, picker.Results.Items[^1].Id);
        Assert.True(picker.CanSelect(selected));
        Assert.DoesNotContain(selected, picker.Results.Items);
        while (picker.Results.CanLoadPrevious)
        {
            await picker.LoadPreviousAsync();
            Assert.InRange(picker.Results.Items.Count, 1, 300);
        }
        Assert.Equal(1, picker.Results.Items[0].Id);
        Assert.Contains(requests, request => request.BeforeTaskId.HasValue);
        await picker.LoadBeginningAsync();
        Assert.Equal(50, picker.Results.Items.Count);
        Assert.Equal(1, picker.Results.Items[0].Id);
        Assert.True(picker.CanSelect(selected));
    }
}
