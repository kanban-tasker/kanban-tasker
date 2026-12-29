using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.Presentation.ViewModels
{
    public sealed partial class MyPlateViewModel : Observable
    {
        private readonly IBoardServices _boardServices;
        private readonly ITaskServices _taskServices;
        private readonly IAgendaService _agendaService;
        private readonly ISettingsService _settings;
        private string _query = string.Empty;
        private string _selectedPriority = "All";
        private string _selectedBoard = "All";
        private TaskCalendarItem? _selectedTask;
        private bool _includeArchived;
        private string _loadErrorMessage = string.Empty;
        private bool _isLoading;

        public MyPlateViewModel(
            IBoardServices boardServices,
            ITaskServices taskServices,
            IAgendaService agendaService,
            ISettingsService settings,
            AgendaTaskEditorViewModel taskEditor,
            IBackendSessionService? backendSession = null,
            IWorkspaceSelectionService? workspaceSelection = null)
        {
            _boardServices = boardServices;
            _taskServices = taskServices;
            _agendaService = agendaService;
            _settings = settings;
            TaskEditor = taskEditor;
            TaskEditor.TaskChanged += async (_, _) => await RefreshAsync();
            TaskEditor.Closed += (_, _) => SelectedTask = null;
            PriorityOptions = ["All", "None", "Low", "Medium", "High", "Critical"];
            LoadedCommand = new AsyncRelayCommand(RefreshAsync);
            InitializePaging(backendSession, workspaceSelection);
        }

        public ICommand LoadedCommand { get; }
        public AgendaTaskEditorViewModel TaskEditor { get; }
        public ObservableCollection<TaskCalendarItem> Tasks { get; } = [];
        public ObservableCollection<string> BoardOptions { get; } = ["All"];
        public ObservableCollection<string> PriorityOptions { get; }
        public List<BoardDto> Boards { get; private set; } = [];

        public void UpdateTimeStatus()
        {
            foreach (var item in Tasks)
            {
                item.UpdateTimeStatus();
            }
        }

        public TaskCalendarItem? SelectedTask
        {
            get => _selectedTask;
            set => SetProperty(ref _selectedTask, value);
        }

        public string LoadErrorMessage
        {
            get => _loadErrorMessage;
            private set
            {
                if (SetProperty(ref _loadErrorMessage, value))
                {
                    OnPropertyChanged(nameof(HasLoadError));
                    NotifyTaskDisplayStateChanged();
                }
            }
        }

        public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadErrorMessage);

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    NotifyTaskDisplayStateChanged();
                }
            }
        }

        public bool ShowEmptyState => !IsLoading && !HasLoadError && Tasks.Count == 0;

        public bool ShowTaskList => !IsLoading && Tasks.Count > 0;

        public string Query
        {
            get => _query;
            set
            {
                if (SetProperty(ref _query, value))
                {
                    _ = RefreshAsync();
                }
            }
        }

        public string SelectedPriority
        {
            get => _selectedPriority;
            set
            {
                if (SetProperty(ref _selectedPriority, value))
                {
                    _ = RefreshAsync();
                }
            }
        }

        public string SelectedBoard
        {
            get => _selectedBoard;
            set
            {
                if (SetProperty(ref _selectedBoard, value))
                {
                    _ = RefreshAsync();
                }
            }
        }

        public bool IncludeArchived
        {
            get => _includeArchived;
            set
            {
                if (SetProperty(ref _includeArchived, value))
                {
                    _ = RefreshAsync();
                }
            }
        }

        public void Refresh()
        {
            if (UsesAgendaPaging) { _ = RefreshAsync(); return; }
            if (_pageWorkspace is { IsLoaded: false }) { _ = RefreshAsync(); return; }
            var current = BeginLocalSnapshot();
            IsLoading = true;
            try
            {
                LoadErrorMessage = string.Empty;
                ApplySnapshot(BuildSnapshotAsync(current).GetAwaiter().GetResult());
            }
            catch (Exception) when (!current()) { }
            catch (CloudWorkspaceAccessRequiredException ex)
            {
                ClearTasks();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudWorkspaceSignInRequiredException ex)
            {
                ClearTasks();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                ClearTasks();
                LoadErrorMessage = $"My Plate could not load agenda data. {ex.Message}";
            }
            catch (Exception ex)
            {
                ClearTasks();
                LoadErrorMessage = $"My Plate could not load agenda data. {ex.Message}";
            }
            finally
            {
                if (current()) IsLoading = false;
            }
        }

        public async Task RefreshAsync()
        {
            if (UsesAgendaPaging) { await RefreshPagedTasksAsync(); return; }
            var current = BeginLocalSnapshot(allowWorkspaceInitialization: true);
            IsLoading = true;
            try
            {
                LoadErrorMessage = string.Empty;
                await Services.LocalAgendaBootstrap.InitializeAsync(_pageWorkspace, current);
                current = BeginLocalSnapshot();
                var snapshot = await BuildSnapshotAsync(current);
                if (current()) ApplySnapshot(snapshot);
            }
            catch (Exception) when (!current()) { }
            catch (CloudWorkspaceAccessRequiredException ex)
            {
                ClearTasks();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudWorkspaceSignInRequiredException ex)
            {
                ClearTasks();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                ClearTasks();
                LoadErrorMessage = $"My Plate could not load agenda data. {ex.Message}";
            }
            catch (Exception ex)
            {
                ClearTasks();
                LoadErrorMessage = $"My Plate could not load agenda data. {ex.Message}";
            }
            finally
            {
                if (current()) IsLoading = false;
            }
        }

        private long _localReadGeneration;

        private Func<bool> BeginLocalSnapshot(bool allowWorkspaceInitialization = false)
        {
            var generation = ++_localReadGeneration;
            var workspace = _pageWorkspace?.CurrentWorkspaceId;
            var initializing = allowWorkspaceInitialization && workspace is null && _pageWorkspace is { IsLoaded: false };
            var account = _pageSession?.GetRememberedUser()?.Id;
            var authentication = _pageSession?.AuthenticationGeneration;
            return () => generation == _localReadGeneration && !UsesAgendaPaging &&
                (initializing || _pageWorkspace?.CurrentWorkspaceId == workspace) && _pageSession?.GetRememberedUser()?.Id == account &&
                _pageSession?.AuthenticationGeneration == authentication;
        }

        private async Task<MyPlateSnapshot> BuildSnapshotAsync(Func<bool> current)
        {
            if (!current()) throw new OperationCanceledException("The local agenda owner changed.");
            var local = _agendaService is Services.IClientLocalAgendaScopeFactory factory ? factory.CaptureLocalScope() : _agendaService;
            var scope = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? AgendaScope.All : AgendaScope.Current;
            var selectedBoard = SelectedBoard;
            var agenda = await local.GetMyPlateAsync(new AgendaQuery
            {
                Scope = scope,
                Query = Query,
                IncludeArchived = IncludeArchived,
                Priority = SelectedPriority == "All" ? string.Empty : SelectedPriority
            });
            if (!current()) throw new OperationCanceledException("The local agenda owner changed.");
            var boards = agenda.Boards.ToList();
            var selectedBoardId = boards.FirstOrDefault(board => board.Name == selectedBoard)?.Id;
            var tasks = agenda.Tasks
                .Where(task => selectedBoardId == null || task.BoardId == selectedBoardId)
                .Select(task => new TaskCalendarItem(task, string.IsNullOrWhiteSpace(task.BoardName) ? "Unknown board" : task.BoardName, task.WorkspaceName))
                .OrderBy(item => PriorityRank(item.Priority))
                .ThenBy(item => item.DueAt ?? DateTimeOffset.MaxValue)
                .ThenBy(item => item.ContextName)
                .ToList();

            return new MyPlateSnapshot(boards, tasks);
        }

        private void ApplySnapshot(MyPlateSnapshot snapshot)
        {
            Boards = snapshot.Boards;
            BoardOptions.Clear();
            BoardOptions.Add("All");
            foreach (var board in Boards.OrderBy(board => board.Name))
            {
                BoardOptions.Add(board.Name);
            }

            Tasks.Clear();
            foreach (var task in snapshot.Tasks)
            {
                Tasks.Add(task);
            }

            NotifyTaskDisplayStateChanged();
        }

        private void ClearTasks()
        {
            Tasks.Clear();
            NotifyTaskDisplayStateChanged();
        }

        private void NotifyTaskDisplayStateChanged()
        {
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(ShowTaskList));
        }

        public void ArchiveTask(TaskCalendarItem item)
        {
            _taskServices.ArchiveTask(item.Task.Id);
            Refresh();
        }

        public void MoveTaskToTop(TaskCalendarItem item)
        {
            _taskServices.MoveTaskToTop(item.Task.Id);
            Refresh();
        }

        public Task OpenTaskAsync(TaskCalendarItem item)
        {
            SelectedTask = item;
            return TaskEditor.OpenAsync(item);
        }

        private sealed record MyPlateSnapshot(List<BoardDto> Boards, List<TaskCalendarItem> Tasks);

        private static int PriorityRank(string priority) => priority switch
        {
            "Critical" => 0,
            "High" => 1,
            "Medium" => 2,
            "Low" => 3,
            "None" => 4,
            _ => 5
        };
    }
}
