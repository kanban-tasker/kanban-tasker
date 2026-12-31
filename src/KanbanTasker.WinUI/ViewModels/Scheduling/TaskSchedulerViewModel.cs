using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using SharedRelayCommand = KanbanTasker.Shared.Base.RelayCommand;

namespace KanbanTasker.WinUI.ViewModels;

public sealed partial class TaskSchedulerViewModel : Observable
{
    private const string DisplayModeSettingKey = "Scheduler.DisplayMode";
    private const string ViewModeSettingKey = "Scheduler.ViewMode";
    private readonly IBoardServices _boardServices;
    private readonly ITaskServices _taskServices;
    private readonly IAgendaService _agendaService;
    private readonly ISettingsService _settings;
    private ScheduleViewMode _selectedViewMode = ScheduleViewMode.Week;
    private SchedulerViewOption _selectedViewOption;
    private ScheduleDisplayMode _selectedDisplayMode = ScheduleDisplayMode.All;
    private SchedulerDisplayModeOption _selectedDisplayModeOption;
    private DateTimeOffset _selectedDate = DateTimeOffset.Now;
    private TaskDto _currentTask = new();
    private string _paneTitle = "Edit Task";
    private string _paneSubtitle = string.Empty;
    private string _paneContext = string.Empty;
    private bool _isEditorOpen;
    private string _tagText = string.Empty;
    private bool _isLoading;
    private bool _isSaving;
    private bool _isOpeningEditor;
    private int _openEditorVersion;
    private string _loadErrorMessage = string.Empty;
    private string _queryText = string.Empty;
    private string _selectedPriority = "All";
    private bool _excludeCompleted;
    private DateTimeOffset? _editorDueDate;
    private DateTimeOffset? _editorStartDate;
    private DateTimeOffset? _editorEndDate;
    private TimeSpan _editorDueTime = DefaultScheduleTime;
    private TimeSpan _editorStartTime = DefaultScheduleTime;
    private TimeSpan _editorEndTime = DefaultScheduleTime.Add(TimeSpan.FromMinutes(30));
    private bool _isDueAllDay;
    private TimeZoneInfo _editorZone = TimeZoneInfo.Local;
    public string EditorTimeZoneLabel => $"Times in {_editorZone.DisplayName}";
    public int TodayDayNumber { get; private set; }
    private static int LocalDayNumber(TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date).DayNumber;

    private ScheduleDateSnapshot _dueSnapshot = new(null, null, default);
    private ScheduleDateSnapshot _startSnapshot = new(null, null, default);
    private ScheduleDateSnapshot _endSnapshot = new(null, null, default);
    private bool _hasLoaded;
    private int _refreshVersion;
    private CancellationTokenSource? _queuedRefreshCancellation;
    private CancellationTokenSource? _refreshCancellation;
    private ObservableCollection<ScheduleOccurrenceDto> _occurrences = [];
    private static readonly TimeSpan DefaultScheduleTime = new(9, 0, 0);

