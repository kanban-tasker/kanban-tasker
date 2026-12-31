using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Lists;
using KanbanTasker.WinUI.Views.Dialogs;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Models;
using KanbanTasker.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;

namespace KanbanTasker.WinUI.Views;

public sealed partial class ListsView : Page
{
    private const double StackedPageBreakpoint = 760;
    private const double StackedControlsBreakpoint = 700;
    private const double NarrowFiltersBreakpoint = 520;

    private readonly ListsViewModel _viewModel;
    private readonly IListItemNavigationRequestStore _navigationRequestStore;
    private readonly INavigationService _navigationService;
    private readonly IWorkspaceTagCatalogChangedNotifier _tagCatalogChangedNotifier;
    private bool _isUpdatingAccentColor;
    private bool _isShowingPlanLimit;
    private bool _isTagCatalogSubscribed;

    public ListsViewModel ViewModel => _viewModel;

    public ListsView()
    {
        _viewModel = App.Current.ServiceHost.Services.GetRequiredService<ListsViewModel>();
        _navigationRequestStore = App.Current.ServiceHost.Services.GetRequiredService<IListItemNavigationRequestStore>();
        _navigationService = App.Current.ServiceHost.Services.GetRequiredService<INavigationService>();
        _tagCatalogChangedNotifier = App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogChangedNotifier>();
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += ListsView_Loaded;
        Unloaded += ListsView_Unloaded;
        SyncAccentPickerFromViewModel();
    }

    private async void ListsView_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ListCatalogWindowChanged -= ListCatalogWindowChanged;
        ViewModel.ListCatalogWindowChanged += ListCatalogWindowChanged;
        ViewModel.ListItemWindowChanged -= ListItemWindowChanged;
        ViewModel.ListItemWindowChanged += ListItemWindowChanged;
        SubscribeToTagCatalogChanges();
        if (ViewModel.LoadedCommand is IAsyncRelayCommand command)
        {
            await command.ExecuteAsync(null);
        }

