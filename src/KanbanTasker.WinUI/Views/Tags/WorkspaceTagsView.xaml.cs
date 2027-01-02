using KanbanTasker.Presentation;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace KanbanTasker.WinUI.Views;

public sealed partial class WorkspaceTagsView : Page
{
    private const double CompactBreakpoint = 900;
    private const double NarrowBreakpoint = 480;
    private readonly INavigationService _navigationService;
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly IWorkspaceDataModeService _dataModeService;
    private readonly ILogger<WorkspaceTagsView> _logger;
    private CancellationTokenSource? _navigationLifetime;
    private bool _isSubscribed;
    private NavigationPageKeys _returnPage = NavigationPageKeys.WorkspacesPage;
    private bool _isCompact;
    private bool _showEditor;
    private bool _allowNavigation;
    private bool _isUpdatingColor;
    private int _saveConfirmationVersion;

    public WorkspaceTagsViewModel ViewModel { get; }

    public WorkspaceTagsView()
    {
        var services = App.Current.ServiceHost.Services;
        ViewModel = services.GetRequiredService<WorkspaceTagsViewModel>();
        _navigationService = services.GetRequiredService<INavigationService>();
        _workspaceSelectionService = services.GetRequiredService<IWorkspaceSelectionService>();
        _dataModeService = services.GetRequiredService<IWorkspaceDataModeService>();
        _logger = services.GetRequiredService<ILogger<WorkspaceTagsView>>();
        InitializeComponent();
        DataContext = ViewModel;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _allowNavigation = false;
        BeginNavigationLifetime();
        SubscribeToLifecycleChanges();
        var cancellationToken = NavigationToken;
        var request = e.Parameter as WorkspaceTagsNavigationRequest;
        _returnPage = IsSupportedReturnPage(request?.ReturnPage)
            ? request!.ReturnPage
            : NavigationPageKeys.WorkspacesPage;
        var workspace = _workspaceSelectionService.SelectedWorkspace;
        if (workspace?.Id is not > 0 ||
            workspace.ArchivedAt is not null ||
            (request != null && request.WorkspaceId != workspace.Id))
        {
            ReturnToWorkspaces();
            return;
        }

        try
        {
            await ViewModel.InitializeAsync(workspace.Id, workspace.Name, cancellationToken);
            ApplyResponsiveLayout(ActualWidth);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        if (!_allowNavigation && ViewModel.IsDirty)
        {
            e.Cancel = true;
            _ = ConfirmAndReplayNavigationAsync(e.NavigationMode, e.SourcePageType, e.Parameter);
            return;
        }

        EndNavigationLifetime();
        UnsubscribeFromLifecycleChanges();
        ViewModel.Suspend();
        base.OnNavigatingFrom(e);
    }

    private CancellationToken NavigationToken =>
        _navigationLifetime?.Token ?? new CancellationToken(canceled: true);

    private void BeginNavigationLifetime()
    {
        EndNavigationLifetime();
        _navigationLifetime = new CancellationTokenSource();
    }

    private void EndNavigationLifetime()
    {
        var lifetime = Interlocked.Exchange(ref _navigationLifetime, null);
        if (lifetime == null)
        {
            return;
        }

        lifetime.Cancel();
        lifetime.Dispose();
    }

    private void SubscribeToLifecycleChanges()
    {
        if (_isSubscribed)
        {
            return;
        }

        _workspaceSelectionService.SelectedWorkspaceChanged += WorkspaceSelectionService_SelectedWorkspaceChanged;
        _dataModeService.ModeChanged += DataModeService_ModeChanged;
        _isSubscribed = true;
    }

    private void UnsubscribeFromLifecycleChanges()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _workspaceSelectionService.SelectedWorkspaceChanged -= WorkspaceSelectionService_SelectedWorkspaceChanged;
        _dataModeService.ModeChanged -= DataModeService_ModeChanged;
        _isSubscribed = false;
    }

    private void WorkspaceTagsView_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyResponsiveLayout(e.NewSize.Width);

