using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Controls.KanbanBoard.Events;
using KanbanTasker.WinUI.Helpers;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanColumnControl : UserControl
{
    internal const string DragFormat = "KanbanTasker.TaskId";
    internal const string DragSourceColumnFormat = "KanbanTasker.SourceColumnId";
    private static readonly bool LogScrollDiagnostics = false;
    private readonly HashSet<KanbanCardControl> _realizedCardControls = [];

    public KanbanColumnControl()
    {
        InitializeComponent();
        KanbanTasker.WinUI.Helpers.IncrementalScroll.SetUserIntentObserver(CardsScrollViewer, ObserveViewportIntent);
        Unloaded += KanbanColumnControl_Unloaded;
        Loaded += (_, _) =>
        {
            AttachViewportColumn();
            FindViewportBoard()?.RefreshTaskReadAdmission();
            FindViewportBoard()?.QueueTaskReadAdmissionAfterLayout();
            LoadInitialPage();
        };
        GotFocus += (_, _) => { if (Column is { } column) column.IsKeyboardFocusPinned = true; };
        LostFocus += (_, _) => DispatcherQueue.TryEnqueueObserved(() =>
        {
            if (Column is not { } column)
                return;
            if (!IsLoaded || XamlRoot is null)
            {
                column.IsKeyboardFocusPinned = false;
                return;
            }
            var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
            while (focused is not null && !ReferenceEquals(focused, this))
                focused = VisualTreeHelper.GetParent(focused);
            column.IsKeyboardFocusPinned = focused is not null;
        });
    }

    internal event EventHandler<KanbanCardInvokedEventArgs>? CardInvoked;

    internal event EventHandler<KanbanStepToggledEventArgs>? StepToggled;

    internal event EventHandler<KanbanCardContextActionEventArgs>? ContextActionRequested;

    internal event EventHandler<CardDropRequestedEventArgs>? CardDropRequested;

    internal event EventHandler<KanbanColumnCollapsedChangedEventArgs>? ColumnCollapsedChanged;

    internal event EventHandler<KanbanAddTaskRequestedEventArgs>? AddTaskRequested;

    internal event EventHandler<KanbanEditColumnRequestedEventArgs>? EditColumnRequested;

    public KanbanBoardColumn? Column
    {
        get => (KanbanBoardColumn?)GetValue(ColumnProperty);
        set => SetValue(ColumnProperty, value);
    }

    public static readonly DependencyProperty ColumnProperty =
        DependencyProperty.Register(nameof(Column), typeof(KanbanBoardColumn), typeof(KanbanColumnControl), new PropertyMetadata(null,
            (sender, args) => ((KanbanColumnControl)sender).ChangeViewportColumn(
                args.OldValue as KanbanBoardColumn, args.NewValue as KanbanBoardColumn)));

    private void LoadInitialPage()
    {
        if (IsLoaded && Column is { IsPaged: true, HasPagingError: false, IsCollapsed: false } column
            && (!column.UsesBoundedHeaderWindow || column.IsTaskReadAdmitted || column.IsInteractionPinned)
            && (column.Cards.Count == 0 || !column.IsTaskWindowCurrent) && column.LoadMoreCommand?.CanExecute(null) == true)
            column.LoadMoreCommand.Execute(null);
    }

    public bool CanDragCards
    {
        get => (bool)GetValue(CanDragCardsProperty);
        set => SetValue(CanDragCardsProperty, value);
    }

    public static readonly DependencyProperty CanDragCardsProperty =
        DependencyProperty.Register(nameof(CanDragCards), typeof(bool), typeof(KanbanColumnControl), new PropertyMetadata(false));

    public double ColumnWidth
    {
        get => (double)GetValue(ColumnWidthProperty);
        set => SetValue(ColumnWidthProperty, value);
    }

    public static readonly DependencyProperty ColumnWidthProperty =
        DependencyProperty.Register(nameof(ColumnWidth), typeof(double), typeof(KanbanColumnControl), new PropertyMetadata(300d));

    public double AvailableColumnBodyHeight
    {
        get => (double)GetValue(AvailableColumnBodyHeightProperty);
        set => SetValue(AvailableColumnBodyHeightProperty, value);
    }

    public static readonly DependencyProperty AvailableColumnBodyHeightProperty =
        DependencyProperty.Register(nameof(AvailableColumnBodyHeight), typeof(double), typeof(KanbanColumnControl), new PropertyMetadata(480d));

    public IReadOnlyList<string> MoveTargetColumns
    {
        get => (IReadOnlyList<string>)GetValue(MoveTargetColumnsProperty);
        set => SetValue(MoveTargetColumnsProperty, value);
    }

    public static readonly DependencyProperty MoveTargetColumnsProperty =
        DependencyProperty.Register(nameof(MoveTargetColumns), typeof(IReadOnlyList<string>), typeof(KanbanColumnControl), new PropertyMetadata(Array.Empty<string>(), OnCardMenuTargetsChanged));

    public bool UsePagedDestinations
    {
        get => (bool)GetValue(UsePagedDestinationsProperty);
        set => SetValue(UsePagedDestinationsProperty, value);
    }

    public static readonly DependencyProperty UsePagedDestinationsProperty =
        DependencyProperty.Register(nameof(UsePagedDestinations), typeof(bool), typeof(KanbanColumnControl),
            new PropertyMetadata(false, OnCardMenuTargetsChanged));

    public IReadOnlyList<TaskListDto> CopyTargetLists
    {
        get => (IReadOnlyList<TaskListDto>)GetValue(CopyTargetListsProperty);
        set => SetValue(CopyTargetListsProperty, value);
    }

    public static readonly DependencyProperty CopyTargetListsProperty =
        DependencyProperty.Register(nameof(CopyTargetLists), typeof(IReadOnlyList<TaskListDto>), typeof(KanbanColumnControl), new PropertyMetadata(Array.Empty<TaskListDto>(), OnCardMenuTargetsChanged));

    private static void OnCardMenuTargetsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanColumnControl control)
        {
            control.RefreshCardMenuTargets();
        }
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        if (Column == null)
        {
            return;
        }

        Column.IsCollapsed = !Column.IsCollapsed;
        LoadInitialPage();
        ColumnCollapsedChanged?.Invoke(this, new KanbanColumnCollapsedChangedEventArgs(Column));
    }

    private void AddTaskButton_Click(object sender, RoutedEventArgs e)
    {
        if (Column == null)
        {
            return;
        }

        AddTaskRequested?.Invoke(this, new KanbanAddTaskRequestedEventArgs(Column.Name, Column.IsReadOnlyUnassigned));
    }

    private void CardControl_CardInvoked(object sender, KanbanCardInvokedEventArgs e) =>
        CardInvoked?.Invoke(this, e);

    private void EditColumnButton_Click(object sender, RoutedEventArgs e)
    {
        if (Column is not { IsReadOnlyUnassigned: false, Id: > 0 } column)
        {
            return;
        }

        EditColumnRequested?.Invoke(this, new KanbanEditColumnRequestedEventArgs(column.Id, column.Name));
    }

    private void CardControl_StepToggled(object sender, KanbanStepToggledEventArgs e) =>
        StepToggled?.Invoke(this, e);

    private void CardControl_ContextActionRequested(object sender, KanbanCardContextActionEventArgs e) =>
        ContextActionRequested?.Invoke(this, e);

    private void CardsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is KanbanCardControl cardControl)
        {
            _realizedCardControls.Add(cardControl);
            ApplyCardMenuTargets(cardControl);
            RenderDragPreview(FindViewportBoard()?.DragPreview);
        }
    }

    private void CardsRepeater_ElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is KanbanCardControl cardControl)
        {
            _realizedCardControls.Remove(cardControl);
            cardControl.SetDragPreview(0, false, animate: false);
            cardControl.OwnerColumnControl = null;
        }
    }

    private void KanbanColumnControl_Unloaded(object sender, RoutedEventArgs e)
    {
        ResetLoadingIndicator();
        _verticalRestore.ObserveUserIntent();
        if (Column is not null)
        {
            Column.PropertyChanged -= ColumnViewportChanged;
            Column.IsKeyboardFocusPinned = false;
        }
        HideDropIndicator();
        ClearLocalDragPreview();
        _realizedCardControls.Clear();
    }

    internal void RefreshCardMenuTargets()
    {
        foreach (var cardControl in _realizedCardControls.ToList())
        {
            ApplyCardMenuTargets(cardControl);
        }
    }

    internal bool IsReadyForReveal =>
        ActualWidth > 0
        && ActualHeight > 0
        && (Column?.IsCollapsed == true ||
            CardsHost.ActualHeight > 0
            && (Column?.Cards.Count is null or 0 || _realizedCardControls.Count > 0));

    internal int RealizedCardCount => _realizedCardControls.Count;

    private void CardsDropSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        CardsContentHost.MinHeight = Math.Max(0, e.NewSize.Height);
        CardsDropSurface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
    }

    private void ApplyCardMenuTargets(KanbanCardControl cardControl)
    {
        cardControl.CanDragCard = CanDragCards && Column is { IsReadOnlyUnassigned: false, IsTaskWindowCurrent: true };
        cardControl.OwnerColumn = Column;
        cardControl.OwnerColumnControl = this;
        cardControl.MoveTargetColumns = MoveTargetColumns;
        cardControl.CopyTargetLists = CopyTargetLists;
        cardControl.UsePagedDestinations = UsePagedDestinations;
    }

    private void CardsDropSurface_DragOver(object sender, DragEventArgs e)
    {
        if (!CanAcceptPreview(e) || Column is null)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            HideDropIndicator();
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"Move to {Column.Name}";
        UpdateDropIndicator(e);
        e.Handled = true;
    }

    private async void CardsDropSurface_Drop(object sender, DragEventArgs e)
    {
        if (!CanAcceptPreview(e) || Column == null)
        {
            return;
        }

        var taskIdText = e.DataView.Properties.TryGetValue(DragFormat, out var value)
            ? value?.ToString()
            : null;
        if (string.IsNullOrWhiteSpace(taskIdText) && e.DataView.Contains(StandardDataFormats.Text))
        {
            taskIdText = await e.DataView.GetTextAsync();
        }

        if (!int.TryParse(taskIdText, out var taskId))
        {
            HideDropIndicator();
            return;
        }

        // Re-resolve stable neighbors even if a page arrived since the last DragOver.
        // An invalidated slot must not silently become a different move on release.
        var preview = FindViewportBoard()?.DragPreview;
        if (preview is null || !ReferenceEquals(preview.Target, Column) || preview.TargetIndex is not { } targetIndex)
        {
            FindViewportBoard()?.EndDragPreview();
            e.Handled = true;
            return;
        }
        var sourceId = e.DataView.Properties.TryGetValue(DragSourceColumnFormat, out var source)
            && int.TryParse(source?.ToString(), out var parsedSource) ? parsedSource : (int?)null;
        FindViewportBoard()?.EndDragPreview();
        CardDropRequested?.Invoke(this, new CardDropRequestedEventArgs(taskId, Column, targetIndex, sourceId));
        HideDropIndicator();
        e.Handled = true;
    }

    private void CardsDropSurface_DragLeave(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(CardsDropSurface);
        if (point.X < 0 || point.Y < 0 || point.X > CardsDropSurface.ActualWidth || point.Y > CardsDropSurface.ActualHeight)
            HideDropIndicator();
    }

    private void CardsScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (CardsScrollViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var properties = e.GetCurrentPoint(CardsScrollViewer).Properties;
        var wheelDelta = properties.MouseWheelDelta;
        if (!ScrollInputIntent.TryGetWheelDirection(wheelDelta, properties.IsHorizontalMouseWheel,
            horizontalViewport: false, out _))
        {
            return;
        }

        var targetOffset = Math.Clamp(
            CardsScrollViewer.VerticalOffset - wheelDelta,
            0,
            CardsScrollViewer.ScrollableHeight);
        CardsScrollViewer.ChangeView(null, targetOffset, null, disableAnimation: true);
        e.Handled = true;
    }

    private void UpdateDropIndicator(DragEventArgs e)
    {
        if (Column == null)
        {
            HideDropIndicator();
            return;
        }

        if (PointerInPlaceholder(e.GetPosition(CardsDropSurface)))
            return;

        var target = CalculateDropTarget(e);
        FindViewportBoard()?.TargetDragPreview(Column, target.Index);
    }

    private (int Index, double Y) CalculateDropTarget(DragEventArgs e)
    {
        if (Column == null || Column.Cards.Count == 0)
        {
            return (0, 8);
        }

        var pointerInHost = e.GetPosition(CardsDropSurface);
        var best = FindNearestRealizedDropTarget(pointerInHost.Y);
        return best ?? (Column.Cards.Count, pointerInHost.Y);
    }

    private (int Index, double Y)? FindNearestRealizedDropTarget(double pointerY)
    {
        if (Column == null)
        {
            return null;
        }

        var realizedCards = _realizedCardControls
            .Where(control => control.Card is not null && control.Card.Id != _preview?.TaskId)
            .Select(control => new
            {
                Index = Column.Cards.IndexOf(control.Card!),
                Element = control
            })
            .Where(item => item.Index >= 0)
            .Select(item =>
            {
                var bounds = GetCardBoundsInHost(item.Element!);
                var top = BoardDragPreviewGeometry.HitTop(bounds.Top, item.Element.PreviewOffset);
                return new
                {
                    item.Index,
                    Top = top,
                    DropAfterY = top + bounds.Height,
                    Mid = top + bounds.Height / 2
                };
            })
            .OrderBy(item => item.Top)
            .ToList();

        if (realizedCards.Count == 0)
        {
            return null;
        }

        foreach (var item in realizedCards)
        {
            if (pointerY < item.Mid)
            {
                return (item.Index, item.Top);
            }
        }

        var last = realizedCards[^1];
        return (last.Index + 1, last.DropAfterY);
    }

    private FrameworkElement? GetCardElement(int index)
    {
        if (index < 0)
        {
            return null;
        }

        if (Column == null || index >= Column.Cards.Count)
        {
            return null;
        }

        var card = Column.Cards[index];
        return _realizedCardControls.FirstOrDefault(control =>
            control.Card?.Id.Equals(card.Id, StringComparison.OrdinalIgnoreCase) == true);
    }

    private (double Top, double Height, double DropAfterY) GetCardBoundsInHost(FrameworkElement element)
    {
        var transform = element.TransformToVisual(CardsDropSurface);
        var point = transform.TransformPoint(new Point(0, 0));
        var height = element.ActualHeight;
        var top = point.Y - (element is KanbanCardControl card ? card.PreviewOffset : 0);
        return (top, height, top + height);
    }

    private void HideDropIndicator()
    {
        if (FindViewportBoard() is { DragPreview: { } preview } board && ReferenceEquals(preview.Target, Column))
            board.TargetDragPreview(null);
        DropIndicator.Visibility = Visibility.Collapsed;
    }

    private void CardsScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        CaptureViewportTask();
        if (_preview is { } preview)
            RenderDragPreview(preview);
        LogScrollMetrics();
    }

    [Conditional("DEBUG")]
    private void LogScrollMetrics()
    {
        if (Column == null)
        {
            return;
        }

        if (!LogScrollDiagnostics)
        {
            return;
        }

        Debug.WriteLine(
            $"[BoardScroll:{Column.Name}] Count={Column.Cards.Count} " +
            $"Viewport={CardsScrollViewer.ViewportHeight:0.##} " +
            $"Extent={CardsScrollViewer.ExtentHeight:0.##} " +
            $"Scrollable={CardsScrollViewer.ScrollableHeight:0.##} " +
            $"Offset={CardsScrollViewer.VerticalOffset:0.##}");
    }

    private static T? FindDataContext<T>(DependencyObject? current)
        where T : class
    {
        while (current != null)
        {
            if (current is FrameworkElement { DataContext: T dataContext })
            {
                return dataContext;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    internal sealed class CardDropRequestedEventArgs(int taskId, KanbanBoardColumn targetColumn, int targetIndex, int? sourceColumnId = null) : EventArgs
    {
        public int TaskId { get; } = taskId;

        public KanbanBoardColumn TargetColumn { get; } = targetColumn;

        public int TargetIndex { get; } = targetIndex;
        public int? SourceColumnId { get; } = sourceColumnId;
    }
}
