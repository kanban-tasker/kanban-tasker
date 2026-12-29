using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KanbanTasker.Shared.Dto;
using KanbanTasker.WinUI.Controls.KanbanBoard.Events;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanCardControl : UserControl
{
    private KanbanBoardColumn? _dragColumn;
    private KanbanBoardControl? _dragBoard;
    internal KanbanBoardColumn? OwnerColumn
    {
        get; set;
    }

    public KanbanCardControl()
    {
        InitializeComponent();
        Unloaded += (_, _) => Card?.Checklist?.Release();
        CardRoot.DropCompleted += (_, _) =>
        {
            if (_dragColumn is not null)
                _dragColumn.IsDragPinned = false;
            _dragColumn = null;
            _dragBoard?.EndDragPreview();
            _dragBoard = null;
        };
    }

    public event EventHandler<KanbanCardInvokedEventArgs>? CardInvoked;

    public event EventHandler<KanbanStepToggledEventArgs>? StepToggled;

    public event EventHandler<KanbanCardContextActionEventArgs>? ContextActionRequested;

    public KanbanTaskCard? Card
    {
        get => (KanbanTaskCard?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    public static readonly DependencyProperty CardProperty =
        DependencyProperty.Register(nameof(Card), typeof(KanbanTaskCard), typeof(KanbanCardControl),
            new PropertyMetadata(null, (_, args) => (args.OldValue as KanbanTaskCard)?.Checklist?.Release()));

    public bool CanDragCard
    {
        get => (bool)GetValue(CanDragCardProperty);
        set => SetValue(CanDragCardProperty, value);
    }

    public static readonly DependencyProperty CanDragCardProperty =
        DependencyProperty.Register(nameof(CanDragCard), typeof(bool), typeof(KanbanCardControl), new PropertyMetadata(false));

    public IReadOnlyList<string> MoveTargetColumns
    {
        get => (IReadOnlyList<string>)GetValue(MoveTargetColumnsProperty);
        set => SetValue(MoveTargetColumnsProperty, value);
    }

    public static readonly DependencyProperty MoveTargetColumnsProperty =
        DependencyProperty.Register(nameof(MoveTargetColumns), typeof(IReadOnlyList<string>), typeof(KanbanCardControl), new PropertyMetadata(Array.Empty<string>()));

    public bool UsePagedDestinations
    {
        get => (bool)GetValue(UsePagedDestinationsProperty);
        set => SetValue(UsePagedDestinationsProperty, value);
    }

    public static readonly DependencyProperty UsePagedDestinationsProperty =
        DependencyProperty.Register(nameof(UsePagedDestinations), typeof(bool), typeof(KanbanCardControl),
            new PropertyMetadata(false));

    public IReadOnlyList<TaskListDto> CopyTargetLists
    {
        get => (IReadOnlyList<TaskListDto>)GetValue(CopyTargetListsProperty);
        set => SetValue(CopyTargetListsProperty, value);
    }

    public static readonly DependencyProperty CopyTargetListsProperty =
        DependencyProperty.Register(nameof(CopyTargetLists), typeof(IReadOnlyList<TaskListDto>), typeof(KanbanCardControl), new PropertyMetadata(Array.Empty<TaskListDto>()));

    private void CardRoot_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!CanDragCard || Card is not { } card)
        {
            args.Cancel = true;
            return;
        }

        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.Data.Properties[KanbanColumnControl.DragFormat] = card.Id;
        if (OwnerColumn is { } column)
        {
            _dragColumn = column;
            column.IsDragPinned = true;
            args.Data.Properties[KanbanColumnControl.DragSourceColumnFormat] = column.Id;
        }
        args.Data.SetText(card.Id);
        _dragBoard = OwnerColumnControl?.BeginCardDrag(card.Id, ActualHeight);
    }

    private void CardRoot_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // Ignore only the control that owns this gesture, never a later unrelated card tap.
        for (var source = e.OriginalSource as DependencyObject; source is not null && source != this;
            source = VisualTreeHelper.GetParent(source))
        {
            if (source is ButtonBase) return;
        }

        InvokeCard();
    }

    private void CardControl_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, this)
            || e.Key is not (VirtualKey.Enter or VirtualKey.Space))
        {
            return;
        }

        InvokeCard();
        e.Handled = true;
    }

    private void InvokeCard()
    {
        if (IsLoaded && IsEnabled && Card is { } card)
        {
            CardInvoked?.Invoke(this, new KanbanCardInvokedEventArgs(card));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new KanbanCardAutomationPeer(this);

    private sealed class KanbanCardAutomationPeer(KanbanCardControl owner)
        : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        // UIA_E_ELEMENTNOTENABLED from UIAutomationCoreApi.h.
        private const int ElementNotEnabledHResult = unchecked((int)0x80040200);

        protected override string GetClassNameCore() => nameof(KanbanCardControl);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

        public void Invoke()
        {
            if (!IsEnabled())
            {
                throw new COMException("The card is disabled.", ElementNotEnabledHResult);
            }

            var card = owner.Card;
            owner.DispatcherQueue.TryEnqueueObserved(() =>
            {
                if (ReferenceEquals(owner.Card, card))
                {
                    owner.InvokeCard();
                }
            });
        }
    }

    private void CardStepCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not { } card ||
            sender is not CheckBox { DataContext: KanbanStepPreview step, IsChecked: bool isComplete })
        {
            return;
        }

        if (card.Checklist?.CanToggle == false)
        {
            CoerceStepCheckBoxState(sender as CheckBox);
            return;
        }
        StepToggled?.Invoke(this, new KanbanStepToggledEventArgs(
            card,
            step,
            new KanbanStepToggleRequest
            {
                TaskId = step.TaskId,
                StepId = step.Id,
                IsComplete = isComplete
            }));
    }

    private void CardStepCheckBox_Loaded(object sender, RoutedEventArgs e)
    {
        CoerceStepCheckBoxState(sender as CheckBox);
    }

    private void CardStepCheckBox_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        CoerceStepCheckBoxState(sender as CheckBox);
    }

    private void CardStepCheckBox_Indeterminate(object sender, RoutedEventArgs e)
    {
        CoerceStepCheckBoxState(sender as CheckBox);
    }

    private void CardStepCheckBox_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private async void MoreSteps_Click(object sender, RoutedEventArgs e)
    {
        if (Card?.Checklist is { } checklist) await checklist.ToggleExpansionCommand.ExecuteAsync(null);
    }

    private static void CoerceStepCheckBoxState(CheckBox? checkBox)
    {
        if (checkBox?.DataContext is not KanbanStepPreview step)
        {
            return;
        }

        checkBox.IsThreeState = false;
        if (checkBox.IsChecked != step.IsComplete)
        {
            checkBox.IsChecked = step.IsComplete;
        }
    }

    private void CardMenuFlyout_Opening(object sender, object e)
    {
        MoveTopMenuItem.IsEnabled = OwnerColumn?.IsReadOnlyUnassigned != true;
        MoveToSubMenu.Items.Clear();
        if (UsePagedDestinations)
        {
            var move = new MenuFlyoutItem { Text = "Choose a column…" };
            move.Click += (_, _) => RaiseContextAction(KanbanCardContextAction.MoveToColumn);
            MoveToSubMenu.Items.Add(move);
            CopyToListSubMenu.Items.Clear();
            var copy = new MenuFlyoutItem { Text = "Choose a list…" };
            copy.Click += (_, _) => RaiseContextAction(KanbanCardContextAction.CopyToList);
            CopyToListSubMenu.Items.Add(copy);
            return;
        }
        foreach (var column in MoveTargetColumns)
        {
            var item = new MenuFlyoutItem { Text = column };
            item.Click += (_, _) => RaiseContextAction(KanbanCardContextAction.MoveToColumn, targetColumn: column);
            MoveToSubMenu.Items.Add(item);
        }

        if (MoveToSubMenu.Items.Count == 0)
        {
            MoveToSubMenu.Items.Add(new MenuFlyoutItem { Text = "No columns", IsEnabled = false });
        }

        CopyToListSubMenu.Items.Clear();
        foreach (var list in CopyTargetLists)
        {
            var item = new MenuFlyoutItem { Text = list.Name };
            item.Click += (_, _) => RaiseContextAction(KanbanCardContextAction.CopyToList, targetList: list);
            CopyToListSubMenu.Items.Add(item);
        }

        if (CopyToListSubMenu.Items.Count == 0)
        {
            CopyToListSubMenu.Items.Add(new MenuFlyoutItem { Text = "No lists yet", IsEnabled = false });
        }
    }

    private void MoveTopMenuItem_Click(object sender, RoutedEventArgs e) =>
        RaiseContextAction(KanbanCardContextAction.MoveToTop);

    private void ArchiveMenuItem_Click(object sender, RoutedEventArgs e) =>
        RaiseContextAction(KanbanCardContextAction.Archive);

    private void RaiseContextAction(KanbanCardContextAction action, string? targetColumn = null, TaskListDto? targetList = null)
    {
        if (Card is { } card)
        {
            ContextActionRequested?.Invoke(this, new KanbanCardContextActionEventArgs(card, action, targetColumn, targetList, OwnerColumn?.Id));
        }
    }
}
