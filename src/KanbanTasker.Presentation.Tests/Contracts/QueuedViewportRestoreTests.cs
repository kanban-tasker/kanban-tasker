using KanbanTasker.WinUI.Helpers;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class QueuedViewportRestoreTests
{
    [Theory]
    [InlineData(120, false, false, true, true)]
    [InlineData(-120, false, false, true, false)]
    [InlineData(120, true, true, true, false)]
    [InlineData(-120, true, true, true, true)]
    [InlineData(120, true, false, false, false)]
    [InlineData(-120, true, false, false, false)]
    [InlineData(120, false, true, false, false)]
    [InlineData(-120, false, true, false, false)]
    [InlineData(0, false, false, false, false)]
    [InlineData(0, true, true, false, false)]
    public void WheelInputIsAdmittedOnlyForItsOwnAxis(int delta, bool horizontalWheel,
        bool horizontalViewport, bool admitted, bool preceding)
    {
        Assert.Equal(admitted, ScrollInputIntent.TryGetWheelDirection(delta, horizontalWheel,
            horizontalViewport, out var actualDirection));
        Assert.Equal(preceding, actualDirection);
    }

    [Fact]
    public void RejectedDispatchDoesNotSuppressCaptureOrTheNextRestore()
    {
        var restore = new QueuedViewportRestore();
        var callbacks = new Queue<Action>();
        var count = 0;
        restore.TryQueue(_ => false, () => count++);
        Assert.False(restore.IsQueued);
        restore.TryQueue(callback => { callbacks.Enqueue(callback); return true; }, () => count++);
        Assert.True(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.Equal(1, count);
        Assert.False(restore.IsQueued);
    }

    [Fact]
    public void RejectedOldDispatchCannotClearANewerIntentGeneration()
    {
        var restore = new QueuedViewportRestore();
        var callbacks = new Queue<Action>();
        var count = 0;
        restore.TryQueue(_ =>
        {
            restore.ObserveUserIntent();
            restore.TryQueue(callback => { callbacks.Enqueue(callback); return true; }, () => count++);
            return false;
        }, () => count += 100);
        Assert.True(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.Equal(1, count);
        Assert.False(restore.IsQueued);
    }

    [Theory]
    [InlineData(100, 120, false)]
    [InlineData(100, 80, true)]
    public void ScrollbarArrowOrTrackUsesActualOffsetDeltaOnce(double previous, double current, bool preceding)
    {
        var now = DateTimeOffset.UnixEpoch;
        var press = new ScrollbarPressIntent();
        press.Arm(true, now);
        Assert.True(press.TryResolveDirection(previous, current, now.AddMilliseconds(100), out var actual));
        Assert.Equal(preceding, actual);
        Assert.False(press.IsPending);
        Assert.False(press.TryResolveDirection(current, current + 20, now.AddMilliseconds(200), out _));
    }

    [Fact]
    public void PressWithoutOffsetMovementDoesNotLoadAndExpiredPressCannotReviveLayoutChange()
    {
        var now = DateTimeOffset.UnixEpoch;
        var press = new ScrollbarPressIntent();
        press.Arm(true, now);
        Assert.False(press.TryResolveDirection(100, 100, now.AddMilliseconds(100), out _));
        Assert.True(press.IsPending);
        Assert.False(press.TryResolveDirection(100, 120, now.AddSeconds(1), out _));
        Assert.False(press.IsPending);
    }

    [Fact]
    public void ProgrammaticOnlyChangesAndFreshKnownDirectionNeverUseOldPress()
    {
        var now = DateTimeOffset.UnixEpoch;
        var press = new ScrollbarPressIntent();
        Assert.False(press.TryResolveDirection(100, 120, now, out _));
        press.Arm(false, now);
        Assert.False(press.TryResolveDirection(100, 120, now, out _));
        press.Arm(true, now);
        press.Cancel(); // RecordIntent from a newer wheel/key/pointer move wins.
        Assert.False(press.TryResolveDirection(100, 80, now.AddMilliseconds(100), out _));
    }

    [Theory]
    [InlineData("thumb")]
    [InlineData("track")]
    [InlineData("arrow")]
    public void ScrollbarPressCancelsQueuedRestoreBeforeNativeOffsetChange(string origin)
    {
        Assert.NotEmpty(origin);
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var column = new KanbanBoardColumn();
        column.RequestViewportRestore();
        var changeViews = 0;
        restore.Queue(callbacks.Enqueue, () => changeViews++);
        ScrollInputIntent.ObserveScrollbarPress(true, () =>
        {
            restore.ObserveUserIntent();
            column.IsViewportRestorePending = false;
        });
        callbacks.Dequeue()();
        Assert.Equal(0, changeViews);
        Assert.False(column.IsViewportRestorePending);
        Assert.False(restore.IsQueued);
    }

    [Fact]
    public void NonScrollbarPressDoesNotCancelStructuralCorrection()
    {
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var changeViews = 0;
        restore.Queue(callbacks.Enqueue, () => changeViews++);
        ScrollInputIntent.ObserveScrollbarPress(false, restore.ObserveUserIntent);
        Assert.True(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.Equal(1, changeViews);
    }

    [Fact]
    public async Task UserScrollDuringHeldReadUpdatesBookmarkBeforeWindowPublication()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var column = new KanbanBoardColumn { ViewportTaskId = 290, ViewportTaskOffset = 15 };
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) => query.Cursor == "300" ? held.Task : Task.FromResult(new PageDto<TaskSummaryDto>(
            Enumerable.Range(query.Cursor is null ? 1 : int.Parse(query.Cursor) + 1, 50)
                .Select(Row).ToArray(),
            (query.Cursor is null ? 50 : int.Parse(query.Cursor) + 50).ToString(), "v1", 1000)),
            () => true, () => new BoardTaskWindowBookmark(column.ViewportTaskId, new HashSet<int>()));
        for (var page = 0; page < 6; page++) await window.LoadMoreAsync();
        var read = window.LoadMoreAsync();
        column.UpdatePaging(1000, window.IsLoading, true, false, string.Empty);
        Assert.True(column.IsLoading);
        Assert.True(ViewportCapture.CanCapture(true, column.IsPaged, column.IsViewportRestorePending));

        column.ViewportTaskId = 20;
        column.ViewportTaskOffset = 25;
        held.SetResult(new(Enumerable.Range(301, 50)
            .Select(Row).ToArray(), "350", "v1", 1000));
        await read;

        Assert.Contains(window.Items, row => row.Id == 20);
        Assert.Equal(1, window.Items[0].Id);
        Assert.Equal(300, window.Items.Count);
        Assert.Equal(20, column.ViewportTaskId);
        Assert.Equal(25, column.ViewportTaskOffset);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ViewportCaptureKeepsLoadedPagedAndStructuralGuards(bool loaded, bool paged, bool pending) =>
        Assert.False(ViewportCapture.CanCapture(loaded, paged, pending));

    [Theory]
    [InlineData("wheel")]
    [InlineData("key")]
    [InlineData("touch")]
    public void FreshVerticalIntentAllowsNewAnchorCaptureAndCancelsOldChangeView(string input)
    {
        Assert.NotEmpty(input);
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var column = new KanbanBoardColumn { ViewportTaskId = 10, ViewportTaskOffset = 15 };
        column.RequestViewportRestore();
        var changeViews = 0;
        restore.Queue(callbacks.Enqueue, () => { changeViews++; column.IsViewportRestorePending = false; });

        // The CardsScrollViewer intent observer clears the pending capture suppression before native scrolling.
        restore.ObserveUserIntent();
        column.IsViewportRestorePending = false;
        if (!column.IsViewportRestorePending)
        {
            column.ViewportTaskId = 20;
            column.ViewportTaskOffset = 25;
        }
        callbacks.Dequeue()();

        Assert.Equal(0, changeViews);
        Assert.Equal(20, column.ViewportTaskId);
        Assert.Equal(25, column.ViewportTaskOffset);
        Assert.False(column.IsViewportRestorePending);
    }

    [Fact]
    public void CancelledVerticalCallbackCannotClearNewStructuralPendingState()
    {
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var column = new KanbanBoardColumn();
        column.RequestViewportRestore();
        restore.Queue(callbacks.Enqueue, () => column.IsViewportRestorePending = false);
        restore.ObserveUserIntent();
        column.IsViewportRestorePending = false;
        column.RequestViewportRestore();
        restore.Queue(callbacks.Enqueue, () => column.IsViewportRestorePending = false);
        callbacks.Dequeue()();
        Assert.True(column.IsViewportRestorePending);
        Assert.True(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.False(column.IsViewportRestorePending);
    }

    [Theory]
    [InlineData("wheel")]
    [InlineData("key")]
    [InlineData("touch")]
    public void FreshIntentBeforeDeferredCallbackPreservesNewViewport(string input)
    {
        Assert.NotEmpty(input);
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var offset = 200d;
        restore.Queue(callbacks.Enqueue, () => offset = 100);
        Assert.True(restore.IsQueued);
        restore.ObserveUserIntent();
        offset = 300; // Native input and fresh viewport bookkeeping are no longer suppressed.
        Assert.False(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.Equal(300, offset);
    }

    [Fact]
    public void InvalidatedOldCallbackCannotClearOrExecuteNewGeneration()
    {
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var restored = new List<int>();
        restore.Queue(callbacks.Enqueue, () => restored.Add(1));
        restore.ObserveUserIntent();
        restore.Queue(callbacks.Enqueue, () => restored.Add(2));
        callbacks.Dequeue()();
        Assert.True(restore.IsQueued);
        Assert.Empty(restored);
        callbacks.Dequeue()();
        Assert.Equal(new[] { 2 }, restored);
        Assert.False(restore.IsQueued);
    }

    [Fact]
    public void StructuralChangesCoalesceWithinOneIntentGeneration()
    {
        var callbacks = new Queue<Action>();
        var restore = new QueuedViewportRestore();
        var count = 0;
        restore.Queue(callbacks.Enqueue, () => count++);
        restore.Queue(callbacks.Enqueue, () => count++);
        Assert.Single(callbacks);
        callbacks.Dequeue()();
        Assert.Equal(1, count);
    }

    private static TaskSummaryDto Row(int id) => new(id, 7, "Task", "Preview", "Open", id, "None", "", false, false,
        null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, []);
}
