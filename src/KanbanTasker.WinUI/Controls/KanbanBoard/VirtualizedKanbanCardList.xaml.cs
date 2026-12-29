using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Controls.KanbanBoard.Events;
using KanbanTasker.Presentation.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class VirtualizedKanbanCardList : UserControl
{
    private const int CardRenderBatchSize = 12;
    private static readonly bool LogColumnScrollDiagnostics = false;

    private readonly HashSet<KanbanCardControl> _realizedCards = [];
    private int _renderGeneration;
    private int _nextCardIndex;
    private bool _renderBatchQueued;

    public VirtualizedKanbanCardList()
    {
        InitializeComponent();
        Unloaded += VirtualizedKanbanCardList_Unloaded;
    }

    public event EventHandler<KanbanCardInvokedEventArgs>? CardInvoked;

    public event EventHandler<KanbanStepToggledEventArgs>? StepToggled;

    public event EventHandler<KanbanCardContextActionEventArgs>? ContextActionRequested;

    public event EventHandler<KanbanCardControlRealizedEventArgs>? CardRealized;

    public event EventHandler<KanbanCardControlRealizedEventArgs>? CardUnrealized;

    public ObservableCollection<KanbanTaskCard>? CardsSource
    {
        get => (ObservableCollection<KanbanTaskCard>?)GetValue(CardsSourceProperty);
        set => SetValue(CardsSourceProperty, value);
    }

    public static readonly DependencyProperty CardsSourceProperty =
        DependencyProperty.Register(nameof(CardsSource), typeof(ObservableCollection<KanbanTaskCard>), typeof(VirtualizedKanbanCardList), new PropertyMetadata(null, OnCardsSourceChanged));

    public bool CanDragCards
    {
        get => (bool)GetValue(CanDragCardsProperty);
        set => SetValue(CanDragCardsProperty, value);
    }

    public static readonly DependencyProperty CanDragCardsProperty =
        DependencyProperty.Register(nameof(CanDragCards), typeof(bool), typeof(VirtualizedKanbanCardList), new PropertyMetadata(false, OnCardMenuPropertyChanged));

    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    public static readonly DependencyProperty ViewportHeightProperty =
        DependencyProperty.Register(nameof(ViewportHeight), typeof(double), typeof(VirtualizedKanbanCardList), new PropertyMetadata(480d));

    public IReadOnlyList<string> MoveTargetColumns
    {
        get => (IReadOnlyList<string>)GetValue(MoveTargetColumnsProperty);
        set => SetValue(MoveTargetColumnsProperty, value);
    }

    public static readonly DependencyProperty MoveTargetColumnsProperty =
        DependencyProperty.Register(nameof(MoveTargetColumns), typeof(IReadOnlyList<string>), typeof(VirtualizedKanbanCardList), new PropertyMetadata(Array.Empty<string>(), OnCardMenuPropertyChanged));

    public bool UsePagedDestinations
    {
        get => (bool)GetValue(UsePagedDestinationsProperty);
        set => SetValue(UsePagedDestinationsProperty, value);
    }

    public static readonly DependencyProperty UsePagedDestinationsProperty =
        DependencyProperty.Register(nameof(UsePagedDestinations), typeof(bool), typeof(VirtualizedKanbanCardList),
            new PropertyMetadata(false, OnCardMenuPropertyChanged));

    public IReadOnlyList<TaskListDto> CopyTargetLists
    {
        get => (IReadOnlyList<TaskListDto>)GetValue(CopyTargetListsProperty);
        set => SetValue(CopyTargetListsProperty, value);
    }

    public static readonly DependencyProperty CopyTargetListsProperty =
        DependencyProperty.Register(nameof(CopyTargetLists), typeof(IReadOnlyList<TaskListDto>), typeof(VirtualizedKanbanCardList), new PropertyMetadata(Array.Empty<TaskListDto>(), OnCardMenuPropertyChanged));

    public void RefreshCardMenuTargets()
    {
        foreach (var cardControl in _realizedCards.ToList())
        {
            ApplyCardMenuTargets(cardControl);
        }
    }

    private static void OnCardsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not VirtualizedKanbanCardList control)
        {
            return;
        }

        if (e.OldValue is INotifyCollectionChanged oldCollection)
        {
            oldCollection.CollectionChanged -= control.CardsSource_CollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged newCollection)
        {
            newCollection.CollectionChanged += control.CardsSource_CollectionChanged;
        }

        control.RestartCardRendering(resetScroll: true);
    }

    private static void OnCardMenuPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VirtualizedKanbanCardList control)
        {
            control.RefreshCardMenuTargets();
        }
    }

    private void CardsSource_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RestartCardRendering(resetScroll: false);

    private void RestartCardRendering(bool resetScroll)
    {
        _renderGeneration++;
        _nextCardIndex = 0;
        _renderBatchQueued = false;
        ClearCardControls();
        if (resetScroll)
        {
            CardsScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        }

        QueueRenderBatch(_renderGeneration);
    }

    private void QueueRenderBatch(int generation)
    {
        if (_renderBatchQueued)
        {
            return;
        }

        _renderBatchQueued = true;
        DispatcherQueue.TryEnqueueObserved(DispatcherQueuePriority.Low, () =>
        {
            _renderBatchQueued = false;
            RenderNextBatch(generation);
        });
    }

    private void RenderNextBatch(int generation)
    {
        if (generation != _renderGeneration)
        {
            return;
        }

        var cards = CardsSource;
        if (cards == null || _nextCardIndex >= cards.Count)
        {
            LogDiagnostics("complete");
            return;
        }

        var endIndex = Math.Min(cards.Count, _nextCardIndex + CardRenderBatchSize);
        for (var index = _nextCardIndex; index < endIndex; index++)
        {
            AddCardControl(cards[index]);
        }

        _nextCardIndex = endIndex;
        if (_nextCardIndex < cards.Count)
        {
            QueueRenderBatch(generation);
        }
        else
        {
            LogDiagnostics("complete");
        }
    }

    private void AddCardControl(KanbanTaskCard card)
    {
        var cardControl = new KanbanCardControl
        {
            Card = card,
            DataContext = card
        };
        ApplyCardMenuTargets(cardControl);
        cardControl.CardInvoked += CardControl_CardInvoked;
        cardControl.StepToggled += CardControl_StepToggled;
        cardControl.ContextActionRequested += CardControl_ContextActionRequested;
        _realizedCards.Add(cardControl);
        CardsStackPanel.Children.Add(cardControl);
        CardRealized?.Invoke(this, new KanbanCardControlRealizedEventArgs(cardControl));
    }

    private void ClearCardControls()
    {
        foreach (var cardControl in _realizedCards.ToList())
        {
            RemoveCardControl(cardControl);
        }

        CardsStackPanel.Children.Clear();
    }

    private void RemoveCardControl(KanbanCardControl cardControl)
    {
        cardControl.CardInvoked -= CardControl_CardInvoked;
        cardControl.StepToggled -= CardControl_StepToggled;
        cardControl.ContextActionRequested -= CardControl_ContextActionRequested;
        if (_realizedCards.Remove(cardControl))
        {
            CardUnrealized?.Invoke(this, new KanbanCardControlRealizedEventArgs(cardControl));
        }
    }

    private void VirtualizedKanbanCardList_Unloaded(object sender, RoutedEventArgs e)
    {
        _renderGeneration++;
        _renderBatchQueued = false;
        if (CardsSource is INotifyCollectionChanged collection)
        {
            collection.CollectionChanged -= CardsSource_CollectionChanged;
        }

        ClearCardControls();
    }

    private void CardControl_CardInvoked(object? sender, KanbanCardInvokedEventArgs e) =>
        CardInvoked?.Invoke(this, e);

    private void CardControl_StepToggled(object? sender, KanbanStepToggledEventArgs e) =>
        StepToggled?.Invoke(this, e);

    private void CardControl_ContextActionRequested(object? sender, KanbanCardContextActionEventArgs e) =>
        ContextActionRequested?.Invoke(this, e);

    private void ApplyCardMenuTargets(KanbanCardControl cardControl)
    {
        cardControl.CanDragCard = CanDragCards;
        cardControl.MoveTargetColumns = MoveTargetColumns;
        cardControl.CopyTargetLists = CopyTargetLists;
        cardControl.UsePagedDestinations = UsePagedDestinations;
    }

    private void LogDiagnostics(string phase)
    {
        if (!LogColumnScrollDiagnostics)
        {
            return;
        }

        System.Diagnostics.Debug.WriteLine($"[BoardScroll:Column] Phase={phase} Realized={_realizedCards.Count} Offset={CardsScrollViewer.VerticalOffset:0.##} Viewport={CardsScrollViewer.ViewportHeight:0.##} Extent={CardsScrollViewer.ExtentHeight:0.##} Scrollable={CardsScrollViewer.ScrollableHeight:0.##}");
    }

    public sealed class KanbanCardControlRealizedEventArgs(KanbanCardControl cardControl) : EventArgs
    {
        public KanbanCardControl CardControl { get; } = cardControl;
    }
}
