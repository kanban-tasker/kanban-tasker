using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Controls.KanbanBoard.Events;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Models;
using KanbanTasker.WinUI.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanBoardControl : UserControl
{
    private const double ColumnHeaderHeight = 66;
    private const double MinimumColumnBodyHeight = 240;
    private const int RevealReadyTimeoutMilliseconds = 1500;
    private double _computedColumnWidth = 300;
    private double _availableColumnBodyHeight = 480;
    private bool _loggedRevealDiagnostics;
    private ObservableCollection<KanbanBoardColumn>? _headerWindowSource;

    public KanbanBoardControl()
    {
        InitializeComponent();
        KanbanTasker.WinUI.Helpers.IncrementalScroll.SetUserIntentObserver(BoardScrollViewer, _horizontalRestore.ObserveUserIntent);
        Loaded += BoardControl_Loaded;
        Unloaded += BoardControl_Unloaded;
    }

    private void BoardControl_Loaded(object sender, RoutedEventArgs args)
    {
        AttachHeaderWindow();
        QueueRetainedHeaderRestore();
        RefreshPreparedColumns();
    }

    private void BoardControl_Unloaded(object sender, RoutedEventArgs args)
    {
        EndDragPreview();
        CancelTaskReadAdmissionAfterLayout();
        DetachHeaderWindow();
    }

    private void AttachHeaderWindow()
    {
        DetachHeaderWindow();
        if (!IsLoaded)
            return;
        _headerWindowSource = ColumnsSource;
        if (_headerWindowSource is not null)
            _headerWindowSource.CollectionChanged += HeaderWindowChanged;
    }

    private void DetachHeaderWindow()
    {
        _horizontalRestore.ObserveUserIntent();
        if (_headerWindowSource is not null)
            _headerWindowSource.CollectionChanged -= HeaderWindowChanged;
        _headerWindowSource = null;
    }

    private void QueueRetainedHeaderRestore()
    {
        if (ColumnsSource?.Any(column => column.IsViewportAnchor && column.UsesBoundedHeaderWindow) == true)
            HeaderWindowChanged(ColumnsSource, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public event EventHandler<KanbanCardInvokedEventArgs>? CardInvoked;

    public event EventHandler<KanbanCardMovedEventArgs>? CardMoved;

    public event EventHandler<KanbanStepToggledEventArgs>? StepToggled;

    public event EventHandler<KanbanCardContextActionEventArgs>? CardContextActionRequested;

    public event EventHandler<KanbanColumnCollapsedChangedEventArgs>? ColumnCollapsedChanged;

    public event EventHandler<KanbanAddTaskRequestedEventArgs>? AddTaskRequested;

    public event EventHandler<KanbanEditColumnRequestedEventArgs>? EditColumnRequested;

    public ObservableCollection<KanbanBoardColumn>? ColumnsSource
    {
        get => (ObservableCollection<KanbanBoardColumn>?)GetValue(ColumnsSourceProperty);
        set => SetValue(ColumnsSourceProperty, value);
    }

    public static readonly DependencyProperty ColumnsSourceProperty =
        DependencyProperty.Register(nameof(ColumnsSource), typeof(ObservableCollection<KanbanBoardColumn>), typeof(KanbanBoardControl), new PropertyMetadata(null, OnColumnsSourceChanged));

    public bool CanDragCards
    {
        get => (bool)GetValue(CanDragCardsProperty);
        set => SetValue(CanDragCardsProperty, value);
    }

    public static readonly DependencyProperty CanDragCardsProperty =
        DependencyProperty.Register(nameof(CanDragCards), typeof(bool), typeof(KanbanBoardControl), new PropertyMetadata(false, OnInteractionPropertyChanged));

    public bool SearchIsActive
    {
        get => (bool)GetValue(SearchIsActiveProperty);
        set => SetValue(SearchIsActiveProperty, value);
    }

    public static readonly DependencyProperty SearchIsActiveProperty =
        DependencyProperty.Register(nameof(SearchIsActive), typeof(bool), typeof(KanbanBoardControl), new PropertyMetadata(false));

    public string SortMode
    {
        get => (string)GetValue(SortModeProperty);
        set => SetValue(SortModeProperty, value);
    }

    public static readonly DependencyProperty SortModeProperty =
        DependencyProperty.Register(nameof(SortMode), typeof(string), typeof(KanbanBoardControl), new PropertyMetadata("Manual"));

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public static readonly DependencyProperty MinColumnWidthProperty =
        DependencyProperty.Register(nameof(MinColumnWidth), typeof(double), typeof(KanbanBoardControl), new PropertyMetadata(260d, OnLayoutPropertyChanged));

    public double MaxColumnWidth
    {
        get => (double)GetValue(MaxColumnWidthProperty);
        set => SetValue(MaxColumnWidthProperty, value);
    }

    public static readonly DependencyProperty MaxColumnWidthProperty =
        DependencyProperty.Register(nameof(MaxColumnWidth), typeof(double), typeof(KanbanBoardControl), new PropertyMetadata(380d, OnLayoutPropertyChanged));

    public double DefaultColumnWidth
    {
        get => (double)GetValue(DefaultColumnWidthProperty);
        set => SetValue(DefaultColumnWidthProperty, value);
    }

    public static readonly DependencyProperty DefaultColumnWidthProperty =
        DependencyProperty.Register(nameof(DefaultColumnWidth), typeof(double), typeof(KanbanBoardControl), new PropertyMetadata(300d, OnLayoutPropertyChanged));

    public IReadOnlyList<string> MoveTargetColumns
    {
        get => (IReadOnlyList<string>)GetValue(MoveTargetColumnsProperty);
        set => SetValue(MoveTargetColumnsProperty, value);
    }

    public static readonly DependencyProperty MoveTargetColumnsProperty =
        DependencyProperty.Register(nameof(MoveTargetColumns), typeof(IReadOnlyList<string>), typeof(KanbanBoardControl), new PropertyMetadata(Array.Empty<string>(), OnInteractionPropertyChanged));

    public bool UsePagedDestinations
    {
        get => (bool)GetValue(UsePagedDestinationsProperty);
        set => SetValue(UsePagedDestinationsProperty, value);
    }

    public static readonly DependencyProperty UsePagedDestinationsProperty =
        DependencyProperty.Register(nameof(UsePagedDestinations), typeof(bool), typeof(KanbanBoardControl),
            new PropertyMetadata(false, OnInteractionPropertyChanged));

    public IReadOnlyList<TaskListDto> CopyTargetLists
    {
        get => (IReadOnlyList<TaskListDto>)GetValue(CopyTargetListsProperty);
        set => SetValue(CopyTargetListsProperty, value);
    }

    public static readonly DependencyProperty CopyTargetListsProperty =
        DependencyProperty.Register(nameof(CopyTargetLists), typeof(IReadOnlyList<TaskListDto>), typeof(KanbanBoardControl), new PropertyMetadata(Array.Empty<TaskListDto>(), OnInteractionPropertyChanged));

    private static void OnColumnsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanBoardControl control)
        {
            control.EndDragPreview();
            control.AttachHeaderWindow();
            control._loggedRevealDiagnostics = false;
            control.RecomputeColumnWidth();
            control.RecomputeColumnBodyHeight();
            control.QueueRetainedHeaderRestore();
            control.RefreshPreparedColumns();
        }
    }

    private static void OnInteractionPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanBoardControl control)
        {
            if (!control.CanDragCards)
                control.EndDragPreview();
            control.RefreshPreparedColumns();
        }
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanBoardControl control)
        {
            control.RecomputeColumnWidth();
            control.RecomputeColumnBodyHeight();
            control.RefreshPreparedColumns();
        }
    }

    private void BoardSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RecomputeColumnWidth();
        RecomputeColumnBodyHeight();
        RefreshPreparedColumns();
    }

    private void ColumnsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is KanbanColumnControl columnControl)
        {
            PrepareColumnControl(columnControl);
            QueueTaskReadAdmissionAfterLayout();
        }
    }

    private void PrepareColumnControl(KanbanColumnControl columnControl)
    {
        columnControl.CanDragCards = CanDragCards && columnControl.Column?.IsReadOnlyUnassigned != true;
        columnControl.ColumnWidth = columnControl.Column?.IsCollapsed == true ? 48 : _computedColumnWidth;
        columnControl.AvailableColumnBodyHeight = _availableColumnBodyHeight;
        columnControl.MoveTargetColumns = MoveTargetColumns;
        columnControl.CopyTargetLists = CopyTargetLists;
        columnControl.UsePagedDestinations = UsePagedDestinations;
        columnControl.RefreshCardMenuTargets();
        columnControl.RenderDragPreview(DragPreview);
        columnControl.CardInvoked -= ColumnControl_CardInvoked;
        columnControl.CardInvoked += ColumnControl_CardInvoked;
        columnControl.StepToggled -= ColumnControl_StepToggled;
        columnControl.StepToggled += ColumnControl_StepToggled;
        columnControl.ContextActionRequested -= ColumnControl_ContextActionRequested;
        columnControl.ContextActionRequested += ColumnControl_ContextActionRequested;
        columnControl.CardDropRequested -= ColumnControl_CardDropRequested;
        columnControl.CardDropRequested += ColumnControl_CardDropRequested;
        columnControl.ColumnCollapsedChanged -= ColumnControl_ColumnCollapsedChanged;
        columnControl.ColumnCollapsedChanged += ColumnControl_ColumnCollapsedChanged;
        columnControl.AddTaskRequested -= ColumnControl_AddTaskRequested;
        columnControl.AddTaskRequested += ColumnControl_AddTaskRequested;
        columnControl.EditColumnRequested -= ColumnControl_EditColumnRequested;
        columnControl.EditColumnRequested += ColumnControl_EditColumnRequested;
    }

    private void RefreshPreparedColumns()
    {
        if (ColumnsSource == null)
        {
            return;
        }

        for (var index = 0; index < ColumnsSource.Count; index++)
        {
            if (ColumnsRepeater.TryGetElement(index) is KanbanColumnControl columnControl)
            {
                PrepareColumnControl(columnControl);
            }
        }
        RefreshTaskReadAdmission();
        QueueTaskReadAdmissionAfterLayout();
    }

    public async Task WaitForReadyToRevealAsync(CancellationToken cancellationToken)
    {
        if (ColumnsSource == null || ColumnsSource.Count == 0)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stableLayoutPasses = 0;
        var timeoutTimer = DispatcherQueue.CreateTimer();

        void Complete(string reason)
        {
            if (completion.TrySetResult())
            {
                LogRevealDiagnostics(reason);
            }
        }

        void OnLayoutUpdated(object? sender, object args)
        {
            if (completion.Task.IsCompleted)
            {
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
                return;
            }

            if (HasPreparedVisibleColumns())
            {
                stableLayoutPasses++;
                if (stableLayoutPasses >= 2)
                {
                    Complete("ready");
                }
            }
            else
            {
                stableLayoutPasses = 0;
            }
        }

        void OnTimeout(DispatcherQueueTimer sender, object args)
        {
            Complete("timeout");
        }

        timeoutTimer.Interval = TimeSpan.FromMilliseconds(RevealReadyTimeoutMilliseconds);
        timeoutTimer.IsRepeating = false;
        try
        {
            timeoutTimer.Tick += OnTimeout;
            LayoutUpdated += OnLayoutUpdated;
            timeoutTimer.Start();
            // Cancellation may originate off-thread; XAML cleanup stays on the caller's UI context.
            using var cancellationRegistration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            DispatcherQueue.TryEnqueueObserved(() => OnLayoutUpdated(this, EventArgs.Empty));
            await completion.Task;
        }
        finally
        {
            LayoutUpdated -= OnLayoutUpdated;
            timeoutTimer.Tick -= OnTimeout;
            timeoutTimer.Stop();
        }
    }

    private bool HasPreparedVisibleColumns()
    {
        if (ColumnsSource == null || ColumnsSource.Count == 0)
        {
            return true;
        }

        if (BoardSurface.ActualWidth <= 0 || BoardSurface.ActualHeight <= 0)
        {
            return false;
        }

        return BoardRevealReadiness.AreVisibleColumnsReady(
            BoardScrollViewer.ViewportWidth, GetColumnRevealBounds());
    }

    private IEnumerable<BoardRevealReadiness.Column> GetColumnRevealBounds()
    {
        var expectedLeft = -BoardScrollViewer.HorizontalOffset;
        for (var index = 0; index < ColumnsSource!.Count; index++)
        {
            var column = ColumnsSource[index];
            var expectedWidth = column.IsCollapsed ? 48 : _computedColumnWidth;
            if (ColumnsRepeater.TryGetElement(index) is KanbanColumnControl columnControl
                && ReferenceEquals(columnControl.Column, column) && columnControl.ActualWidth > 0)
            {
                var left = columnControl.TransformToVisual(BoardScrollViewer).TransformPoint(new Point()).X;
                yield return new(left, columnControl.ActualWidth, columnControl.IsReadyForReveal);
            }
            else
            {
                // Missing visible elements must still delay reveal. Bounds follow the
                // horizontal StackLayout's exact collapsed width and 12-pixel spacing.
                yield return new(expectedLeft, expectedWidth, false);
            }

            expectedLeft += expectedWidth + 12;
        }
    }

    private int EstimateVisibleColumnCount()
    {
        if (ColumnsSource == null || ColumnsSource.Count == 0)
        {
            return 0;
        }

        var columnWidth = Math.Max(1, _computedColumnWidth + 12);
        var visibleColumns = (int)Math.Ceiling(BoardSurface.ActualWidth / columnWidth) + 1;
        return Math.Clamp(visibleColumns, 1, ColumnsSource.Count);
    }

    [Conditional("DEBUG")]
    private void LogRevealDiagnostics(string reason)
    {
        if (_loggedRevealDiagnostics || ColumnsSource == null)
        {
            return;
        }

        _loggedRevealDiagnostics = true;
        var expectedVisibleColumns = EstimateVisibleColumnCount();
        var visibleSummaries = Enumerable.Range(0, expectedVisibleColumns)
            .Select(index => ColumnsRepeater.TryGetElement(index) is KanbanColumnControl columnControl
                ? $"{columnControl.Column?.Name ?? index.ToString()}:cards={columnControl.Column?.Cards.Count ?? 0},realized={columnControl.RealizedCardCount}"
                : $"{index}:not-ready")
            .ToArray();

        Debug.WriteLine($"[BoardPerf:Custom] Reveal realized first viewport ({reason}): {string.Join("; ", visibleSummaries)}");
        var admission = Enumerable.Range(0, Math.Min(ColumnsSource.Count, 12))
            .Select(index => ColumnsRepeater.TryGetElement(index) is KanbanColumnControl control
                ? $"{index}:loaded={control.IsLoaded},width={control.ActualWidth},"
                    + $"left={control.TransformToVisual(BoardScrollViewer).TransformPoint(new Point()).X},"
                    + $"admitted={control.Column?.IsTaskReadAdmitted},paged={control.Column?.IsPaged},"
                    + $"current={control.Column?.IsTaskWindowCurrent},restore={control.Column?.IsViewportRestorePending},"
                    + $"cards={control.Column?.Cards.Count},canRead={control.Column?.LoadMoreCommand?.CanExecute(null)}"
                : $"{index}:unrealized");
        var logger = App.Current.ServiceHost.Services.GetService(typeof(KanbanTasker.Shared.Services.ILoggerService))
            as KanbanTasker.Shared.Services.ILoggerService;
        logger?.Debug($"[BoardAdmission] reason={reason},loaded={IsLoaded},viewport={BoardScrollViewer.ViewportWidth},restore={_horizontalRestore.IsQueued}; {string.Join("; ", admission)}");
    }

    private void RecomputeColumnWidth()
    {
        var visibleColumnCount = Math.Max(1, ColumnsSource?.Count(column => !column.IsCollapsed) ?? 1);
        if (BoardSurface.ActualWidth <= 0)
        {
            _computedColumnWidth = DefaultColumnWidth;
            return;
        }

        var spacing = Math.Max(0, visibleColumnCount - 1) * 12;
        var collapsedWidth = (ColumnsSource?.Count(column => column.IsCollapsed) ?? 0) * 60;
        var available = Math.Max(MinColumnWidth, BoardSurface.ActualWidth - spacing - collapsedWidth);
        _computedColumnWidth = Math.Clamp(available / visibleColumnCount, MinColumnWidth, MaxColumnWidth);
    }

    private void RecomputeColumnBodyHeight()
    {
        if (BoardSurface.ActualHeight <= 0)
        {
            _availableColumnBodyHeight = 480;
            return;
        }

        _availableColumnBodyHeight = Math.Max(MinimumColumnBodyHeight, BoardSurface.ActualHeight - ColumnHeaderHeight);
    }

    private void ColumnControl_CardInvoked(object? sender, KanbanCardInvokedEventArgs e) =>
        CardInvoked?.Invoke(this, e);

    private void ColumnControl_AddTaskRequested(object? sender, KanbanAddTaskRequestedEventArgs e) =>
        AddTaskRequested?.Invoke(this, e);

    private void ColumnControl_StepToggled(object? sender, KanbanStepToggledEventArgs e) =>
        StepToggled?.Invoke(this, e);

    private void ColumnControl_EditColumnRequested(object? sender, KanbanEditColumnRequestedEventArgs e) =>
        EditColumnRequested?.Invoke(this, e);

    private void ColumnControl_ContextActionRequested(object? sender, KanbanCardContextActionEventArgs e) =>
        CardContextActionRequested?.Invoke(this, e);

    private void ColumnControl_ColumnCollapsedChanged(object? sender, KanbanColumnCollapsedChangedEventArgs e)
    {
        RecomputeColumnWidth();
        RefreshPreparedColumns();
        ColumnCollapsedChanged?.Invoke(this, e);
    }

    private void ColumnControl_CardDropRequested(object? sender, KanbanColumnControl.CardDropRequestedEventArgs e)
    {
        if (!CanDragCards || ColumnsSource == null)
        {
            return;
        }

        var taskId = e.TaskId.ToString();
        if (e.TargetColumn.IsReadOnlyUnassigned)
            return;
        var sourceColumn = ColumnsSource.FirstOrDefault(column => (e.SourceColumnId is null || column.Id == e.SourceColumnId)
            && column.Cards.Any(card => card.Id == taskId));
        if (e.TargetColumn.UsesBoundedHeaderWindow && e.SourceColumnId is not > 0)
            return;
        if (sourceColumn == null || !sourceColumn.IsTaskWindowCurrent)
        {
            return;
        }

        var card = sourceColumn.Cards.First(item => item.Id == taskId);
        var oldIndex = sourceColumn.Cards.IndexOf(card);
        var oldColumnName = sourceColumn.Name;
        var targetIndex = Math.Clamp(e.TargetIndex, 0, e.TargetColumn.Cards.Count);

        if (ReferenceEquals(sourceColumn, e.TargetColumn) && BoardDragPreviewGeometry.IsNoOp(oldIndex, targetIndex))
            return;

        if (ReferenceEquals(sourceColumn, e.TargetColumn) && oldIndex < targetIndex)
        {
            targetIndex--;
        }

        sourceColumn.Cards.Remove(card);
        var existingTarget = e.TargetColumn.Cards.FirstOrDefault(item => item.Id == taskId);
        if (existingTarget is not null)
        {
            var existingIndex = e.TargetColumn.Cards.IndexOf(existingTarget);
            e.TargetColumn.Cards.Remove(existingTarget);
            if (existingIndex < targetIndex)
                targetIndex--;
        }
        card.Category = e.TargetColumn.Name;
        e.TargetColumn.Cards.Insert(targetIndex, card);
        var beforeTaskId = targetIndex + 1 < e.TargetColumn.Cards.Count
            && int.TryParse(e.TargetColumn.Cards[targetIndex + 1].Id, out var beforeId)
                ? beforeId
                : (int?)null;
        var afterTaskId = targetIndex > 0
            && int.TryParse(e.TargetColumn.Cards[targetIndex - 1].Id, out var afterId)
                ? afterId
                : (int?)null;
        sourceColumn.NotifyCountsChanged();
        e.TargetColumn.NotifyCountsChanged();

        CardMoved?.Invoke(this, new KanbanCardMovedEventArgs(new KanbanCardMoveRequest
        {
            TaskId = e.TaskId,
            SourceColumn = oldColumnName,
            SourceColumnId = sourceColumn.Id,
            TargetColumn = e.TargetColumn.Name,
            TargetColumnId = e.TargetColumn.Id,
            OldIndex = oldIndex,
            NewIndex = targetIndex,
            BeforeTaskId = beforeTaskId,
            AfterTaskId = afterTaskId
        }));
    }

    public void RollbackMove(KanbanCardMoveRequest request)
    {
        if (ColumnsSource == null)
        {
            return;
        }

        var taskId = request.TaskId.ToString();
        var sourceColumn = ColumnsSource.FirstOrDefault(column => request.SourceColumnId is { } sourceId ? column.Id == sourceId
            : column.Name.Equals(request.SourceColumn, StringComparison.OrdinalIgnoreCase));
        var currentColumn = ColumnsSource.FirstOrDefault(column => (request.TargetColumnId is null || column.Id == request.TargetColumnId)
            && column.Cards.Any(card => card.Id == taskId));
        var card = currentColumn?.Cards.FirstOrDefault(item => item.Id == taskId);
        if (sourceColumn == null || currentColumn == null || card == null)
        {
            return;
        }

        currentColumn.Cards.Remove(card);
        card.Category = sourceColumn.Name;
        if (!sourceColumn.Cards.Any(item => item.Id == taskId))
            sourceColumn.Cards.Insert(Math.Clamp(request.OldIndex, 0, sourceColumn.Cards.Count), card);
        currentColumn.NotifyCountsChanged();
        sourceColumn.NotifyCountsChanged();
    }
}
