using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.Helpers;
using KanbanTasker.WinUI.Controls.KanbanBoard.Events;
using KanbanTasker.WinUI.Views.Dialogs;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Shared.Base;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.UI.Dispatching;
using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace KanbanTasker.WinUI.Views;

public sealed partial class BoardView : Page
{
    private const double CardFilterStatusTextHideWidth = 1120;
    private const double CardFilterStatusTextShowWidth = 1180;
    private Border? _loadingOverlay;
    private ProgressRing? _loadingRing;
    private TextBlock? _loadingTitle;
    private TextBlock? _loadingText;
    private Button? _loadingRetry;
    private bool _isBoardRetryPending;
    private bool _isColumnEditorOpen;
    private DispatcherQueueTimer? _boardCooldownTimer;
    private BoardViewModel? _boardCooldownTimerOwner;
    private long _boardCooldownTimerVersion;
    private DateTimeOffset? _boardCooldownTimerDeadline;
    private int _loadVersion;
    private CancellationTokenSource? _boardLoadCts;
    private bool _deferCustomBoardSourceAttach;
    private int _copyTargetListsLoadVersion;
    private readonly BoardViewShellState _shell = new();
    private readonly BoardOptions _boardOptions;
    private BoardColumnSubscriptions? _columnSubscriptions;

    public BoardViewModel ViewModel { get; set; } = null!;

    public BoardView()
    {
        _boardOptions = App.Current.ServiceHost.Services.GetService<IOptions<BoardOptions>>()?.Value ?? new BoardOptions();
        InitializeComponent();
        EnsureUiSynchronizationContext();
        DataContext = _shell;
        ConfigureCustomBoardSurface();
        AddLoadingOverlay();
        Loaded += BoardView_Loaded;
        Unloaded += BoardView_Unloaded;
    }

    public async Task LoadBoardAsync(BoardViewModel selectedBoard, CancellationToken cancellationToken = default)
    {
        selectedBoard.AttachUiContext(EnsureUiSynchronizationContext());

        var timer = Stopwatch.StartNew();
        var loadVersion = Interlocked.Increment(ref _loadVersion);
        var previousLoad = Interlocked.Exchange(ref _boardLoadCts, new CancellationTokenSource());
        previousLoad?.Cancel();
        var loadCts = _boardLoadCts!;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(loadCts.Token, cancellationToken);
        var loadToken = linkedCts.Token;

        try
        {
            _deferCustomBoardSourceAttach = true;
            ViewModel?.CancelPendingCardQuery();
            await Task.Yield();
            VerifyBoardLoadVersion(loadVersion, loadToken);

            var sourceDetachTimer = Stopwatch.StartNew();
            customKanbanBoard.ColumnsSource = null;
            sourceDetachTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Detached custom board source for '{selectedBoard.Board.Name}' in {sourceDetachTimer.ElapsedMilliseconds} ms.");

            var shellTimer = Stopwatch.StartNew();
            selectedBoard.PrepareCustomBoardColumnShells();
            shellTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Prepared shell columns for '{selectedBoard.Board.Name}' in {shellTimer.ElapsedMilliseconds} ms.");

            await Task.Yield();
            VerifyBoardLoadVersion(loadVersion, loadToken);

            if (!ReferenceEquals(ViewModel, selectedBoard))
            {
                var attachStateTimer = Stopwatch.StartNew();
                UnsubscribeFromViewModel();
                ViewModel = selectedBoard;
                _shell.Attach(ViewModel);
                // This notice belongs to the board view model, not the lightweight header shell.
                TaskNavigationNotice.DataContext = ViewModel;
                RefreshCompiledBindings();
                UpdateTaskEditorDataContext();
                UpdateLoadingOverlay();
                attachStateTimer.Stop();
                Debug.WriteLine($"[BoardPerf:Custom] Attached board state for '{selectedBoard.Board.Name}' in {attachStateTimer.ElapsedMilliseconds} ms.");
            }
            else
            {
                _shell.Attach(ViewModel);
                RefreshCompiledBindings();
                UpdateTaskEditorDataContext();
            }
            SubscribeToViewModel();

            var propertyAttachTimer = Stopwatch.StartNew();
            UpdateCustomBoardProperties();
            propertyAttachTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Attached board properties for '{selectedBoard.Board.Name}' in {propertyAttachTimer.ElapsedMilliseconds} ms.");

            await Task.Yield();
            VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);
            var initializeTimer = Stopwatch.StartNew();
            await selectedBoard.InitializeAsync(true, loadToken);
            initializeTimer.Stop();
            VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);

            var rebuildTimer = Stopwatch.StartNew();
            UpdateCustomBoardMenus();
            _deferCustomBoardSourceAttach = false;
            var sourceAttachTimer = Stopwatch.StartNew();
            AttachCustomBoardColumnsSource();
            sourceAttachTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Attached custom board source for '{selectedBoard.Board.Name}' in {sourceAttachTimer.ElapsedMilliseconds} ms.");