    public TaskSchedulerViewModel(
        IBoardServices boardServices,
        ITaskServices taskServices,
        IAgendaService agendaService,
        ISettingsService settings,
        IBackendSessionService? backendSession = null,
        IWorkspaceSelectionService? workspaceSelection = null,
        KanbanTasker.Api.Client.KanbanApiClient? apiClient = null,
        KanbanTasker.Api.Client.IApiAccessTokenProvider? tokenProvider = null,
        Func<TimeZoneInfo>? timeZoneProvider = null)
    {
        _boardServices = boardServices;
        _taskServices = taskServices;
        _agendaService = agendaService;
        _settings = settings;
        _timeZoneProvider = timeZoneProvider ?? (() => TimeZoneInfo.Local);
        TodayDayNumber = LocalDayNumber(_timeZoneProvider());
        ViewOptions =
        [
            new("Day", ScheduleViewMode.Day),
            new("Week", ScheduleViewMode.Week),
            new("Work week", ScheduleViewMode.WorkWeek),
            new("Month", ScheduleViewMode.Month)
        ];
        DisplayModeOptions =
        [
            new("Due tasks", ScheduleDisplayMode.DueTasks),
            new("Start dates", ScheduleDisplayMode.Starts),
            new("Work blocks", ScheduleDisplayMode.WorkBlocks),
            new("Schedule", ScheduleDisplayMode.All)
        ];
        _selectedViewOption = ResolveViewModeOption();
        _selectedViewMode = _selectedViewOption.Value;
        _selectedDisplayModeOption = ResolveDisplayModeOption();
        _selectedDisplayMode = _selectedDisplayModeOption.Value;
        SaveTaskCommand = new AsyncRelayCommand(SaveCurrentTaskAsync, CanSaveCurrentTask);
        CloseEditorCommand = new SharedRelayCommand(CloseEditor);
        ClearDueCommand = new SharedRelayCommand(ClearDueSchedule);
        ClearStartCommand = new SharedRelayCommand(ClearStartSchedule);
        ClearEndCommand = new SharedRelayCommand(ClearEndSchedule);
        OpenOccurrenceCommand = new AsyncRelayCommand<ScheduleOccurrenceDto>(OpenOccurrenceAsync,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        EmptySlotCommand = new AsyncRelayCommand<DateTimeOffset>(OpenNewTaskAtSlotAsync, CanOpenNewTaskAtSlot);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !UsesSchedulePaging || !SchedulePages.IsCoolingDown);
        InitializeSchedulePaging(backendSession, workspaceSelection, apiClient, tokenProvider);
        InitializeColumnPaging();
    }

    public ObservableCollection<ScheduleOccurrenceDto> Occurrences
    {
        get => _occurrences;
        private set => SetProperty(ref _occurrences, value);
    }

    public IReadOnlyList<SchedulerViewOption> ViewOptions { get; }
    public IReadOnlyList<SchedulerDisplayModeOption> DisplayModeOptions { get; }
    public ObservableCollection<string> ColumnNames { get; } = [];
    public ObservableCollection<string> ColorKeys { get; } = ["None", "Low", "Medium", "High", "Critical"];
    public ObservableCollection<string> PriorityFilters { get; } = ["All", "None", "Low", "Medium", "High", "Critical"];
    public ObservableCollection<string> ReminderTimes { get; } =
    [
        "None",
        "At Time of Due Date",
        "5 Minutes Before",
        "10 Minutes Before",
        "15 Minutes Before",
        "1 Hour Before",
        "2 Hours Before",
        "1 Day Before",
        "2 Days Before"
    ];

