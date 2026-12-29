using KanbanTasker.Presentation.ViewModels;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.WinUI.Views.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using KanbanTasker.Presentation.Models;
using KanbanTasker.WinUI.Helpers;
using KanbanTasker.Shared.Models.Common;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace KanbanTasker.WinUI.Views
{
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class BoardsView : Page
    {
        private const int BoardSwitchDebounceMilliseconds = 120;
        private static readonly TimeSpan BoardDetailLoadTimeout = TimeSpan.FromSeconds(20);

        private readonly IServiceScope _viewModelScope;

        public BoardsViewModel ViewModel => (BoardsViewModel)DataContext;
        private BoardNavigationRequest? _navigationRequest;
        private BoardView? _boardView;
        private BoardViewModel? _loadingBoard;
        private BoardViewModel? _loadedBoard;
        private BoardViewModel? _activeBoardLoadBoard;
        private Task? _activeBoardLoadTask;
        private CancellationTokenSource? _boardSwitchDebounceCts;
        private int _boardSelectionVersion;
        private bool _suppressCurrentBoardChanged;
        private bool _isUnloaded;
        private ScrollViewer? _boardCatalogScroll;
        private DiscoveryViewportBookmark? _boardBookmark;
        private long _boardUserGeneration;
        private long _boardRestoreGeneration;
        private long _boardObservedResetGeneration;
        private bool _boardRestorePending;

        public BoardsView()
        {
            this.InitializeComponent();
            SizeChanged += (_, e) =>
            {
                var inset = PageContentSpacing.GetHorizontalInset(e.NewSize.Width);
                BoardsContentRoot.Margin = new Thickness(inset, 0, 0, 0);
            };

            _viewModelScope = App.Current.ServiceHost.Services.CreateScope();
            try
            {
                this.DataContext = _viewModelScope.ServiceProvider.GetRequiredService<BoardsViewModel>();
                ViewModel.CurrentBoardChanged += ViewModel_CurrentBoardChanged;
                ViewModel.PropertyChanged += ViewModel_PropertyChanged;
                Loaded += BoardsView_Loaded;
                Unloaded += BoardsView_Unloaded;
                SetBoardShellState(BoardShellState.Empty);
            }
            catch
            {
                _viewModelScope.Dispose();
                throw;
            }
        }

        private async void BoardsView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isUnloaded) return;

            ViewModel.BoardWindowChanged -= BoardWindowChanged;
            ViewModel.BoardWindowChanged += BoardWindowChanged;
            ViewModel.BoardWindowChanging -= BoardWindowChanging;
            ViewModel.BoardWindowChanging += BoardWindowChanging;
            SetBoardShellState(
                ViewModel.CurrentBoard == null ? BoardShellState.LoadingBoards : BoardShellState.LoadingBoard,
                ViewModel.CurrentBoard?.Board.Name);

            await Task.Yield();

            if (_isUnloaded) return;

            BoardViewModel? boardToShow = null;
            var forceBoardShow = false;
            _suppressCurrentBoardChanged = true;
            try
            {
                await ExecuteLoadedCommandAsync();
                if (_isUnloaded) return;

                if (_navigationRequest != null)
                {
                    boardToShow = await ViewModel.NavigateToBoardAsync(_navigationRequest);
                    if (_isUnloaded) return;
                    _navigationRequest = null;
                    forceBoardShow = boardToShow != null;
                }

                boardToShow ??= ViewModel.CurrentBoard;
            }
            finally
            {
                _suppressCurrentBoardChanged = false;
            }

            if (boardToShow != null)
            {
                ShowBoard(boardToShow, force: forceBoardShow || _loadedBoard == null);
            }
            else
            {
                UpdateBoardShellFromViewModel();
            }
        }

        private async Task ExecuteLoadedCommandAsync()
        {
            if (ViewModel.LoadedCommand is IAsyncRelayCommand asyncCommand)
            {
                await asyncCommand.ExecuteAsync(null);
            }
            else if (ViewModel.LoadedCommand.CanExecute(null))
            {
                ViewModel.LoadedCommand.Execute(null);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.Parameter is BoardNavigationRequest request)
            {
                _navigationRequest = request;
            }
        }

        private void BoardsView_Unloaded(object sender, RoutedEventArgs e)
        {
            _isUnloaded = true;
            ViewModel.BoardWindowChanged -= BoardWindowChanged;
            ViewModel.BoardWindowChanging -= BoardWindowChanging;
            _boardRestoreGeneration++;
            if (_boardCatalogScroll is not null) _boardCatalogScroll.ViewChanged -= BoardCatalog_ViewChanged;
            _boardCatalogScroll = null;
            Loaded -= BoardsView_Loaded;
            Unloaded -= BoardsView_Unloaded;
            ViewModel.CurrentBoardChanged -= ViewModel_CurrentBoardChanged;
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            Interlocked.Increment(ref _boardSelectionVersion);
            _boardSwitchDebounceCts?.Cancel();
            _boardSwitchDebounceCts?.Dispose();
            _boardSwitchDebounceCts = null;
            _loadingBoard = null;
            _activeBoardLoadBoard = null;
            _activeBoardLoadTask = null;
            BoardContentHost.Content = null;
            _viewModelScope.Dispose();
        }

        private void ViewModel_CurrentBoardChanged(object? sender, EventArgs e)
        {
            if (!_suppressCurrentBoardChanged
                && _navigationRequest == null
                && ViewModel.CurrentBoard != null
                && !ReferenceEquals(_loadedBoard, ViewModel.CurrentBoard)
                && !ReferenceEquals(_loadingBoard, ViewModel.CurrentBoard))
            {
                ShowBoard(ViewModel.CurrentBoard);
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(BoardsViewModel.IsLoading)
                or nameof(BoardsViewModel.CurrentBoard)
                or nameof(BoardsViewModel.StatusText)
                or nameof(BoardsViewModel.HasBoardCatalogAccessDenied)
                or nameof(BoardsViewModel.HasBlockingRecovery))
            {
                UpdateBoardShellFromViewModel();
            }
        }

        private void HidePaneButton_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.IsBoardsPaneOpen = !ViewModel.IsBoardsPaneOpen;
        }

        private void BoardsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var selectedBoard = e.ClickedItem as BoardViewModel;
            if (selectedBoard == null) return;

            ShowBoard(selectedBoard, force: true);
        }

        private void BoardsListView_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            // A filtered-out row must not close the current board or discard its unsaved editor.
            if (args.AddedItems.FirstOrDefault() is BoardViewModel board) ViewModel.CurrentBoard = board;
        }

        private void BoardsListView_Loaded(object sender, RoutedEventArgs args)
        {
            if (_boardCatalogScroll is not null) _boardCatalogScroll.ViewChanged -= BoardCatalog_ViewChanged;
            _boardCatalogScroll = FindBoardScrollViewer(BoardsListView);
            if (_boardCatalogScroll is null) return;
            _boardCatalogScroll.ViewChanged += BoardCatalog_ViewChanged;
            IncrementalScroll.SetUserIntentObserver(BoardsListView, () =>
            {
                _boardUserGeneration++;
                _boardRestorePending = false;
                CaptureBoardViewport();
            });
        }

        private void BoardCatalog_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (_boardRestorePending) return;
            CaptureBoardViewport();
        }

        private void BoardWindowChanged(object? sender, EventArgs args)
        {
            if (ViewModel.BoardList.Count == 0) { _boardRestorePending = false; return; }
            var bookmark = _boardBookmark;
            var target = ViewModel.BoardList.FirstOrDefault(item => item.Board.ID == bookmark?.Id)
                ?? ViewModel.BoardList[0];
            var top = target.Board.ID == bookmark?.Id ? bookmark.Top : 0;
            var publication = ++_boardRestoreGeneration;
            var intent = _boardUserGeneration;
            DiscoveryListViewport.Restore(BoardsListView, _boardCatalogScroll, target, top,
                () => publication == _boardRestoreGeneration && intent == _boardUserGeneration
                    && ViewModel.BoardList.Contains(target),
                () => { if (publication == _boardRestoreGeneration) _boardRestorePending = false; });
        }

        private void BoardWindowChanging(object? sender, EventArgs args)
        {
            if (_boardObservedResetGeneration != ViewModel.BoardWindowResetGeneration)
            {
                _boardObservedResetGeneration = ViewModel.BoardWindowResetGeneration;
                _boardBookmark = null;
            }
            else CaptureBoardViewport();
            _boardRestorePending = true;
        }

        private void CaptureBoardViewport()
        {
            if (_boardCatalogScroll is not { } scroll) return;
            _boardBookmark = DiscoveryListViewport.Capture<BoardViewModel>(BoardsListView.ItemsPanelRoot,
                scroll, item => item.Board.ID);
            ViewModel.RememberVisibleBoard(_boardBookmark?.Id);
        }

        private static ScrollViewer? FindBoardScrollViewer(DependencyObject parent)
        {
            if (parent is ScrollViewer scroll) return scroll;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                if (FindBoardScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
            }
            return null;
        }

        private async void AddBoardButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.CreateBoardCommand.CanExecute(null))
            {
                return;
            }

            var dialog = new BoardEditorDialog(XamlRoot);
            BoardViewModel? createdBoard = null;
            PlanLimitRequest? pendingPlanLimit = null;
            async void HandlePrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
            {
                var deferral = args.GetDeferral();
                try
                {
                    createdBoard = await ViewModel.CreateBoardAsync(dialog.BoardName, dialog.BoardDescription);
                    pendingPlanLimit = ViewModel.TakePendingPlanLimit();
                    args.Cancel = createdBoard is null && pendingPlanLimit is null;
                    if (args.Cancel)
                    {
                        dialog.ShowSaveError(ViewModel.StatusText);
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            }

            dialog.PrimaryButtonClick += HandlePrimaryButtonClick;
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                dialog.PrimaryButtonClick -= HandlePrimaryButtonClick;
            }

            if (pendingPlanLimit is { } limit)
            {
                await ShowPlanLimitDialogAsync(limit.Title, limit.Message);
                return;
            }

            if (createdBoard != null)
            {
                ShowBoard(createdBoard, force: true);
            }
        }

        private async Task ShowPlanLimitDialogAsync(string title, string message)
        {
            if (await PlanLimitDialog.ShowAsync(XamlRoot, title, message))
            {
                ViewModel.OpenAccountPlanCommand.Execute(null);
            }
        }

        private async void DeleteBoardButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.DeleteSelectedBoardCommand is IAsyncRelayCommand asyncCommand)
            {
                await asyncCommand.ExecuteAsync(null);
            }
            else if (ViewModel.DeleteSelectedBoardCommand.CanExecute(null))
            {
                ViewModel.DeleteSelectedBoardCommand.Execute(null);
            }

            if (ViewModel.CurrentBoard != null)
            {
                ShowBoard(ViewModel.CurrentBoard, force: true);
            }
            else
            {
                _loadedBoard = null;
                BoardContentHost.Content = null;
                UpdateBoardShellFromViewModel();
            }
        }

        private async void RenameBoardMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not BoardViewModel board)
            {
                return;
            }

            var textBox = new TextBox
            {
                Header = "Board name",
                Text = board.Board.Name,
                MaxLength = BoardInputPolicy.MaximumNameLength,
                SelectionStart = 0,
                SelectionLength = board.Board.Name.Length
            };
            var nameErrorText = new TextBlock
            {
                Text = "Board name is required.",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            var dialog = new ContentDialog
            {
                Title = "Rename board",
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        textBox,
                        nameErrorText
                    }
                },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            void UpdateValidation()
            {
                var input = BoardInputPolicy.Validate(textBox.Text, board.Board.Notes);
                dialog.IsPrimaryButtonEnabled = input.IsValid;
                nameErrorText.Visibility = input.ErrorCode == BoardInputPolicy.NameRequiredCode
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            textBox.TextChanged += (_, _) => UpdateValidation();
            UpdateValidation();

            async void HandlePrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
            {
                var deferral = args.GetDeferral();
                try
                {
                    var saved = await ViewModel.RenameBoardAsync(board, textBox.Text);
                    args.Cancel = !saved;
                    if (!saved)
                    {
                        nameErrorText.Text = "Board could not be saved. Try again.";
                        nameErrorText.Visibility = Visibility.Visible;
                    }
                }
                catch
                {
                    args.Cancel = true;
                    nameErrorText.Text = "Board could not be saved. Try again.";
                    nameErrorText.Visibility = Visibility.Visible;
                }
                finally
                {
                    deferral.Complete();
                }
            }

            dialog.PrimaryButtonClick += HandlePrimaryButtonClick;
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                dialog.PrimaryButtonClick -= HandlePrimaryButtonClick;
            }
        }

        private async void EditBoardDetailsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not BoardViewModel board)
            {
                return;
            }

            try { await board.EnsureCompleteBoardAsync(); }
            catch (OperationCanceledException) { return; }
            catch
            {
                await new ContentDialog
                {
                    Title = "Board details unavailable",
                    Content = "Could not load the complete board details. Try again before editing.",
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot
                }.ShowAsync();
                return;
            }
            var dialog = new BoardEditorDialog(XamlRoot, board.Board.Name, board.Board.Notes);

            await dialog.ShowForSaveAsync((name, description) =>
                ViewModel.UpdateBoardDetailsAsync(board, name, description));
        }

        private async void DeleteBoardMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not BoardViewModel board)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "Delete board?",
                Content = $"Delete \"{board.Board.Name}\" and all of its tasks?",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.DeleteBoardAsync(board);
                if (ViewModel.CurrentBoard != null)
                {
                    ShowBoard(ViewModel.CurrentBoard, force: true);
                }
                else
                {
                    _loadedBoard = null;
                    BoardContentHost.Content = null;
                    UpdateBoardShellFromViewModel();
                }
            }
        }

        private async void DeleteSelectedBoardsButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedBoards = BoardsListView.SelectedItems.OfType<BoardViewModel>().ToList();
            if (selectedBoards.Count == 0 && ViewModel.CurrentBoard != null)
            {
                selectedBoards.Add(ViewModel.CurrentBoard);
            }

            if (selectedBoards.Count == 0)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = selectedBoards.Count == 1 ? "Delete board?" : $"Delete {selectedBoards.Count} boards?",
                Content = "This deletes the selected boards and all of their tasks. This cannot be undone.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            foreach (var board in selectedBoards.ToList())
            {
                await ViewModel.DeleteBoardAsync(board);
            }

            if (ViewModel.CurrentBoard != null)
            {
                ShowBoard(ViewModel.CurrentBoard, force: true);
            }
            else
            {
                _loadedBoard = null;
                BoardContentHost.Content = null;
                UpdateBoardShellFromViewModel();
            }
        }

        private void ShowBoard(BoardViewModel board, bool force = false)
        {
            if (_isUnloaded) return;

            _ = ObserveBoardLoadAsync(ShowBoardAsync(board, force), board);
        }

        private static async Task ObserveBoardLoadAsync(Task loadTask, BoardViewModel board)
        {
            try
            {
                await loadTask;
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine($"[BoardPerf:Custom] Board load canceled for '{board.Board.Name}'.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BoardPerf:Custom] Board load failed for '{board.Board.Name}': {ex}");
            }
        }

        private async Task ShowBoardAsync(BoardViewModel board, bool force = false)
        {
            if (ReferenceEquals(_activeBoardLoadBoard, board)
                && _activeBoardLoadTask is { IsCompleted: false } activeLoadTask)
            {
                try
                {
                    await activeLoadTask;
                }
                catch (OperationCanceledException)
                {
                }

                return;
            }

            var loadTask = ShowBoardCoreAsync(board, force);
            _activeBoardLoadBoard = board;
            _activeBoardLoadTask = loadTask;

            try
            {
                await loadTask;
            }
            finally
            {
                if (ReferenceEquals(_activeBoardLoadBoard, board)
                    && ReferenceEquals(_activeBoardLoadTask, loadTask))
                {
                    _activeBoardLoadBoard = null;
                    _activeBoardLoadTask = null;
                }
            }
        }

        private async void ContinueLocallyButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "Continue locally?",
                Content = "This device will use local workspace data. Your cloud workspace is not deleted.",
                PrimaryButtonText = "Continue locally",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary
                && ViewModel.ContinueLocallyCommand.CanExecute(null))
            {
                await ViewModel.ContinueLocallyCommand.ExecuteAsync(null);
            }
        }

        private async Task ShowBoardCoreAsync(BoardViewModel board, bool force = false)
        {
            if (ViewModel.HasBoardCatalogAccessDenied)
            {
                UpdateBoardShellFromViewModel();
                return;
            }
            if (!force && ReferenceEquals(_loadedBoard, board) && BoardContentHost.Content != null)
            {
                SetBoardShellState(BoardShellState.Content);
                return;
            }

            var selectionVersion = Interlocked.Increment(ref _boardSelectionVersion);
            var previouslyLoadedBoard = _loadedBoard;
            var hadLoadedContent = previouslyLoadedBoard != null && BoardContentHost.Content != null;
            _loadingBoard = board;
            _loadedBoard = null;
            if (!ReferenceEquals(previouslyLoadedBoard, board))
            {
                _boardView?.CancelPendingBoardLoad();
            }

            if (!ReferenceEquals(ViewModel.CurrentBoard, board))
            {
                ViewModel.CurrentBoard = board;
            }

            var shellTimer = Stopwatch.StartNew();
            SetBoardShellState(BoardShellState.LoadingBoard, board.Board.Name);
            shellTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Board shell for '{board.Board.Name}' shown in {shellTimer.ElapsedMilliseconds} ms.");

            if (ShouldDebounceBoardSwitch(board, previouslyLoadedBoard, hadLoadedContent))
            {
                if (!await DebounceBoardSwitchAsync(board, selectionVersion))
                {
                    Debug.WriteLine($"[BoardPerf:Custom] Ignored stale board selection for '{board.Board.Name}' during switch debounce.");
                    ClearLoadingBoard(board);
                    return;
                }
            }

            await Task.Yield();
            if (selectionVersion != Volatile.Read(ref _boardSelectionVersion))
            {
                Debug.WriteLine($"[BoardPerf:Custom] Ignored stale board selection for '{board.Board.Name}' before BoardView attach.");
                ClearLoadingBoard(board);
                return;
            }

            try
            {
                if (_boardView == null)
                {
                    var createTimer = Stopwatch.StartNew();
                    _boardView = new BoardView();
                    createTimer.Stop();
                    Debug.WriteLine($"[BoardPerf] BoardView created in {createTimer.ElapsedMilliseconds} ms.");
                }

                if (selectionVersion != Volatile.Read(ref _boardSelectionVersion))
                {
                    ClearLoadingBoard(board);
                    return;
                }

                if (!ReferenceEquals(BoardContentHost.Content, _boardView))
                {
                    BoardContentHost.Content = _boardView;
                }

                using var loadTimeoutCts = new CancellationTokenSource(BoardDetailLoadTimeout);
                await _boardView.LoadBoardAsync(board, loadTimeoutCts.Token);
                if (selectionVersion != Volatile.Read(ref _boardSelectionVersion))
                {
                    Debug.WriteLine($"[BoardPerf:Custom] Ignored stale board selection for '{board.Board.Name}' before content reveal.");
                    ClearLoadingBoard(board);
                    return;
                }

                var revealTimer = Stopwatch.StartNew();
                _loadedBoard = board;
                ClearLoadingBoard(board);
                SetBoardShellState(BoardShellState.Content);
                revealTimer.Stop();
                Debug.WriteLine($"[BoardPerf:Custom] Revealed board content for '{board.Board.Name}' in {revealTimer.ElapsedMilliseconds} ms.");
            }
            catch (OperationCanceledException) when (selectionVersion != Volatile.Read(ref _boardSelectionVersion))
            {
                ClearLoadingBoard(board);
                Debug.WriteLine($"[BoardPerf:Custom] Canceled board switch for '{board.Board.Name}'.");
            }
            catch (OperationCanceledException)
            {
                _boardView?.CancelPendingBoardLoad();
                if (selectionVersion == Volatile.Read(ref _boardSelectionVersion))
                {
                    ClearLoadingBoard(board);
                    BoardContentLoadingTitle.Text = "Board could not be opened.";
                    BoardContentLoadingText.Text = "This board took too long to load. Select it again or refresh the board list to retry.";
                    BoardContentHost.Visibility = Visibility.Collapsed;
                    BoardContentLoadingPanel.Visibility = Visibility.Visible;
                    BoardContentEmptyPanel.Visibility = Visibility.Collapsed;
                    Debug.WriteLine($"[BoardPerf:Custom] Timed out loading board '{board.Board.Name}' after {BoardDetailLoadTimeout.TotalSeconds:0} seconds.");
                }
            }
            catch (Exception ex)
            {
                if (selectionVersion == Volatile.Read(ref _boardSelectionVersion))
                {
                    ClearLoadingBoard(board);
                    BoardContentLoadingTitle.Text = "Board could not be opened.";
                    BoardContentLoadingText.Text = ex.Message;
                    BoardContentHost.Visibility = Visibility.Collapsed;
                    BoardContentLoadingPanel.Visibility = Visibility.Visible;
                    BoardContentEmptyPanel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private static bool ShouldDebounceBoardSwitch(
            BoardViewModel board,
            BoardViewModel? previouslyLoadedBoard,
            bool hadLoadedContent)
        {
            return hadLoadedContent
                && !ReferenceEquals(previouslyLoadedBoard, board);
        }

        private async Task<bool> DebounceBoardSwitchAsync(BoardViewModel board, int selectionVersion)
        {
            var previousDebounce = _boardSwitchDebounceCts;
            previousDebounce?.Cancel();
            previousDebounce?.Dispose();

            var debounceCts = new CancellationTokenSource();
            _boardSwitchDebounceCts = debounceCts;

            try
            {
                await Task.Delay(BoardSwitchDebounceMilliseconds, debounceCts.Token);
                return ReferenceEquals(_boardSwitchDebounceCts, debounceCts)
                    && ReferenceEquals(_loadingBoard, board)
                    && selectionVersion == Volatile.Read(ref _boardSelectionVersion);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                if (ReferenceEquals(_boardSwitchDebounceCts, debounceCts))
                {
                    _boardSwitchDebounceCts = null;
                }

                debounceCts.Dispose();
            }
        }

        private void ClearLoadingBoard(BoardViewModel board)
        {
            if (ReferenceEquals(_loadingBoard, board))
            {
                _loadingBoard = null;
            }
        }

        private void UpdateBoardShellFromViewModel()
        {
            if (ViewModel.HasBoardCatalogAccessDenied)
            {
                RetireBoardContent();
                SetBoardShellState(BoardShellState.CatalogAccessDenied);
                return;
            }
            if (ViewModel.HasBlockingRecovery)
            {
                RetireBoardContent();
                SetBoardShellState(BoardShellState.CloudRecovery);
                return;
            }

            if (_loadingBoard != null)
            {
                SetBoardShellState(BoardShellState.LoadingBoard, _loadingBoard.Board.Name);
                return;
            }

            if (_loadedBoard != null && BoardContentHost.Content != null)
            {
                SetBoardShellState(BoardShellState.Content);
                return;
            }

            if (ViewModel.CurrentBoard != null)
            {
                SetBoardShellState(BoardShellState.LoadingBoard, ViewModel.CurrentBoard.Board.Name);
                return;
            }

            SetBoardShellState(ViewModel.IsLoading ? BoardShellState.LoadingBoards : BoardShellState.Empty);
        }

        private void RetireBoardContent()
        {
            Interlocked.Increment(ref _boardSelectionVersion);
            _boardSwitchDebounceCts?.Cancel();
            _boardView?.CancelPendingBoardLoad();
            _loadedBoard = null;
            _loadingBoard = null;
            _activeBoardLoadBoard = null;
            _activeBoardLoadTask = null;
            BoardContentHost.Content = null;
            _boardView = null;
        }

        private void SetBoardShellState(BoardShellState state, string? boardName = null)
        {
            var keepContentInLayout = state is BoardShellState.Content or BoardShellState.LoadingBoard;
            BoardContentHost.Visibility = keepContentInLayout ? Visibility.Visible : Visibility.Collapsed;
            BoardContentHost.Opacity = state == BoardShellState.Content ? 1 : 0;
            BoardContentHost.IsHitTestVisible = state == BoardShellState.Content;
            BoardContentLoadingPanel.Visibility = state is BoardShellState.LoadingBoards or BoardShellState.LoadingBoard or BoardShellState.CatalogAccessDenied
                ? Visibility.Visible
                : Visibility.Collapsed;
            BoardCloudRecoveryPanel.Visibility = state == BoardShellState.CloudRecovery ? Visibility.Visible : Visibility.Collapsed;
            BoardContentEmptyPanel.Visibility = state == BoardShellState.Empty ? Visibility.Visible : Visibility.Collapsed;
            BoardContentLoadingRing.IsActive = state is BoardShellState.LoadingBoards or BoardShellState.LoadingBoard;
            BoardContentLoadingRing.Visibility = BoardContentLoadingRing.IsActive ? Visibility.Visible : Visibility.Collapsed;

            if (state == BoardShellState.CatalogAccessDenied)
            {
                BoardContentLoadingTitle.Text = "Board access could not be confirmed.";
                BoardContentLoadingText.Text = ViewModel.BoardPages.Error;
            }
            else if (state == BoardShellState.LoadingBoards)
            {
                BoardContentLoadingTitle.Text = "Loading boards...";
                BoardContentLoadingText.Text = "Preparing your workspace.";
            }
            else if (state == BoardShellState.LoadingBoard)
            {
                BoardContentLoadingTitle.Text = string.IsNullOrWhiteSpace(boardName)
                    ? "Loading board..."
                    : $"Loading {boardName}...";
                BoardContentLoadingText.Text = "Columns and cards will appear in a moment.";
            }
        }

        private enum BoardShellState
        {
            LoadingBoards,
            LoadingBoard,
            Content,
            Empty,
            CloudRecovery,
            CatalogAccessDenied
        }
    }
}