            var readyTimer = Stopwatch.StartNew();
            await customKanbanBoard.WaitForReadyToRevealAsync(loadToken);
            readyTimer.Stop();
            VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);
            Debug.WriteLine($"[BoardPerf:Custom] Custom board visuals ready for '{selectedBoard.Board.Name}' in {readyTimer.ElapsedMilliseconds} ms.");

            await selectedBoard.OpenPendingTaskAfterLoadAsync();
            VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);
            SynchronizeTaskEditorPane();

            rebuildTimer.Stop();
            timer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Board '{selectedBoard.Board.Name}' load complete in {timer.ElapsedMilliseconds} ms. Initialize={initializeTimer.ElapsedMilliseconds} ms, RebuildColumns={rebuildTimer.ElapsedMilliseconds} ms.");
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _boardLoadCts, null, loadCts), loadCts))
            {
                _deferCustomBoardSourceAttach = false;
            }
            loadCts.Dispose();
        }
    }

    private void VerifyBoardLoadVersion(int loadVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (loadVersion != Volatile.Read(ref _loadVersion))
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private void VerifyBoardLoadOwner(BoardViewModel selectedBoard, int loadVersion, CancellationToken cancellationToken)
    {
        VerifyBoardLoadVersion(loadVersion, cancellationToken);
        if (!ReferenceEquals(ViewModel, selectedBoard))
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    public void CancelPendingBoardLoad()
    {
        Interlocked.Increment(ref _loadVersion);
        _boardLoadCts?.Cancel();
        ViewModel?.CancelPendingCardQuery();
    }

    private void TaskNavigationNotice_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel?.DismissTaskNavigationNotice();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is BoardViewModel selectedBoard)
        {
            _ = ObserveBoardLoadAsync(LoadBoardAsync(selectedBoard));
        }
    }

    private static async Task ObserveBoardLoadAsync(Task loadTask)
    {
        try
        {
            await loadTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[BoardPerf:Custom] Unobserved board load failure: {ex}");
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Interlocked.Increment(ref _loadVersion);
        _boardLoadCts?.Cancel();
        ViewModel?.CancelPendingCardQuery();
        UnsubscribeFromViewModel();
        _shell.Attach(null);
        customKanbanBoard.ColumnsSource = null;
        base.OnNavigatedFrom(e);
    }

    private void ConfigureCustomBoardSurface()
    {
        customKanbanBoard.MinColumnWidth = _boardOptions.MinColumnWidth;
        customKanbanBoard.MaxColumnWidth = _boardOptions.MaxColumnWidth;
        customKanbanBoard.DefaultColumnWidth = _boardOptions.DefaultColumnWidth;
        AttachBoardInteractionHandlers();

        customKanbanBoard.Visibility = Visibility.Visible;
    }

    private void AttachBoardInteractionHandlers()
    {
        DetachBoardInteractionHandlers();
        customKanbanBoard.CardInvoked += CustomKanbanBoard_CardInvoked;
        customKanbanBoard.CardMoved += CustomKanbanBoard_CardMoved;
        customKanbanBoard.StepToggled += CustomKanbanBoard_StepToggled;
        customKanbanBoard.CardContextActionRequested += CustomKanbanBoard_CardContextActionRequested;
        customKanbanBoard.AddTaskRequested += CustomKanbanBoard_AddTaskRequested;
        customKanbanBoard.EditColumnRequested += CustomKanbanBoard_EditColumnRequested;
    }

    private void DetachBoardInteractionHandlers()
    {
        customKanbanBoard.CardInvoked -= CustomKanbanBoard_CardInvoked;
        customKanbanBoard.CardMoved -= CustomKanbanBoard_CardMoved;
        customKanbanBoard.StepToggled -= CustomKanbanBoard_StepToggled;
        customKanbanBoard.CardContextActionRequested -= CustomKanbanBoard_CardContextActionRequested;
        customKanbanBoard.AddTaskRequested -= CustomKanbanBoard_AddTaskRequested;
        customKanbanBoard.EditColumnRequested -= CustomKanbanBoard_EditColumnRequested;
    }

    private async void CustomKanbanBoard_CardInvoked(object? sender, KanbanCardInvokedEventArgs e)
    {
        await ViewModel.EditTaskFromCardAsync(e.Card);
    }

    private async void CustomKanbanBoard_AddTaskRequested(object? sender, KanbanAddTaskRequestedEventArgs e)
    {
        if (e.CreateColumn) { await ViewModel.CreatePagedColumnAsync(); return; }
        ViewModel.NewTask(e.ColumnName);
    }

    private async void CustomKanbanBoard_EditColumnRequested(object? sender, KanbanEditColumnRequestedEventArgs e)
    {
        await ShowColumnEditorAsync(e.ColumnId, e.ColumnName);
    }

    private async void CustomKanbanBoard_CardMoved(object? sender, KanbanCardMovedEventArgs e)
    {
        var model = ViewModel;
        var columns = customKanbanBoard.ColumnsSource;
        var ownership = model.CardMoveOwnershipGeneration;
        if (!await model.PersistCustomCardMoveAsync(e.Request)
            && ReferenceEquals(model, ViewModel) && model.CardMoveOwnershipGeneration == ownership
            && ReferenceEquals(columns, customKanbanBoard.ColumnsSource) && !model.HasPendingCardMove(e.Request.TaskId))
        {
            customKanbanBoard.RollbackMove(e.Request);
            model.SynchronizeCustomBoardOrderFromBoardColumns();
        }
    }

    private async void CustomKanbanBoard_StepToggled(object? sender, KanbanStepToggledEventArgs e)
    {
        await ViewModel.SetStepCompleteFromBoardAsync(e.Card, e.Step, e.Request.IsComplete);
    }

    private async void CustomKanbanBoard_CardContextActionRequested(object? sender, KanbanCardContextActionEventArgs e)
    {
        if (!int.TryParse(e.Card.Id, out var taskId))
        {
            return;
        }

        switch (e.Action)
        {
            case KanbanCardContextAction.MoveToTop:
                ViewModel.MoveTaskToTop(taskId, e.SourceColumnId);
                break;
            case KanbanCardContextAction.MoveToColumn:
                if (ViewModel.UsesTaskPages) await ChooseDestinationAsync(taskId, false);
                else if (!string.IsNullOrWhiteSpace(e.TargetColumn)) ViewModel.MoveTaskToColumn(taskId, e.TargetColumn);
                break;
            case KanbanCardContextAction.CopyToList:
                if (ViewModel.UsesTaskPages) await ChooseDestinationAsync(taskId, true);
                else if (e.TargetList != null) await ViewModel.CopyTaskToListAsync(taskId, e.TargetList.Id);
                break;
            case KanbanCardContextAction.Archive:
                ViewModel.ArchiveTask(taskId);
                break;
        }
    }

    private async Task ChooseDestinationAsync(int taskId, bool lists)
    {
        var viewModel = ViewModel;
        using var picker = viewModel.OpenDestinationPicker(lists);
        if (picker is null) return;
        if (lists && viewModel.CopyResultUnknown)
        {
            var confirmation = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Check the previous copy first",
                Content = "The previous copy may have completed. Inspect the destination list before allowing another copy.",
                PrimaryButtonText = "I checked the result", CloseButtonText = "Keep blocked"
            };
            if (await confirmation.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(ViewModel, viewModel))
                viewModel.AcknowledgeCopyResult(picker);
            return;
        }
        var dialog = new BoardDestinationDialog(picker, lists) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Selection is { } selection
            && ReferenceEquals(ViewModel, viewModel))
            await viewModel.ApplyDestinationAsync(picker, selection, taskId, lists);
    }

    private async void AddColumnMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isAddingColumn) return;
        var owner = ViewModel;
        if (!owner.UsesTaskPages)
        {
            owner.AddColumn();
            return;
        }

        _isAddingColumn = true;
        try
        {
            var saved = await owner.CreatePagedColumnAsync();
            if (saved || !ReferenceEquals(owner, ViewModel) || !IsLoaded) return;

            await new ContentDialog
            {
                Title = "Column could not be added",
                Content = "Check the board before trying again. If the new column is not there, refresh the board and retry.",
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            }.ShowAsync();
        }
        finally
        {
            _isAddingColumn = false;
        }
    }

    private async void EditBoardDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BoardEditorDialog(XamlRoot, ViewModel.Board.Name, ViewModel.Board.Notes);

        await dialog.ShowForSaveAsync(ViewModel.SaveBoardDetailsAsync);
    }

    private async void ManageColumnsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.UsesTaskPages) { await ShowColumnDialogSafelyAsync(ShowPagedColumnOrderAsync); return; }
        var list = new ListView
        {
            ItemsSource = ViewModel.Columns,
            DisplayMemberPath = nameof(PresentationColumn.ColumnName),
            SelectionMode = ListViewSelectionMode.Single,
            MinHeight = 260
        };

        var moveUp = new Button { Content = "Move up" };
        var moveDown = new Button { Content = "Move down" };
        moveUp.Click += (_, _) => MoveSelectedColumn(list, -1);
        moveDown.Click += (_, _) => MoveSelectedColumn(list, 1);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(list);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { moveUp, moveDown } });

        var dialog = new ContentDialog
        {
            Title = "Manage columns",
            Content = panel,
            PrimaryButtonText = "Save order",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.PersistColumnOrder();
        }
    }

    private void MoveSelectedColumn(ListView list, int delta)
    {
        if (list.SelectedItem is not PresentationColumn selected)
        {
            return;
        }

        var oldIndex = ViewModel.Columns.IndexOf(selected);
        var newIndex = Math.Clamp(oldIndex + delta, 0, ViewModel.Columns.Count - 1);
        if (oldIndex == newIndex)
        {
            return;
        }

        ViewModel.Columns.Move(oldIndex, newIndex);
        list.SelectedItem = selected;
    }

    private async void RenameColumnMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await ShowColumnEditorAsync();
    }

    private async Task ShowColumnEditorAsync(int? columnId = null, string? columnName = null)
    {
        if (_isColumnEditorOpen || !IsLoaded)
        {
            return;
        }

        _isColumnEditorOpen = true;

        try
        {
            if (ViewModel.UsesTaskPages)
            {
                await ShowColumnDialogSafelyAsync(() => ShowPagedColumnEditAsync(delete: false, columnId: columnId));
            }
            else
            {
                await ShowLocalColumnEditAsync(columnId, columnName);
            }
        }
        finally
        {
            _isColumnEditorOpen = false;
        }
    }

    private async Task ShowLocalColumnEditAsync(int? columnId, string? columnName)
    {
        var owner = ViewModel;
        var columnPicker = CreateColumnPicker();
        if (columnPicker == null)
        {
            return;
        }

        if (columnId is not null)
        {
            var target = owner.Columns.FirstOrDefault(column => column.Id == columnId);
            if (target is null || !target.ColumnName.Equals(columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            columnPicker.SelectedItem = target.ColumnName;
        }

        var textBox = new TextBox
        {
            Header = "Column name",
            Text = columnPicker.SelectedItem?.ToString() ?? string.Empty,
            SelectionStart = 0,
            SelectionLength = columnPicker.SelectedItem?.ToString()?.Length ?? 0
        };

        var maxBox = new NumberBox
        {
            Header = "Maximum tasks",
            Minimum = 1,
            Maximum = 1000,
            SmallChange = 1,
            LargeChange = 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var unlimitedToggle = new ToggleSwitch
        {
            Header = "Task limit",
            OnContent = "No max",
            OffContent = "Limit column"
        };

        void LoadColumnDetails()
        {
            var selectedName = columnPicker.SelectedItem?.ToString() ?? string.Empty;
            var column = owner.Columns.FirstOrDefault(item =>
                item.ColumnName.Equals(selectedName, StringComparison.OrdinalIgnoreCase));
            if (column == null)
            {
                return;
            }

            textBox.Text = column.ColumnName;
            textBox.SelectionStart = 0;
            textBox.SelectionLength = column.ColumnName.Length;
            unlimitedToggle.IsOn = column.MaxTaskLimit <= 0;
            maxBox.Value = column.MaxTaskLimit <= 0 ? 10 : column.MaxTaskLimit;
            maxBox.IsEnabled = !unlimitedToggle.IsOn;
        }

        unlimitedToggle.Toggled += (_, _) => maxBox.IsEnabled = !unlimitedToggle.IsOn;
        columnPicker.SelectionChanged += (_, _) => LoadColumnDetails();
        LoadColumnDetails();

        var content = new StackPanel
        {
            Spacing = 12
        };
        content.Children.Add(columnPicker);
        content.Children.Add(textBox);
        content.Children.Add(unlimitedToggle);
        content.Children.Add(maxBox);

        var dialog = new ContentDialog
        {
            Title = "Edit column",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && ReferenceEquals(owner, ViewModel) && IsLoaded)
        {
            var maxTaskLimit = unlimitedToggle.IsOn
                ? 0
                : Math.Max(1, double.IsNaN(maxBox.Value) ? 10 : (int)Math.Round(maxBox.Value));
            owner.UpdateColumnDetails(columnPicker.SelectedItem?.ToString() ?? string.Empty, textBox.Text, maxTaskLimit);
        }
    }

    private async void DeleteColumnMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.UsesTaskPages) { await ShowColumnDialogSafelyAsync(() => ShowPagedColumnEditAsync(delete: true)); return; }
        var columnPicker = CreateColumnPicker();
        if (columnPicker == null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete column?",
            Content = columnPicker,
            PrimaryButtonText = "Delete column and tasks",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.DeleteColumnByName(columnPicker.SelectedItem?.ToString() ?? string.Empty);
        }
    }

    private ComboBox? CreateColumnPicker()
    {
        if (ViewModel.ColumnNames.Count == 0)
        {
            return null;
        }

        return new ComboBox
        {
            Header = "Column",
            ItemsSource = ViewModel.ColumnNames,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }

    private void BoardView_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        AttachBoardInteractionHandlers();
    }

    private void BoardView_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        Interlocked.Increment(ref _loadVersion);
        _boardLoadCts?.Cancel();
        ViewModel?.CancelPendingCardQuery();
        DetachBoardInteractionHandlers();
        UnsubscribeFromViewModel();
        _shell.Attach(null);
        customKanbanBoard.ColumnsSource = null;
    }

    private async void AddStepButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.AddStepAsync();
    }

    private void RemoveTagButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: KanbanTagChip tag })
            ViewModel.RemoveTaskTag(tag.Name);
    }

    private async void DeleteStepButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TaskStepDto step })
            await ViewModel.DeleteStepAsync(step);
    }

    private async void EditTagsButton_Click(object sender, RoutedEventArgs e)
    {
        var workspaceId = ViewModel.Board.WorkspaceId;
        if (workspaceId is not > 0)
        {
            return;
        }

        var editor = ViewModel.CurrentTask;
        var dialog = new TaskTagPickerDialog(
            App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogService>(),
            App.Current.ServiceHost.Services.GetRequiredService<IWorkspaceTagCatalogChangedNotifier>(),
            workspaceId.Value,
            ViewModel.CurrentTask.Tags)
        {
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (!ReferenceEquals(editor, ViewModel.CurrentTask) || ViewModel.Board.WorkspaceId != workspaceId) return;
        foreach (var name in dialog.DeletedNames) ViewModel.ForgetDeletedWorkspaceTag(name);
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.ApplyTags(dialog.SelectedNames, dialog.SelectedTags);
        }
    }

    private async void ManageWorkspaceTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsPaneOpen)
        {
            await ShowFinishEditingBeforeTagsAsync();
            return;
        }

        var workspace = App.Current.ServiceHost.Services
            .GetRequiredService<IWorkspaceSelectionService>()
            .SelectedWorkspace;
        if (workspace?.Id is not > 0)
        {
            return;
        }

        App.Current.ServiceHost.Services
            .GetRequiredService<INavigationService>()
            .NavigateTo(
                Shared.Enums.NavigationPageKeys.WorkspaceTagsPage,
                new WorkspaceTagsNavigationRequest(
                    workspace.Id,
                    workspace.Name,
                    Shared.Enums.NavigationPageKeys.BoardsPage));
    }

    private async Task ShowFinishEditingBeforeTagsAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Finish editing this task",
            Content = "Save or close the task editor before opening workspace tag management so your draft is not lost.",
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close
        };
        await dialog.ShowAsync();
    }

    private async void StepCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: TaskStepDto step })
        {
            await ViewModel.ToggleStepAsync(step);
        }
    }

    private void SaveNoteButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SaveNote();
    }

    private async void PostActivityButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.PostOrUpdateActivityAsync();
    }

    private void CancelEditActivityButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CancelEditActivity();
    }

    private void EditActivityButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TaskActivityEntryDto entry })
        {
            ViewModel.BeginEditActivity(entry);
        }
    }

    private async void DeleteActivityButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TaskActivityEntryDto entry })
        {
            await ViewModel.DeleteActivityAsync(entry);
        }
    }

    private async void AddAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        foreach (var file in files)
        {
            ViewModel.AddAttachmentFromFile(file.Path);
        }
    }

    private void OpenAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetAttachment(sender, out var attachment))
        {
            ViewModel.OpenAttachment(attachment);
        }
    }

    private void RevealAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetAttachment(sender, out var attachment))
        {
            ViewModel.RevealAttachment(attachment);
        }
    }

    private void CancelAttachmentUploadButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetUpload(sender, out var upload))
        {
            ViewModel.CancelAttachmentUpload(upload);
        }
    }

    private void RetryAttachmentUploadButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetUpload(sender, out var upload))
        {
            ViewModel.RetryAttachmentUpload(upload);
        }
    }

    private void RemoveAttachmentUploadButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetUpload(sender, out var upload))
        {
            ViewModel.RemoveAttachmentUpload(upload);
        }
    }

    private async void RemoveAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetAttachment(sender, out var attachment))
        {
            var fileName = string.IsNullOrWhiteSpace(attachment.FileName)
                ? "this attachment"
                : attachment.FileName;
            var dialog = new ContentDialog
            {
                Title = "Delete attachment?",
                Content = $"This removes \"{fileName}\" from this task.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            await ViewModel.RemoveAttachmentAsync(attachment);
        }
    }

    private static bool TryGetAttachment(object sender, out TaskAttachmentDto attachment)
    {
        attachment = null!;
        var dataContext = (sender as FrameworkElement)?.DataContext;
        if (dataContext is TaskAttachmentDto directAttachment)
        {
            attachment = directAttachment;
            return true;
        }

        if (dataContext is AttachmentListItemViewModel { Attachment: { } rowAttachment })
        {
            attachment = rowAttachment;
            return true;
        }

        return false;
    }

    private static bool TryGetUpload(object sender, out AttachmentUploadItemViewModel upload)
    {
        upload = null!;
        var dataContext = (sender as FrameworkElement)?.DataContext;
        if (dataContext is AttachmentUploadItemViewModel directUpload)
        {
            upload = directUpload;
            return true;
        }

        if (dataContext is AttachmentListItemViewModel { Upload: { } rowUpload })
        {
            upload = rowUpload;
            return true;
        }

        return false;
    }

    private void SubscribeToViewModel()
    {
        UnsubscribeFromViewModel();
        ViewModel.AttachmentWindowChanged += AttachmentWindowChanged;
        ViewModel.StepWindowChanged += StepWindowChanged;
        ViewModel.NoteWindowChanged += NoteWindowChanged;
        ViewModel.ActivityWindowChanged += ActivityWindowChanged;
        ViewModel.BoardTaskPages.TaskReadFailed += BoardTaskReadFailed;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        _columnSubscriptions = new BoardColumnSubscriptions(
            ViewModel.Columns, Columns_CollectionChanged, Column_PropertyChanged);

        UpdateLoadingOverlay();
    }

    private void UnsubscribeFromViewModel()
    {
        StopBoardCooldownWakeup();
        _columnSubscriptions?.Dispose();
        _columnSubscriptions = null;
        if (ViewModel == null)
        {
            return;
        }

        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.AttachmentWindowChanged -= AttachmentWindowChanged;
        ViewModel.StepWindowChanged -= StepWindowChanged;
        ViewModel.NoteWindowChanged -= NoteWindowChanged;
        ViewModel.ActivityWindowChanged -= ActivityWindowChanged;
        ViewModel.BoardTaskPages.TaskReadFailed -= BoardTaskReadFailed;
    }

    private void BoardTaskReadFailed(object? sender, BoardTaskReadFailure failure)
    {
        if (!ReferenceEquals(sender, ViewModel?.BoardTaskPages)) return;
        App.Current.ServiceHost.Services.GetService<ILoggerService>()?.Warn(
            $"Board task read failed. Operation={failure.Operation}; Category={failure.Category}; Status={(failure.StatusCode is { } status ? ((int)status).ToString() : "none")}");
    }

    private void Columns_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateCustomBoardMenus();

        _shell.RefreshFor(nameof(BoardViewModel.ColumnNames));
    }

    private void Column_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PresentationColumn.ColumnName) or nameof(PresentationColumn.Position) or nameof(PresentationColumn.MaxTaskLimit))
        {
            UpdateCustomBoardMenus();

            _shell.RefreshFor(nameof(BoardViewModel.ColumnNames));
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _shell.RefreshFor(e.PropertyName);

        if (e.PropertyName is nameof(BoardViewModel.IsLoading) or nameof(BoardViewModel.HasLoadError)
            or nameof(BoardViewModel.LoadErrorMessage) or nameof(BoardViewModel.HasBoardPagingError)
            or nameof(BoardViewModel.BoardPagingError) or nameof(BoardViewModel.BoardFeedbackMessage)
            or nameof(BoardViewModel.HasBoardCooldownNotice) or nameof(BoardViewModel.CanRetryBoardRead))
        {
            UpdateLoadingOverlay();
        }
        else if (e.PropertyName == nameof(BoardViewModel.SortMode))
        {
            customKanbanBoard.SortMode = ViewModel.SortMode;
        }
        else if (e.PropertyName == nameof(BoardViewModel.CanReorderCards))
        {
            customKanbanBoard.CanDragCards = ViewModel.CanReorderCards;
        }
        else if (e.PropertyName is nameof(BoardViewModel.BoardColumns))
        {
            AttachCustomBoardColumnsSource();
        }
        else if (e.PropertyName is nameof(BoardViewModel.SearchQuery) or nameof(BoardViewModel.HasActiveCardQuery))
        {
            customKanbanBoard.SearchIsActive = ViewModel.HasActiveCardQuery;
        }
        else if (e.PropertyName == nameof(BoardViewModel.IsPaneOpen) && ViewModel.IsPaneOpen)
        {
            EnsureTaskEditorLoaded();
        }
    }

    private void BoardHeaderGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        BoardTitleTextBlock.MaxWidth = Math.Max(0, e.NewSize.Width - 40);
        UpdateCardFilterStatusTextVisibility(e.NewSize.Width);
    }

    private void UpdateCardFilterStatusTextVisibility(double headerWidth)
    {
        if (CardFilterStatusTextBlock == null)
        {
            return;
        }

        if (headerWidth < CardFilterStatusTextHideWidth)
        {
            CardFilterStatusTextBlock.Visibility = Visibility.Collapsed;
        }
        else if (headerWidth > CardFilterStatusTextShowWidth)
        {
            CardFilterStatusTextBlock.Visibility = Visibility.Visible;
        }
    }

    private void UpdateCustomBoardMenus()
    {
        if (ViewModel == null)
        {
            return;
        }

        customKanbanBoard.MoveTargetColumns = ViewModel.ColumnNames.ToList();
        customKanbanBoard.UsePagedDestinations = ViewModel.UsesTaskPages;
        _ = LoadCopyTargetListsAsync(ViewModel);
    }

    private async Task LoadCopyTargetListsAsync(BoardViewModel boardViewModel)
    {
        var loadVersion = Interlocked.Increment(ref _copyTargetListsLoadVersion);
        customKanbanBoard.CopyTargetLists = Array.Empty<TaskListDto>();
        if (boardViewModel.UsesTaskPages) return;

        try
        {
            var copyTargets = await boardViewModel.GetTaskCopyTargetListsAsync();
            if (loadVersion != Volatile.Read(ref _copyTargetListsLoadVersion)
                || !ReferenceEquals(ViewModel, boardViewModel))
            {
                return;
            }

            customKanbanBoard.CopyTargetLists = copyTargets;
        }
        catch (Exception ex)
        {
            if (loadVersion == Volatile.Read(ref _copyTargetListsLoadVersion)
                && ReferenceEquals(ViewModel, boardViewModel))
            {
                Debug.WriteLine($"[BoardPerf:Custom] Copy-to-list targets could not load for '{boardViewModel.Board.Name}'. {ex.Message}");
                customKanbanBoard.CopyTargetLists = Array.Empty<TaskListDto>();
            }
        }
    }

    private SynchronizationContext EnsureUiSynchronizationContext()
    {
        if (SynchronizationContext.Current is { } current)
        {
            return current;
        }

        var context = new DispatcherQueueBackedSynchronizationContext(DispatcherQueue.GetForCurrentThread());
        SynchronizationContext.SetSynchronizationContext(context);
        return context;
    }

    private sealed class DispatcherQueueBackedSynchronizationContext(DispatcherQueue dispatcherQueue) : SynchronizationContext
    {
        private readonly int _uiThreadId = Environment.CurrentManagedThreadId;

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!dispatcherQueue.TryEnqueueObserved(() => d(state)))
            {
                throw new InvalidOperationException("Could not schedule work on the WinUI dispatcher.");
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == _uiThreadId)
            {
                d(state);
                return;
            }

            using var completed = new ManualResetEventSlim();
            Exception? exception = null;

            if (!dispatcherQueue.TryEnqueueObserved(() =>
            {
                try
                {
                    d(state);
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
                finally
                {
                    completed.Set();
                }
            }))
            {
                throw new InvalidOperationException("Could not schedule work on the WinUI dispatcher.");
            }

            completed.Wait();
            if (exception != null)
            {
                throw exception;
            }
        }

        public override SynchronizationContext CreateCopy() => this;
    }

    private void UpdateCustomBoardProperties()
    {
        if (ViewModel == null)
        {
            return;
        }

        customKanbanBoard.CanDragCards = ViewModel.CanReorderCards;
        customKanbanBoard.SearchIsActive = ViewModel.HasActiveCardQuery;
        customKanbanBoard.SortMode = ViewModel.SortMode;
        UpdateCustomBoardMenus();
    }

    private void AttachCustomBoardColumnsSource()
    {
        if (_deferCustomBoardSourceAttach || ViewModel == null)
        {
            return;
        }

        customKanbanBoard.ColumnsSource = ViewModel.BoardColumns;
    }

    private void EnsureTaskEditorLoaded()
    {
        if (ViewModel == null)
        {
            return;
        }

        if (TaskEditorContent == null)
        {
            var timer = Stopwatch.StartNew();
            FindName(nameof(TaskEditorContent));
            timer.Stop();
            Debug.WriteLine($"[BoardPerf] Task editor pane loaded in {timer.ElapsedMilliseconds} ms.");
        }

        UpdateTaskEditorDataContext();
        RefreshCompiledBindings();
    }

    private void SynchronizeTaskEditorPane()
    {
        if (ViewModel == null)
        {
            return;
        }

        _shell.RefreshFor(nameof(BoardViewModel.IsPaneOpen));
        if (ViewModel.IsPaneOpen)
        {
            EnsureTaskEditorLoaded();
        }
    }

    private void UpdateTaskEditorDataContext()
    {
        if (TaskEditorContent != null)
        {
            TaskEditorContent.DataContext = ViewModel;
        }
    }

    private void RefreshCompiledBindings()
    {
        if (ViewModel == null || TaskEditorContent == null)
        {
            return;
        }

        Bindings.Update();
    }

    private void AddLoadingOverlay()
    {
        if (splitView.Content is not Grid contentGrid)
        {
            return;
        }

        var panel = new Grid
        {
            ColumnSpacing = 12
        };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _loadingRing = new ProgressRing
        {
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            IsIndeterminate = true
        };
        panel.Children.Add(_loadingRing);
        var message = new StackPanel { Spacing = 2 };
        Grid.SetColumn(message, 1);
        panel.Children.Add(message);
        _loadingTitle = new TextBlock
        {
            Text = "Loading board...",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        message.Children.Add(_loadingTitle);
        _loadingText = new TextBlock
        {
            Text = "Columns and cards will appear in a moment.",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SecondaryTextStyle"],
            TextWrapping = TextWrapping.WrapWholeWords,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 3
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_loadingText,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        message.Children.Add(_loadingText);
        _loadingRetry = new Button { Content = "Try again", VerticalAlignment = VerticalAlignment.Center };
        _loadingRetry.Click += RetryBoardLoadButton_Click;
        Grid.SetColumn(_loadingRetry, 2);
        panel.Children.Add(_loadingRetry);

        _loadingOverlay = new Border
        {
            Margin = new Thickness(0, 0, 20, 8),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(4),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["LayerBorderStyle"],
            Child = panel,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_loadingOverlay, 2);
        contentGrid.Children.Add(_loadingOverlay);
    }

    private async void RetryBoardLoadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBoardRetryPending || ViewModel is not { CanRetryBoardRead: true } board) return;
        _isBoardRetryPending = true;
        UpdateLoadingOverlay();
        try
        {
            await board.RetryLoadAsync();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _isBoardRetryPending = false;
            UpdateLoadingOverlay();
        }
    }

    private void UpdateLoadingOverlay()
    {
        if (_loadingOverlay == null || ViewModel == null)
        {
            return;
        }

        var isLoading = ViewModel.IsLoading;
        var hasError = ViewModel.HasLoadError || ViewModel.HasBoardPagingError || ViewModel.HasBoardCooldownNotice;
        UpdateBoardCooldownWakeup();
        _loadingOverlay.Visibility = isLoading || hasError ? Visibility.Visible : Visibility.Collapsed;
        if (_loadingRing != null)
        {
            _loadingRing.IsActive = isLoading;
            _loadingRing.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_loadingRetry != null)
        {
            _loadingRetry.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
            _loadingRetry.Content = ViewModel.UsesTaskPages ? "Refresh board" : "Try again";
            _loadingRetry.IsEnabled = ViewModel.CanRetryBoardRead && !_isBoardRetryPending;
        }
        if (_loadingTitle != null)
        {
            var hasOtherError = !string.IsNullOrWhiteSpace(ViewModel.BoardVisibleLoadError)
                || !string.IsNullOrWhiteSpace(ViewModel.BoardVisiblePagingError);
            _loadingTitle.Text = hasOtherError ? "Board needs attention"
                : ViewModel.HasBoardCooldownNotice
                    ? ViewModel.BoardTaskPages.IsReadCooldownActive ? "Requests temporarily paused" : "Ready to retry"
                    : "Loading board...";
        }
        if (_loadingText != null)
        {
            _loadingText.Text = hasError
                ? ViewModel.BoardFeedbackMessage
                : "Columns and cards will appear in a moment.";
            ToolTipService.SetToolTip(_loadingText, _loadingText.Text);
        }
        var isColdLoading = isLoading && !ViewModel.BoardColumns.Any(column => column.Cards.Count > 0);
        customKanbanBoard.Opacity = isColdLoading ? 0.35 : 1;
        customKanbanBoard.IsHitTestVisible = !isColdLoading;
    }

    private void UpdateBoardCooldownWakeup()
    {
        var board = ViewModel;
        var deadline = board.BoardTaskPages.RetryNotBefore;
        var version = board.BoardTaskPages.OwnershipVersion;
        if (!board.BoardTaskPages.IsReadCooldownActive)
        {
            StopBoardCooldownWakeup();
            return;
        }
        if (_boardCooldownTimer?.IsRunning == true && ReferenceEquals(board, _boardCooldownTimerOwner)
            && version == _boardCooldownTimerVersion && deadline == _boardCooldownTimerDeadline) return;
        StopBoardCooldownWakeup();
        _boardCooldownTimerOwner = board;
        _boardCooldownTimerVersion = version;
        _boardCooldownTimerDeadline = deadline;
        _boardCooldownTimer ??= DispatcherQueue.CreateTimer();
        _boardCooldownTimer.IsRepeating = false;
        _boardCooldownTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, board.BoardTaskPages.CooldownRemaining.TotalMilliseconds));
        _boardCooldownTimer.Tick += BoardCooldownTimer_Tick;
        _boardCooldownTimer.Start();
    }

    private void BoardCooldownTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        var board = _boardCooldownTimerOwner;
        var current = ReferenceEquals(board, ViewModel) && board is not null
            && board.BoardTaskPages.OwnershipVersion == _boardCooldownTimerVersion
            && board.BoardTaskPages.RetryNotBefore == _boardCooldownTimerDeadline;
        StopBoardCooldownWakeup();
        if (!current) return;
        board!.NotifyBoardCooldownTimeChanged();
        UpdateLoadingOverlay();
    }

    private void StopBoardCooldownWakeup()
    {
        if (_boardCooldownTimer is not null)
        {
            _boardCooldownTimer.Stop();
            _boardCooldownTimer.Tick -= BoardCooldownTimer_Tick;
        }
        _boardCooldownTimerOwner = null;
        _boardCooldownTimerDeadline = null;
    }

    private sealed class BoardViewShellState : Observable
    {
        private static readonly IReadOnlyList<string> EmptySortModes = Array.Empty<string>();
        private BoardViewModel? _activeBoard;

        public string BoardName => _activeBoard?.Board.Name ?? string.Empty;

        public string BoardNotes => _activeBoard?.Board.Notes ?? string.Empty;

        public bool BoardHasNotes => _activeBoard?.Board.HasNotes == true;

        public string SearchQuery
        {
            get => _activeBoard?.SearchQuery ?? string.Empty;
            set
            {
                if (_activeBoard != null && _activeBoard.SearchQuery != value)
                {
                    _activeBoard.SearchQuery = value;
                }
            }
        }

        public IReadOnlyList<string> SortModes => _activeBoard?.SortModes ?? EmptySortModes;

        public string SortMode
        {
            get => _activeBoard?.SortMode ?? "Manual";
            set
            {
                if (_activeBoard != null && _activeBoard.SortMode != value)
                {
                    _activeBoard.SortMode = value;
                }
            }
        }

        public bool IsFilteringCards => _activeBoard?.IsFilteringCards == true;

        public bool IsArchiveLoading => _activeBoard?.IsArchiveLoading == true;

        public string CardFilterStatusText => _activeBoard?.CardFilterStatusText ?? string.Empty;

        public bool ShowArchive
        {
            get => _activeBoard?.ShowArchive == true;
            set
            {
                if (_activeBoard != null && _activeBoard.ShowArchive != value)
                {
                    _activeBoard.ShowArchive = value;
                }
            }
        }

        public ICommand? NewTaskCommand => _activeBoard?.NewTaskCommand;
        public ICommand? LoadMoreBoardColumnsCommand => _activeBoard?.LoadMoreBoardColumnsCommand;
        public ICommand? RefreshBoardTaskPagesCommand => _activeBoard?.RefreshBoardTaskPagesCommand;
        public ICommand? ShowFirstBoardColumnsCommand => _activeBoard?.ShowFirstBoardColumnsCommand;
        public bool UsesTaskPages => _activeBoard?.UsesTaskPages == true;
        public string BoardColumnPageSummary => _activeBoard?.BoardColumnPageSummary ?? string.Empty;
        public string BoardPagingError => _activeBoard?.BoardPagingError ?? string.Empty;
        public bool HasBoardPagingError => _activeBoard?.HasBoardPagingError == true;
        public bool IsBoardAnchoredWindow => _activeBoard?.IsBoardAnchoredWindow == true;

        public bool IsPaneOpen => _activeBoard?.IsPaneOpen == true;

        public void Attach(BoardViewModel? board)
        {
            if (ReferenceEquals(_activeBoard, board))
            {
                RefreshAll();
                return;
            }

            _activeBoard = board;
            RefreshAll();
        }

        public void RefreshFor(string? propertyName)
        {
            switch (propertyName)
            {
                case nameof(BoardViewModel.UsesTaskPages):
                case nameof(BoardViewModel.BoardColumnPageSummary):
                case nameof(BoardViewModel.BoardPagingError):
                case nameof(BoardViewModel.HasBoardPagingError):
                case nameof(BoardViewModel.IsBoardAnchoredWindow):
                    RefreshPaging();
                    break;
                case nameof(BoardViewModel.SearchQuery):
                case nameof(BoardViewModel.HasActiveCardQuery):
                    OnPropertyChanged(nameof(SearchQuery));
                    break;
                case nameof(BoardViewModel.SortMode):
                    OnPropertyChanged(nameof(SortMode));
                    break;
                case nameof(BoardViewModel.IsFilteringCards):
                    OnPropertyChanged(nameof(IsFilteringCards));
                    break;
                case nameof(BoardViewModel.IsArchiveLoading):
                    OnPropertyChanged(nameof(IsArchiveLoading));
                    break;
                case nameof(BoardViewModel.CardFilterStatusText):
                    OnPropertyChanged(nameof(CardFilterStatusText));
                    break;
                case nameof(BoardViewModel.ShowArchive):
                    OnPropertyChanged(nameof(ShowArchive));
                    break;
                case nameof(BoardViewModel.IsPaneOpen):
                    OnPropertyChanged(nameof(IsPaneOpen));
                    break;
                case nameof(BoardViewModel.ColumnNames):
                    OnPropertyChanged(nameof(SortModes));
                    break;
                case nameof(BoardViewModel.Board):
                    OnPropertyChanged(nameof(BoardName));
                    OnPropertyChanged(nameof(BoardNotes));
                    OnPropertyChanged(nameof(BoardHasNotes));
                    break;
                default:
                    break;
            }
        }

        private void RefreshAll()
        {
            RefreshPaging();
            OnPropertyChanged(nameof(BoardName));
            OnPropertyChanged(nameof(BoardNotes));
            OnPropertyChanged(nameof(BoardHasNotes));
            OnPropertyChanged(nameof(SearchQuery));
            OnPropertyChanged(nameof(SortModes));
            OnPropertyChanged(nameof(SortMode));
            OnPropertyChanged(nameof(IsFilteringCards));
            OnPropertyChanged(nameof(IsArchiveLoading));
            OnPropertyChanged(nameof(CardFilterStatusText));
            OnPropertyChanged(nameof(ShowArchive));
            OnPropertyChanged(nameof(NewTaskCommand));
            OnPropertyChanged(nameof(IsPaneOpen));
        }

        private void RefreshPaging()
        {
            OnPropertyChanged(nameof(UsesTaskPages));
            OnPropertyChanged(nameof(BoardColumnPageSummary));
            OnPropertyChanged(nameof(LoadMoreBoardColumnsCommand));
            OnPropertyChanged(nameof(RefreshBoardTaskPagesCommand));
            OnPropertyChanged(nameof(ShowFirstBoardColumnsCommand));
            OnPropertyChanged(nameof(BoardPagingError));
            OnPropertyChanged(nameof(HasBoardPagingError));
            OnPropertyChanged(nameof(IsBoardAnchoredWindow));
        }
    }
}
