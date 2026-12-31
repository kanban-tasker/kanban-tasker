using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using System.Threading.Tasks;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Presentation.ViewModels
{
    public partial class MainViewModel : Observable
    {
        private readonly INavigationService _navigationService;
        private readonly IBackendAvailabilityService _backendAvailabilityService;
        private readonly IWorkspaceSelectionService _workspaceSelectionService;
        private const int MessageDuration = 3000;
        //private readonly IAppNotificationService _appNotificationService;
        //private readonly IDialogService _dialogService;
        //private readonly INavigationService _navigationService;
        //public Func<PresentationBoard, IAppNotificationService, BoardViewModel> boardViewModelFactory;
        private ObservableCollection<BoardViewModel> _boardList = [];
        private BoardViewModel? _currentBoard;
        // _tmpBoard is used to save the current board when a user clicks the Add button, than cancels.
        // Should be able to remove this property when this ticket is fixed: https://github.com/microsoft/microsoft-ui-xaml/issues/1200
        private string _boardEditorTitle = string.Empty;
        private string _oldBoardName = string.Empty;
        private string _oldBoardNotes = string.Empty;
        private string _workspaceSwitcherSearchText = string.Empty;

        private BoardViewModel? TmpBoard { get; set; }

        public ICommand NewBoardCommand { get; set; }
        public ICommand EditBoardCommand { get; set; }
        public ICommand SaveBoardCommand { get; set; }
        public ICommand CancelSaveBoardCommand { get; set; }
        public ICommand DeleteBoardCommand { get; set; }
        public ICommand OpenSettingsCommand { get; set; }
        public ICommand OpenCalendarCommand { get; set; }
        public ICommand OpenBoardListCommand { get; set; }
        public ICommand NavigationViewItemInvokedCommand { get; set; }

        /// <summary>
        ///  Initializes boards and tasks.
        ///  Sorts the tasks by column index so that they are
        ///  loaded in as they were left when the app was last closed.
        /// </summary>
        public MainViewModel(
            INavigationService navigationService,
            IBackendAvailabilityService backendAvailabilityService,
            IWorkspaceSelectionService workspaceSelectionService,
            IBackendSessionService? backendSession = null,
            IWorkspaceDataModeService? dataMode = null)
        {
            //this.boardViewModelFactory = boardViewModelFactory;
            //this.dataProvider = dataProvider;
            this._navigationService = navigationService;
            this._backendAvailabilityService = backendAvailabilityService;
            this._workspaceSelectionService = workspaceSelectionService;
            _backendSession = backendSession;
            ShowAccountNavigation = dataMode?.IsLocalOnly != true;
            InitializeSwitcherPaging();
            //this._appNotificationService = appNotificationService;
            //this._dialogService = dialogService;

            NewBoardCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(NewBoard, () => true);
            EditBoardCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(EditBoard, () => CurrentBoard != null);
            SaveBoardCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(SaveBoard, () => true);
            CancelSaveBoardCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(CancelSaveBoard, () => true);
            DeleteBoardCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(DeleteBoard, () => CurrentBoard != null);
            OpenSettingsCommand = new AsyncRelayCommand(OpenSettingsDialog, () => true);
            OpenCalendarCommand = new AsyncRelayCommand(OpenCalendarDialog, () => true);
            OpenBoardListCommand = new AsyncRelayCommand(OpenBoardListDialog, () => true);

            NavigationViewItemInvokedCommand =
               new AsyncRelayCommand<string>(OnNavigationViewItemInvoked);

            _workspaceSelectionService.SelectedWorkspaceChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(SelectedWorkspace));
                OnPropertyChanged(nameof(SelectedWorkspaceName));
                ReconcileWorkspaceSwitcherCurrent();
            };

            //InitializeBoards();
        }

        public ObservableCollection<WorkspaceDto> Workspaces => _workspaceSelectionService.Workspaces;

        public ObservableCollection<WorkspaceItemViewModel> WorkspaceSwitcherItems { get; } = [];

        public WorkspaceDto? SelectedWorkspace
        {
            get => _workspaceSelectionService.SelectedWorkspace;
            set => _ = _workspaceSelectionService.SelectWorkspaceAsync(value);
        }

        public string SelectedWorkspaceName => SelectedWorkspace?.Name ?? "Workspace";

        public string WorkspaceSwitcherSearchText
        {
            get => _workspaceSwitcherSearchText;
            set
            {
                if (SetProperty(ref _workspaceSwitcherSearchText, value))
                {
                    if (UsesPagedWorkspaceSwitcher) _ = UiTask.ObserveAsync(QueueSwitcherQueryAsync());
                    else ApplyWorkspaceSwitcherFilter();
                }
            }
        }

        public bool ShowWorkspaceSwitcherSearch => UsesPagedWorkspaceSwitcher || Workspaces.Count > 5;

        public bool IsWorkspaceSwitcherEmpty => WorkspaceSwitcherItems.Count == 0
            && (!UsesPagedWorkspaceSwitcher || !WorkspaceSwitcherPages.IsLoading && !WorkspaceSwitcherPages.HasError);

        public string WorkspaceSwitcherHeading => _backendAvailabilityService.IsCloudMode
            ? "Cloud workspaces"
            : "Local workspaces";

        public bool ShowAccountNavigation { get; }

        public string WorkspaceSwitcherDescription => !ShowAccountNavigation
            ? "Stored on this device."
            : !_backendAvailabilityService.IsCloudMode
            ? "Stored on this device. Cloud plan limits do not apply."
            : _backendSession?.UsesServerSignIn == true
                ? "Stored on your server and subject to its limits."
                : "Stored in Kanban cloud and subject to your plan limits.";

        public string WorkspaceOperationStatus => _workspaceSelectionService.StatusText;

        public string? LastWorkspaceOperationErrorCode => _workspaceSelectionService.LastOperationErrorCode;

        public Task SelectWorkspaceAsync(WorkspaceDto workspace) => _workspaceSelectionService.SelectWorkspaceAsync(workspace);

        public async Task InitializeWorkspacesAsync()
        {
            await _workspaceSelectionService.InitializeAsync();
            OnPropertyChanged(nameof(Workspaces));
            OnPropertyChanged(nameof(SelectedWorkspace));
            OnPropertyChanged(nameof(SelectedWorkspaceName));
            if (!UsesPagedWorkspaceSwitcher) PrepareWorkspaceSwitcher();
        }

        public Task CreateWorkspaceAsync(string? name) =>
            string.IsNullOrWhiteSpace(name)
                ? Task.CompletedTask
                : CreateWorkspaceCoreAsync(name, null);

        public Task CreateWorkspaceAsync(string? name, string? description) =>
            string.IsNullOrWhiteSpace(name)
                ? Task.CompletedTask
                : CreateWorkspaceCoreAsync(name, description);

        private async Task CreateWorkspaceCoreAsync(string name, string? description)
        {
            await _workspaceSelectionService.CreateWorkspaceAsync(name, description);
            OnPropertyChanged(nameof(Workspaces));
            OnPropertyChanged(nameof(SelectedWorkspace));
            OnPropertyChanged(nameof(SelectedWorkspaceName));
            if (!UsesPagedWorkspaceSwitcher) PrepareWorkspaceSwitcher();
        }

        public void PrepareWorkspaceSwitcher()
        {
            if (UsesPagedWorkspaceSwitcher)
            {
                _ = UiTask.ObserveAsync(QueueSwitcherQueryAsync());
                OnPropertyChanged(nameof(ShowWorkspaceSwitcherSearch));
                OnPropertyChanged(nameof(WorkspaceSwitcherHeading));
                OnPropertyChanged(nameof(WorkspaceSwitcherDescription));
                return;
            }

            if (!ShowWorkspaceSwitcherSearch && !string.IsNullOrEmpty(_workspaceSwitcherSearchText))
            {
                _workspaceSwitcherSearchText = string.Empty;
                OnPropertyChanged(nameof(WorkspaceSwitcherSearchText));
            }

            OnPropertyChanged(nameof(ShowWorkspaceSwitcherSearch));
            OnPropertyChanged(nameof(WorkspaceSwitcherHeading));
            OnPropertyChanged(nameof(WorkspaceSwitcherDescription));
            ApplyWorkspaceSwitcherFilter();
        }

        public void ClearWorkspaceSwitcherSearch()
        {
            WorkspaceSwitcherSearchText = string.Empty;
        }

        private void ApplyWorkspaceSwitcherFilter()
        {
            var search = WorkspaceSwitcherSearchText.Trim();
            var selectedWorkspaceId = SelectedWorkspace?.Id;
            var matches = Workspaces
                .Where(workspace => workspace.ArchivedAt is null)
                .Where(workspace => string.IsNullOrWhiteSpace(search) ||
                                    workspace.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                                    workspace.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(workspace => workspace.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(workspace => new WorkspaceItemViewModel(workspace, workspace.Id == selectedWorkspaceId))
                .ToList();

            WorkspaceSwitcherItems.Clear();
            foreach (var workspace in matches)
            {
                WorkspaceSwitcherItems.Add(workspace);
            }

            OnPropertyChanged(nameof(IsWorkspaceSwitcherEmpty));
        }

        private void ReconcileWorkspaceSwitcherCurrent()
        {
            var selectedWorkspaceId = SelectedWorkspace?.Id;
            foreach (var item in WorkspaceSwitcherItems)
            {
                item.IsCurrent = item.Id == selectedWorkspaceId;
            }
        }

        private Task OnNavigationViewItemInvoked(string? parameter)
        {
            return TryNavigateFromTagAsync(parameter);
        }

        public async Task<bool> EnsureInitialRemoteAccessAsync()
        {
            try
            {
                return await EnsureBackendAvailableAsync();
            }
            catch
            {
                return false;
            }
        }

        public async Task<bool> TryNavigateFromTagAsync(string? parameter)
        {
            if (string.IsNullOrWhiteSpace(parameter))
            {
                return false;
            }

            return await NavigateFromTagAsync(parameter);
        }

        private Task<bool> NavigateFromTagAsync(string parameter)
        {
            if (!TryConvertTagToPageKey(parameter, out var pageKey))
            {
                return Task.FromResult(false);
            }

            _navigationService.NavigateTo(pageKey);
            return Task.FromResult(true);
        }

        private async Task<bool> EnsureBackendAvailableAsync()
        {
            if (!_backendAvailabilityService.IsCloudMode)
            {
                return true;
            }

            var backend = await _backendAvailabilityService.CheckAsync();
            if (backend.IsAvailable)
            {
                return true;
            }

            _navigationService.NavigateTo(NavigationPageKeys.BoardsPage);
            return false;
        }

        private static bool TryConvertTagToPageKey(string tag, out NavigationPageKeys pageKey)
        {
            pageKey = tag switch
            {
                "Home" => NavigationPageKeys.HomePage,
                "Workspaces" => NavigationPageKeys.WorkspacesPage,
                "Overview" => NavigationPageKeys.MyPlatePage,
                "Boards" => NavigationPageKeys.BoardsPage,
                "Lists" => NavigationPageKeys.ListsPage,
                "Calendar" => NavigationPageKeys.CalendarPage,
                "Scheduler" => NavigationPageKeys.SchedulerPage,
                "MicrosoftTodo" => NavigationPageKeys.MicrosoftTodoPage,
                "AiAssistant" => NavigationPageKeys.AiAssistantPage,
                _ => default
            };

            return tag is "Home"
                or "Workspaces"
                or "Overview"
                or "Boards"
                or "Lists"
                or "Calendar"
                or "Scheduler"
                or "MicrosoftTodo"
                or "AiAssistant";
        }


        /// <summary>
        /// List of all boards
        /// </summary>
        public ObservableCollection<BoardViewModel> BoardList
        {
            get => _boardList;
            set => SetProperty(ref _boardList, value);
        }

        /// <summary>
        /// Currently selected board
        /// </summary>
        public BoardViewModel? CurrentBoard
        {
            get => _currentBoard;
            set { _currentBoard = value; OnPropertyChanged(); }
        }

        public string BoardEditorTitle
        {
            get => _boardEditorTitle;
            set => SetProperty(ref _boardEditorTitle, value);
        }

        //public IAdaptiveClient<IServiceManifest> DataProvider
        //{
        //    get => dataProvider;
        //}

        //public IAppNotificationService AppNotificationService
        //{
        //    get => _appNotificationService;
        //}

        public async void NewBoard()
        {
            //var dialogOpen = _dialogService.CheckForOpenDialog();
            //if (!dialogOpen)
            //{
            //    BoardEditorTitle = "New Board";

            //    BoardViewModel newBoard = boardViewModelFactory(
            //        new PresentationBoard(new BoardDTO()),
            //        _appNotificationService);

            //    _tmpBoard = CurrentBoard;            // Workaround for this issue.  Don't remove this line till it's fixed. https://github.com/microsoft/microsoft-ui-xaml/issues/1200
            //    if (_tmpBoard != null)
            //    {
            //        _oldBoardName = _tmpBoard.Board.Name;
            //        _oldBoardNotes = _tmpBoard.Board.Notes;
            //    }

            //    CurrentBoard = null;                // Workaround for this issue.  Don't remove this line till it's fixed. https://github.com/microsoft/microsoft-ui-xaml/issues/1200
            //    CurrentBoard = newBoard;
            //    // Don't add to BoardList here.  Wait till user saves.

            //    await _dialogService.ShowEditBoardDialog(this);
            //}
        }

        public async void EditBoard()
        {
            //BoardEditorTitle = "Edit Board";

            //_tmpBoard = CurrentBoard;
            //_oldBoardName = _tmpBoard.Board.Name;
            //_oldBoardNotes = _tmpBoard.Board.Notes;

            //await _dialogService.ShowEditBoardDialog(this);
        }

        public void SaveBoard()
        {
            //if (CurrentBoard.Board == null)
            //    return;
            //if (string.IsNullOrEmpty(CurrentBoard.Board.Name))
            //    return;
            //if (string.IsNullOrEmpty(CurrentBoard.Board.Notes))
            //    return;

            //BoardDto dto = CurrentBoard.Board.ToBoardDTO();
            //bool isNew = dto.Id == 0;
            //RowOpResult<BoardDto> result = null;

            //// Add board to db and collection
            //result = dataProvider.Call(x => x.BoardServices.SaveBoard(dto));

            //if (isNew && result.Success)
            //{
            //    CurrentBoard.Board.ID = result.Entity.Id;
            //    BoardList.Add(CurrentBoard);
            //    dataProvider.Call(x => x.BoardServices.CreateColumns(CurrentBoard.Board.ID));

            //    // Set columns to collection
            //    CurrentBoard.Columns.Clear();
            //    var columns = dataProvider.Call(x => x.BoardServices.GetColumns(CurrentBoard.Board.ID));
            //    for (int i = 0; i < columns.Count; i++)
            //    {
            //        CurrentBoard.Columns.Add(new PresentationColumn(
            //            columns.Find(x => x.Position == i)));
            //    }
            //}

            //_appNotificationService.DisplayNotificationAsync(
            //    result.Success ? "Board saved successfully" : result.ErrorMessage,
            //    MessageDuration);
        }

        public void CancelSaveBoard()
        {
            // BUG: Currently _tmpBoard still holds edited version?
            if (CurrentBoard != null)
            {
                CurrentBoard.Board.Name = "";
                CurrentBoard.Board.Notes = "";
            }

            CurrentBoard = null;
            CurrentBoard = TmpBoard;

            // hack
            if (CurrentBoard != null)
            {
                CurrentBoard.Board.Name = _oldBoardName;
                CurrentBoard.Board.Notes = _oldBoardNotes;
            }
        }

        public void DeleteBoard()
        {
            //if (CurrentBoard == null)
            //    return;

            //dataProvider.Call(x => x.BoardServices.DeleteBoard(CurrentBoard.Board.ID));
            //BoardList.Remove(CurrentBoard);

            //CurrentBoard.Board.Name = ""; // uwp bug
            //CurrentBoard.Board.Notes = ""; // uwp bug
            //CurrentBoard = null; // uwp bug
            //CurrentBoard = BoardList.LastOrDefault();
        }

        internal void SetCurrentBoardOnClose()
        {
            if (BoardList.Count == 0)
                CurrentBoard = null; // Displays NoBoardsView after
            else
            {
                CurrentBoard = null;
                CurrentBoard = TmpBoard;
            }
        }

        public async Task OpenSettingsDialog()
        {
            //await _dialogService.ShowSettingsDialog();
        }

        public async Task OpenCalendarDialog()
        {
            //if (CurrentBoard != null)
            //    await _dialogService.ShowCalendarDialog(this);
        }

        public async Task OpenBoardListDialog()
        {
            //await _dialogService.ShowBoardListDialog(this);
        }
    }
}
