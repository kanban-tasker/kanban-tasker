using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace KanbanTasker.Presentation.ViewModels
{
    public sealed partial class TaskScheduleViewModel : Observable
    {
        private readonly IBoardServices _boardServices;
        private readonly ITaskServices _taskServices;
        private readonly IListServices _listServices;
        private readonly IAgendaService _agendaService;
        private readonly IMicrosoftTodoSyncService _todoSyncService;
        private readonly ISettingsService _settings;
        private DateTimeOffset _selectedDate = DateTimeOffset.Now;
        private TaskCalendarItem? _selectedTask;
        private string _clockText = string.Empty;
        private string _loadErrorMessage = string.Empty;
        private bool _isLoading;
        private long _localReadGeneration;

        public TaskScheduleViewModel(
            IBoardServices boardServices,
            ITaskServices taskServices,
            IListServices listServices,
            IAgendaService agendaService,
            IMicrosoftTodoSyncService todoSyncService,
            ISettingsService settings,
            AgendaTaskEditorViewModel taskEditor,
            IBackendSessionService? backendSession = null,
            IWorkspaceSelectionService? workspaceSelection = null,
            KanbanApiClient? apiClient = null,
            IApiAccessTokenProvider? tokenProvider = null)
        {
            _boardServices = boardServices;
            _taskServices = taskServices;
            _listServices = listServices;
            _agendaService = agendaService;
            _todoSyncService = todoSyncService;
            _settings = settings;
            TaskEditor = taskEditor;
            InitializePaging(backendSession, workspaceSelection, apiClient, tokenProvider);
            OpenTaskCommand = new AsyncRelayCommand<TaskCalendarItem>(OpenTaskAsync, item => item != null, AsyncRelayCommandOptions.AllowConcurrentExecutions);
            TaskEditor.TaskChanged += async (_, _) => await RefreshAsync();
            TaskEditor.Closed += (_, _) => SelectedTask = null;
            SelectedDateTasks.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(SelectedDateTaskCountText));
                NotifySelectedDateDisplayStateChanged();
            };
            TodayTasks.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(TodayTaskCountText));
                NotifyTodayDisplayStateChanged();
            };
        }

        public ObservableCollection<TaskCalendarItem> AllTasks { get; } = [];
        public AgendaTaskEditorViewModel TaskEditor { get; }
        public IAsyncRelayCommand<TaskCalendarItem> OpenTaskCommand { get; }

        public ObservableCollection<BoardDto> Boards { get; } = [];

        public ObservableCollection<TaskCalendarItem> SelectedDateTasks { get; } = [];

        public ObservableCollection<TaskCalendarItem> TodayTasks { get; } = [];

        public ObservableCollection<TaskListItemDto> ListItemsDueToday { get; } = [];

        public ObservableCollection<MicrosoftTodoTaskCacheDto> MicrosoftTodoTasks { get; } = [];
        public ObservableCollection<MicrosoftTodoTaskCacheDto> MicrosoftTodoTodayTasks { get; } = [];
        public ObservableCollection<MicrosoftTodoTaskCacheDto> MicrosoftTodoImportantTasks { get; } = [];
        public ObservableCollection<MicrosoftTodoTaskCacheDto> MicrosoftTodoUpcomingTasks { get; } = [];
        public ObservableCollection<MicrosoftTodoTaskCacheDto> MicrosoftTodoAttentionTasks { get; } = [];

        public DateTimeOffset SelectedDate
        {
            get => _selectedDate;
            set
            {
                if (SetProperty(ref _selectedDate, value))
                {
                    OnPropertyChanged(nameof(SelectedDateHeading));
                    if (UsesAgendaPaging) _ = RefreshSelectedDatePageAsync();
                    else RefreshSelectedDateTasks();
                }
            }
        }

        public string SelectedDateHeading => SelectedDate.ToString("dddd, MMMM d");
        public string SelectedDateTaskCountText => UsesAgendaPaging ? PageCountText(DatePages) : FormatTaskCount(SelectedDateTasks.Count);
        public string TodayTaskCountText => UsesAgendaPaging ? PageCountText(TodayPages) : FormatTaskCount(TodayTasks.Count);
        public bool ShowSelectedDateEmptyState => !UsesAgendaPaging && !IsLoading && !HasLoadError && SelectedDateTasks.Count == 0;

        // The panel owns initial loading. Once rows exist, the list footer owns paging progress.
        public bool ShowSelectedDateLoading => UsesAgendaPaging
            ? SelectedDateTasks.Count == 0 && (IsLoading || DatePages.IsLoading)
            : IsLoading;

        public bool ShowSelectedDateTaskList => UsesAgendaPaging
            ? !ShowSelectedDateLoading
            : !IsLoading && !HasLoadError && SelectedDateTasks.Count > 0;

        private static string FormatTaskCount(int count) => count == 1 ? "1 task" : $"{count} tasks";

        public TaskCalendarItem? SelectedTask
        {
            get => _selectedTask;
            set => SetProperty(ref _selectedTask, value);
        }

        public string ClockText
        {
            get => _clockText;
            set => SetProperty(ref _clockText, value);
        }

        public string LoadErrorMessage
        {
            get => _loadErrorMessage;
            private set
            {
                if (SetProperty(ref _loadErrorMessage, value))
                {
                    OnPropertyChanged(nameof(HasLoadError));
                    NotifyTodayDisplayStateChanged();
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
                    RefreshAgendaCommand.NotifyCanExecuteChanged();
                    NotifyTodayDisplayStateChanged();
                }
            }
        }

        public bool ShowTodayEmptyState => !IsLoading && !HasLoadError && TodayTasks.Count == 0
            && (!UsesAgendaPaging || TodayPages is { IsComplete: true, HasError: false, IsLoading: false, TotalCount: 0 });

        public bool ShowTodayTaskList => UsesAgendaPaging
            ? !ShowTodayEmptyState
            : !IsLoading && TodayTasks.Count > 0;

        public void Refresh()
        {
            if (UsesAgendaPaging) { _ = RefreshPagedAgendaAsync(); return; }
            if (_pagingWorkspace is { IsLoaded: false }) { _ = RefreshAsync(); return; }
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
                ClearAgendaCollections();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudWorkspaceSignInRequiredException ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = $"Today could not load agenda data. {ex.Message}";
            }
            catch (Exception ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = $"Today could not load agenda data. {ex.Message}";
            }
            finally
            {
                if (current()) IsLoading = false;
            }
        }

        public async Task RefreshAsync()
        {
            if (UsesAgendaPaging) { await RefreshPagedAgendaAsync(); return; }
            var current = BeginLocalSnapshot(allowWorkspaceInitialization: true);
            IsLoading = true;
            try
            {
                LoadErrorMessage = string.Empty;
                await Services.LocalAgendaBootstrap.InitializeAsync(_pagingWorkspace, current);
                current = BeginLocalSnapshot();
                var snapshot = await BuildSnapshotAsync(current);
                if (current()) ApplySnapshot(snapshot);
            }
            catch (Exception) when (!current()) { }
            catch (CloudWorkspaceAccessRequiredException ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudWorkspaceSignInRequiredException ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = ex.Message;
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = $"Today could not load agenda data. {ex.Message}";
            }
            catch (Exception ex)
            {
                ClearAgendaCollections();
                LoadErrorMessage = $"Today could not load agenda data. {ex.Message}";
            }
            finally
            {
                if (current()) IsLoading = false;
            }
        }

        private Func<bool> BeginLocalSnapshot(bool allowWorkspaceInitialization = false)
        {
            var generation = ++_localReadGeneration;
            var workspace = _pagingWorkspace?.CurrentWorkspaceId;
            var initializing = allowWorkspaceInitialization && workspace is null && _pagingWorkspace is { IsLoaded: false };
            var account = _pagingSession?.GetRememberedUser()?.Id;
            var authentication = _pagingSession?.AuthenticationGeneration;
            return () => generation == _localReadGeneration && !UsesAgendaPaging &&
                (initializing || _pagingWorkspace?.CurrentWorkspaceId == workspace) && _pagingSession?.GetRememberedUser()?.Id == account &&
                _pagingSession?.AuthenticationGeneration == authentication;
        }

        private async Task<TaskScheduleSnapshot> BuildSnapshotAsync(Func<bool> current)
        {
            void Verify() { if (!current()) throw new OperationCanceledException("The local agenda owner changed."); }
            Verify();
            var localBoards = Services.LocalTaskScope.CaptureBoards(_boardServices, _pagingWorkspace?.CurrentWorkspaceId);
            var agenda = _agendaService is Services.IClientLocalAgendaScopeFactory factory ? factory.CaptureLocalScope() : _agendaService;
            var boardsResult = await RunExpectedCloudReadAsync(() => { Verify(); return localBoards.GetBoards(); });
            Verify();
            if (boardsResult.Exception != null)
            {
                throw boardsResult.Exception;
            }

            var boards = boardsResult.Value ?? [];
            var scope = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? AgendaScope.All : AgendaScope.Current;
            var today = DateTimeOffset.Now;
            var calendar = await agenda.GetCalendarAsync(new AgendaQuery
            {
                Scope = scope,
                Date = today,
                From = today.AddYears(-1),
                To = today.AddYears(1)
            });
            Verify();
            var todayAgenda = await agenda.GetTodayAsync(new AgendaQuery
            {
                Scope = scope,
                Date = today
            });
            Verify();
            var items = calendar.Tasks
                .Select(task => new TaskCalendarItem(task, string.IsNullOrWhiteSpace(task.BoardName) ? "Unknown board" : task.BoardName, task.WorkspaceName))
                .OrderBy(item => item.DueAt)
                .ToList();

            var todo = BuildMicrosoftTodoSnapshot();
            return new TaskScheduleSnapshot(boards, items, todayAgenda.ListItemsDueToday, todo);
        }

        private void ApplySnapshot(TaskScheduleSnapshot snapshot)
        {
            Boards.Clear();
            foreach (var board in snapshot.Boards)
            {
                Boards.Add(board);
            }

            AllTasks.Clear();
            foreach (var item in snapshot.AllTasks)
            {
                AllTasks.Add(item);
            }

            ListItemsDueToday.Clear();
            foreach (var item in snapshot.ListItemsDueToday)
            {
                ListItemsDueToday.Add(item);
            }

            ApplyMicrosoftTodoSnapshot(snapshot.MicrosoftTodo);
            RefreshTodayTasks();
            RefreshSelectedDateTasks();
            UpdateClock();
        }

        private void ClearAgendaCollections()
        {
            AllTasks.Clear();
            SelectedDateTasks.Clear();
            TodayTasks.Clear();
            ListItemsDueToday.Clear();
            NotifyTodayDisplayStateChanged();
        }

        public async Task<bool> AddTaskAsync(
            BoardDto board,
            string column,
            string title,
            string description,
            string priority,
            DateTimeOffset? dueDate,
            TimeSpan? dueTime,
            string reminderTime)
        {
            if (board == null || string.IsNullOrWhiteSpace(title))
            {
                return false;
            }

            var dueAt = TaskDatePresentation.ResolveLocalDateAndTime(dueDate, dueTime ?? TimeSpan.FromHours(17));
            var workspaceId = _pagingWorkspace?.CurrentWorkspaceId;
            var localTasks = Services.LocalTaskScope.Capture(_taskServices, workspaceId);
            var localBoards = Services.LocalTaskScope.CaptureBoards(_boardServices, workspaceId);
            bool IsCurrentLocalScope() => !UsesAgendaPaging && _pagingWorkspace?.CurrentWorkspaceId == workspaceId;
            var columns = await Task.Run(() => localBoards.GetColumns(board.Id));
            if (!IsCurrentLocalScope()) throw new OperationCanceledException("The task destination changed.");
            var defaultColumn = string.IsNullOrWhiteSpace(column)
                ? columns.FirstOrDefault()?.ColumnName ?? "Open"
                : column;
            var task = new TaskDto
            {
                BoardId = board.Id,
                Title = title,
                Description = description ?? string.Empty,
                Category = defaultColumn,
                ColorKey = string.IsNullOrWhiteSpace(priority) ? "Low" : priority,
                DueAt = dueAt,
                DueDate = dueDate?.ToString("d") ?? string.Empty,
                TimeDue = dueTime?.ToString(@"hh\:mm") ?? string.Empty,
                ReminderTime = string.IsNullOrWhiteSpace(reminderTime) ? "None" : reminderTime,
                DateCreated = DateTimeOffset.Now.ToString("O")
            };

            var result = await Task.Run(() => localTasks.SaveTask(task));
            if (!IsCurrentLocalScope()) throw new OperationCanceledException("The task destination changed.");
            if (!result.Success)
            {
                return false;
            }

            await RefreshAsync();
            return true;
        }

        public async Task OpenTaskAsync(TaskCalendarItem? item)
        {
            if (item == null)
            {
                return;
            }

            SelectedTask = item;
            await TaskEditor.OpenAsync(item);
        }

        public void UpdateClock()
        {
            ClockText = DateTimeOffset.Now.ToString("h:mm:ss tt");
            foreach (var item in SelectedDateTasks.Concat(TodayTasks).Distinct())
            {
                item.UpdateTimeStatus();
            }
        }

        public async Task<string[]> GetColumnNamesAsync(int boardId)
        {
            if (UsesAgendaPaging) throw new InvalidOperationException("Use the paged column selector for cloud tasks.");
            var workspace = _pagingWorkspace?.CurrentWorkspaceId;
            var local = Services.LocalTaskScope.CaptureBoards(_boardServices, workspace);
            var columns = await Task.Run(() => local.GetColumns(boardId));
            if (UsesAgendaPaging || _pagingWorkspace?.CurrentWorkspaceId != workspace)
                throw new OperationCanceledException("The task destination changed.");
            return columns
                .OrderBy(column => column.Position)
                .Select(column => column.ColumnName)
                .ToArray();
        }

        private void RefreshSelectedDateTasks()
        {
            SelectedDateTasks.Clear();
            foreach (var item in AllTasks.Where(IsOnSelectedDate))
            {
                SelectedDateTasks.Add(item);
            }
        }

        private void RefreshTodayTasks()
        {
            TodayTasks.Clear();
            var today = DateTimeOffset.Now.Date;
            foreach (var item in AllTasks.Where(item => item.CalendarDate == today))
            {
                TodayTasks.Add(item);
            }

            NotifyTodayDisplayStateChanged();
        }

        private void NotifySelectedDateDisplayStateChanged()
        {
            OnPropertyChanged(nameof(ShowSelectedDateLoading));
            OnPropertyChanged(nameof(ShowSelectedDateTaskList));
            OnPropertyChanged(nameof(ShowSelectedDateEmptyState));
        }

        private void NotifyTodayDisplayStateChanged()
        {
            NotifySelectedDateDisplayStateChanged();
            OnPropertyChanged(nameof(ShowTodayEmptyState));
            OnPropertyChanged(nameof(ShowTodayTaskList));
        }

        private void RefreshListItemsDueToday()
        {
            ListItemsDueToday.Clear();
            foreach (var item in BuildListItemsDueToday())
            {
                ListItemsDueToday.Add(item);
            }
        }

        private List<TaskListItemDto> BuildListItemsDueToday()
        {
            var today = DateTimeOffset.Now.Date;
            return _listServices.GetLists()
                .SelectMany(list =>
                {
                    foreach (var item in list.Items)
                    {
                        item.ListId = list.Id;
                        item.List = new TaskListDto
                        {
                            Id = list.Id,
                            Name = list.Name,
                            Notes = list.Notes,
                            ColorHex = list.ColorHex,
                            IconKey = list.IconKey,
                            SortOrder = list.SortOrder
                        };
                    }

                    return list.Items;
                })
                .Where(item => !item.IsCompleted && item.ArchivedAt == null && item.DueAt?.Date == today)
                .OrderBy(item => item.DueAt)
                .Take(6)
                .ToList();
        }

        private void RefreshMicrosoftTodoTasks()
        {
            ApplyMicrosoftTodoSnapshot(BuildMicrosoftTodoSnapshot());
        }

        private MicrosoftTodoHomeSnapshot BuildMicrosoftTodoSnapshot()
        {
            var empty = new MicrosoftTodoHomeSnapshot([], [], [], [], []);
            if (!_settings.Get("MicrosoftTodoShowOnHome", true))
            {
                return empty;
            }

            var today = DateTimeOffset.Now.Date;
            var tasks = _todoSyncService.GetCachedTasks()
                         .Where(task => !task.Status.Equals("completed", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
                         .ToList();
            var todayTasks = tasks.Where(task => task.DueAt?.Date == today).Take(4).ToList();
            var importantTasks = tasks.Where(task => task.Importance.Equals("high", StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
            var upcomingTasks = tasks.Where(task => task.DueAt?.Date > today).Take(4).ToList();
            var attentionTasks = Array.Empty<MicrosoftTodoTaskCacheDto>();
            var merged = todayTasks
                .Concat(importantTasks)
                .Concat(upcomingTasks)
                .Distinct()
                .ToList();
            return new MicrosoftTodoHomeSnapshot(merged, todayTasks, importantTasks, upcomingTasks, attentionTasks);
        }

        private void ApplyMicrosoftTodoSnapshot(MicrosoftTodoHomeSnapshot snapshot)
        {
            MicrosoftTodoTasks.Clear();
            MicrosoftTodoTodayTasks.Clear();
            MicrosoftTodoImportantTasks.Clear();
            MicrosoftTodoUpcomingTasks.Clear();
            MicrosoftTodoAttentionTasks.Clear();
            foreach (var item in snapshot.Today)
            {
                MicrosoftTodoTodayTasks.Add(item);
            }

            foreach (var item in snapshot.Important)
            {
                MicrosoftTodoImportantTasks.Add(item);
            }

            foreach (var item in snapshot.Upcoming)
            {
                MicrosoftTodoUpcomingTasks.Add(item);
            }

            foreach (var item in snapshot.Attention)
            {
                MicrosoftTodoAttentionTasks.Add(item);
            }

            foreach (var item in snapshot.All)
            {
                MicrosoftTodoTasks.Add(item);
            }
        }

        private bool IsOnSelectedDate(TaskCalendarItem item)
        {
            return item.CalendarDate == SelectedDate.Date;
        }

        private static Task<ExpectedCloudReadResult<T>> RunExpectedCloudReadAsync<T>(Func<T> read) =>
            Task.Run(() =>
            {
                try
                {
                    return new ExpectedCloudReadResult<T>(read(), null);
                }
                catch (Exception ex) when (ex is CloudWorkspaceSignInRequiredException or CloudWorkspaceAccessRequiredException or CloudSessionRefreshUnavailableException)
                {
                    return new ExpectedCloudReadResult<T>(default, ex);
                }
            });

        private sealed record TaskScheduleSnapshot(
            IReadOnlyList<BoardDto> Boards,
            IReadOnlyList<TaskCalendarItem> AllTasks,
            IReadOnlyList<TaskListItemDto> ListItemsDueToday,
            MicrosoftTodoHomeSnapshot MicrosoftTodo);

        private sealed record ExpectedCloudReadResult<T>(T? Value, Exception? Exception);

        private sealed record MicrosoftTodoHomeSnapshot(
            IReadOnlyList<MicrosoftTodoTaskCacheDto> All,
            IReadOnlyList<MicrosoftTodoTaskCacheDto> Today,
            IReadOnlyList<MicrosoftTodoTaskCacheDto> Important,
            IReadOnlyList<MicrosoftTodoTaskCacheDto> Upcoming,
            IReadOnlyList<MicrosoftTodoTaskCacheDto> Attention);
    }
}
