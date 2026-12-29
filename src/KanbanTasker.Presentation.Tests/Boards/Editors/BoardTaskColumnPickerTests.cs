using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task EditorColumnPickerTraversesBeyondBoardWindowWithoutMovingBoardOrMutatingDraft()
    {
        var reads = 0;
        var model = PagedBoardModel(method =>
        {
            var args = TestProxy.CurrentArguments!;
            if (method.Name == nameof(IClientBoardDestinationSession.ReadEditorColumnSelectionAsync))
                return Task.FromResult(new ConfiguredColumnSelectionDto(PickerColumn(999), "Column 1", "v1", PickerColumn(1)));
            Assert.Equal(nameof(IClientBoardDestinationSession.ReadMoveColumnsAsync), method.Name);
            reads++;
            return Task.FromResult(ReadPickerColumns(args));
        });
        await model.InitializeAsync();
        var boardOrigin = model.BoardColumns[0];
        boardOrigin.IsViewportAnchor = true;
        var retainedIds = model.BoardTaskPages.Catalog.Items.Select(row => row.Id).ToArray();
        model.IsPaneOpen = true;
        var draft = model.CurrentTask;
        draft.Category = "Column 999";
        draft.Title = "Unsaved title";
        draft.Description = "Unsaved notes";
        using var picker = new ConfiguredColumnPicker();
        await model.InitializeTaskColumnPickerAsync(picker);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        for (var index = 0; picker.CanLoadMore && index < 30; index++)
        {
            picker.CaptureViewport(picker.Window.Items[^1].Id);
            await picker.LoadMoreAsync();
            Assert.InRange(picker.Window.Items.Count, 1, 300);
        }
        Assert.Equal(1000, picker.Window.Items[^1].Id);
        for (var index = 0; picker.CanLoadPrevious && index < 30; index++)
        {
            picker.CaptureViewport(picker.Window.Items[0].Id);
            await picker.LoadPreviousAsync();
        }
        Assert.Equal(1, picker.Window.Items[0].Id);
        Assert.True(reads > 20);
        Assert.Equal(retainedIds, model.BoardTaskPages.Catalog.Items.Select(row => row.Id));
        Assert.Same(boardOrigin, model.BoardColumns[0]);
        Assert.True(boardOrigin.IsViewportAnchor);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Column 999", draft.Category);
        Assert.Equal("Unsaved title", draft.Title);
        Assert.Equal("Unsaved notes", draft.Description);
        Assert.True(picker.CanUseSelection("Column 999"));
        model.CancelEdit();
        Assert.False(picker.TrySelect(picker.Window.Items[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorColumnPickerRejectsHeldPageAfterDraftReplacementOrCancel(bool cancel)
    {
        var held = new TaskCompletionSource<PageDto<ConfiguredColumnDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method =>
        {
            if (method.Name == nameof(IClientBoardDestinationSession.ReadEditorColumnSelectionAsync))
                return Task.FromResult(new ConfiguredColumnSelectionDto(PickerColumn(1), "Column 1", "v1", PickerColumn(1)));
            Assert.Equal(nameof(IClientBoardDestinationSession.ReadMoveColumnsAsync), method.Name);
            arrived.SetResult();
            return held.Task;
        });
        await model.InitializeAsync();
        model.IsPaneOpen = true;
        model.CurrentTask.Category = "Column 1";
        using var picker = new ConfiguredColumnPicker();
        var opening = model.InitializeTaskColumnPickerAsync(picker);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel) model.CancelEdit();
        else model.CurrentTask = new(new TaskDto { BoardId = 7, Title = "Replacement draft", Category = "Keep" });
        held.SetResult(new([PickerColumn(1)], null, "v1", 1));
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(picker.Window.Items);
        Assert.False(picker.TrySelect(PickerColumn(1)));
        if (!cancel) Assert.Equal("Keep", model.CurrentTask.Category);
    }

    private static ConfiguredColumnDto PickerColumn(int id) => new(id, 7, $"Column {id}", id);

    private static PageDto<ConfiguredColumnDto> ReadPickerColumns(object?[] args)
    {
        var page = Assert.IsType<PageRequest>(args[3]);
        Assert.Equal(50, page.PageSize);
        var anchor = (int?)args[6];
        var before = (int?)args[7];
        var start = before is { } preceding ? Math.Max(0, preceding - 51)
            : page.Cursor is { } cursor ? int.Parse(cursor) : anchor is { } origin ? origin - 1 : 0;
        var rows = Enumerable.Range(start + 1, Math.Min(50, 1000 - start)).Select(PickerColumn).ToArray();
        var next = before.HasValue ? start > 0 ? start.ToString() : null
            : start + rows.Length < 1000 ? (start + rows.Length).ToString() : null;
        return new(rows, next, "v1", 1000, IsAnchoredWindow: anchor.HasValue || before.HasValue);
    }
}
