using KanbanTasker.WinUI.Helpers;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardRevealReadinessTests
{
    [Fact]
    public void PreparedAndLoadedColumnsScheduleAdmissionAfterLayoutWithoutScrolling()
    {
        var board = ReadSource("WinUi.KanbanBoardControl.Source");
        var column = ReadSource("WinUi.KanbanColumnControl.Source");
        var prepared = board[board.IndexOf("private void ColumnsRepeater_ElementPrepared", StringComparison.Ordinal)..
            board.IndexOf("private void PrepareColumnControl", StringComparison.Ordinal)];

        Assert.Contains("QueueTaskReadAdmissionAfterLayout();", prepared);
        Assert.Contains("FindViewportBoard()?.QueueTaskReadAdmissionAfterLayout();", column);
    }

    [Fact]
    public void PostLayoutAdmissionIsOneShotAndRemovedOnUnload()
    {
        var viewport = ReadSource("WinUi.KanbanBoardViewport.Source");
        var board = ReadSource("WinUi.KanbanBoardControl.Source");
        var handler = viewport[viewport.IndexOf("private void TaskAdmission_LayoutUpdated", StringComparison.Ordinal)..
            viewport.IndexOf("private void CancelTaskReadAdmissionAfterLayout", StringComparison.Ordinal)];
        var unload = board[board.IndexOf("private void BoardControl_Unloaded", StringComparison.Ordinal)..
            board.IndexOf("private void AttachHeaderWindow", StringComparison.Ordinal)];

        Assert.Matches(@"if\s*\(!IsLoaded \|\| _taskAdmissionLayoutQueued\)\s+return;", viewport);
        Assert.True(handler.IndexOf("CancelTaskReadAdmissionAfterLayout();", StringComparison.Ordinal)
            < handler.IndexOf("RefreshTaskReadAdmission();", StringComparison.Ordinal));
        Assert.Contains("CancelTaskReadAdmissionAfterLayout();", unload);
        Assert.Contains("LayoutUpdated -= TaskAdmission_LayoutUpdated;", viewport);
        Assert.DoesNotContain("UpdateLayout()", handler);
        Assert.DoesNotContain("QueueTaskReadAdmissionAfterLayout()", handler);
    }

    private static string ReadSource(string name)
    {
        using var stream = typeof(BoardRevealReadinessTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void ReboundColumnReplaysAnAlreadyPendingRestoreBeforeInitialRead()
    {
        var viewport = ReadSource("WinUi.KanbanColumnViewport.Source");
        var change = viewport[viewport.IndexOf("private void ChangeViewportColumn", StringComparison.Ordinal)..
            viewport.IndexOf("private void CaptureViewportTask", StringComparison.Ordinal)];
        var attach = viewport[viewport.IndexOf("private void AttachViewportColumn", StringComparison.Ordinal)..
            viewport.IndexOf("private void ChangeViewportColumn", StringComparison.Ordinal)];

        Assert.Contains("AttachViewportColumn();", change);
        Assert.True(change.IndexOf("previous.PropertyChanged -= ColumnViewportChanged", StringComparison.Ordinal)
            < change.IndexOf("AttachViewportColumn();", StringComparison.Ordinal));
        Assert.True(change.IndexOf("AttachViewportColumn();", StringComparison.Ordinal)
            < change.IndexOf("LoadInitialPage();", StringComparison.Ordinal));
        Assert.Contains("if (column.IsViewportRestorePending)", attach);
        Assert.Contains("ColumnViewportChanged(column, new(nameof(KanbanBoardColumn.ViewportRestoreVersion)))", attach);
    }

    [Fact]
    public void RetainedHorizontalPositionDoesNotWaitForTheUnrealizedPrefix()
    {
        BoardRevealReadiness.Column[] columns =
        [
            new(-624, 300, false),
            new(-312, 300, false),
            new(0, 300, true),
            new(312, 300, true),
            new(624, 300, false)
        ];

        Assert.True(BoardRevealReadiness.AreVisibleColumnsReady(600, columns));
    }

    [Theory]
    [InlineData(-20, false)]
    [InlineData(590, false)]
    [InlineData(-300, true)]
    [InlineData(600, true)]
    public void PartialColumnsMustBeReadyButOffscreenOverscanDoesNotBlock(double left, bool expected)
    {
        BoardRevealReadiness.Column[] columns = [new(0, 48, true), new(left, 300, false)];

        Assert.Equal(expected, BoardRevealReadiness.AreVisibleColumnsReady(600, columns));
    }

    [Fact]
    public void CollapsedWidthsDoNotLimitTheNumberOfVisibleColumns()
    {
        var columns = Enumerable.Range(0, 10)
            .Select(index => new BoardRevealReadiness.Column(index * 60, 48, index != 9));

        Assert.False(BoardRevealReadiness.AreVisibleColumnsReady(600, columns));
    }

    [Fact]
    public void AnExpectedVisibleButUnrealizedColumnPreventsEarlyReveal()
    {
        BoardRevealReadiness.Column[] columns = [new(-12, 48, true), new(48, 300, false)];

        Assert.False(BoardRevealReadiness.AreVisibleColumnsReady(600, columns));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnmeasuredViewportIsNotReady(double viewportWidth)
    {
        Assert.False(BoardRevealReadiness.AreVisibleColumnsReady(viewportWidth, [new(0, 300, true)]));
    }

    [Theory]
    [InlineData(double.NaN, 300)]
    [InlineData(double.PositiveInfinity, 300)]
    [InlineData(0, 0)]
    [InlineData(0, double.NaN)]
    public void InvalidColumnGeometryIsNotReady(double left, double width)
    {
        Assert.False(BoardRevealReadiness.AreVisibleColumnsReady(600, [new(left, width, true)]));
    }

    [Fact]
    public void NoVisibleColumnIsNotAReadyBoard()
    {
        Assert.False(BoardRevealReadiness.AreVisibleColumnsReady(600, [new(-300, 300, true)]));
    }

    [Fact]
    public void ActualControlUsesViewportGeometryRatherThanPrefixIndices()
    {
        using var stream = typeof(BoardRevealReadinessTests).Assembly
            .GetManifestResourceStream("WinUi.KanbanBoardControl.Source")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var start = source.IndexOf("private bool HasPreparedVisibleColumns()", StringComparison.Ordinal);
        var end = source.IndexOf("private int EstimateVisibleColumnCount()", start, StringComparison.Ordinal);
        var readiness = source[start..end];

        Assert.Contains("BoardRevealReadiness.AreVisibleColumnsReady", readiness);
        Assert.Contains("BoardScrollViewer.ViewportWidth", readiness);
        Assert.Contains("BoardScrollViewer.HorizontalOffset", readiness);
        Assert.Contains("TransformToVisual(BoardScrollViewer)", readiness);
        Assert.Contains("column.IsCollapsed ? 48 : _computedColumnWidth", readiness);
        Assert.Contains("ReferenceEquals(columnControl.Column, column)", readiness);
        Assert.DoesNotContain("EstimateVisibleColumnCount()", readiness);
        Assert.DoesNotContain("GetOrCreateElement", readiness);
        Assert.DoesNotContain("UpdateLayout", readiness);
    }

    [Fact]
    public void CollapsedHeadersDoNotWaitForTheHiddenCardBody()
    {
        using var stream = typeof(BoardRevealReadinessTests).Assembly
            .GetManifestResourceStream("WinUi.KanbanColumnControl.Source")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var start = source.IndexOf("internal bool IsReadyForReveal =>", StringComparison.Ordinal);
        var end = source.IndexOf("internal int RealizedCardCount", start, StringComparison.Ordinal);
        var readiness = source[start..end];

        Assert.Contains("ActualWidth > 0", readiness);
        Assert.Contains("ActualHeight > 0", readiness);
        Assert.Contains("Column?.IsCollapsed == true ||", readiness);
        Assert.Contains("CardsHost.ActualHeight > 0", readiness);
        Assert.Contains("_realizedCardControls.Count > 0", readiness);
    }
}