        if (!IsLoaded) return;
        var request = _navigationRequestStore.Take();
        if (request != null)
        {
            var selected = await ViewModel.SelectListItemForOpenAsync(request.ListId, request.ItemId);
            if (selected != null && IsLoaded && selected.Item.Id == request.ItemId && selected.Item.ListId == request.ListId)
            {
                ViewModel.TryOpenItemEditor(selected);
            }
        }
    }

    private void ListsView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width);
    }

    private void ApplyResponsiveLayout(double availableWidth)
    {
        ApplyPageLayout(availableWidth);
        ApplyHeaderLayout(availableWidth < StackedControlsBreakpoint);
        ApplyFilterLayout(availableWidth);

        EditorSplitView.DisplayMode = availableWidth < StackedPageBreakpoint
            ? SplitViewDisplayMode.Overlay
            : SplitViewDisplayMode.Inline;
        EditorSplitView.OpenPaneLength = Math.Max(240, Math.Min(430, availableWidth - 24));
    }

    private void ApplyPageLayout(double availableWidth)
    {
        var isStacked = availableWidth < StackedPageBreakpoint;
        var inset = PageContentSpacing.GetHorizontalInset(availableWidth);
        var bottom = availableWidth < NarrowFiltersBreakpoint ? 12 : availableWidth < 1100 ? 16 : 20;
        PageLayoutGrid.Padding = new Thickness(inset, 8, inset, bottom);
        PageLayoutGrid.ColumnSpacing = isStacked ? 0 : 18;
        PageLayoutGrid.RowSpacing = isStacked ? 16 : 0;
        MasterPane.Padding = isStacked ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 18, 0);
        MasterPane.BorderThickness = isStacked ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);

        MasterColumn.Width = isStacked ? new GridLength(1, GridUnitType.Star) : new GridLength(318);
        DetailColumn.Width = isStacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        MasterRow.Height = isStacked ? new GridLength(230) : new GridLength(1, GridUnitType.Star);
        DetailRow.Height = isStacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

        Grid.SetRow(MasterPane, 0);
        Grid.SetColumn(MasterPane, 0);
        Grid.SetRow(DetailHost, isStacked ? 1 : 0);
        Grid.SetColumn(DetailHost, isStacked ? 0 : 1);
    }

    private void ApplyHeaderLayout(bool isStacked)
    {
        DetailHeaderActionsRow.Height = isStacked ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(DetailHeaderActions, isStacked ? 1 : 0);
        Grid.SetColumn(DetailHeaderActions, isStacked ? 0 : 2);
        Grid.SetColumnSpan(DetailHeaderActions, isStacked ? 3 : 1);
        DetailHeaderActions.HorizontalAlignment = isStacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        DetailHeaderActions.Margin = isStacked ? new Thickness(0, 10, 0, 0) : new Thickness(0);
    }

    private void ApplyFilterLayout(double availableWidth)
    {
        var isStacked = availableWidth < StackedControlsBreakpoint;
        var isNarrow = availableWidth < NarrowFiltersBreakpoint;

        FilterSecondaryRow.Height = isStacked ? GridLength.Auto : new GridLength(0);
        FilterTogglesRow.Height = isNarrow ? GridLength.Auto : new GridLength(0);
        FilterGrid.ColumnDefinitions[0].Width = isStacked
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(260);
        FilterGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);

        Grid.SetRow(ItemSearchBox, 0);
        Grid.SetColumn(ItemSearchBox, 0);
        Grid.SetColumnSpan(ItemSearchBox, isStacked ? 4 : 1);

        Grid.SetRow(VisibleItemCountText, isStacked ? 1 : 0);
        Grid.SetColumn(VisibleItemCountText, isStacked ? 0 : 1);
        Grid.SetColumnSpan(VisibleItemCountText, isStacked ? (isNarrow ? 4 : 2) : 1);

        Grid.SetRow(ShowCompletedCheckBox, isNarrow ? 2 : isStacked ? 1 : 0);
        Grid.SetColumn(ShowCompletedCheckBox, isNarrow ? 0 : 2);
        Grid.SetColumnSpan(ShowCompletedCheckBox, isNarrow ? 2 : 1);

        Grid.SetRow(GroupDueCheckBox, isNarrow ? 2 : isStacked ? 1 : 0);
        Grid.SetColumn(GroupDueCheckBox, isNarrow ? 2 : 3);
        Grid.SetColumnSpan(GroupDueCheckBox, isNarrow ? 2 : 1);
    }

    private void NewItemButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenNewItemEditor();
    }

    private async void ManageWorkspaceTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsEditorOpen)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Finish editing this item",
                Content = "Save or close the editor before opening workspace tag management so your draft is not lost.",
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
            return;
        }

        var workspace = App.Current.ServiceHost.Services
            .GetRequiredService<IWorkspaceSelectionService>()
            .SelectedWorkspace;
        if (workspace?.Id is not > 0)
        {
            return;
        }

        _navigationService.NavigateTo(
            NavigationPageKeys.WorkspaceTagsPage,
            new WorkspaceTagsNavigationRequest(
                workspace.Id,
                workspace.Name,
                NavigationPageKeys.ListsPage));
    }

    private async void EditItemTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentWorkspaceId is not > 0)
        {
            return;
        }

        var context = ViewModel.CaptureInteractionContext();
        var catalogService = App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogService>();
        var notifier = App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogChangedNotifier>();
        var dialog = new TaskTagPickerDialog(
            catalogService,
            notifier,
            ViewModel.CurrentWorkspaceId.Value,
            SplitTags(ViewModel.EditorItemTags))
        {
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (!ViewModel.IsInteractionCurrent(context)) return;
        if (dialog.DeletedNames.Count > 0)
            ViewModel.ApplyEditorItemTags(SplitTags(ViewModel.EditorItemTags).Except(dialog.DeletedNames, StringComparer.OrdinalIgnoreCase));
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.TryApplyEditorItemTags(context, dialog.SelectedTags);
        }
    }

    private void ListsView_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.ListCatalogWindowChanged -= ListCatalogWindowChanged;
        if (_catalogScroll is not null) _catalogScroll.ViewChanged -= CatalogScroll_ViewChanged;
        ViewModel.ListItemWindowChanged -= ListItemWindowChanged;
        _catalogScroll = null;
        ViewModel.Dispose();
        if (!_isTagCatalogSubscribed)
        {
            return;
        }

        _tagCatalogChangedNotifier.CatalogChanged -= TagCatalogChangedNotifier_CatalogChanged;
        _isTagCatalogSubscribed = false;
    }

    private async void CatalogList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TaskListSummaryDto list)
            await ViewModel.SelectCatalogListAsync(list.Id);
    }

    private ScrollViewer? _catalogScroll;
    private Helpers.DiscoveryViewportBookmark? _catalogBookmark;
    private Helpers.DiscoveryViewportBookmark? _itemBookmark;
    private readonly QueuedViewportRestore _catalogRestore = new();
    private readonly QueuedViewportRestore _itemRestore = new();

    private void CatalogList_Loaded(object sender, RoutedEventArgs e)
    {
        if (_catalogScroll is not null) _catalogScroll.ViewChanged -= CatalogScroll_ViewChanged;
        _catalogScroll = FindCatalogScrollViewer((DependencyObject)sender);
        if (_catalogScroll is not null) _catalogScroll.ViewChanged += CatalogScroll_ViewChanged;
        Helpers.IncrementalScroll.SetUserIntentObserver(CatalogList, _catalogRestore.ObserveUserIntent);
        Helpers.IncrementalScroll.SetUserIntentObserver(ItemsScroll, _itemRestore.ObserveUserIntent);
    }

    private static ScrollViewer? FindCatalogScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            if (FindCatalogScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
        }
        return null;
    }

    private void CatalogScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || _catalogRestore.IsQueued) return;

        _catalogBookmark = Helpers.DiscoveryListViewport.Capture<TaskListSummaryDto>(
            CatalogList.ItemsPanelRoot, scroll, item => item.Id);
        ViewModel.RememberVisibleList(_catalogBookmark?.Id);
    }

    private void ListCatalogWindowChanged(object? sender, EventArgs args)
    {
        var generation = ViewModel.ListCatalogViewportGeneration;
        bool OwnsWindow() => ViewModel.ListCatalogViewportGeneration == generation;
        if (_catalogBookmark is { } bookmark && ViewModel.VisibleListId == bookmark.Id
            && ViewModel.CatalogPages.Items.FirstOrDefault(item => item.Id == bookmark.Id) is { } expected)
        {
            _catalogRestore.TryQueue(callback => CatalogList.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
                Helpers.DiscoveryListViewport.RestoreNow(CatalogList, _catalogScroll, expected, bookmark.Top, OwnsWindow));
            return;
        }

        Helpers.DiscoveryListViewport.RestoreFirst(CatalogList, _catalogScroll, OwnsWindow);
    }

    private void ItemsScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || _itemRestore.IsQueued) return;

        _itemBookmark = Helpers.ListItemViewport.Capture(ItemGroupCards, scroll);
        ViewModel.RememberVisibleItem(_itemBookmark?.Id);
    }

    private void ListItemWindowChanged(object? sender, EventArgs args)
    {
        if (ViewModel.ItemPages.Items.Count == 0) return;
        var first = ViewModel.ItemPages.Items[0];
        var generation = ViewModel.ListItemViewportGeneration;
        bool OwnsWindow() => ViewModel.ListItemViewportGeneration == generation
            && ViewModel.ItemPages.Items.Count > 0 && ReferenceEquals(ViewModel.ItemPages.Items[0], first);
        if (ViewModel.ListItemViewportAnchorId is null)
        {
            // Manual server order is not the visual due-group order. Start means the visual top.
            ItemGroupCards.DispatcherQueue.TryEnqueueObserved(() =>
            {
                if (ItemGroupCards.IsLoaded && OwnsWindow())
                    ItemsScroll.ChangeView(null, 0, null, disableAnimation: true);
            });
            return;
        }
        var anchorId = ViewModel.ListItemViewportAnchorId;
        ListItemCard? card = null;
        foreach (var group in ViewModel.ItemGroups)
            foreach (var item in group.Items)
                if (item.Item.Id == anchorId) card = item;
        if (card is null) return;
        var top = _itemBookmark?.Id == anchorId ? _itemBookmark.Top : 0;
        _itemRestore.TryQueue(callback => ItemGroupCards.DispatcherQueue.TryEnqueueObserved(() => callback()), () =>
            Helpers.ListItemViewport.RestoreNow(ItemGroupCards, ItemsScroll, card, OwnsWindow, top));
    }

    private void SubscribeToTagCatalogChanges()
    {
        if (_isTagCatalogSubscribed)
        {
            return;
        }

        _tagCatalogChangedNotifier.CatalogChanged += TagCatalogChangedNotifier_CatalogChanged;
        _isTagCatalogSubscribed = true;
    }

    private async void TagCatalogChangedNotifier_CatalogChanged(object? sender, int workspaceId)
    {
        if (ViewModel.CurrentWorkspaceId == workspaceId)
        {
            await ViewModel.RefreshTagCatalogAsync();
        }
    }

    private static string[] SplitTags(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async void ListItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetListItem(sender, out var item) &&
            sender is CheckBox checkBox &&
            checkBox.IsChecked is bool isChecked)
        {
            try
            {
                await ViewModel.ToggleItemAsync(item, isChecked);
            }
            finally
            {
                // Refresh can recycle this control. Restore its current binding, never the pre-await item.
                if (TryGetListItem(checkBox, out var currentItem))
                {
                    checkBox.IsChecked = currentItem.IsCompleted;
                }
            }
        }
    }

    private async void MoveItemUp_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetListItem(sender, out var item))
        {
            await ViewModel.MoveItemAsync(item, -1);
        }
    }

    private async void MoveItemDown_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetListItem(sender, out var item))
        {
            await ViewModel.MoveItemAsync(item, 1);
        }
    }

    private async void ArchiveItem_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetListItem(sender, out var item))
        {
            var context = ViewModel.CaptureInteractionContext();
            var listId = item.ListId;
            var itemId = item.Id;
            if (await ConfirmArchiveAsync("Archive item?", "This removes the item from the active list."))
            {
                await ViewModel.ArchiveItemAsync(context, listId, itemId);
            }
        }
    }

    private async void ConvertItem_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetListItem(sender, out var item))
        {
            await ViewModel.ConvertItemToTaskAsync(item);
        }
    }

    private async void EditItem_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetListItem(sender, out var item))
        {
            return;
        }

        ViewModel.OpenItemEditor(item);
    }

    private static bool TryGetListItem(object sender, out TaskListItemDto item)
    {
        item = null!;
        if ((sender as FrameworkElement)?.DataContext is ListItemCard card)
        {
            item = card.Item;
            return true;
        }

        if ((sender as FrameworkElement)?.DataContext is TaskListItemDto contextItem)
        {
            item = contextItem;
            return true;
        }

        if (sender is FrameworkElement { Tag: TaskListItemDto taggedItem })
        {
            item = taggedItem;
            return true;
        }

        return false;
    }

    private async void ArchiveEditorButton_Click(object sender, RoutedEventArgs e)
    {
        var context = ViewModel.CaptureInteractionContext();
        var title = ViewModel.IsListEditor ? "Archive list?" : "Archive item?";
        var message = ViewModel.IsListEditor
            ? "This removes the list and its items from active lists."
            : "This removes the item from the active list.";
        if (ViewModel.ArchiveEditorCommand is IAsyncRelayCommand command &&
            command.CanExecute(null) &&
            await ConfirmArchiveAsync(title, message))
        {
            await ViewModel.ArchiveEditorAsync(context);
        }
    }

    private async Task<bool> ConfirmArchiveAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "Archive",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void NewItemTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter &&
            ViewModel.AddItemCommand is IAsyncRelayCommand command &&
            command.CanExecute(null))
        {
            e.Handled = true;
            await command.ExecuteAsync(null);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ListsViewModel.IsEditorOpen) or
            nameof(ListsViewModel.EditorMode) or
            nameof(ListsViewModel.EditorListColorHex))
        {
            SyncAccentPickerFromViewModel();
        }

        if (e.PropertyName == nameof(ListsViewModel.HasPendingPlanLimit) &&
            ViewModel.HasPendingPlanLimit &&
            !_isShowingPlanLimit)
        {
            _ = ShowPendingPlanLimitAsync();
        }
    }

    private async Task ShowPendingPlanLimitAsync()
    {
        if (ViewModel.TakePendingPlanLimit() is not { } limit)
        {
            return;
        }

        _isShowingPlanLimit = true;
        try
        {
            if (await PlanLimitDialog.ShowAsync(XamlRoot, limit.Title, limit.Message))
            {
                ViewModel.CloseEditor();
                _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage, AccountPlanSection.Plan);
            }
        }
        finally
        {
            _isShowingPlanLimit = false;
        }
    }

    private void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string colorHex })
        {
            SetListAccentColor(colorHex);
        }
    }

    private void ListAccentColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isUpdatingAccentColor)
        {
            return;
        }

        ViewModel.EditorListColorHex = ToHex(args.NewColor);
    }

    private void SetListAccentColor(string colorHex)
    {
        if (!TryParseHex(colorHex, out var color, out var normalized))
        {
            TryParseHex("#0C66E4", out color, out normalized);
        }

        _isUpdatingAccentColor = true;
        ViewModel.EditorListColorHex = normalized;
        ListAccentColorPicker.Color = color;
        _isUpdatingAccentColor = false;
    }

    private void SyncAccentPickerFromViewModel()
    {
        if (!ViewModel.IsListEditor || !ViewModel.IsEditorOpen)
        {
            return;
        }

        if (!TryParseHex(ViewModel.EditorListColorHex, out var color, out var normalized))
        {
            TryParseHex("#0C66E4", out color, out normalized);
        }

        _isUpdatingAccentColor = true;
        if (ViewModel.EditorListColorHex != normalized)
        {
            ViewModel.EditorListColorHex = normalized;
        }

        ListAccentColorPicker.Color = color;
        _isUpdatingAccentColor = false;
    }

    private static bool TryParseHex(string? value, out Color color, out string normalized)
    {
        normalized = string.Empty;
        color = Colors.Transparent;
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var hex = trimmed.TrimStart('#');
        if (hex.Length != 6 ||
            !byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        color = Color.FromArgb(255, r, g, b);
        normalized = $"#{hex.ToUpperInvariant()}";
        return true;
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