    private void ApplyResponsiveLayout(double width)
    {
        _isCompact = width < CompactBreakpoint;
        var inset = KanbanTasker.WinUI.Helpers.PageContentSpacing.GetHorizontalInset(width);
        var bottom = width < NarrowBreakpoint ? 12 : width < 1000 ? 16 : 24;
        PageRoot.Padding = new Thickness(inset, 8, inset, bottom);
        PageTitle.FontSize = width < NarrowBreakpoint ? 22 : 26;

        ContentGrid.ColumnSpacing = _isCompact ? 0 : 16;
        CatalogColumn.Width = _isCompact ? new GridLength(1, GridUnitType.Star) : new GridLength(320);
        EditorColumn.Width = _isCompact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        CatalogRow.Height = new GridLength(1, GridUnitType.Star);
        EditorRow.Height = new GridLength(0);
        Grid.SetRow(CatalogPane, 0);
        Grid.SetColumn(CatalogPane, 0);
        Grid.SetRow(EditorPane, _isCompact ? 1 : 0);
        Grid.SetColumn(EditorPane, _isCompact ? 0 : 1);
        BackToTagsButton.Visibility = _isCompact ? Visibility.Visible : Visibility.Collapsed;
        EditorPane.Padding = width < NarrowBreakpoint ? new Thickness(12) : new Thickness(20);
        var isNarrow = width < NarrowBreakpoint;
        HeaderGrid.RowSpacing = isNarrow ? 10 : 0;
        HeaderActionRow.Height = isNarrow ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(NewTagButton, isNarrow ? 1 : 0);
        Grid.SetColumn(NewTagButton, isNarrow ? 0 : 2);
        Grid.SetColumnSpan(NewTagButton, isNarrow ? 3 : 1);
        NewTagButton.HorizontalAlignment = isNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        DeleteActionRow.Height = isNarrow ? GridLength.Auto : new GridLength(0);
        EditorActions.RowSpacing = isNarrow ? 10 : 0;
        Grid.SetRow(DeleteTagButton, isNarrow ? 1 : 0);
        Grid.SetColumn(DeleteTagButton, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(DeleteTagButton, isNarrow ? 2 : 1);
        UpdateCompactPane();
    }

    private void UpdateCompactPane()
    {
        if (!_isCompact)
        {
            CatalogPane.Visibility = Visibility.Visible;
            EditorPane.Visibility = Visibility.Visible;
            NewTagButton.Visibility = Visibility.Visible;
            return;
        }

        CatalogRow.Height = _showEditor ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        EditorRow.Height = _showEditor ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        CatalogPane.Visibility = _showEditor ? Visibility.Collapsed : Visibility.Visible;
        EditorPane.Visibility = _showEditor ? Visibility.Visible : Visibility.Collapsed;
        NewTagButton.Visibility = _showEditor ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void WorkspaceTagsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not TaskTagDto tag || !await ConfirmDiscardIfNeededAsync())
        {
            return;
        }

        ViewModel.Select(tag);
        WorkspaceTagsList.SelectedItem = tag;
        SyncPickerFromDraft();
        _showEditor = true;
        UpdateCompactPane();
        ResetEditorScrollPosition();
    }

