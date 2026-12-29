using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeldHeaderRefreshSamplesLatestUserViewportButExplicitStartStillResets(bool fromStart)
    {
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var model = PagedBoardModel(effective: true,
            columnRead: _ => ++reads == 1 ? Task.FromResult(ViewportHeaders()) : held.Task,
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0)));
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns) column.IsViewportRestorePending = false;
        model.BoardColumns[0].IsViewportAnchor = true;
        model.BoardColumns[0].HorizontalViewportOffset = 11;
        var original = model.BoardColumns.ToArray();
        var latest = original[2];
        var read = fromStart ? model.ShowFirstBoardColumnsCommand.ExecuteAsync(null)
            : model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(2, reads);
        foreach (var column in original) column.IsViewportAnchor = column.Id == 3;
        latest.HorizontalViewportOffset = 77;
        held.SetResult(ViewportHeaders());
        await read;

        Assert.Equal(fromStart ? 1 : 3, Assert.Single(model.BoardColumns, column => column.IsViewportAnchor).Id);
        if (!fromStart)
        {
            Assert.Same(latest, model.BoardColumns[2]);
            Assert.Equal(77, latest.HorizontalViewportOffset);
        }
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task LateHeaderReplyFromRevokedOwnerCannotRestoreOldViewport()
    {
        var current = true;
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var model = PagedBoardModel(isOwnerCurrent: () => current, effective: true,
            columnRead: _ => ++reads == 1 ? Task.FromResult(ViewportHeaders()) : held.Task,
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0)));
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns) column.IsViewportRestorePending = false;
        var read = model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        foreach (var column in model.BoardColumns) column.IsViewportAnchor = column.Id == 3;
        var versions = model.BoardColumns.Select(column => column.ViewportRestoreVersion).ToArray();
        current = false;
        held.SetResult(ViewportHeaders());
        await read;
        Assert.Equal(3, Assert.Single(model.BoardColumns, column => column.IsViewportAnchor).Id);
        Assert.Equal(versions, model.BoardColumns.Select(column => column.ViewportRestoreVersion));
    }

    [Fact]
    public async Task ChangedQueryDoesNotImportOldOwnerViewportDuringHeldHeaderRead()
    {
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var model = PagedBoardModel(effective: true, columnRead: _ =>
        {
            if (++reads == 1) return Task.FromResult(ViewportHeaders());
            started.TrySetResult();
            return held.Task;
        }, taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0)));
        await model.InitializeAsync();
        var originals = model.BoardColumns.ToArray();
        model.BoardTaskPages.Changed += (_, _) =>
        {
            if (reads > 1 && model.BoardColumns.Count == 3 && model.BoardColumns[0].IsViewportAnchor)
                published.TrySetResult();
        };
        model.SortMode = "Due date";
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(model.BoardColumns);
        foreach (var column in originals) column.IsViewportAnchor = column.Id == 3;
        originals[2].HorizontalViewportOffset = 77;
        held.SetResult(ViewportHeaders());
        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Assert.Single(model.BoardColumns, column => column.IsViewportAnchor).Id);
    }

    private static PageDto<BoardColumnSummaryDto> ViewportHeaders() => new(
        Enumerable.Range(1, 3).Select(id => new BoardColumnSummaryDto(id, 7, $"Column{id}", "", id, 0, 300,
            "", false, false, false, 0) { DefaultCategory = "Column1", FirstConfiguredColumnId = 1 }).ToArray(),
        null, "v1", 3);
}