    public IAsyncRelayCommand SaveTaskCommand { get; }
    public ICommand CloseEditorCommand { get; }
    public ICommand ClearDueCommand { get; }
    public ICommand ClearStartCommand { get; }
    public ICommand ClearEndCommand { get; }
    public ICommand OpenOccurrenceCommand { get; }
    public IAsyncRelayCommand<DateTimeOffset> EmptySlotCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsScheduleResultComplete));
                OnPropertyChanged(nameof(IsBusy));
                SaveTaskCommand.NotifyCanExecuteChanged();
                EmptySlotCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(SchedulerActivityMessage));
                SaveTaskCommand.NotifyCanExecuteChanged();
                EmptySlotCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsBusy => IsLoading || IsSaving;

    public string SchedulerActivityMessage => IsSaving
        ? "Saving task…"
        : string.IsNullOrEmpty(SchedulePages.PreparationMessage)
            ? "Loading calendar…"
            : SchedulePages.PreparationMessage;

    public string LoadErrorMessage
    {
        get => _loadErrorMessage;
        private set
        {
            if (SetProperty(ref _loadErrorMessage, value))
            {
                OnPropertyChanged(nameof(IsScheduleResultComplete));
                OnPropertyChanged(nameof(HasLoadError));
            }
        }
    }

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadErrorMessage);

    public DateTimeOffset SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (SetProperty(ref _selectedDate, value))
            {
                Refresh();
            }
        }
    }

    public ScheduleViewMode SelectedViewMode
    {
        get => _selectedViewMode;
        set
        {
            if (SetProperty(ref _selectedViewMode, value))
            {
                _settings.Set(ViewModeSettingKey, value.ToString());
                _selectedViewOption = ViewOptions.First(option => option.Value == value);
                OnPropertyChanged(nameof(SelectedViewOption));
                Refresh();
            }
        }
    }

    public SchedulerViewOption SelectedViewOption
    {
        get => _selectedViewOption;
        set
        {
            if (value != null && SetProperty(ref _selectedViewOption, value))
            {
                SelectedViewMode = value.Value;
            }
        }
    }

    public ScheduleDisplayMode SelectedDisplayMode
    {
        get => _selectedDisplayMode;
        set
        {
            if (SetProperty(ref _selectedDisplayMode, value))
            {
                _settings.Set(DisplayModeSettingKey, value.ToString());
                _selectedDisplayModeOption = DisplayModeOptions.First(option => option.Value == value);
                OnPropertyChanged(nameof(SelectedDisplayModeOption));
                Refresh();
            }
        }
    }

    public SchedulerDisplayModeOption SelectedDisplayModeOption
    {
        get => _selectedDisplayModeOption;
        set
        {
            if (value != null && SetProperty(ref _selectedDisplayModeOption, value))
            {
                SelectedDisplayMode = value.Value;
            }
        }
    }

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (SetProperty(ref _queryText, value))
            {
                Refresh();
            }
        }
    }

    public string SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            if (SetProperty(ref _selectedPriority, value ?? "All"))
            {
                Refresh();
            }
        }
    }

    public bool ExcludeCompleted
    {
        get => _excludeCompleted;
        set
        {
            if (SetProperty(ref _excludeCompleted, value))
            {
                Refresh();
            }
        }
    }

    public TaskDto CurrentTask
    {
        get => _currentTask;
        private set
        {
            if (SetProperty(ref _currentTask, value))
            {
                TagText = value.Tags ?? string.Empty;
                LoadEditorScheduleFields(value);
                OnPropertyChanged(nameof(SelectedColorKey));
                OnPropertyChanged(nameof(SelectedReminderTime));
                SaveTaskCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public DateTimeOffset? EditorDueDate
    {
        get => _editorDueDate;
        set
        {
            var wasEmpty = _editorDueDate == null;
            if (SetProperty(ref _editorDueDate, value))
            {
                if (value != null && wasEmpty)
                {
                    EditorDueTime = DefaultScheduleTime;
                }

                OnPropertyChanged(nameof(IsDueTimeEnabled));
            }
        }
    }

    public TimeSpan EditorDueTime
    {
        get => _editorDueTime;
        set => SetProperty(ref _editorDueTime, value);
    }

    public bool IsDueTimeEnabled => EditorDueDate != null && !IsDueAllDay;

    public bool IsDueAllDay
    {
        get => _isDueAllDay;
        set
        {
            if (SetProperty(ref _isDueAllDay, value))
            {
                if (value && EditorDueDate == null)
                {
                    EditorDueDate = TaskDatePresentation.PickerDate(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _editorZone), _editorZone);
                }

                OnPropertyChanged(nameof(IsDueTimeEnabled));
            }
        }
    }

    public DateTimeOffset? EditorStartDate
    {
        get => _editorStartDate;
        set
        {
            var wasEmpty = _editorStartDate == null;
            if (SetProperty(ref _editorStartDate, value))
            {
                if (value != null && wasEmpty)
                {
                    EditorStartTime = DefaultScheduleTime;
                }

                OnPropertyChanged(nameof(IsStartTimeEnabled));
            }
        }
    }

    public TimeSpan EditorStartTime
    {
        get => _editorStartTime;
        set => SetProperty(ref _editorStartTime, value);
    }

    public bool IsStartTimeEnabled => EditorStartDate != null;

    public DateTimeOffset? EditorEndDate
    {
        get => _editorEndDate;
        set
        {
            var wasEmpty = _editorEndDate == null;
            if (SetProperty(ref _editorEndDate, value))
            {
                if (value != null && wasEmpty)
                {
                    EditorEndTime = EditorStartDate?.Date == value?.Date
                        ? EditorStartTime.Add(TimeSpan.FromMinutes(30))
                        : DefaultScheduleTime.Add(TimeSpan.FromMinutes(30));
                }

                OnPropertyChanged(nameof(IsEndTimeEnabled));
            }
        }
    }

    public TimeSpan EditorEndTime
    {
        get => _editorEndTime;
        set => SetProperty(ref _editorEndTime, value);
    }

    public bool IsEndTimeEnabled => EditorEndDate != null;

    public string PaneTitle
    {
        get => _paneTitle;
        private set => SetProperty(ref _paneTitle, value);
    }

    public string PaneSubtitle
    {
        get => _paneSubtitle;
        private set => SetProperty(ref _paneSubtitle, value);
    }

    public string PaneContext
    {
        get => _paneContext;
        private set => SetProperty(ref _paneContext, value);
    }

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set
        {
            if (SetProperty(ref _isEditorOpen, value) && !value)
            {
                ClearEditorStateAfterClose();
            }
        }
    }

    public string TagText
    {
        get => _tagText;
        set
        {
            if (SetProperty(ref _tagText, value))
            {
                CurrentTask.Tags = value ?? string.Empty;
            }
        }
    }

    public string SelectedColorKey
    {
        get => string.IsNullOrWhiteSpace(CurrentTask.ColorKey) ? "None" : CurrentTask.ColorKey;
        set
        {
            CurrentTask.ColorKey = value ?? "None";
            OnPropertyChanged();
        }
    }

    public string SelectedReminderTime
    {
        get => string.IsNullOrWhiteSpace(CurrentTask.ReminderTime) ? "None" : CurrentTask.ReminderTime;
        set
        {
            CurrentTask.ReminderTime = value ?? "None";
            OnPropertyChanged();
        }
    }

    public void Refresh()
    {
        QueueRefresh();
    }

    public Task RefreshAsync()
    {
        CancelQueuedRefresh();
        return StartRefreshAsync();
    }

    public Task InitializeAsync()
    {
        if (_hasLoaded)
        {
            return Task.CompletedTask;
        }

        _hasLoaded = true;
        return RefreshAsync();
    }

    public void Deactivate()
    {
        DeactivateSchedulePaging();
        CancelQueuedRefresh();
        var previous = Interlocked.Exchange(ref _refreshCancellation, null);
        previous?.Cancel();
    }

    private void QueueRefresh()
    {
        _refreshCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _queuedRefreshCancellation, cancellation);
        previous?.Cancel();
        _ = RunQueuedRefreshAsync(cancellation);
    }

    private async Task RunQueuedRefreshAsync(CancellationTokenSource cancellationSource)
    {
        try
        {
            await Task.Delay(250, cancellationSource.Token);
            if (!cancellationSource.IsCancellationRequested && ReferenceEquals(_queuedRefreshCancellation, cancellationSource))
            {
                await StartRefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_queuedRefreshCancellation, cancellationSource))
            {
                _queuedRefreshCancellation = null;
            }

            cancellationSource.Dispose();
        }
    }

    private void CancelQueuedRefresh()
    {
        var previous = Interlocked.Exchange(ref _queuedRefreshCancellation, null);
        previous?.Cancel();
    }

    private Task StartRefreshAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _refreshCancellation, cancellation);
        previous?.Cancel();
        return RefreshCoreAsync(version, cancellation);
    }

    private async Task RefreshCoreAsync(int version, CancellationTokenSource cancellationSource)
    {
        var cancellationToken = cancellationSource.Token;
        var showLoadingOverlay = UsesSchedulePaging || Occurrences.Count == 0;
        if (showLoadingOverlay)
        {
            IsLoading = true;
        }

        LoadErrorMessage = string.Empty;
        try
        {
            var zone = _timeZoneProvider();
            _loadedTimeZone = zone;
            var (from, to) = KanbanTasker.Presentation.Models.ScheduleVisibleRange.For(
                DateOnly.FromDateTime(SelectedDate.Date), SelectedViewMode, zone);
            var scope = _settings.Get("ShowAgendaAcrossWorkspaces", false) ? AgendaScope.All : AgendaScope.Current;
            var query = new AgendaQuery
            {
                Scope = scope,
                From = from,
                To = to,
                TimeZoneId = ScheduleVisibleRange.ProjectionTimeZoneId(zone),
                Query = QueryText,
                Priority = SelectedPriority,
                DisplayMode = SelectedDisplayMode,
                ExcludeCompleted = ExcludeCompleted
            };
            if (UsesSchedulePaging)
            {
                await LoadPagedScheduleAsync(query, zone, version, cancellationToken);
                return;
            }
            if (from == to)
            {
                Occurrences = [];
                return;
            }
            var localWorkspace = _scheduleWorkspace?.CurrentWorkspaceId;
            var localAccount = _scheduleSession?.GetRememberedUser()?.Id;
            var localAuthentication = _scheduleSession?.AuthenticationGeneration;
            var initializing = localWorkspace is null && _scheduleWorkspace is { IsLoaded: false };
            await LocalAgendaBootstrap.InitializeAsync(_scheduleWorkspace, () =>
                version == Volatile.Read(ref _refreshVersion) && !cancellationToken.IsCancellationRequested && !UsesSchedulePaging &&
                (initializing || localWorkspace == _scheduleWorkspace?.CurrentWorkspaceId) &&
                localAccount == _scheduleSession?.GetRememberedUser()?.Id && localAuthentication == _scheduleSession?.AuthenticationGeneration);
            localWorkspace = _scheduleWorkspace?.CurrentWorkspaceId;
            var localAgenda = _agendaService is IClientLocalAgendaScopeFactory factory ? factory.CaptureLocalScope() : _agendaService;
            var schedule = await localAgenda.GetScheduleAsync(query, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (version != Volatile.Read(ref _refreshVersion) || UsesSchedulePaging || !zone.Equals(_timeZoneProvider()) ||
                localWorkspace != _scheduleWorkspace?.CurrentWorkspaceId || localAccount != _scheduleSession?.GetRememberedUser()?.Id ||
                localAuthentication != _scheduleSession?.AuthenticationGeneration)
            {
                return;
            }

            Occurrences = new ObservableCollection<ScheduleOccurrenceDto>(
                schedule.Occurrences.Select(ToLocalOccurrence));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _refreshVersion))
            {
                LoadErrorMessage = FormatLoadError(ex);
            }
        }
        finally
        {
            if (version == Volatile.Read(ref _refreshVersion))
            {
                if (showLoadingOverlay)
                {
                    IsLoading = false;
                }

                if (ReferenceEquals(_refreshCancellation, cancellationSource))
                {
                    _refreshCancellation = null;
                }
            }

            cancellationSource.Dispose();
        }
    }

    private static ScheduleOccurrenceDto ToLocalOccurrence(ScheduleOccurrenceDto occurrence) => new()
    {
        Id = occurrence.Id,
        ProjectionOrdinal = occurrence.ProjectionOrdinal,
        SourceType = occurrence.SourceType,
        TaskId = occurrence.TaskId,
        BoardId = occurrence.BoardId,
        WorkspaceId = occurrence.WorkspaceId,
        Title = occurrence.Title,
        DescriptionPreview = occurrence.DescriptionPreview,
        WorkspaceName = occurrence.WorkspaceName,
        BoardName = occurrence.BoardName,
        ColumnName = occurrence.ColumnName,
        Tags = occurrence.Tags,
        Priority = occurrence.Priority,
        ColorKey = occurrence.ColorKey,
        Kind = occurrence.Kind,
        StartsAt = occurrence.StartsAt.ToLocalTime(),
        EndsAt = occurrence.EndsAt.ToLocalTime(),
        IsAllDay = occurrence.IsAllDay,
        IsCompleted = occurrence.IsCompleted,
        IsArchived = occurrence.IsArchived,
        IsOverdue = occurrence.IsOverdue,
        IsRecurring = occurrence.IsRecurring,
        RecurrenceKind = occurrence.RecurrenceKind,
        RecurrenceInterval = occurrence.RecurrenceInterval,
        SourceTaskId = occurrence.SourceTaskId,
        TaskStartAt = occurrence.TaskStartAt?.ToLocalTime(),
        TaskDueAt = occurrence.TaskDueAt?.ToLocalTime(),
        TaskEndAt = occurrence.TaskEndAt?.ToLocalTime()
    };

    private static string FormatLoadError(Exception exception)
    {
        if (exception is HttpRequestException { StatusCode: { } statusCode })
        {
            return $"Scheduler could not load tasks. The scheduler API returned {(int)statusCode} {statusCode}. {exception.Message}";
        }

        return $"Scheduler could not load tasks. {exception.Message}";
    }

    private async Task OpenOccurrenceAsync(ScheduleOccurrenceDto? occurrence)
    {
        if (occurrence == null)
        {
            return;
        }

        if (UsesSchedulePaging) { await OpenCloudOccurrenceAsync(occurrence); return; }

        var openVersion = Interlocked.Increment(ref _openEditorVersion);
        var localWorkspace = _scheduleWorkspace?.CurrentWorkspaceId;
        LoadErrorMessage = string.Empty;
        PaneTitle = "Edit Task";
        PaneSubtitle = string.IsNullOrWhiteSpace(occurrence.Title) ? "Untitled task" : occurrence.Title;
        PaneContext = $"{occurrence.WorkspaceName} - {occurrence.BoardName}";
        IsEditorOpen = true;
        try
        {
            var localTasks = LocalTaskScope.Capture(_taskServices, localWorkspace);
            var localBoards = LocalTaskScope.CaptureBoards(_boardServices, localWorkspace);
            var snapshot = await Task.Run(() =>
            {
                var task = localTasks.GetTask(occurrence.TaskId);
                var columns = task == null
                    ? []
                    : localBoards.GetColumns(task.BoardId).OrderBy(column => column.Position).Select(column => column.ColumnName).ToList();
                return new TaskEditorSnapshot(task, columns, $"{occurrence.WorkspaceName} - {occurrence.BoardName}");
            });
            if (openVersion != Volatile.Read(ref _openEditorVersion) || !IsLocalScheduleScopeCurrent(localWorkspace))
            {
                return;
            }

            if (snapshot.Task == null)
            {
                LoadErrorMessage = "Scheduler could not open that task. It may have been moved or deleted.";
                IsEditorOpen = false;
                return;
            }

            LoadColumns(snapshot.ColumnNames);
            _localEditorWorkspace = localWorkspace;
            CurrentTask = snapshot.Task;
            PaneTitle = "Edit Task";
            PaneSubtitle = string.IsNullOrWhiteSpace(snapshot.Task.Title) ? "Untitled task" : snapshot.Task.Title;
            PaneContext = snapshot.Context;
            IsEditorOpen = true;
        }
        catch (Exception ex)
        {
            if (openVersion == Volatile.Read(ref _openEditorVersion))
            {
                LoadErrorMessage = $"Scheduler could not open that task. {ex.Message}";
            }
        }
    }

    private bool CanOpenNewTaskAtSlot(DateTimeOffset slot) => !IsBusy && !_isOpeningEditor;

    private int? _localEditorWorkspace;

    private bool IsLocalScheduleScopeCurrent(int? workspaceId) =>
        !_scheduleClosed && !UsesSchedulePaging && _scheduleWorkspace?.CurrentWorkspaceId == workspaceId;

    private async Task OpenNewTaskAtSlotAsync(DateTimeOffset slot)
    {
        if (UsesSchedulePaging) { await OpenCloudTaskAtSlotAsync(slot); return; }
        if (_isOpeningEditor)
        {
            return;
        }

        _isOpeningEditor = true;
        var openVersion = Interlocked.Increment(ref _openEditorVersion);
        var localWorkspace = _scheduleWorkspace?.CurrentWorkspaceId;
        EmptySlotCommand.NotifyCanExecuteChanged();
        try
        {
            var localBoards = LocalTaskScope.CaptureBoards(_boardServices, localWorkspace);
            var snapshot = await Task.Run(() =>
            {
                var board = localBoards.GetBoards().OrderBy(item => item.Name).FirstOrDefault();
                if (board == null)
                {
                    return new NewTaskEditorSnapshot(null, [], string.Empty);
                }

                var columns = localBoards.GetColumns(board.Id)
                    .OrderBy(column => column.Position)
                    .Select(column => column.ColumnName)
                    .ToList();
                return new NewTaskEditorSnapshot(board, columns, board.Name);
            });

            if (openVersion != _openEditorVersion || !IsLocalScheduleScopeCurrent(localWorkspace)) return;

            if (snapshot.Board == null)
            {
                LoadErrorMessage = "Create a board before adding scheduled tasks.";
                return;
            }

            var column = snapshot.ColumnNames.FirstOrDefault() ?? "Open";
            _localEditorWorkspace = localWorkspace;
            LoadColumns(snapshot.ColumnNames.Count == 0 ? [column] : snapshot.ColumnNames);
            CurrentTask = new TaskDto
            {
                BoardId = snapshot.Board.Id,
                Category = column,
                ColorKey = "None",
                CreatedAt = DateTimeOffset.Now,
                DueAt = slot,
                StartAt = slot,
                EndAt = slot.AddMinutes(30),
                ReminderTime = "None",
                RecurrenceKind = "None",
                RecurrenceBehavior = "RegenerateOnComplete",
                RecurrenceInterval = 1
            };
            PaneTitle = "New Task";
            PaneSubtitle = slot.ToString("f");
            PaneContext = snapshot.Context;
            IsEditorOpen = true;
            SaveTaskCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            LoadErrorMessage = $"Scheduler could not create a task draft. {ex.Message}";
        }
        finally
        {
            _isOpeningEditor = false;
            EmptySlotCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanSaveCurrentTask() =>
        !IsBusy && (!UsesSchedulePaging || _cloudDetailsReady && ColumnPicker.CanUseSelection(CurrentTask.Category))
        && CurrentTask.BoardId > 0 && !string.IsNullOrWhiteSpace(CurrentTask.Title);

    private async Task SaveCurrentTaskAsync()
    {
        if (UsesSchedulePaging) { await SaveCloudScheduledTaskAsync(); return; }
        if (!CanSaveCurrentTask())
        {
            return;
        }

        IsSaving = true;
        LoadErrorMessage = string.Empty;
        var editingTask = CurrentTask;
        var version = _openEditorVersion;
        var workspaceId = _localEditorWorkspace;
        bool IsCurrent() => version == _openEditorVersion && ReferenceEquals(editingTask, CurrentTask)
            && IsLocalScheduleScopeCurrent(workspaceId);
        try
        {
            if (!IsCurrent()) throw new OperationCanceledException("The task editor changed.");
            ApplyEditorScheduleFields(CurrentTask);
            var localTasks = LocalTaskScope.Capture(_taskServices, workspaceId);
            var task = EditableTaskMetadata.CloneScalars(CurrentTask);
            var result = await Task.Run(() => localTasks.SaveTask(task));
            if (!IsCurrent()) return;
            if (!result.Success)
            {
                LoadErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "Scheduler could not save the task."
                    : result.ErrorMessage;
                return;
            }

            CloseEditor();
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrent()) LoadErrorMessage = $"Scheduler could not save the task. {ex.Message}";
        }
        finally
        {
            if (version == _openEditorVersion) IsSaving = false;
        }
    }

    private void CloseEditor()
    {
        if (IsEditorOpen)
        {
            IsEditorOpen = false;
            return;
        }

        ClearEditorStateAfterClose();
    }

    private void ClearEditorStateAfterClose()
    {
        IsSaving = false;
        ColumnPicker.Clear();
        UsesColumnPaging = false;
        _cloudDetailsReady = false;
        _cloudEditorOwner = null;
        CurrentTask = new TaskDto();
        ColumnNames.Clear();
        PaneTitle = string.Empty;
        PaneSubtitle = string.Empty;
        PaneContext = string.Empty;
        ResetEditorOpenState();
    }

    private void ResetEditorOpenState()
    {
        _isOpeningEditor = false;
        Interlocked.Increment(ref _openEditorVersion);
        SaveTaskCommand.NotifyCanExecuteChanged();
        EmptySlotCommand.NotifyCanExecuteChanged();
    }

    private void ClearDueSchedule()
    {
        EditorDueDate = null;
        EditorDueTime = DefaultScheduleTime;
        IsDueAllDay = false;
    }

    private void ClearStartSchedule()
    {
        EditorStartDate = null;
        EditorStartTime = DefaultScheduleTime;
    }

    private void ClearEndSchedule()
    {
        EditorEndDate = null;
        EditorEndTime = DefaultScheduleTime.Add(TimeSpan.FromMinutes(30));
    }

    private void LoadEditorScheduleFields(TaskDto task)
    {
        _editorZone = _timeZoneProvider();
        OnPropertyChanged(nameof(EditorTimeZoneLabel));
        _isDueAllDay = IsUtcMidnightDueOnly(task);
        SetEditorDateTime(TaskDatePresentation.ForEditor(task.DueAt, task.StartAt, task.EndAt, _editorZone),
            value => _editorDueDate = value, value => _editorDueTime = value);
        SetEditorDateTime(TaskDatePresentation.LocalInstant(task.StartAt, _editorZone),
            value => _editorStartDate = value, value => _editorStartTime = value);
        SetEditorDateTime(TaskDatePresentation.LocalInstant(task.EndAt, _editorZone),
            value => _editorEndDate = value, value => _editorEndTime = value);
        _dueSnapshot = new(task.DueAt, _editorDueDate, _editorDueTime, _isDueAllDay);
        _startSnapshot = new(task.StartAt, _editorStartDate, _editorStartTime);
        _endSnapshot = new(task.EndAt, _editorEndDate, _editorEndTime);
        OnPropertyChanged(nameof(EditorDueDate));
        OnPropertyChanged(nameof(EditorDueTime));
        OnPropertyChanged(nameof(IsDueAllDay));
        OnPropertyChanged(nameof(IsDueTimeEnabled));
        OnPropertyChanged(nameof(EditorStartDate));
        OnPropertyChanged(nameof(EditorStartTime));
        OnPropertyChanged(nameof(IsStartTimeEnabled));
        OnPropertyChanged(nameof(EditorEndDate));
        OnPropertyChanged(nameof(EditorEndTime));
        OnPropertyChanged(nameof(IsEndTimeEnabled));
    }

    private void SetEditorDateTime(DateTimeOffset? value, Action<DateTimeOffset?> setDate, Action<TimeSpan> setTime)
    {
        setDate(TaskDatePresentation.PickerDate(value, _editorZone));
        // The control edits minutes; retain finer precision only in the original snapshot.
        setTime(value is { } instant ? new TimeSpan(instant.Hour, instant.Minute, 0) : DefaultScheduleTime);
    }

    private void ApplyEditorScheduleFields(TaskDto task)
    {
        // Validate every edited input before mutating any canonical timestamp.
        var due = _dueSnapshot.Resolve(EditorDueDate, EditorDueTime, IsDueAllDay, _editorZone);
        var start = _startSnapshot.Resolve(EditorStartDate, EditorStartTime, timeZone: _editorZone);
        var end = _endSnapshot.Resolve(EditorEndDate, EditorEndTime, timeZone: _editorZone);
        task.DueAt = due;
        task.StartAt = start;
        task.EndAt = end;
        task.DueDate = task.DueAt?.ToString("d") ?? string.Empty;
        task.StartDate = task.StartAt?.ToString("d") ?? string.Empty;
        task.FinishDate = task.EndAt?.ToString("d") ?? string.Empty;
        task.TimeDue = task.DueAt?.ToString("HH:mm") ?? string.Empty;
    }

    private static bool IsUtcMidnightDueOnly(TaskDto task) =>
        TaskDatePresentation.IsDateOnly(task.DueAt, task.StartAt, task.EndAt);

    private void LoadColumns(IEnumerable<string> columnNames)
    {
        ColumnNames.Clear();
        foreach (var columnName in columnNames)
        {
            ColumnNames.Add(columnName);
        }
    }

    private SchedulerDisplayModeOption ResolveDisplayModeOption()
    {
        var configured = _settings.Get(DisplayModeSettingKey, ScheduleDisplayMode.All.ToString());
        return DisplayModeOptions.FirstOrDefault(option => option.Value.ToString().Equals(configured, StringComparison.OrdinalIgnoreCase))
            ?? DisplayModeOptions.First(option => option.Value == ScheduleDisplayMode.All);
    }

    private SchedulerViewOption ResolveViewModeOption()
    {
        var configured = _settings.Get(ViewModeSettingKey, ScheduleViewMode.Week.ToString());
        return ViewOptions.FirstOrDefault(option => option.Value.ToString().Equals(configured, StringComparison.OrdinalIgnoreCase))
            ?? ViewOptions[1];
    }

    private static DateTimeOffset StartOfDay(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, 0, 0, 0, value.Offset);

    private static DateTimeOffset StartOfWeek(DateTimeOffset value) =>
        StartOfDay(value).AddDays(-(int)value.DayOfWeek);

    private sealed record TaskEditorSnapshot(TaskDto? Task, IReadOnlyList<string> ColumnNames, string Context);
    private sealed record NewTaskEditorSnapshot(BoardDto? Board, IReadOnlyList<string> ColumnNames, string Context);
}