    private async void NewTagButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardIfNeededAsync())
        {
            return;
        }

        WorkspaceTagsList.SelectedItem = null;
        ViewModel.StartNew();
        SyncPickerFromDraft();
        _showEditor = true;
        UpdateCompactPane();
        ResetEditorScrollPosition();
    }

    private async void BackToTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardIfNeededAsync())
        {
            return;
        }

        _showEditor = false;
        UpdateCompactPane();
    }

    private async void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardIfNeededAsync())
        {
            return;
        }

        _allowNavigation = true;
        NavigateBackOrFallback();
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        var cancellationToken = NavigationToken;
        try
        {
            await ViewModel.LoadAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var cancellationToken = NavigationToken;
        var editor = ViewModel.EditorGeneration;
        var search = ViewModel.SearchText;
        try
        {
            var outcome = await ViewModel.SaveAsync(cancellationToken);
            if (outcome == WorkspaceTagSaveOutcome.Failed || cancellationToken.IsCancellationRequested
                || editor != ViewModel.EditorGeneration || search != ViewModel.SearchText)
            {
                return;
            }

            if (outcome == WorkspaceTagSaveOutcome.Created)
            {
                ViewModel.SearchText = string.Empty;
                WorkspaceTagsList.SelectedItem = ViewModel.SelectedTag;
                _ = UiTask.ObserveAsync(ShowSaveConfirmationAsync("Tag created."));

                if (_isCompact)
                {
                    _showEditor = false;
                    UpdateCompactPane();
                    DispatcherQueue.TryEnqueueObserved(
                        () =>
                        {
                            if (!cancellationToken.IsCancellationRequested && editor == ViewModel.EditorGeneration)
                                WorkspaceTagsList.ScrollIntoView(ViewModel.SelectedTag);
                        });
                }
                else
                {
                    WorkspaceTagsList.ScrollIntoView(ViewModel.SelectedTag);
                }

                return;
            }

            WorkspaceTagsList.SelectedItem = ViewModel.SelectedTag;
            _ = UiTask.ObserveAsync(ShowSaveConfirmationAsync("Changes saved."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ShowSaveConfirmationAsync(string message)
    {
        var version = ++_saveConfirmationVersion;
        var cancellationToken = NavigationToken;
        SaveConfirmationInfoBar.Message = message;
        SaveConfirmationInfoBar.IsOpen = true;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            if (version == _saveConfirmationVersion)
            {
                SaveConfirmationInfoBar.IsOpen = false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedTag is not { } tag)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete “{tag.Name}”?",
            Content = "The reusable tag will be deleted and removed from all tasks and list items in this workspace. This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        var cancellationToken = NavigationToken;
        var editor = ViewModel.EditorGeneration;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                !cancellationToken.IsCancellationRequested && editor == ViewModel.EditorGeneration
                && ViewModel.SelectedTag?.Id == tag.Id && await ViewModel.DeleteAsync(cancellationToken)
                && !cancellationToken.IsCancellationRequested && editor == ViewModel.EditorGeneration)
            {
                WorkspaceTagsList.SelectedItem = null;
                _showEditor = false;
                UpdateCompactPane();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string color })
        {
            ViewModel.DraftColorHex = color;
            SyncPickerFromDraft();
        }
    }

    private void TagColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isUpdatingColor)
        {
            return;
        }

        ViewModel.DraftColorHex = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
        UpdateQuickColorSelection(ViewModel.DraftColorHex);
    }

    private void HexColorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            UpdateQuickColorSelection(textBox.Text);
        }
    }

    private void SyncPickerFromDraft()
    {
        if (!TryParseColor(ViewModel.DraftColorHex, out var color))
        {
            return;
        }

        _isUpdatingColor = true;
        TagColorPicker.Color = color;
        _isUpdatingColor = false;
        UpdateQuickColorSelection(ViewModel.DraftColorHex);
    }

    private void UpdateQuickColorSelection(string? color)
    {
        Ellipse[] swatchRings =
        [
            BlueSwatchRing,
            GreenSwatchRing,
            OrangeSwatchRing,
            RedSwatchRing,
            PurpleSwatchRing,
            CyanSwatchRing,
            SlateSwatchRing
        ];

        foreach (var ring in swatchRings)
        {
            ring.StrokeThickness = string.Equals(
                ring.Tag as string,
                color?.Trim(),
                StringComparison.OrdinalIgnoreCase)
                ? 2
                : 0;
        }
    }

    private void ResetEditorScrollPosition()
    {
        EditorScrollViewer.ChangeView(null, 0, null, true);
        DispatcherQueue.TryEnqueueObserved(
            () => EditorScrollViewer.ChangeView(null, 0, null, true));
    }

    private async Task<bool> ConfirmDiscardIfNeededAsync()
    {
        if (!ViewModel.IsDirty)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Discard tag changes?",
            Content = "Your unsaved tag changes will be lost.",
            PrimaryButtonText = "Discard",
            CloseButtonText = "Keep editing",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }

        ViewModel.DiscardChanges();
        return true;
    }

    private async Task ConfirmAndReplayNavigationAsync(
        NavigationMode mode,
        Type sourcePageType,
        object parameter)
    {
        if (!await ConfirmDiscardIfNeededAsync())
        {
            return;
        }

        _allowNavigation = true;
        if (mode == NavigationMode.Back)
        {
            NavigateBackOrFallback();
        }
        else
        {
            Frame.Navigate(sourcePageType, parameter);
        }
    }

    private void WorkspaceSelectionService_SelectedWorkspaceChanged(object? sender, EventArgs e)
    {
        var selectedWorkspace = _workspaceSelectionService.SelectedWorkspace;
        if (selectedWorkspace?.Id != ViewModel.WorkspaceId ||
            selectedWorkspace.ArchivedAt is not null)
        {
            ReturnToWorkspaces();
        }
    }

    private void DataModeService_ModeChanged(object? sender, EventArgs e) => ReturnToWorkspaces();

    private void ReturnToWorkspaces()
    {
        _allowNavigation = true;
        _navigationService.NavigateTo(NavigationPageKeys.WorkspacesPage);
    }

    private void NavigateBackOrFallback()
    {
        if (Frame.CanGoBack)
        {
            try
            {
                Frame.GoBack();
                return;
            }
            catch (COMException)
            {
                _logger.LogWarning("WinUI frame back navigation failed for Workspace tags; using the contextual return page.");
            }
        }

        _navigationService.NavigateTo(_returnPage);
    }

    private static bool IsSupportedReturnPage(NavigationPageKeys? pageKey) =>
        pageKey is NavigationPageKeys.BoardsPage or
            NavigationPageKeys.ListsPage or
            NavigationPageKeys.WorkspacesPage;

    private static bool TryParseColor(string? value, out Color color)
    {
        color = Microsoft.UI.Colors.DodgerBlue;
        var text = value?.Trim().TrimStart('#');
        if (text?.Length != 6 || !uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return false;
        }

        color = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
}
