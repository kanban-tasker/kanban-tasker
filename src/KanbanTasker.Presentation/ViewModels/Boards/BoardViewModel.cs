using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Linq;
using KanbanTasker.Shared.Base;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using KanbanTasker.Api.Client;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Threading;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.Presentation.ViewModels
{
    public partial class BoardViewModel : Observable
    {
        private const string DEFAULT_COLOR_KEY = "None";
        private const string DEFAULT_REMINDER_TIME = "None";
        private const string DEFAULT_CATEGORY = "Open";
        private const string DEFAULT_SORT_MODE = "Manual";
        private const int CUSTOM_BOARD_CARD_BATCH_SIZE = 12;
        private const int MaxAttachmentFailureMessageLength = 140;
        private static readonly HashSet<string> BlockedAttachmentExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".bat",
            ".cmd",
            ".com",
            ".exe",
            ".jar",
            ".js",
            ".msi",
            ".ps1",
            ".scr",
            ".vbs"
        };

        private readonly IBoardServices _boardServices;
        private readonly IBoardReadService _boardReadService;
        private readonly ITaskServices _taskServices;
        private readonly ITagServices _tagServices;
        private readonly IListServices? _listServices;
        private readonly ISettingsService? _settings;
        private readonly IWorkspaceDataModeService? _dataModeService;
        private readonly KanbanApiClient? _apiClient;
        private readonly IRecentTaskActivityContextStore? _recentTaskActivityContextStore;
        private readonly ILocalDataPathService? _localDataPathService;
        private SynchronizationContext? _uiContext;
        private PresentationBoard _board = new(new BoardDto());
        private PresentationTask _currentTask = new(new TaskDto());
        private ObservableCollection<string> _suggestedTagsCollection = [];
        private ObservableCollection<string> _colorKeys = [];
        private ObservableCollection<string> _reminderTimes = [];
        private ObservableCollection<PresentationColumn> _columns = [];
        private string _paneTitle = string.Empty;
        private string _NewColName = string.Empty;
        private string _currentCategory = string.Empty;
        private bool _isPaneOpen;
        private bool _isPointerEntered = false;
        private bool _isEditingTask;
        private bool _isProgressRingActive = false;
        private bool _isPassedDue = false;
        private int _newColumnMax = 10;
        private string _searchQuery = string.Empty;
        private string _sortMode = DEFAULT_SORT_MODE;
        private bool _showArchive;
        private string _newStepTitle = string.Empty;
        private string _stepStatus = string.Empty;
        private bool _isStepBusy;
        private string _activityDraftText = string.Empty;
        private string _activityStatus = string.Empty;
        private TaskActivityEntryDto? _editingActivityEntry;
        private bool _isActivityBusy;
        private string _noteText = string.Empty;
        private string _attachmentStatus = string.Empty;
        private bool _isLoading;
        private bool _isFilteringCards;
        private string _loadErrorMessage = string.Empty;
        private string _taskSaveErrorMessage = string.Empty;
        private string _cardFilterStatusText = string.Empty;
        private bool _isInitialized;
        private int _loadVersion;
        private int _taskDetailsVersion;
        private int _boardColumnsHydrationVersion;
        private int? _openEditorTaskId;
        private CancellationTokenSource? _cardQueryCts;
        private readonly SemaphoreSlim _cardMovePersistenceGate = new(1, 1);
        private int? _pendingOpenTaskId;
        private bool _notifyWhenPendingTaskUnavailable;
        private string _taskNavigationStatusMessage = string.Empty;
        private bool _isProcessingAttachmentUploads;
        private readonly Dictionary<string, KanbanTaskCard> _cardCache = [];
        private ObservableCollection<KanbanBoardColumn> _boardColumns = [];

        private ObservableCollection<KanbanTaskCard> _taskDetails = [];
        public ObservableCollection<KanbanTaskCard> TaskDetails
        {
            get => _taskDetails;
            set => SetProperty(ref _taskDetails, value);
        }

        public ObservableCollection<KanbanBoardColumn> BoardColumns
        {
            get => _boardColumns;
            private set => SetProperty(ref _boardColumns, value);
        }

        private enum CardQueryApplyMode
        {
            Replace,
            Diff
        }


        public ICommand NewTaskCommand { get; set; } = new RelayCommand(() => { });
        public ICommand EditTaskCommand { get; set; } = new RelayCommand(() => { });
        public ICommand SaveTaskCommand { get; set; } = new RelayCommand(() => { });
        public ICommand DeleteTaskCommand { get; set; } = new RelayCommand(() => { });
        public ICommand DeleteTagCommand { get; set; } = new RelayCommand(() => { });
        public ICommand CancelEditCommand { get; set; } = new RelayCommand(() => { });
        public ICommand UpdateColumnCommand { get; set; } = new RelayCommand(() => { });
        public ICommand LoadColumnsCommand { get; set; } = new RelayCommand(() => { });
        public ICommand AddColumnCommand { get; set; } = new RelayCommand(() => { });

        //public BoardViewModel() { this.TaskDetails = this.GetTaskDetails(); }

        /// <summary>
        /// Initializes the commands and tasks for the current board.
        /// </summary>
        public BoardViewModel(
            PresentationBoard board,
            IBoardServices boardServices,
            IBoardReadService boardReadService,
            ITaskServices taskServices,
            ITagServices tagServices,
            IListServices? listServices = null,
            ISettingsService? settings = null,
            IWorkspaceDataModeService? dataModeService = null,
            KanbanApiClient? apiClient = null,
            IRecentTaskActivityContextStore? recentTaskActivityContextStore = null,
            ILocalDataPathService? localDataPathService = null,
            IAgendaChecklistSessionFactory? checklistSessions = null)
        {
            Board = board;
            _boardServices = boardServices;
            _boardReadService = boardReadService;
            _taskServices = taskServices;
            _tagServices = tagServices;
            _listServices = listServices;
            _settings = settings;
            _dataModeService = dataModeService;
            _apiClient = apiClient;
            _recentTaskActivityContextStore = recentTaskActivityContextStore;
            _localDataPathService = localDataPathService;
            _checklistSessions = checklistSessions;
            InitializeActivityPaging();
            InitializeChildPaging();
            InitializeNotePaging();
            InitializeTaskPageCommands();
            CaptureUiContext();

            CurrentTask = Board.Tasks.FirstOrDefault() ?? new PresentationTask(new TaskDto { BoardId = Board.ID });
            NewTaskCommand = new RelayCommand(NewTask);
            EditTaskCommand = new RelayCommand<int>(EditTask);
            SaveTaskCommand = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(SaveTaskAsync);
            DeleteTaskCommand = new RelayCommand<int>(DeleteTask);
            DeleteTagCommand = new RelayCommand<string>(DeleteTag);
            CancelEditCommand = new RelayCommand(CancelEdit);
            UpdateColumnCommand = new RelayCommand<string>(UpdateColumn);
            AddColumnCommand = new RelayCommand(AddColumn);

            Columns = new ObservableCollection<PresentationColumn>();

            ColorKeys = new ObservableCollection<string>
            {
                "None", "Low", "Medium", "High", "Critical"
            };

            ReminderTimes = new ObservableCollection<string>
            {
                "None",
                "At Time of Due Date",
                "5 Minutes Before",
                "10 Minutes Before",
                "15 Minutes Before",
                "1 Hour Before",
                "2 Hours Before",
                "1 Day Before",
                "2 Days Before"
            };

            PaneTitle = "New Task";
        }

        public void AttachUiContext(SynchronizationContext uiContext)
        {
            _uiContext = uiContext ?? throw new ArgumentNullException(nameof(uiContext));
        }

        public Task InitializeAsync()
        {
            return InitializeAsync(hydrateCustomBoardProgressively: false, CancellationToken.None);
        }

        public async Task RetryLoadAsync()
        {
            if (IsLoading) return;
            InitialBoardReadOwner? owner = null;
            try
            {
                owner = CaptureInitialBoardReadOwner();
                if (_isInitialized)
                {
                    await ReloadBoardTasksForArchiveStateAsync(preserveTaskEditor: true);
                }
                else
                {
                    await InitializeCoreAsync(hydrateCustomBoardProgressively: true, CancellationToken.None, preserveTaskEditor: true);
                }
                if (owner.IsCurrent() && UsesTaskPages && !BoardTaskPages.IsAccessDenied)
                    await RefreshPagedTagColorsAsync(force: true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                if (owner?.IsCurrent() == true)
                {
                    owner.Commit(() => LoadErrorMessage = $"Board recovery failed. {exception.Message}");
                }
            }
        }

        public Task InitializeAsync(bool hydrateCustomBoardProgressively, CancellationToken cancellationToken)
        {
            return InitializeCoreAsync(hydrateCustomBoardProgressively, cancellationToken, preserveTaskEditor: false);
        }

        private async Task InitializeCoreAsync(bool hydrateCustomBoardProgressively, CancellationToken cancellationToken,
            bool preserveTaskEditor)
        {
            if (_isInitialized)
            {
                if (UsesTaskPages) return;
                if (hydrateCustomBoardProgressively)
                {
                    IsLoading = true;
                    IsProgressRingActive = true;
                    try
                    {
                        await HydrateCustomBoardColumnsAsync(TaskDetails.ToList(), cancellationToken);
                    }
                    finally
                    {
                        IsProgressRingActive = false;
                        IsLoading = false;
                    }
                }
                EnsureSortModeSelection();
                return;
            }

            var loadVersion = Interlocked.Increment(ref _loadVersion);
            InitialBoardReadOwner? readOwner = null;
            IsLoading = true;
            IsProgressRingActive = true;
            LoadErrorMessage = string.Empty;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                readOwner = CaptureInitialBoardReadOwner();
                await EnsureCompleteBoardAsync(cancellationToken);
                readOwner.Verify();
                await DetectTaskPagingAsync(cancellationToken);
                readOwner.Verify();
                if (UsesTaskPages)
                {
                    await InitializePagedBoardAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    readOwner.Commit(() => _isInitialized = UsesTaskPages);
                    return;
                }
                var dataTimer = Stopwatch.StartNew();
                var result = await ReadInitialBoardAsync(readOwner, ShowArchive, cancellationToken);
                if (loadVersion != _loadVersion || cancellationToken.IsCancellationRequested || !readOwner.IsCurrent())
                {
                    return;
                }
                dataTimer.Stop();
                Debug.WriteLine($"[BoardPerf] Board '{Board.Name}' data fetched in {dataTimer.ElapsedMilliseconds} ms.");

                var taskApplyTimer = Stopwatch.StartNew();
                readOwner.Commit(() =>
                {
                    ApplyBoardColumns(result.Configuration.Columns.ToList());
                    ApplyTagCatalog(result.Configuration.Tags.OrderBy(tag => tag.Name).ToList());
                    ApplyBoardTasks(result.Tasks.ToList(), preserveTaskEditor);
                });
                taskApplyTimer.Stop();
                Debug.WriteLine($"[BoardPerf] Applied board tasks in {taskApplyTimer.ElapsedMilliseconds} ms.");
                if (hydrateCustomBoardProgressively)
                {
                    var cards = await BuildTaskCardsAsync(cancellationToken);
                    if (loadVersion != _loadVersion || cancellationToken.IsCancellationRequested || !readOwner.IsCurrent())
                    {
                        return;
                    }

                    ReplaceTaskDetailsCache(cards);
                    TaskDetails = new ObservableCollection<KanbanTaskCard>(cards);
                    await HydrateCustomBoardColumnsAsync(cards, cancellationToken, readOwner.IsCurrent);
                }
                else
                {
                    await ApplyTaskDetailsAsync(isOwnerCurrent: readOwner.IsCurrent);
                }

                readOwner.Commit(() => _isInitialized = true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (loadVersion == _loadVersion && !cancellationToken.IsCancellationRequested
                    && readOwner?.IsCurrent() != false)
                {
                    LoadErrorMessage = $"Board could not load. {ex.Message}";
                    TaskDetails = [];
                }
            }
            finally
            {
                if (loadVersion == _loadVersion && readOwner?.IsCurrent() != false)
                {
                    IsProgressRingActive = false;
                    IsLoading = false;
                }
            }
        }

        public void PrepareCustomBoardColumnShells()
        {
            if (UsesTaskPages)
            {
                foreach (var column in BoardColumns)
                {
                    if (!column.IsViewportRestorePending && column.ViewportTaskId is > 0
                        && column.Cards.Any(card => card.Id == column.ViewportTaskId.Value.ToString()))
                    {
                        column.RequestViewportRestore();
                    }
                }

                return;
            }

            ReplaceBoardColumnShells(TaskDetails.ToList());
        }

        public async Task OpenPendingTaskAfterLoadAsync()
        {
            if (_pendingOpenTaskId is not { } taskId)
            {
                return;
            }

            _pendingOpenTaskId = null;
            if (!UsesTaskPages && Board.Tasks.All(task => task.ID != taskId))
            {
                if (_notifyWhenPendingTaskUnavailable)
                {
                    TaskNavigationStatusMessage = "This task isn't available or you don't have access to it.";
                }

                _notifyWhenPendingTaskUnavailable = false;
                return;
            }

            _notifyWhenPendingTaskUnavailable = false;
            TaskNavigationStatusMessage = string.Empty;
            try { await EditTaskAsync(taskId); }
            catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                TaskNavigationStatusMessage = "This task isn't available or you don't have access to it.";
            }
        }

        public void RequestOpenTaskAfterLoad(int taskId, bool notifyWhenUnavailable = false)
        {
            IsPaneOpen = false;
            TaskNavigationStatusMessage = string.Empty;
            _pendingOpenTaskId = taskId;
            _notifyWhenPendingTaskUnavailable = notifyWhenUnavailable;
        }

        public void DismissTaskNavigationNotice() => TaskNavigationStatusMessage = string.Empty;

        private IReadOnlyList<KanbanTaskCard> GetTaskDetails()
        {
            return BuildTaskDetails(Board.Tasks.ToList(), SearchQuery, ShowArchive, SortMode);
        }

        private IReadOnlyList<KanbanTaskCard> BuildTaskDetails(
            IReadOnlyList<PresentationTask> taskSnapshot,
            string searchQuery,
            bool showArchive,
            string sortMode)
        {
            var tasks = taskSnapshot.Where(task => task.IsArchived == showArchive);
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                tasks = tasks.Where(task =>
                    Contains(task.Title, searchQuery) ||
                    Contains(task.Description, searchQuery) ||
                    task.Tags.Any(tag => Contains(tag, searchQuery)) ||
                    Contains(task.Category, searchQuery));
            }

            tasks = SortTasks(tasks, sortMode);

            return tasks.Select(ToKanbanTaskCard).ToList();
        }

        private IEnumerable<PresentationTask> SortTasks(IEnumerable<PresentationTask> tasks, string sortMode)
        {
            var columnPositions = Columns
                .Where(column => !string.IsNullOrWhiteSpace(column.ColumnName))
                .GroupBy(column => NormalizeCategory(column.ColumnName), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Min(column => column.Position),
                    StringComparer.OrdinalIgnoreCase);

            var ordered = tasks.OrderBy(task =>
                columnPositions.TryGetValue(NormalizeCategory(task.Category), out var position)
                    ? position
                    : int.MaxValue);
            return NormalizeSortMode(sortMode) switch
            {
                "Priority" => ordered
                    .ThenBy(task => GetPrioritySortRank(task.ColorKey))
                    .ThenBy(task => task.PositionKey),
                "Due date" => ordered
                    .ThenBy(task => task.DueAt?.ToUniversalTime().Ticks ?? long.MaxValue)
                    .ThenBy(task => task.PositionKey),
                _ => ordered.ThenBy(task => task.PositionKey)
            };
        }

        private static int GetPrioritySortRank(string? colorKey) => colorKey switch
        {
            "Critical" => 0,
            "High" => 1,
            "Medium" => 2,
            "Low" => 3,
            "None" => 4,
            _ => 5
        };

        private string NormalizeCategory(string? category)
        {
            return string.IsNullOrWhiteSpace(category)
                ? GetDefaultCategory()
                : category;
        }

        private string GetDefaultCategory()
        {
            if (UsesTaskPages) return BoardTaskPages.DefaultCategory;
            return Columns
                .OrderBy(column => column.Position)
                .Select(column => column.ColumnName)
                .FirstOrDefault(columnName => !string.IsNullOrWhiteSpace(columnName))
                ?? DEFAULT_CATEGORY;
        }

        private string NormalizeSortMode(string? sortMode)
        {
            return SortModes.FirstOrDefault(mode => mode.Equals(sortMode, StringComparison.OrdinalIgnoreCase))
                ?? DEFAULT_SORT_MODE;
        }

        private void EnsureSortModeSelection()
        {
            var normalized = NormalizeSortMode(_sortMode);
            if (!string.Equals(_sortMode, normalized, StringComparison.Ordinal))
            {
                SortMode = normalized;
                return;
            }

            OnPropertyChanged(nameof(SortMode));
        }

        private void ApplyBoardTasks(IEnumerable<TaskDto> tasks, bool preserveTaskEditor = false)
        {
            Board.Tasks = new ObservableCollection<PresentationTask>(tasks.Select(task =>
            {
                var presentation = new PresentationTask(task) { Board = Board };
                return presentation;
            }));

            // Explicit recovery refreshes server rows, not the independent editor or its uncommitted fields.
            if (preserveTaskEditor) return;

            CurrentTask = Board.Tasks.FirstOrDefault(task => task.ID == CurrentTask.ID)
                ?? Board.Tasks.FirstOrDefault()
                ?? new PresentationTask(new TaskDto { BoardId = Board.ID });
        }

        private KanbanTaskCard ToKanbanTaskCard(PresentationTask task)
        {
            var steps = task.Steps.OrderBy(step => step.Position).ToList();
            var taskId = task.ID.ToString();

            var card = new KanbanTaskCard
            {
                Id = taskId,
                Title = string.IsNullOrWhiteSpace(task.Title) ? "Untitled task" : task.Title,
                Description = task.HasCompleteDetails ? task.Description : task.DescriptionPreview,
                Category = NormalizeCategory(task.Category),
                IndicatorColorKey = string.IsNullOrWhiteSpace(task.ColorKey) ? DEFAULT_COLOR_KEY : task.ColorKey,
                Tags = task.Tags.ToList(),
                TagChips = task.Tags.Select(name => ToTagChip(name, task.TagDisplay)).ToList(),
                DueAt = task.DueAt,
                StartAt = task.StartAt,
                EndAt = task.EndAt,
                StepCount = !task.HasCompleteDetails ? task.SummaryStepCount ?? steps.Count : steps.Count,
                CompletedStepCount = !task.HasCompleteDetails ? task.SummaryCompletedStepCount ?? steps.Count(step => step.IsComplete) : steps.Count(step => step.IsComplete),
                HiddenStepCount = Math.Max(0, (!task.HasCompleteDetails ? task.SummaryStepCount ?? steps.Count : steps.Count) - 3),
                AttachmentCount = task.SummaryAttachmentCount ?? 0,
                StepPreview = BuildStepPreview(steps),
                IsArchived = task.IsArchived,
                BoardName = task.Board?.Name ?? string.Empty,
                IsOpenInEditor = _openEditorTaskId == task.ID
            };
            card.Checklist = CreateCardChecklist(card, task.ID);
            return card;
        }

        /// <summary>
        /// An instance of the current board
        /// </summary>
        public PresentationBoard Board
        {
            get => _board;
            set => SetProperty(ref _board, value);
        }

        /// <summary>
        /// The columns for a board
        /// </summary>
        public ObservableCollection<PresentationColumn> Columns
        {
            get => _columns;
            set => SetProperty(ref _columns, value);
        }

        public ObservableCollection<string> ColumnNames { get; } = [];
        public ObservableCollection<string> SortModes { get; } = ["Manual", "Priority", "Due date"];
        public ObservableCollection<TaskTagDto> TagCatalog { get; } = [];
        public ObservableCollection<TaskStepDto> CurrentTaskSteps { get; } = [];
        public ObservableCollection<TaskActivityEntryDto> CurrentTaskActivityEntries { get; } = [];
        public ObservableCollection<TaskAttachmentDto> CurrentTaskAttachments { get; } = [];
        public ObservableCollection<AttachmentUploadItemViewModel> AttachmentUploadQueue { get; } = [];
        public ObservableCollection<AttachmentListItemViewModel> AttachmentItems { get; } = [];
        public ObservableCollection<TaskNoteVersionDto> CurrentTaskNoteVersions { get; } = [];
        public bool HasTaskAttachments => CurrentTaskAttachments.Count > 0;
        public bool HasAttachmentUploads => AttachmentUploadQueue.Count > 0;
        public bool HasTaskSteps => CurrentTaskSteps.Count > 0;
        public bool HasTaskActivity => CurrentTaskActivityEntries.Count > 0;
        public bool CanPostActivity => CurrentTask.ID > 0;
        public bool CanSubmitActivity => CanPostActivity && !IsActivityBusy;
        public bool IsEditingActivity => _editingActivityEntry != null;
        public string ActivitySubmitText => IsEditingActivity ? "Save update" : "Post update";
        // Independent servers enforce their own upload limits when creating the upload session.
        private bool ExceedsAttachmentLimit(long bytes) =>
            _dataModeService?.IsIndependentInstallation != true && bytes > MaxAttachmentSizeBytes;

        private const long MaxAttachmentSizeBytes = 150L * 1024 * 1024;
        private const string MaxAttachmentSizeLabel = "150 MB";
        public IReadOnlyList<KanbanTagChip> CurrentTaskTagChips =>
            CurrentTask?.Tags?.Select(name => ToTagChip(name, CurrentTask.TagDisplay)).ToList() ?? [];

        public bool HasColumns => Columns.Count > 0;

        /// <summary>
        /// An instance of the current task
        /// </summary>
        public PresentationTask CurrentTask
        {
            get => _currentTask;
            set
            {
                if (SetProperty(ref _currentTask, value))
                {
                    ActivityPages.Clear();
                    _activityPageTaskId = null;
                    OnPropertyChanged(nameof(TagText));
                    OnPropertyChanged(nameof(CurrentTaskTagChips));
                    OnPropertyChanged(nameof(SelectedColorKey));
                    OnPropertyChanged(nameof(SelectedReminderTime));
                    OnPropertyChanged(nameof(CanPostActivity));
                    OnPropertyChanged(nameof(CanSubmitActivity));
                }
            }
        }

        public string TagText
        {
            get => CurrentTask.Tags == null ? string.Empty : string.Join(", ", CurrentTask.Tags);
            set
            {
                CurrentTask.Tags = new ObservableCollection<string>(
                    (value ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                OnPropertyChanged();
                OnPropertyChanged(nameof(CurrentTaskTagChips));
            }
        }

        public ObservableCollection<string> SuggestedTagsCollection
        {
            get => _suggestedTagsCollection;
            set => SetProperty(ref _suggestedTagsCollection, value);
        }

        /// <summary>
        /// Flag for enabling a progress ring when true
        /// </summary>
        public bool IsProgressRingActive
        {
            get => _isProgressRingActive;
            set => SetProperty(ref _isProgressRingActive, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(CanUseBoard));
                    OnPropertyChanged(nameof(CanReorderCards));
                }
            }
        }

        public string LoadErrorMessage
        {
            get => _loadErrorMessage;
            private set => SetBoardLoadError(value, null);
        }

        public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadErrorMessage);

        public string TaskNavigationStatusMessage
        {
            get => _taskNavigationStatusMessage;
            private set
            {
                if (SetProperty(ref _taskNavigationStatusMessage, value))
                {
                    OnPropertyChanged(nameof(HasTaskNavigationStatus));
                }
            }
        }

        public bool HasTaskNavigationStatus => !string.IsNullOrWhiteSpace(TaskNavigationStatusMessage);

        public string TaskSaveErrorMessage
        {
            get => _taskSaveErrorMessage;
            private set
            {
                if (SetProperty(ref _taskSaveErrorMessage, value))
                {
                    OnPropertyChanged(nameof(HasTaskSaveError));
                }
            }
        }

        public bool HasTaskSaveError => !string.IsNullOrWhiteSpace(TaskSaveErrorMessage);

        public bool CanUseBoard => !IsLoading && !HasLoadError;

        public bool HasActiveCardQuery =>
            !string.IsNullOrWhiteSpace(SearchQuery) ||
            !string.Equals(SortMode, DEFAULT_SORT_MODE, StringComparison.OrdinalIgnoreCase);

        public bool CanReorderCards => CanUseBoard && !IsFilteringCards && !HasActiveCardQuery;

        public bool IsFilteringCards
        {
            get => _isFilteringCards;
            private set
            {
                if (SetProperty(ref _isFilteringCards, value))
                {
                    OnPropertyChanged(nameof(CanReorderCards));
                }
            }
        }

        public string CardFilterStatusText
        {
            get => _cardFilterStatusText;
            private set => SetProperty(ref _cardFilterStatusText, value);
        }

        /// <summary>
        /// The color keys for a task
        /// </summary>
        public ObservableCollection<string> ColorKeys
        {
            get => _colorKeys;
            set => SetProperty(ref _colorKeys, value);
        }

        /// <summary>
        /// The possible reminder times for a task 
        /// </summary>
        public ObservableCollection<string> ReminderTimes
        {
            get => _reminderTimes;
            set => SetProperty(ref _reminderTimes, value);
        }

        
         /// <summary>
        /// Determines if pointer entered
        /// inside of a card
        /// </summary>
        public bool IsPointerEntered
        {
            get => _isPointerEntered;
            set => SetProperty(ref _isPointerEntered, value);
        }

        /// <summary>
        /// Flag for if a task is currently being edited
        /// </summary>
        public bool IsEditingTask
        {
            get => _isEditingTask;
            set => SetProperty(ref _isEditingTask, value);
        }

        /// <summary>
        /// The category to be displayed on the edit/new task pane
        /// </summary>
        public string CurrentCategory
        {
            get => _currentCategory;
            set => SetProperty(ref _currentCategory, value);
        }

        /// <summary>
        /// Gets or sets the selected item of the color key combo box. 
        /// Updates the current tasks color key.
        /// </summary>
        public string SelectedColorKey
        {
            get
            {
                if (string.IsNullOrEmpty(CurrentTask.ColorKey))
                    return DEFAULT_COLOR_KEY;
                else
                    return CurrentTask.ColorKey;
            }
            set
            {
                CurrentTask.ColorKey = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the selected item of the reminder time combo box.
        /// Updates the current tasks reminder time.
        /// </summary>
        public string SelectedReminderTime
        {
            get
            {
                if (string.IsNullOrEmpty(CurrentTask.ReminderTime))
                    return DEFAULT_REMINDER_TIME;
                else
                    return CurrentTask.ReminderTime;
            }
            set
            {
                CurrentTask.ReminderTime = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Flag for determining if the current task is passed due. 
        /// </summary>
        public bool IsPassedDue
        {
            get => _isPassedDue;
            set => SetProperty(ref _isPassedDue, value);
        }

        /// <summary>
        /// Used to make a copy of the current task to revert changes when cancelling editing
        /// </summary>
        public PresentationTask? OriginalTask { get; set; }

        public string NewColumnName
        {
            get { return _NewColName; }
            set
            {
                _NewColName = value;
                OnPropertyChanged();
            }
        }

        public int NewColumnMax
        {
            get => _newColumnMax;
            set => SetProperty(ref _newColumnMax, value);
        }

        public string PaneTitle
        {
            get => _paneTitle;
            set => SetProperty(ref _paneTitle, value);
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (SetProperty(ref _searchQuery, value))
                {
                    OnPropertyChanged(nameof(HasActiveCardQuery));
                    OnPropertyChanged(nameof(CanReorderCards));
                    _ = ApplyTaskDetailsAsync(CardQueryApplyMode.Diff, TimeSpan.FromMilliseconds(250), showFilteringStatus: true);
                }
            }
        }

        public string SortMode
        {
            get => _sortMode;
            set
            {
                var normalized = NormalizeSortMode(value);
                if (SetProperty(ref _sortMode, normalized))
                {
                    OnPropertyChanged(nameof(HasActiveCardQuery));
                    OnPropertyChanged(nameof(CanReorderCards));
                    _ = ApplyTaskDetailsAsync(CardQueryApplyMode.Diff, showFilteringStatus: true);
                }
                else if (!string.Equals(value, normalized, StringComparison.Ordinal))
                {
                    OnPropertyChanged();
                }
            }
        }

        public bool ShowArchive
        {
            get => _showArchive;
            set
            {
                if (SetProperty(ref _showArchive, value))
                {
                    _ = ReloadBoardTasksForArchiveStateAsync();
                }
            }
        }

        public bool IsPaneOpen
        {
            get => _isPaneOpen;
            set
            {
                if (SetProperty(ref _isPaneOpen, value) && !value)
                {
                    ActivityPages.CancelPendingRead();
                    NotePages.CancelPendingRead();
                    StepPages.CancelPendingRead();
                    AttachmentPages.CancelPendingRead();
                    SetOpenEditorTask(null);
                }
            }
        }

        public string NewStepTitle
        {
            get => _newStepTitle;
            set
            {
                if (SetProperty(ref _newStepTitle, value))
                {
                    OnPropertyChanged(nameof(CanAddStep));
                }
            }
        }

        public string StepStatus
        {
            get => _stepStatus;
            private set
            {
                if (SetProperty(ref _stepStatus, value))
                {
                    OnPropertyChanged(nameof(HasStepStatus));
                }
            }
        }

        public bool HasStepStatus => !string.IsNullOrWhiteSpace(StepStatus);

        public bool IsStepBusy
        {
            get => _isStepBusy;
            private set
            {
                if (SetProperty(ref _isStepBusy, value))
                {
                    OnPropertyChanged(nameof(CanAddStep));
                    NotifyChildPaging();
                }
            }
        }

        public bool CanAddStep => !IsStepBusy && !string.IsNullOrWhiteSpace(NewStepTitle);

        public string ActivityDraftText
        {
            get => _activityDraftText;
            set => SetProperty(ref _activityDraftText, value);
        }

        public string ActivityStatus
        {
            get => _activityStatus;
            set => SetProperty(ref _activityStatus, value);
        }

        public bool IsActivityBusy
        {
            get => _isActivityBusy;
            private set
            {
                if (SetProperty(ref _isActivityBusy, value))
                {
                    OnPropertyChanged(nameof(CanSubmitActivity));
                }
            }
        }

        public string NoteText
        {
            get => _noteText;
            set => SetProperty(ref _noteText, value);
        }

        public string AttachmentStatus
        {
            get => _attachmentStatus;
            set => SetProperty(ref _attachmentStatus, value);
        }

        /// <summary>
        /// Prepares a task to be created in the given column
        /// and initializes <see cref="CurrentTask"/>
        /// </summary>
        /// <param name="tag"></param>
        public void NewTask()
        {
            NewTask(GetDefaultCategory());
        }

        public void NewTask(string category)
        {
            _taskEditGeneration++;
            TaskSaveErrorMessage = string.Empty;
            SetOpenEditorTask(null);
            IsEditingTask = true;
            PaneTitle = "New Task";
            var now = DateTimeOffset.Now;

            CurrentTask = new PresentationTask(new TaskDto
            {
                BoardId = Board.ID,
                Category = NormalizeCategory(category),
                ColorKey = DEFAULT_COLOR_KEY,
                ReminderTime = DEFAULT_REMINDER_TIME,
                DateCreated = now.ToString("O"),
                CreatedAt = now,
                DueAt = now,
                StartAt = now,
                EndAt = now
            })
            {
                Board = Board
            };

            SelectedColorKey = DEFAULT_COLOR_KEY;
            SelectedReminderTime = DEFAULT_REMINDER_TIME;
            OriginalTask = null;
            InitializeSuggestedTags();
            LoadTaskDetailsCollections();
            IsPaneOpen = true;
        }

        /// <summary>
        /// Prepares a task with the given ID for editing and initializes <see cref="CurrentTask"/>
        /// </summary>
        /// <param name="taskID"></param>
        public void EditTask(int taskID)
        {
            _ = EditTaskAsync(taskID);
        }

        public async Task EditTaskAsync(int taskID)
        {
            var editGeneration = ++_taskEditGeneration;
            var taskToEdit = await EnsureCompleteTaskAsync(taskID);
            if (editGeneration != _taskEditGeneration || (_cloudPageReader is not null && !UsesActivityPaging)) return;
            TaskSaveErrorMessage = string.Empty;
            IsEditingTask = true;
            PaneTitle = "Edit Task";
            if (_usesTaskPages && !ColumnNames.Contains(taskToEdit.Category)) ColumnNames.Add(taskToEdit.Category);
            // A paged row belongs to the retained board cache, not the unsaved editor.
            CurrentTask = _usesTaskPages
                ? new PresentationTask(taskToEdit.ToTaskDTO(includeBoard: false)) { Board = Board }
                : taskToEdit;
            var editingTask = CurrentTask;
            SetOpenEditorTask(taskID);
            SelectedColorKey = CurrentTask.ColorKey;
            SelectedReminderTime = CurrentTask.ReminderTime;
            InitializeSuggestedTags();
            InitializeDateInformation();
            IsPaneOpen = true;
            await LoadTaskDetailsCollectionsAsync();

            if (!ReferenceEquals(CurrentTask, editingTask) || !IsPaneOpen
                || (_cloudPageReader is not null && !UsesActivityPaging)) return;

            // clone a copy of CurrentTask so we can restore if user cancels
            OriginalTask = new PresentationTask(CurrentTask.ToTaskDTO());
        }

        /// <summary>
        /// Saves the current task instance being created or edited and updates database.
        /// </summary>
        public async Task SaveTaskAsync()
        {
            if (!string.IsNullOrEmpty(CurrentTask?.DateValidationError))
            {
                TaskSaveErrorMessage = CurrentTask.DateValidationError;
                return;
            }
            if (_usesTaskPages) { await SavePagedTaskAsync(); return; }
            var saveTimer = Stopwatch.StartNew();
            Debug.WriteLine("[TaskSave] Save started.");
            TaskSaveErrorMessage = string.Empty;

            if (CurrentTask == null)
            {
                return;
            }

            var taskDto = CurrentTask.ToTaskDTO(includeBoard: false);
            var isNew = taskDto.Id == 0;
            var editingTask = CurrentTask;
            var editingBoard = Board;
            var cloud = _dataModeService?.IsCloudMode == true;
            var commitOwner = _commitPageOwner;
            void VerifySaveOwner()
            {
                if (!ReferenceEquals(editingTask, CurrentTask) || !ReferenceEquals(editingBoard, Board)
                    || cloud != (_dataModeService?.IsCloudMode == true))
                    throw new OperationCanceledException("The task editor changed.");
                if (cloud)
                {
                    if (!ReferenceEquals(commitOwner, _commitPageOwner) || commitOwner is null)
                        throw new OperationCanceledException("The task account changed.");
                    commitOwner(() => { });
                }
            }
            try
            {
                VerifySaveOwner();
                var persistTimer = Stopwatch.StartNew();
                var result = await SaveTaskCoreAsync(taskDto).ConfigureAwait(true);
                VerifySaveOwner();
                persistTimer.Stop();
                Debug.WriteLine($"[TaskSave] Persist completed in {persistTimer.ElapsedMilliseconds} ms. Success={result.Success}.");
                if (!result.Success)
                {
                    TaskSaveErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? "Task could not be saved."
                        : result.ErrorMessage;
                    IsPaneOpen = true;
                    return;
                }

                CurrentTask.ID = result.Entity.Id;
                CurrentTask.PositionKey = result.Entity.PositionKey;
                var collectionTimer = Stopwatch.StartNew();
                if (isNew)
                {
                    Board.Tasks.Add(CurrentTask);
                }
                else
                {
                    var index = Board.Tasks.IndexOf(Board.Tasks.First(task => task.ID == CurrentTask.ID));
                    Board.Tasks[index] = CurrentTask;
                }
                collectionTimer.Stop();
                Debug.WriteLine($"[TaskSave] Task collection updated in {collectionTimer.ElapsedMilliseconds} ms.");

                var detailsTimer = Stopwatch.StartNew();
                await SavePendingTaskDetailsAsync(VerifySaveOwner).ConfigureAwait(true);
                VerifySaveOwner();
                detailsTimer.Stop();
                Debug.WriteLine($"[TaskSave] Pending details saved in {detailsTimer.ElapsedMilliseconds} ms.");

                var tagRefreshTimer = Stopwatch.StartNew();
                await RefreshTagCatalogAsync().ConfigureAwait(true);
                VerifySaveOwner();
                tagRefreshTimer.Stop();
                Debug.WriteLine($"[TaskSave] Tag catalog refreshed in {tagRefreshTimer.ElapsedMilliseconds} ms.");

                var suggestedTagsTimer = Stopwatch.StartNew();
                InitializeSuggestedTags();
                suggestedTagsTimer.Stop();
                Debug.WriteLine($"[TaskSave] Suggested tags initialized in {suggestedTagsTimer.ElapsedMilliseconds} ms.");

                var refreshTimer = Stopwatch.StartNew();
                RefreshTaskDetails();
                refreshTimer.Stop();
                Debug.WriteLine($"[TaskSave] Card refresh scheduled in {refreshTimer.ElapsedMilliseconds} ms.");

                saveTimer.Stop();
                Debug.WriteLine($"[TaskSave] Save completed in {saveTimer.ElapsedMilliseconds} ms.");
                LoadErrorMessage = string.Empty;
                TaskSaveErrorMessage = string.Empty;
                IsEditingTask = false;
                PaneTitle = string.Empty;
                IsPaneOpen = false;
            }
            catch (OperationCanceledException) { }
            catch (CloudWorkspaceSignInRequiredException ex)
            {
                TaskSaveErrorMessage = ex.Message;
                IsPaneOpen = true;
            }
            catch (CloudWorkspaceAccessRequiredException ex)
            {
                TaskSaveErrorMessage = ex.Message;
                IsPaneOpen = true;
            }
            catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                TaskSaveErrorMessage = "Sign in to use your cloud workspace.";
                IsPaneOpen = true;
            }
            catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
            {
                TaskSaveErrorMessage = ex.Message;
                IsPaneOpen = true;
            }
            catch (Exception ex)
            {
                TaskSaveErrorMessage = $"Task could not be saved. {ex.Message}";
                IsPaneOpen = true;
            }
        }

        private async Task<RowOpResult<TaskDto>> SaveTaskCoreAsync(TaskDto taskDto)
        {
            if (_dataModeService?.IsCloudMode == true && _apiClient != null && Board.WorkspaceId is { } workspaceId)
            {
                if (_cloudPageReader is not IClientBoardTaskSession session || _pageAccount is null)
                    throw new OperationCanceledException("Reopen the board before saving this cloud task.");
                var saved = await session.SaveOwnedTaskAsync(workspaceId, taskDto, CancellationToken.None, _pageAccount).ConfigureAwait(true);
                return new RowOpResult<TaskDto>(saved) { Success = true };
            }

            var localTasks = LocalTaskScope.Capture(_taskServices, Board.WorkspaceId);
            return await Task.Run(() => localTasks.SaveTask(taskDto)).ConfigureAwait(true);
        }

        public bool IsReminderSet(PresentationTask task)
        {
            return !string.IsNullOrEmpty(task.DueDate) &&
                task.TimeDue != null &&
                task.ReminderTime != "None" &&
                task.ReminderTime != "";
        }

        /// <summary>
        /// Deletes a task with the given ID from the list and updates the database.
        /// </summary>
        /// <param name="taskID"></param>
        public void DeleteTask(int taskID)
        {
            if (_usesTaskPages) { _ = MutatePagedTaskAsync(taskID, delete: true); return; }
            var task = Board.Tasks.FirstOrDefault(x => x.ID == taskID);
            if (task == null)
            {
                return;
            }

            var result = _taskServices.DeleteTask(taskID);
            if (!result.Success)
            {
                return;
            }

            Board.Tasks.Remove(task);
            CurrentTask = Board.Tasks.LastOrDefault() ?? new PresentationTask(new TaskDto { BoardId = Board.ID });
            IsPaneOpen = false;
            RefreshTaskDetails();
        }

        /// <summary>
        /// Delete's the specified tag from the current task's tag collection
        /// </summary>
        /// <param name="tag"></param>
        public void DeleteTag(string tag)
        {
            CurrentTask?.Tags.Remove(tag);
            OnPropertyChanged(nameof(TagText));
            OnPropertyChanged(nameof(CurrentTaskTagChips));
        }

        private static IReadOnlyList<KanbanStepPreview> BuildStepPreview(IEnumerable<TaskStepDto> steps) =>
            steps.Take(3).Select(step => new KanbanStepPreview
            {
                Id = step.Id,
                TaskId = step.TaskId,
                Title = step.Title,
                IsComplete = step.IsComplete,
                Position = step.Position
            }).ToList();

        private async Task RefreshEditorChecklistCardAsync()
        {
            if (_usesTaskPages)
            {
                // Only the server can supply totals outside the retained checklist window.
                await RefreshBoardTaskQueryAsync();
                return;
            }

            if (!_cardCache.TryGetValue(CurrentTask.ID.ToString(), out var card)) return;
            var steps = CurrentTask.Steps;
            card.StepCount = steps.Count;
            card.CompletedStepCount = steps.Count(step => step.IsComplete);
            card.StepPreview = BuildStepPreview(steps);
            if (card.Checklist is { } checklist) await checklist.ApplyEditorPreviewAsync(card.StepPreview);
        }

        public async Task AddStepAsync()
        {
            if (!CanAddStep)
            {
                return;
            }

            var step = new TaskStepDto { TaskId = CurrentTask.ID, Title = NewStepTitle.Trim(), Position = CurrentTaskSteps.Count };
            if (CurrentTask.ID <= 0)
            {
                CurrentTaskSteps.Add(step);
                NewStepTitle = string.Empty;
                OnPropertyChanged(nameof(HasTaskSteps));
                return;
            }

            var taskId = CurrentTask.ID;
            var editGeneration = _taskEditGeneration;
            var submittedTitle = NewStepTitle;
            IsStepBusy = true;
            StepStatus = string.Empty;
            try
            {
                var result = await SaveStepCoreAsync(step).ConfigureAwait(true);
                if (editGeneration != _taskEditGeneration) return;
                if (!result.Success)
                {
                    StepStatus = "Could not add the step. Try again.";
                    return;
                }

                if (CurrentTask.ID != taskId || editGeneration != _taskEditGeneration) return;

                CurrentTaskSteps.Add(result.Entity);
                SynchronizeCurrentTaskSteps();
                if (NewStepTitle == submittedTitle) NewStepTitle = string.Empty;
                StepStatus = string.Empty;
                OnPropertyChanged(nameof(HasTaskSteps));
                if (_usesTaskPages) await LoadStepPageAsync(true);
                if (editGeneration != _taskEditGeneration) return;
                await RefreshEditorChecklistCardAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (editGeneration == _taskEditGeneration) StepStatus = FormatStepFailureMessage(ex);
            }
            finally
            {
                if (editGeneration == _taskEditGeneration) IsStepBusy = false;
            }
        }

        public async Task DeleteStepAsync(TaskStepDto step)
        {
            if (IsStepBusy || !CurrentTaskSteps.Contains(step)) return;
            if (step.Id == 0)
            {
                CurrentTaskSteps.Remove(step);
                if (CurrentTask.ID <= 0)
                {
                    for (var index = 0; index < CurrentTaskSteps.Count; index++)
                        CurrentTaskSteps[index].Position = index;
                }
                else
                {
                    SynchronizeCurrentTaskSteps();
                }
                OnPropertyChanged(nameof(HasTaskSteps));
                return;
            }
            if (CurrentTask.ID <= 0 || step.TaskId != CurrentTask.ID) return;

            var generation = _taskEditGeneration;
            IsStepBusy = true;
            StepStatus = string.Empty;
            try
            {
                var owner = CaptureFallbackTaskOwner(editor: true);
                owner.Verify();
                if (owner.Cloud is { } cloud)
                {
                    await cloud.DeleteOwnedStepAsync(owner.WorkspaceId, step.TaskId, step.Id, CancellationToken.None, owner.Account!);
                }
                else
                {
                    var result = await Task.Run(() => owner.Local!.DeleteStep(step.Id));
                    owner.Verify();
                    if (!result.Success)
                    {
                        StepStatus = "Could not delete the step. Try again.";
                        return;
                    }
                }

                owner.Verify();
                CurrentTaskSteps.Remove(step);
                SynchronizeCurrentTaskSteps();
                if (OriginalTask?.ID == CurrentTask.ID &&
                    OriginalTask.Steps.FirstOrDefault(item => item.Id == step.Id) is { } originalStep)
                    OriginalTask.Steps.Remove(originalStep);
                OnPropertyChanged(nameof(HasTaskSteps));
                if (_usesTaskPages)
                    await LoadStepPageAsync(true, fromStart: _visibleStepId == step.Id || CurrentTaskSteps.Count == 0);
                owner.Verify();
                await RefreshEditorChecklistCardAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (generation == _taskEditGeneration) StepStatus = FormatStepFailureMessage(ex, "delete");
            }
            finally
            {
                if (generation == _taskEditGeneration) IsStepBusy = false;
            }
        }

        public async Task ToggleStepAsync(TaskStepDto step)
        {
            if (IsStepBusy || step.Id <= 0)
            {
                return;
            }

            var taskId = CurrentTask.ID;
            var editGeneration = _taskEditGeneration;
            var wasComplete = step.IsComplete;
            var previousCompletedAt = step.CompletedAt;
            step.IsComplete = !step.IsComplete;
            step.CompletedAt = step.IsComplete ? DateTimeOffset.Now : null;
            IsStepBusy = true;
            StepStatus = string.Empty;
            try
            {
                var result = await SaveStepCoreAsync(step).ConfigureAwait(true);
                if (editGeneration != _taskEditGeneration) return;
                if (!result.Success || CurrentTask.ID != taskId)
                {
                    step.IsComplete = wasComplete;
                    step.CompletedAt = previousCompletedAt;
                    StepStatus = result.Success ? string.Empty : "Could not update the step. Try again.";
                    return;
                }

                var index = CurrentTaskSteps.IndexOf(step);
                if (index >= 0)
                {
                    CurrentTaskSteps[index] = result.Entity;
                }

                SynchronizeCurrentTaskSteps();
                StepStatus = string.Empty;
                await RefreshEditorChecklistCardAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                step.IsComplete = wasComplete;
                step.CompletedAt = previousCompletedAt;
                if (editGeneration == _taskEditGeneration) StepStatus = FormatStepFailureMessage(ex, "update");
            }
            finally
            {
                if (editGeneration == _taskEditGeneration) IsStepBusy = false;
            }
        }

        public async Task PostOrUpdateActivityAsync()
        {
            if (CurrentTask.ID <= 0)
            {
                ActivityStatus = "Save the task before posting activity.";
                return;
            }

            if (IsActivityBusy)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(ActivityDraftText))
            {
                ActivityStatus = "Write an update before posting.";
                return;
            }

            var body = ActivityDraftText.Trim();
            if (body.Length > 4000)
            {
                ActivityStatus = "Activity updates must be 4000 characters or fewer.";
                return;
            }

            var taskId = CurrentTask.ID;
            var editingEntry = _editingActivityEntry;
            var pagedOwner = _isPageOwnerCurrent;
            var mutationOwner = _commitPageOwner;
            var editingTask = CurrentTask;
            var editingBoard = Board;
            var wasCloud = _dataModeService?.IsCloudMode == true;
            InvalidateActivityPages();
            IsActivityBusy = true;
            ActivityStatus = editingEntry == null ? "Posting update..." : "Saving update...";

            RowOpResult<TaskActivityEntryDto> result;
            try
            {
                result = await SaveActivityCoreAsync(new TaskActivityEntryDto
                {
                    Id = editingEntry?.Id ?? 0,
                    TaskId = taskId,
                    AuthorUserProfileId = editingEntry?.AuthorUserProfileId,
                    AuthorDisplayName = editingEntry?.AuthorDisplayName ?? "You",
                    Body = body,
                    CreatedAt = editingEntry?.CreatedAt ?? DateTimeOffset.Now,
                    UpdatedAt = editingEntry?.UpdatedAt,
                    DeletedAt = editingEntry?.DeletedAt
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = new RowOpResult<TaskActivityEntryDto>(editingEntry ?? new TaskActivityEntryDto())
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }

            await RunOnUiAsync(() => CommitActivityMutation(mutationOwner,
                () => CurrentTask.ID == taskId && pagedOwner?.Invoke() != false
                    && ReferenceEquals(mutationOwner, _commitPageOwner) && ReferenceEquals(editingTask, CurrentTask)
                    && ReferenceEquals(editingBoard, Board) && wasCloud == (_dataModeService?.IsCloudMode == true), () =>
            {
                if (!result.Success)
                {
                    ActivityStatus = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Could not save activity." : result.ErrorMessage;
                    return;
                }

                if (editingEntry == null)
                {
                    CurrentTaskActivityEntries.Insert(0, result.Entity);
                }
                else
                {
                    var existing = CurrentTaskActivityEntries.FirstOrDefault(item => item.Id == editingEntry.Id);
                    var index = existing is null ? -1 : CurrentTaskActivityEntries.IndexOf(existing);
                    if (index >= 0)
                    {
                        CurrentTaskActivityEntries[index] = result.Entity;
                    }
                }

                ActivityDraftText = string.Empty;
                _editingActivityEntry = null;
                ActivityStatus = string.Empty;
                UpdateRecentActivityContext(taskId);
                OnPropertyChanged(nameof(HasTaskActivity));
                OnPropertyChanged(nameof(IsEditingActivity));
                OnPropertyChanged(nameof(ActivitySubmitText));
            })).ConfigureAwait(false);
        }

        public void BeginEditActivity(TaskActivityEntryDto entry)
        {
            if (IsActivityBusy)
            {
                return;
            }

            _editingActivityEntry = entry;
            ActivityDraftText = entry.Body;
            ActivityStatus = string.Empty;
            OnPropertyChanged(nameof(IsEditingActivity));
            OnPropertyChanged(nameof(ActivitySubmitText));
        }

        public void CancelEditActivity()
        {
            if (IsActivityBusy)
            {
                return;
            }

            _editingActivityEntry = null;
            ActivityDraftText = string.Empty;
            ActivityStatus = string.Empty;
            OnPropertyChanged(nameof(IsEditingActivity));
            OnPropertyChanged(nameof(ActivitySubmitText));
        }

        public async Task DeleteActivityAsync(TaskActivityEntryDto entry)
        {
            if (IsActivityBusy)
            {
                return;
            }

            IsActivityBusy = true;
            InvalidateActivityPages();
            var pagedOwner = _isPageOwnerCurrent;
            var mutationOwner = _commitPageOwner;
            var editingTask = CurrentTask;
            var editingBoard = Board;
            var wasCloud = _dataModeService?.IsCloudMode == true;
            ActivityStatus = "Deleting update...";

            RowOpResult result;
            try
            {
                result = await DeleteActivityCoreAsync(entry).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = new RowOpResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }

            await RunOnUiAsync(() => CommitActivityMutation(mutationOwner,
                () => CurrentTask.ID == entry.TaskId && pagedOwner?.Invoke() != false
                    && ReferenceEquals(mutationOwner, _commitPageOwner) && ReferenceEquals(editingTask, CurrentTask)
                    && ReferenceEquals(editingBoard, Board) && wasCloud == (_dataModeService?.IsCloudMode == true), () =>
            {
                if (!result.Success)
                {
                    ActivityStatus = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Could not delete activity." : result.ErrorMessage;
                    return;
                }

                CurrentTaskActivityEntries.Remove(entry);
                if (ReferenceEquals(_editingActivityEntry, entry))
                {
                    _editingActivityEntry = null;
                    ActivityDraftText = string.Empty;
                    OnPropertyChanged(nameof(IsEditingActivity));
                    OnPropertyChanged(nameof(ActivitySubmitText));
                }

                ActivityStatus = string.Empty;
                UpdateRecentActivityContext(entry.TaskId);
                OnPropertyChanged(nameof(HasTaskActivity));
            })).ConfigureAwait(false);
        }

        public async Task RefreshActivityIfOpenAsync(int taskId)
        {
            if (!IsPaneOpen || CurrentTask.ID != taskId || taskId <= 0)
            {
                return;
            }

            if (UsesActivityPaging)
            {
                await RefreshPagedActivityAsync();
                return;
            }

            List<TaskActivityEntryDto> activityEntries;
            var activityOwner = CaptureFallbackTaskOwner(editor: true);
            try
            {
                activityEntries = await Task.Run(() =>
                {
                    activityOwner.Verify();
                    return activityOwner.Local!.GetActivity(taskId).ToList();
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await RunOnUiAsync(() =>
                {
                    if (!activityOwner.IsCurrent()) return;
                    ActivityStatus = FormatActivityFailureMessage(ex);
                }).ConfigureAwait(false);
                return;
            }

            await RunOnUiAsync(() =>
            {
                if (!activityOwner.IsCurrent()) return;
                CurrentTaskActivityEntries.Clear();
                foreach (var activity in activityEntries)
                {
                    CurrentTaskActivityEntries.Add(activity);
                }

                ActivityStatus = "Activity updated.";
                UpdateRecentActivityContext(taskId);
                OnPropertyChanged(nameof(HasTaskActivity));
            }).ConfigureAwait(false);
        }

        public async Task SetStepCompleteFromBoardAsync(KanbanTaskCard card, KanbanStepPreview stepPreview, bool isComplete)
        {
            if (stepPreview.Id <= 0)
            {
                return;
            }

            var previousComplete = stepPreview.IsComplete;
            var previousCompletedCount = card.CompletedStepCount;
            if (previousComplete == isComplete)
            {
                return;
            }

            var stepOwner = CaptureFallbackTaskOwner();
            if (card.Checklist?.BeginMutation() == false) return;
            var confirmed = false;
            stepPreview.IsComplete = isComplete;
            card.CompletedStepCount = Math.Clamp(
                card.CompletedStepCount + (isComplete ? 1 : -1),
                0,
                card.StepCount);

            var presentationTask = Board.Tasks.FirstOrDefault(task => task.ID == stepPreview.TaskId);
            var presentationStep = presentationTask?.Steps.FirstOrDefault(step => step.Id == stepPreview.Id);
            if (presentationStep != null)
            {
                presentationStep.IsComplete = isComplete;
                presentationStep.CompletedAt = isComplete ? DateTimeOffset.Now : null;
            }

            try
            {
                var result = _usesTaskPages
                    ? await SavePagedBoardStepAsync(stepPreview.TaskId, stepPreview.Id, isComplete)
                    : await SaveFallbackBoardStepAsync(stepPreview.TaskId, stepPreview.Id, isComplete, stepOwner);

                if (!stepOwner.IsCurrent()) return;
                confirmed = result;
                if (!result)
                {
                    stepPreview.IsComplete = previousComplete;
                    card.CompletedStepCount = previousCompletedCount;
                    if (presentationStep != null)
                    {
                        presentationStep.IsComplete = previousComplete;
                        presentationStep.CompletedAt = previousComplete ? DateTimeOffset.Now : null;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!stepOwner.IsCurrent()) return;
                stepPreview.IsComplete = previousComplete;
                card.CompletedStepCount = previousCompletedCount;
                if (presentationStep != null)
                {
                    presentationStep.IsComplete = previousComplete;
                    presentationStep.CompletedAt = previousComplete ? DateTimeOffset.Now : null;
                }

                LoadErrorMessage = $"Step could not be saved. {ex.Message}";
            }
            finally
            {
                card.Checklist?.EndMutation(stepPreview, confirmed);
            }
        }

        public void SaveNote()
        {
            if (CurrentTask.ID <= 0 || string.IsNullOrWhiteSpace(NoteText))
            {
                return;
            }

            var documentPath = WriteNoteDocument(CurrentTask, NoteText);
            var result = _taskServices.AddNoteVersion(new TaskNoteVersionDto
            {
                TaskId = CurrentTask.ID,
                Content = NoteText,
                DocumentPath = documentPath
            });

            if (result.Success)
            {
                CurrentTaskNoteVersions.Insert(0, result.Entity);
            }
        }

        public void AddAttachmentFromFile(string sourcePath)
        {
            CaptureUiContext();
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return;
            }

            var sourceInfo = new FileInfo(sourcePath);
            if (ExceedsAttachmentLimit(sourceInfo.Length))
            {
                AddFailedAttachmentUpload(sourceInfo, $"{sourceInfo.Name} is larger than the {MaxAttachmentSizeLabel} attachment limit.");
                AttachmentStatus = $"{sourceInfo.Name} is larger than the {MaxAttachmentSizeLabel} attachment limit.";
                return;
            }

            if (IsBlockedAttachmentFile(sourceInfo.Name))
            {
                const string message = "This file type is not allowed for attachments.";
                AddFailedAttachmentUpload(sourceInfo, message);
                AttachmentStatus = message;
                return;
            }

            if (CurrentTask.ID <= 0)
            {
                AddAttachmentDisplayItem(new TaskAttachmentDto
                {
                    TaskId = 0,
                    WorkspaceId = Board.WorkspaceId ?? 0,
                    FileName = sourceInfo.Name,
                    OriginalFileName = sourceInfo.Name,
                    ContentType = ResolveContentType(sourceInfo.Name),
                    StoragePath = sourcePath,
                    SizeBytes = sourceInfo.Length,
                    CreatedAt = DateTimeOffset.Now
                }, insertAtTop: true);
                AttachmentStatus = $"Ready to attach {sourceInfo.Name} when the task is saved.";
                OnPropertyChanged(nameof(HasTaskAttachments));
                return;
            }

            var upload = new AttachmentUploadItemViewModel(
                CurrentTask.ID,
                Board.WorkspaceId ?? 0,
                Guid.NewGuid().ToString("N"),
                sourceInfo.Name,
                sourcePath,
                sourceInfo.Length,
                ResolveContentType(sourceInfo.Name));
            AddUploadDisplayItem(upload);
            AttachmentStatus = $"Queued {sourceInfo.Name}.";
            StartAttachmentUploadQueue();
        }

        public void CancelAttachmentUpload(AttachmentUploadItemViewModel upload)
        {
            if (upload.Status == "queued")
            {
                upload.Status = "canceled";
                upload.ErrorMessage = string.Empty;
                return;
            }

            upload.Cancellation?.Cancel();
        }

        public void RetryAttachmentUpload(AttachmentUploadItemViewModel upload)
        {
            if (_attachmentOwners.TryGetValue(upload, out var owner) && owner.LocalOutcome.IsUncertain)
            {
                SetUncertainAttachmentUpload(upload);
                return;
            }
            if (!File.Exists(upload.SourcePath))
            {
                upload.Status = "failed";
                upload.ErrorMessage = "Source file was not found.";
                return;
            }

            var sourceInfo = new FileInfo(upload.SourcePath);
            if (ExceedsAttachmentLimit(sourceInfo.Length))
            {
                upload.Status = "failed";
                upload.ErrorMessage = $"{sourceInfo.Name} is larger than the {MaxAttachmentSizeLabel} attachment limit.";
                return;
            }

            if (IsBlockedAttachmentFile(sourceInfo.Name))
            {
                upload.Status = "failed";
                upload.ErrorMessage = "This file type is not allowed for attachments.";
                return;
            }

            upload.ProgressPercent = 0;
            upload.ErrorMessage = string.Empty;
            upload.Status = "queued";
            StartAttachmentUploadQueue();
        }

        public void RemoveAttachmentUpload(AttachmentUploadItemViewModel upload)
        {
            upload.Cancellation?.Cancel();
            RemoveUploadDisplayItem(upload);
        }

        public void RemoveAttachment(TaskAttachmentDto attachment)
        {
            _ = RemoveAttachmentAsync(attachment);
        }

        public async Task RemoveAttachmentAsync(TaskAttachmentDto attachment)
        {
            await RemoveOwnedAttachmentAsync(attachment);
        }

        private void StartAttachmentUploadQueue()
        {
            CaptureUiContext();
            if (_isProcessingAttachmentUploads)
            {
                return;
            }

            _isProcessingAttachmentUploads = true;
            _ = Task.Run(ProcessAttachmentUploadQueueAsync);
        }

        private async Task ProcessAttachmentUploadQueueAsync()
        {
            try
            {
                while (await RunOnUiAsync(() => AttachmentUploadQueue.FirstOrDefault(upload => upload.Status == "queued")).ConfigureAwait(false) is { } next)
                {
                    await UploadAttachmentFromFileAsync(next).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                await RunOnUiAsync(() => AttachmentStatus = MapAttachmentUploadFailure(ex)).ConfigureAwait(false);
            }
            finally
            {
                await RunOnUiAsync(() => _isProcessingAttachmentUploads = false).ConfigureAwait(false);
            }
        }

        private void AddFailedAttachmentUpload(FileInfo sourceInfo, string message)
        {
            var upload = new AttachmentUploadItemViewModel(
                CurrentTask.ID,
                Board.WorkspaceId ?? 0,
                Guid.NewGuid().ToString("N"),
                sourceInfo.Name,
                sourceInfo.FullName,
                sourceInfo.Length,
                ResolveContentType(sourceInfo.Name))
            {
                Status = "failed",
                ErrorMessage = NormalizeAttachmentFailureMessage(message)
            };

            AddUploadDisplayItem(upload);
        }

        private void AddAttachmentDisplayItem(TaskAttachmentDto attachment, bool insertAtTop = false)
        {
            var row = AttachmentListItemViewModel.FromAttachment(attachment);
            if (insertAtTop)
            {
                CurrentTaskAttachments.Insert(0, attachment);
                AttachmentItems.Insert(0, row);
            }
            else
            {
                CurrentTaskAttachments.Add(attachment);
                AttachmentItems.Add(row);
            }

            OnPropertyChanged(nameof(HasTaskAttachments));
        }

        private void AddUploadDisplayItem(AttachmentUploadItemViewModel upload)
        {
            _attachmentOwners.Add(upload, CaptureAttachmentOwner());
            AttachmentUploadQueue.Add(upload);
            var row = AttachmentListItemViewModel.FromUpload(upload);
            row.AttachUploadNotifications();
            AttachmentItems.Insert(0, row);
            OnPropertyChanged(nameof(HasAttachmentUploads));
        }

        private void RemoveUploadDisplayItem(AttachmentUploadItemViewModel upload)
        {
            AttachmentUploadQueue.Remove(upload);
            var row = AttachmentItems.FirstOrDefault(item => ReferenceEquals(item.Upload, upload));
            if (row != null)
            {
                row.DetachUploadNotifications();
                AttachmentItems.Remove(row);
            }

            OnPropertyChanged(nameof(HasAttachmentUploads));
        }

        private void RemoveAttachmentDisplayItem(TaskAttachmentDto attachment)
        {
            CurrentTaskAttachments.Remove(attachment);
            var row = AttachmentItems.FirstOrDefault(item => ReferenceEquals(item.Attachment, attachment) || item.Attachment?.Id == attachment.Id && attachment.Id > 0);
            if (row != null)
            {
                AttachmentItems.Remove(row);
            }

            OnPropertyChanged(nameof(HasTaskAttachments));
        }

        private void ReplaceAttachmentDisplayItem(TaskAttachmentDto oldAttachment, TaskAttachmentDto newAttachment)
        {
            var index = CurrentTaskAttachments.IndexOf(oldAttachment);
            if (index >= 0)
            {
                CurrentTaskAttachments[index] = newAttachment;
            }

            var rowIndex = AttachmentItems
                .Select((row, rowIndex) => new { row, rowIndex })
                .FirstOrDefault(candidate => ReferenceEquals(candidate.row.Attachment, oldAttachment))
                ?.rowIndex;
            if (rowIndex is { } displayIndex)
            {
                AttachmentItems[displayIndex] = AttachmentListItemViewModel.FromAttachment(newAttachment);
            }
            else
            {
                AttachmentItems.Add(AttachmentListItemViewModel.FromAttachment(newAttachment));
            }

            OnPropertyChanged(nameof(HasTaskAttachments));
        }

        private void ConvertUploadDisplayItem(AttachmentUploadItemViewModel upload, TaskAttachmentDto attachment)
        {
            AttachmentUploadQueue.Remove(upload);
            CurrentTaskAttachments.Insert(0, attachment);
            var row = AttachmentItems.FirstOrDefault(item => ReferenceEquals(item.Upload, upload));
            if (row == null)
            {
                AttachmentItems.Insert(0, AttachmentListItemViewModel.FromAttachment(attachment));
            }
            else
            {
                row.ConvertToAttachment(attachment);
            }

            OnPropertyChanged(nameof(HasAttachmentUploads));
            OnPropertyChanged(nameof(HasTaskAttachments));
        }

        private static bool IsBlockedAttachmentFile(string fileName)
        {
            var extension = Path.GetExtension(fileName);
            return !string.IsNullOrWhiteSpace(extension) && BlockedAttachmentExtensions.Contains(extension);
        }

        private void UpdateAttachmentUpload(AttachmentUploadItemViewModel upload, Action update)
        {
            CaptureUiContext();
            if (_uiContext == null || SynchronizationContext.Current == _uiContext)
            {
                update();
                return;
            }

            _uiContext.Post(_ => update(), null);
        }

        private void CaptureUiContext()
        {
            if (_uiContext != null || SynchronizationContext.Current is not { } current)
            {
                return;
            }

            _uiContext = current;
        }

        private Task RunOnUiAsync(Action action)
        {
            CaptureUiContext();
            if (_uiContext == null || SynchronizationContext.Current == _uiContext)
            {
                action();
                return Task.CompletedTask;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _uiContext.Post(_ =>
            {
                try
                {
                    action();
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }, null);

            return completion.Task;
        }

        private Task<T> RunOnUiAsync<T>(Func<T> action)
        {
            CaptureUiContext();
            if (_uiContext == null || SynchronizationContext.Current == _uiContext)
            {
                return Task.FromResult(action());
            }

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _uiContext.Post(_ =>
            {
                try
                {
                    completion.SetResult(action());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }, null);

            return completion.Task;
        }

        private static string MapAttachmentUploadFailure(Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                return string.Empty;
            }

            if (ex is KanbanApiException apiException)
            {
                return apiException.Code switch
                {
                    "blocked_file_type" => "This file type is not allowed for attachments.",
                    "file_too_large" => "This file is larger than the attachment limit.",
                    "quota_exceeded" when apiException.StatusCode == HttpStatusCode.Conflict =>
                        CloudAccessMessages.ForServer("attachments.storage_bytes", detail: apiException.Message),
                    _ when apiException.StatusCode == HttpStatusCode.PaymentRequired &&
                        (apiException.Code == "attachments_not_included" || apiException.Feature is "attachments.enabled" or "attachments.storage_bytes")
                        => apiException.Message,
                    "sha256_mismatch" => "Attachment verification failed. Try uploading the file again.",
                    "upload_expired" => "The upload session expired. Try uploading the file again.",
                    "blob_not_found" => "Attachment upload did not reach storage. Try again.",
                    "blob_size_mismatch" => "Attachment verification failed because the uploaded size changed.",
                    _ when apiException.StatusCode == HttpStatusCode.PaymentRequired => "Cloud access is required to upload attachments.",
                    _ when apiException.StatusCode == HttpStatusCode.Unauthorized => "Sign in again to upload attachments.",
                    _ => NormalizeAttachmentFailureMessage(apiException.Message)
                };
            }

            if (ex is TimeoutException)
            {
                return "Attachment upload timed out. Try again.";
            }

            if (ex is HttpRequestException)
            {
                return "Attachment upload failed before it reached storage.";
            }

            if (ex is IOException)
            {
                return "The attachment file could not be read.";
            }

            return "Attachment upload failed. Try again.";
        }

        private static string NormalizeAttachmentFailureMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return "Attachment upload failed. Try again.";
            }

            var normalized = new string(message.Where(ch => !char.IsControl(ch)).ToArray()).Trim();

            if (string.IsNullOrWhiteSpace(normalized))
            {
                return "Attachment upload failed. Try again.";
            }

            return normalized.Length <= MaxAttachmentFailureMessageLength
                ? normalized
                : $"{normalized[..MaxAttachmentFailureMessageLength]}...";
        }

        private async Task UploadAttachmentFromFileAsync(AttachmentUploadItemViewModel upload)
        {
            if (upload.Status != "queued")
            {
                return;
            }

            if (!_attachmentOwners.TryGetValue(upload, out var owner))
            {
                upload.Status = "canceled";
                return;
            }

            var cancellation = new CancellationTokenSource();
            await RunOnUiAsync(() =>
            {
                upload.Cancellation?.Dispose();
                upload.Cancellation = cancellation;
                upload.IsBusy = true;
                upload.Status = "uploading";
                upload.ProgressPercent = 0;
            }).ConfigureAwait(false);

            try
            {
                TaskAttachmentDto? saved;
                owner.Verify();
                if (owner.CloudSession is not null)
                {
                    var timings = Stopwatch.StartNew();
                    var lastProgressUpdate = Stopwatch.StartNew();
                    var lastPercent = -1;
                    await using var stream = new FileStream(
                        upload.SourcePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 1024 * 1024,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var uploadSizeBytes = stream.Length;
                    saved = await owner.CloudSession.UploadOwnedAttachmentAsync(
                        owner.WorkspaceId,
                        new(owner.TaskId, stream, upload.FileName, upload.ContentType, upload.ClientUploadId),
                        progress =>
                        {
                            var shouldUpdate =
                                progress.Phase != AttachmentTransferProgress.Uploading ||
                                progress.Percent != lastPercent && lastProgressUpdate.ElapsedMilliseconds >= 100 ||
                                progress.Percent - lastPercent >= 2;
                            if (!shouldUpdate)
                            {
                                return;
                            }

                            lastPercent = progress.Percent;
                            lastProgressUpdate.Restart();
                            UpdateAttachmentUpload(upload, () =>
                            {
                                if (!owner.IsCurrent()) return;
                                upload.ProgressPercent = progress.Percent;
                                upload.Status = progress.Phase == AttachmentTransferProgress.Verifying
                                    ? "verifying"
                                    : progress.Phase == AttachmentTransferProgress.Complete
                                        ? "complete"
                                        : "uploading";
                            });
                        },
                        cancellation.Token, owner.Account!).ConfigureAwait(false);
                    Debug.WriteLine($"Attachment upload finished: {upload.FileName}; {uploadSizeBytes} bytes; {timings.ElapsedMilliseconds} ms");
                }
                else
                {
                    await RunOnUiAsync(() => upload.Status = "saving").ConfigureAwait(false);
                    cancellation.Token.ThrowIfCancellationRequested();
                    saved = SaveAttachmentFromSource(upload.SourcePath, owner, upload.ClientUploadId, cancellation.Token);
                    await RunOnUiAsync(() =>
                    {
                        upload.ProgressPercent = 100;
                        upload.Status = "verifying";
                    }).ConfigureAwait(false);
                }

                if (saved == null)
                {
                    await RunOnUiAsync(() =>
                    {
                        upload.Status = "failed";
                        upload.ErrorMessage = "Attachment could not be saved.";
                    }).ConfigureAwait(false);
                    return;
                }

                await RunOnUiAsync(() => owner.Publish(() =>
                {
                    upload.AttachmentId = saved.Id;
                    upload.Status = "complete";
                    upload.IsBusy = false;

                    if (CurrentTask.ID == upload.TaskId)
                    {
                        ConvertUploadDisplayItem(upload, saved);
                        AttachmentStatus = $"Attached {saved.FileName}.";
                    }
                    else
                    {
                        RemoveUploadDisplayItem(upload);
                    }
                })).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await RunOnUiAsync(() =>
                {
                    if (owner.LocalOutcome.IsUncertain) SetUncertainAttachmentUpload(upload);
                    else
                    {
                        upload.Status = "canceled";
                        upload.ErrorMessage = string.Empty;
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var message = MapAttachmentUploadFailure(ex);
                await RunOnUiAsync(() =>
                {
                    if (owner.LocalOutcome.IsUncertain) SetUncertainAttachmentUpload(upload);
                    else
                    {
                        upload.Status = "failed";
                        upload.ErrorMessage = message;
                    }
                    if (owner.IsCurrent()) AttachmentStatus = upload.ErrorMessage;
                }).ConfigureAwait(false);
            }
            finally
            {
                await RunOnUiAsync(() => upload.IsBusy = false).ConfigureAwait(false);
            }
        }

        public void OpenAttachment(TaskAttachmentDto attachment)
        {
            if (File.Exists(attachment.StoragePath))
            {
                Process.Start(new ProcessStartInfo(attachment.StoragePath) { UseShellExecute = true });
                return;
            }

            if (IsCloudAttachment(attachment))
            {
                _ = OpenCloudAttachmentAsync(attachment);
            }
        }

        public void RevealAttachment(TaskAttachmentDto attachment)
        {
            if (File.Exists(attachment.StoragePath))
            {
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!Path.IsPathFullyQualified(windows)) return;
                var explorer = Path.Combine(windows, "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"/select,\"{attachment.StoragePath}\"") { UseShellExecute = true });
                return;
            }

            if (IsCloudAttachment(attachment))
            {
                AttachmentStatus = "Cloud attachments download before opening and are not stored in a local folder.";
            }
        }

        private TaskAttachmentDto? SaveAttachmentFromSource(string sourcePath, AttachmentOperationContext owner,
            string clientUploadId, CancellationToken cancellationToken = default)
        {
            owner.Verify();
            cancellationToken.ThrowIfCancellationRequested();
            if (owner.LocalOutcome.IsUncertain)
                throw new InvalidOperationException("The previous attachment save was not confirmed. Refresh attachments to check the result before adding this file again.");
            if (owner.TaskId <= 0 || owner.LocalTasks is null || string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return null;
            }

            var attachmentFolder = Path.Combine(owner.TaskFolder, "Attachments");
            Directory.CreateDirectory(attachmentFolder);
            var fileName = Path.GetFileName(sourcePath);
            var targetPath = Path.Combine(attachmentFolder, $"{Guid.NewGuid():N}_{fileName}");
            File.Copy(sourcePath, targetPath, overwrite: false);
            var info = new FileInfo(targetPath);
            try
            {
                owner.Verify();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                // Only this newly created copy is ours, and persistence has not been called yet.
                TryDeleteFile(targetPath);
                throw;
            }
            // The captured local adapter cannot dispatch this copy into a replacement cloud account.
            // Keep the owned copy if dispatch has an uncertain result; never delete the user's source.
            var draft = new TaskAttachmentDto
            {
                TaskId = owner.TaskId,
                WorkspaceId = owner.WorkspaceId,
                FileName = fileName,
                OriginalFileName = fileName,
                ContentType = ResolveContentType(fileName),
                StoragePath = targetPath,
                SizeBytes = info.Length,
                ClientUploadId = clientUploadId
            };
            try
            {
                var result = owner.LocalTasks.AddAttachment(draft);
                if (result.Success && result.Entity is null)
                    throw new InvalidOperationException("Attachment save was acknowledged without its saved identity. Refresh attachments to check the result.");
                return result.Success ? result.Entity : null;
            }
            catch
            {
                owner.LocalOutcome.IsUncertain = true;
                throw;
            }
        }

        private async Task OpenCloudAttachmentAsync(TaskAttachmentDto attachment)
        {
            await DownloadOwnedAttachmentAsync(attachment,
                path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
        }

        private static bool IsCloudAttachment(TaskAttachmentDto attachment) => attachment.IsCloudAttachment;

        private static string ResolveContentType(string fileName)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            return extension switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".pdf" => "application/pdf",
                ".txt" => "text/plain",
                ".csv" => "text/csv",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                _ => "application/octet-stream"
            };
        }

        private static string SanitizeFileName(string fileName)
        {
            fileName = Path.GetFileName(fileName);
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                fileName = fileName.Replace(invalid, '_');
            }

            return string.IsNullOrWhiteSpace(fileName) ? "attachment" : fileName;
        }

        /// <summary>
        /// Cancels editing for the CurrentTask and reverts changes
        /// </summary>
        public void CancelEdit()
        {
            _taskEditGeneration++;
            IsProgressRingActive = true;
            IsEditingTask = false;
            PaneTitle = "";
            IsPaneOpen = false;

            // Revert changes to Current Task from OriginalTask, a 
            // copy created when the EditTask command is called
            if (OriginalTask != null && !_usesTaskPages)
            {
                int index = Board.Tasks.IndexOf(CurrentTask);
                var tempTask = new PresentationTask(OriginalTask.ToTaskDTO());

                if (index >= 0) Board.Tasks[index] = tempTask;
                Board.Tasks = new ObservableCollection<PresentationTask>(
                    Board.Tasks.OrderBy(x => x.PositionKey).ThenBy(x => x.ID));

                // Check if a toast notification was deleted
                if (OriginalTask.ReminderTime != DEFAULT_REMINDER_TIME)
                    PrepareAndScheduleToastNotification();
            }

            IsProgressRingActive = false;
        }

        /// <summary>
        /// Sets the new column name and max task limit of
        /// the column changed and updates column in database.
        /// </summary>
        /// <param name="originalColName"></param>
        /// <param name="newColName"></param>
        public void UpdateColumn(string originalName)
        {
            UpdateColumnDetails(originalName, NewColumnName, NewColumnMax);
            NewColumnName = string.Empty;
        }

        /// <summary>
        /// Inserts a tag to the current task's tag collection.
        /// </summary>
        /// <param name="tag"></param>
        /// <returns>A bool containing whether the tag was successfully added or not.</returns>
        public bool AddTag(string tag)
        {
            tag = tag.Trim();
            if (string.IsNullOrWhiteSpace(tag) || CurrentTask.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            CurrentTask.Tags.Add(tag);
            if (!Board.TagsCollection.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                Board.TagsCollection.Add(tag);
            }

            SuggestedTagsCollection.Remove(tag);
            OnPropertyChanged(nameof(TagText));
            OnPropertyChanged(nameof(CurrentTaskTagChips));
            return true;
        }

        public void ForgetDeletedWorkspaceTag(string name)
        {
            foreach (var task in Board.Tasks) RemoveTagName(task.Tags, name);
            if (OriginalTask is not null) RemoveTagName(OriginalTask.Tags, name);
            RemoveTaskTag(name);
            RefreshTaskDetails();
        }

        public void RemoveTaskTag(string name)
        {
            if (CurrentTask.TagDisplay is { } display)
                CurrentTask.TagDisplay = display.Where(tag => !StringComparer.OrdinalIgnoreCase.Equals(tag.RawName, name)).ToArray();
            ApplyTags(CurrentTask.Tags.Where(tag => !StringComparer.OrdinalIgnoreCase.Equals(tag, name)));
        }

        public void ApplyTags(IEnumerable<string> tags, IReadOnlyList<TaskTagDto>? selectedTags = null)
        {
            CurrentTask.Tags = new ObservableCollection<string>(
                tags
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(tag => tag.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase));

            if (selectedTags is not null)
            {
                ApplyTagCatalog(TagCatalog.Concat(selectedTags)
                    .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.Last()).ToArray());
            }

            if (CurrentTask.TagDisplay is not null && selectedTags is not null && Board.WorkspaceId is { } workspaceId)
            {
                CurrentTask.TagDisplay = CurrentTask.Tags.Select(name =>
                {
                    var tag = selectedTags.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    return new TagDisplayDto(workspaceId, name, tag?.Id, tag?.Name ?? name, tag?.ColorHex);
                }).ToArray();
            }

            OnPropertyChanged(nameof(TagText));
            OnPropertyChanged(nameof(CurrentTaskTagChips));
            InitializeSuggestedTags();
            if (UsesTaskPages) _ = RefreshPagedTagColorsAsync(force: true);
        }

        public TaskTagDto? SaveCatalogTag(TaskTagDto tag, string? oldName = null)
        {
            var result = _tagServices.SaveTag(tag);
            if (!result.Success)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(oldName) &&
                !oldName.Equals(result.Entity.Name, StringComparison.OrdinalIgnoreCase))
            {
                ReplaceTagNameInMemory(oldName, result.Entity.Name);
            }

            RefreshTagCatalog();
            RefreshTaskDetails();
            OnPropertyChanged(nameof(CurrentTaskTagChips));
            return result.Entity;
        }

        public void DeleteCatalogTag(TaskTagDto tag, bool removeFromTasks)
        {
            if (tag.Id <= 0)
            {
                return;
            }

            var result = _tagServices.DeleteTag(tag.Id, removeFromTasks);
            if (!result.Success)
            {
                return;
            }

            if (removeFromTasks)
            {
                foreach (var task in Board.Tasks)
                {
                    RemoveTagName(task.Tags, tag.Name);
                }

                RemoveTagName(CurrentTask.Tags, tag.Name);
                OnPropertyChanged(nameof(TagText));
                OnPropertyChanged(nameof(CurrentTaskTagChips));
            }

            RefreshTagCatalog();
            RefreshTaskDetails();
            OnPropertyChanged(nameof(CurrentTaskTagChips));
        }

        public void RefreshTagCatalog()
        {
            ApplyTagCatalog(_tagServices.GetTags().OrderBy(tag => tag.Name));
        }

        private async Task RefreshTagCatalogAsync()
        {
            if (UsesTaskPages) { await RefreshPagedTagColorsAsync(force: true); return; }
            var board = Board;
            var cloud = _dataModeService?.IsCloudMode == true || _cloudPageReader is not null;
            var commit = _commitPageOwner;
            var owner = _isPageOwnerCurrent;
            bool Current() => ReferenceEquals(board, Board) &&
                cloud == (_dataModeService?.IsCloudMode == true || _cloudPageReader is not null) &&
                (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true);
            IReadOnlyList<TaskTagDto> tags;
            if (cloud)
            {
                if (_cloudPageReader is not IClientTaskTagSelectionReader reader || _pageAccount is null || board.WorkspaceId != _pageWorkspaceId)
                    throw new OperationCanceledException("Reopen this board before loading tag metadata.");
                tags = await reader.ReadLegacyTagsAsync(_pageWorkspaceId, CancellationToken.None, _pageAccount);
            }
            else
            {
                var local = LocalTagScope.Capture(_tagServices, board.WorkspaceId);
                tags = await Task.Run(() =>
                {
                    if (!Current()) throw new OperationCanceledException();
                    return local.GetTags();
                }).ConfigureAwait(true);
            }
            if (!Current()) throw new OperationCanceledException("The tag owner changed.");
            void Apply()
            {
                if (!Current()) throw new OperationCanceledException();
                ApplyTagCatalog(tags.OrderBy(tag => tag.Name));
            }
            if (cloud) commit!(Apply); else Apply();
        }

        private void ApplyTagCatalog(IEnumerable<TaskTagDto> tags)
        {
            TagCatalog.Clear();
            foreach (var tag in tags)
            {
                TagCatalog.Add(tag);
            }

            Board.TagsCollection = new ObservableCollection<string>(
                TagCatalog.Select(tag => tag.Name)
                    .Concat(Board.Tasks.SelectMany(task => task.Tags))
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(tag => tag));
            OnPropertyChanged(nameof(CurrentTaskTagChips));
        }

        private void InitializeSuggestedTags()
        {
            // Removes tags from suggested list that are already on the tag, if any
            SuggestedTagsCollection = new ObservableCollection<string>(Board.TagsCollection);

            foreach (var tag in CurrentTask.Tags)
            {
                var existing = SuggestedTagsCollection.FirstOrDefault(item => item.Equals(tag, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    SuggestedTagsCollection.Remove(existing);
                }
            }
        }

        private KanbanTagChip ToTagChip(string tagName) => ToTagChip(tagName, null);

        private KanbanTagChip ToTagChip(string tagName, IReadOnlyList<TagDisplayDto>? display)
        {
            var entry = display?.FirstOrDefault(item => item.RawName == tagName);
            if (entry is not null)
            {
                return new KanbanTagChip
                {
                    Name = tagName,
                    ColorHex = string.IsNullOrWhiteSpace(entry.ColorHex) ? "#E7F0FF" : entry.ColorHex
                };
            }

            var tag = TagCatalog.FirstOrDefault(item => item.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));
            return new KanbanTagChip
            {
                Name = tagName,
                ColorHex = string.IsNullOrWhiteSpace(tag?.ColorHex) ? "#E7F0FF" : tag.ColorHex
            };
        }

        private void ReplaceTagNameInMemory(string oldName, string newName)
        {
            foreach (var task in Board.Tasks)
            {
                ReplaceTagName(task.Tags, oldName, newName);
            }

            ReplaceTagName(CurrentTask.Tags, oldName, newName);
            OnPropertyChanged(nameof(TagText));
            OnPropertyChanged(nameof(CurrentTaskTagChips));
        }

        private static void ReplaceTagName(ObservableCollection<string> tags, string oldName, string newName)
        {
            for (var index = 0; index < tags.Count; index++)
            {
                if (tags[index].Equals(oldName, StringComparison.OrdinalIgnoreCase))
                {
                    tags[index] = newName;
                    return;
                }
            }
        }

        private static void RemoveTagName(ObservableCollection<string> tags, string name)
        {
            var existing = tags.FirstOrDefault(tag => tag.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                tags.Remove(existing);
            }
        }

        private void InitializeDateInformation()
        {
            if (IsEditingTask)
            {
                UpdateDateInformation();
            }
        }

        /// <summary>
        /// Schedules a toast notification using <see cref="ToastService"/> if the current task 
        /// has a selected due date, time due, reminder time when called.
        /// </summary>
        private void PrepareAndScheduleToastNotification()
        {
            //// UWP TimePicker doesn't support Nullable values, defaults to a value either way
            //var dueDate = CurrentTask.DueDate.ToNullableDateTimeOffset();
            //var timeDue = CurrentTask.TimeDue.ToNullableDateTimeOffset();
            //string reminderTime = CurrentTask.ReminderTime;

            //if (reminderTime.Equals(DEFAULT_REMINDER_TIME))
            //    _toastService.RemoveScheduledToast(CurrentTask.ID.ToString());
            //else
            //{
            //    if (dueDate == null || timeDue == null)
            //        return;

            //    // Combine due date and time due
            //    // ToastNotifications require a non-nullable DateTimeOffset
            //    var taskDueDate = new DateTimeOffset(
            //       dueDate.Value.Year, dueDate.Value.Month, dueDate.Value.Day,
            //       timeDue.Value.Hour, timeDue.Value.Minute, timeDue.Value.Second,
            //       timeDue.Value.Offset
            //    );

            //    var scheduledTime = taskDueDate;
            //    switch (reminderTime)
            //    {
            //        case "At Time of Due Date":
            //            break;
            //        case "5 Minutes Before":
            //            scheduledTime = taskDueDate.AddMinutes(-5);
            //            break;
            //        case "10 Minutes Before":
            //            scheduledTime = taskDueDate.AddMinutes(-10);
            //            break;
            //        case "15 Minutes Before":
            //            scheduledTime = taskDueDate.AddMinutes(-15);
            //            break;
            //        case "1 Hour Before":
            //            scheduledTime = taskDueDate.AddHours(-1);
            //            break;
            //        case "2 Hours Before":
            //            scheduledTime = taskDueDate.AddHours(-2);
            //            break;
            //        case "1 Day Before":
            //            scheduledTime = taskDueDate.AddDays(-1);
            //            break;
            //        case "2 Days Before":
            //            scheduledTime = taskDueDate.AddDays(-2);
            //            break;
            //    }

            //    _toastService.ScheduleToast(CurrentTask.ToTaskDTO(), scheduledTime, taskDueDate);
            //}
        }

        private void UpdateDateInformation()
        {
            //DateTimeOffset? dateCreated = CurrentTask.DateCreated.ToNullableDateTimeOffset();
            //DateTimeOffset? today = DateTimeOffset.Now;
            //DateTimeOffset? startDate = CurrentTask.StartDate.ToNullableDateTimeOffset();
            //DateTimeOffset? finishDate = CurrentTask.FinishDate.ToNullableDateTimeOffset();

            //IsPassedDue = CheckIfPastDue(); 

            //// Update DaysWorkedOn
            //if (startDate != null)
            //{
            //    TimeSpan? timeSpan = today - startDate;

            //    if (timeSpan != null)
            //        // Difference in days, hous, mins
            //        CurrentTask.DaysWorkedOn = $"{timeSpan.Value.Days.ToString()} day(s)";
            //}

            ////  Update DaysSinceCreation
            //if (dateCreated != null && today != null)
            //{
            //    TimeSpan? timeSpan = today - dateCreated;

            //    if (timeSpan != null)
            //    {
            //        // Difference in days, hours, mins
            //        CurrentTask.DaysSinceCreation = string.Format(
            //            "{0}d, {1}hrs, {2}min",
            //            timeSpan.Value.Days.ToString(),
            //            timeSpan.Value.Hours.ToString(),
            //            timeSpan.Value.Minutes.ToString());
            //    }
            //}
        }

        /// <summary>
        /// Sets the due date for the current task.
        /// </summary>
        /// <param name="dueDate"></param>
        public void SetDueDate(string dueDate)
        {
            //if (CurrentTask == null)
            //{
            //    _appNotificationService.DisplayNotificationAsync(
            //        "Failed to set due date.  CurrentTask is null. Please try again or restart the application.",
            //        NOTIFICATION_DURATION);
            //    return;
            //}

            //CurrentTask.DueDate = dueDate;
            //IsPassedDue = CheckIfPastDue();
        }

        /// <summary>
        /// Sets the start date for the current task.
        /// </summary>
        /// <param name="startDate"></param>
        public void SetStartDate(string startDate)
        {
            //if (CurrentTask == null)
            //{
            //    _appNotificationService.DisplayNotificationAsync(
            //        "Failed to set due date.  CurrentTask is null. Please try again or restart the application.",
            //        NOTIFICATION_DURATION);
            //    return;
            //}

            //CurrentTask.StartDate = startDate;

            //// Update DaysWorkedOn binding
            //DateTimeOffset? today = DateTimeOffset.Now;
            
            //if (startDate.ToNullableDateTimeOffset() == null) return;
            
            //TimeSpan? ts = today - startDate.ToNullableDateTimeOffset();
            //if (ts != null)
            //{
            //    // Difference in days, hours, minutes
            //    CurrentTask.DaysWorkedOn = $"{ts.Value.Days.ToString()} day(s)";
            //}
        }

        /// <summary>
        /// Sets the finish date for the current task.
        /// </summary>
        /// <param name="finishDate"></param>
        public void SetFinishDate(string finishDate)
        {
            //if (CurrentTask == null)
            //{
            //    _appNotificationService.DisplayNotificationAsync(
            //        "Failed to set due date.  CurrentTask is null. Please try again or restart the application.",
            //        NOTIFICATION_DURATION);
            //    return;
            //}

            //CurrentTask.FinishDate = finishDate;

            // Determine new DaysWorkedOn value to update binding
            //DateTimeOffset? startDate = CurrentTask.StartDate.ToNullableDateTimeOffset();
            //if (finishDate != null && startDate != null)
            //{
            //    TimeSpan? ts = finishDate.ToNullableDateTimeOffset() - startDate;

            //    if (ts != null)
            //        // Difference in days, hours, minutes
            //        CurrentTask.DaysWorkedOn = String.Format("{0}d, {1}hrs, {2}min",
            //            ts.Value.Days.ToString(), ts.Value.Hours.ToString(), ts.Value.Minutes.ToString());
            //}
        }

        /// <summary>
        /// Sets the time due for the current task to be used for the toast notification.
        /// </summary>
        /// <param name="timeDue"></param>
        public void SetTimeDue(string timeDue)
        {
            //if (CurrentTask == null)
            //{
            //    _appNotificationService.DisplayNotificationAsync(
            //        "Failed to set time due.  CurrentTask is null. Please try again or restart the application.",
            //        NOTIFICATION_DURATION);
            //    return;
            //}

            //CurrentTask.TimeDue = timeDue;
            //IsPassedDue = CheckIfPastDue();
        }

        /// <summary>
        /// Checks if the current tasks due date is past due and returns the result.
        /// </summary>
        /// <returns>A value indicating if the current task is past due</returns>
        public bool CheckIfPastDue()
        {
            //var dueDate = CurrentTask.DueDate.ToNullableDateTimeOffset();
            //if (dueDate == null) return false;

            //var timeDue = CurrentTask.TimeDue.ToNullableDateTimeOffset();
            //if (timeDue == null) return false;

            //DateTimeOffset today = DateTimeOffset.Now;
            //DateTimeOffset taskDueDate = new DateTimeOffset(
            //    dueDate.Value.Year, dueDate.Value.Month, dueDate.Value.Day,
            //    timeDue.Value.Hour, timeDue.Value.Minute, timeDue.Value.Second,
            //    timeDue.Value.Offset
            //);

            //return DateTimeOffset.Compare(taskDueDate, today) < 0;
            return true;
        }

        /// <summary>
        /// Shows a local notification on the current board using message as the content.
        /// </summary>
        /// <param name="message"></param>
        public void ShowInAppNotification(string message)
        {
            //_appNotificationService.DisplayNotificationAsync(message, NOTIFICATION_DURATION);
        }

        /// <summary>
        /// Updates the selected card category and position key after dragging it to
        /// a new column.
        /// </summary>
        /// <param name="targetCategory"></param>
        /// <param name="selectedCardModel"></param>
        /// <param name="targetIndex"></param>
        public void UpdateCardColumn(string targetCategory, PresentationTask selectedCardModel, int targetIndex)
        {
            var task = selectedCardModel.ToTaskDTO(includeBoard: false);
            task.Category = NormalizeCategory(targetCategory);
            _taskServices.UpdateColumnData(task);
        }

        /// <summary>
        /// Sets column names for default columns if none exist, or 
        /// retrieves columns from database if there are some.
        /// </summary>
        public void ConfigureBoardColumns()
        {
            ApplyBoardColumns(_boardServices.GetColumns(Board.ID));
        }

        private void ApplyBoardColumns(IEnumerable<ColumnDto> columns)
        {
            Columns.Clear();
            ColumnNames.Clear();
            NewColumnName = string.Empty;

            foreach (var column in columns.OrderBy(column => column.Position))
            {
                Columns.Add(new PresentationColumn(column));
                ColumnNames.Add(column.ColumnName);
            }

            OnPropertyChanged(nameof(HasColumns));
            EnsureSortModeSelection();
        }

        public PresentationColumn CreateColumn(string title, int maxTaskLimit)
        {
            if (_usesTaskPages) throw new InvalidOperationException("Use the asynchronous owned column writer.");
            var columnDto = new ColumnDto
            {
                ColumnName = title,
                MaxTaskLimit = maxTaskLimit,
                Position = Columns.Count,
                BoardId = Board.ID
            };

            columnDto = _boardServices.CreateColumn(columnDto);
            var column = new PresentationColumn(columnDto);
            Columns.Add(column);
            ColumnNames.Add(column.ColumnName);
            OnPropertyChanged(nameof(HasColumns));
            return column;
        }

        public void AddColumn()
        {
            if (_usesTaskPages) { _ = CreatePagedColumnAsync(); return; }
            var title = GetUniqueColumnName("New Column");
            CreateColumn(title, NewColumnMax);
            RefreshTaskDetails();
        }

        public bool RenameColumn(string originalName, string requestedName)
        {
            if (string.IsNullOrWhiteSpace(originalName) || string.IsNullOrWhiteSpace(requestedName))
            {
                return false;
            }

            var column = Columns.SingleOrDefault(x =>
                NormalizeCategory(x.ColumnName).Equals(originalName, StringComparison.OrdinalIgnoreCase));
            return column != null && UpdateColumnDetails(originalName, requestedName, column.MaxTaskLimit);
        }

        public bool UpdateColumnDetails(string originalName, string requestedName, int maxTaskLimit)
        {
            if (_usesTaskPages) return false;
            if (string.IsNullOrWhiteSpace(originalName) || string.IsNullOrWhiteSpace(requestedName))
            {
                return false;
            }

            var column = Columns.SingleOrDefault(x =>
                NormalizeCategory(x.ColumnName).Equals(originalName, StringComparison.OrdinalIgnoreCase));
            if (column == null)
            {
                return false;
            }

            var oldName = column.ColumnName;
            var newName = requestedName.Equals(oldName, StringComparison.OrdinalIgnoreCase)
                ? oldName
                : GetUniqueColumnName(requestedName, oldName);

            column.ColumnName = newName;
            column.MaxTaskLimit = Math.Max(0, maxTaskLimit);
            var result = _boardServices.SaveColumn(column.ToColumnDTO());
            if (!result.Success)
            {
                ConfigureBoardColumns();
                return false;
            }

            if (!newName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
            {
                var index = ColumnNames.IndexOf(oldName);
                if (index >= 0)
                {
                    ColumnNames[index] = newName;
                }

                foreach (var task in Board.Tasks.Where(task =>
                    NormalizeCategory(task.Category).Equals(oldName, StringComparison.OrdinalIgnoreCase)))
                {
                    task.Category = newName;
                    if (!_serverTaskPagingAvailable)
                        _taskServices.UpdateColumnName(task.ID, newName);
                }

                if (_serverTaskPagingAvailable)
                {
                    foreach (var task in Board.Tasks) task.ApplyColumnRename(oldName, newName);
                    CurrentTask.ApplyColumnRename(oldName, newName);
                }

                // A persisted column rename changes the cancel baseline, unlike a draft choice.
                OriginalTask?.ApplyColumnRename(oldName, newName);

                if (IsPaneOpen && NormalizeCategory(CurrentTask.Category).Equals(oldName, StringComparison.OrdinalIgnoreCase))
                {
                    CurrentTask.Category = newName;
                }
            }

            RefreshTaskDetails();
            return true;
        }

        public bool DeleteColumnByName(string columnName)
        {
            if (string.IsNullOrWhiteSpace(columnName))
            {
                return false;
            }

            return DeleteColumn(columnName);
        }

        public async Task<bool> SaveBoardDetailsAsync(string name, string notes)
        {
            var owner = CaptureBoardMutation();
            await EnsureCompleteBoardAsync(CancellationToken.None);
            if (!owner.IsCurrent()) return false;
            var input = BoardInputPolicy.Validate(name, notes);
            if (!input.IsValid)
            {
                LoadErrorMessage = input.ErrorMessage ?? "Board could not be saved.";
                return false;
            }

            var dto = Board.ToBoardDTO();
            dto.Name = input.Name;
            dto.Notes = input.Description;
            var result = await _boardMutations.SaveAsync(owner, dto);
            if (!owner.IsCurrent()) return false;
            if (!result.Success)
            {
                LoadErrorMessage = result.ErrorMessage ?? "Board could not be saved.";
                return false;
            }

            Board.Name = result.Entity.Name;
            Board.Notes = result.Entity.Notes;
            LoadErrorMessage = string.Empty;
            OnPropertyChanged(nameof(Board));
            return true;
        }

        public void PersistColumnOrder()
        {
            if (_usesTaskPages) throw new InvalidOperationException("A partial column catalog cannot be saved as the full order.");
            for (var i = 0; i < Columns.Count; i++)
            {
                Columns[i].Position = i;
            }

            _boardServices.ReorderColumns(Board.ID, Columns.Select(column => column.Id).ToList());
            ConfigureBoardColumns();
            RefreshTaskDetails();
        }

        public bool DeleteColumn(string columnName)
        {
            if (_usesTaskPages) return false;
            var deletedColumn = Columns.SingleOrDefault(x =>
                NormalizeCategory(x.ColumnName).Equals(columnName, StringComparison.OrdinalIgnoreCase));
            if (deletedColumn == null)
            {
                return false;
            }

            var result = _boardServices.DeleteColumn(deletedColumn.ToColumnDTO());
            if (!result.Success)
            {
                return false;
            }

            Columns.Remove(deletedColumn);
            ColumnNames.Remove(deletedColumn.ColumnName);
            Board.Tasks = new ObservableCollection<PresentationTask>(
                Board.Tasks.Where(task =>
                    !NormalizeCategory(task.Category).Equals(columnName, StringComparison.OrdinalIgnoreCase)));
            CurrentTask = Board.Tasks.LastOrDefault() ?? new PresentationTask(new TaskDto { BoardId = Board.ID });
            IsPaneOpen = false;
            RefreshTaskDetails();
            for (int i = 0; i < Columns.Count; i++)
            {
                Columns[i].Position = i;
                _boardServices.UpdateColumnIndex(Columns[i].ToColumnDTO());
            }

            return true;
        }

        public void ArchiveTask(int taskId)
        {
            if (_usesTaskPages) { _ = MutatePagedTaskAsync(taskId, delete: false); return; }
            var task = Board.Tasks.FirstOrDefault(x => x.ID == taskId);
            if (task == null)
            {
                return;
            }

            var result = _taskServices.ArchiveTask(taskId);
            if (!result.Success)
            {
                return;
            }

            task.IsArchived = true;
            IsPaneOpen = false;
            RefreshTaskDetails();
        }

        public void MoveTaskToTop(int taskId, int? configuredColumnId = null)
        {
            if (_usesTaskPages)
            {
                var task = Board.Tasks.FirstOrDefault(item => item.ID == taskId);
                if (task is not null) _ = MovePagedTaskToStartAsync(taskId, task.Category, configuredColumnId);
                return;
            }
            var result = _taskServices.MoveTaskToTop(taskId);
            if (!result.Success)
            {
                return;
            }

            ReloadBoardTasksFromDatabase();
        }

        public void MoveTaskToColumn(int taskId, string column)
        {
            if (_usesTaskPages) { _ = MovePagedTaskToStartAsync(taskId, column); return; }
            var firstTask = Board.Tasks
                .Where(task => task.ID != taskId && NormalizeCategory(task.Category).Equals(NormalizeCategory(column), StringComparison.OrdinalIgnoreCase) && !task.IsArchived)
                .OrderBy(task => task.PositionKey)
                .ThenBy(task => task.ID)
                .FirstOrDefault();
            var result = _taskServices.MoveTask(taskId, new MoveTaskRequestDto { Category = column, BeforeTaskId = firstTask?.ID });
            if (!result.Success)
            {
                return;
            }

            ReloadBoardTasksFromDatabase();
        }

        private void ReloadBoardTasksFromDatabase()
        {
            if (UsesTaskPages) { _ = RefreshBoardTaskQueryAsync(); return; }
            var tasks = _taskServices.SearchTasks(new TaskSearchOptions
            {
                BoardId = Board.ID,
                IncludeArchived = ShowArchive
            });
            ApplyBoardTasks(tasks);
            RefreshTaskDetails();
        }

        private long _archiveLoadGeneration;
        private bool _isArchiveLoading;

        public bool IsArchiveLoading
        {
            get => _isArchiveLoading;
            private set => SetProperty(ref _isArchiveLoading, value);
        }

        private async Task ReloadBoardTasksForArchiveStateAsync(bool preserveTaskEditor = false)
        {
            var generation = ++_archiveLoadGeneration;
            IsArchiveLoading = true;
            try
            {
                await ReloadBoardTasksForArchiveStateCoreAsync(preserveTaskEditor);
            }
            finally
            {
                if (generation == _archiveLoadGeneration)
                {
                    IsArchiveLoading = false;
                }
            }
        }

        private async Task ReloadBoardTasksForArchiveStateCoreAsync(bool preserveTaskEditor)
        {
            if (UsesTaskPages)
            {
                await RefreshBoardTaskQueryAsync();
                return;
            }
            if (!_isInitialized)
            {
                await ApplyTaskDetailsAsync();
                return;
            }

            var loadVersion = Interlocked.Increment(ref _loadVersion);
            IsLoading = true;
            IsProgressRingActive = true;
            LoadErrorMessage = string.Empty;
            var readOwner = CaptureFallbackTaskOwner();
            try
            {
                var tasks = await ReadFallbackBoardTasksAsync(readOwner, ShowArchive);
                if (loadVersion != _loadVersion || !readOwner.IsCurrent())
                {
                    return;
                }

                ApplyBoardTasks(tasks, preserveTaskEditor);
                await ApplyTaskDetailsAsync(isOwnerCurrent: readOwner.IsCurrent);
            }
            catch (Exception ex)
            {
                if (readOwner.IsCurrent()) LoadErrorMessage = $"Board could not load. {ex.Message}";
            }
            finally
            {
                if (loadVersion == _loadVersion && readOwner.IsCurrent())
                {
                    IsProgressRingActive = false;
                    IsLoading = false;
                }
            }
        }

        private string GetUniqueColumnName(string requestedName, string? currentName = null)
        {
            var baseName = string.IsNullOrWhiteSpace(requestedName) ? "New Column" : requestedName.Trim();
            var candidate = baseName;
            var suffix = 2;

            while (ColumnNames.Any(columnName =>
                !columnName.Equals(currentName, StringComparison.OrdinalIgnoreCase) &&
                columnName.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            {
                candidate = $"{baseName} {suffix++}";
            }

            return candidate;
        }

        public async Task EditTaskFromCardAsync(KanbanTaskCard model)
        {
            if (int.TryParse(model.Id?.ToString(), out var taskId))
            {
                await EditTaskAsync(taskId);
            }
        }

        public void EditTaskFromCard(KanbanTaskCard model)
        {
            _ = EditTaskFromCardAsync(model);
        }

        public void PersistKanbanState()
        {
            if (UsesTaskPages) throw new InvalidOperationException("Paged cards must be moved using server-validated neighbors.");
            if (!CanReorderCards)
            {
                return;
            }

            for (var i = 0; i < TaskDetails.Count; i++)
            {
                var model = TaskDetails[i];
                if (!int.TryParse(model.Id?.ToString(), out var taskId))
                {
                    continue;
                }

                var task = Board.Tasks.FirstOrDefault(item => item.ID == taskId);
                if (task == null)
                {
                    continue;
                }

                task.Category = NormalizeCategory(model.Category?.ToString() ?? task.Category);
                _taskServices.UpdateColumnData(task.ToTaskDTO(includeBoard: false));
            }
        }

        public async Task<bool> PersistCustomCardMoveAsync(KanbanCardMoveRequest request)
        {
            if (!CanReorderCards)
            {
                return false;
            }

            if (_usesTaskPages) return await PersistPagedCardMoveAsync(request);

            var board = Board;
            var workspaceId = board.WorkspaceId ?? 0;
            var cloudMode = _dataModeService?.IsCloudMode == true;
            var reader = _cloudPageReader;
            var commit = _commitPageOwner;
            var account = _pageAccount;
            var owner = _isPageOwnerCurrent;
            var cloud = reader is not null || cloudMode;
            var localTasks = cloud ? null : LocalTaskScope.Capture(_taskServices, workspaceId);
            var session = reader as IClientBoardTaskSession;
            bool Current() => ReferenceEquals(board, Board) && (Board.WorkspaceId ?? 0) == workspaceId &&
                cloudMode == (_dataModeService?.IsCloudMode == true) && ReferenceEquals(reader, _cloudPageReader) &&
                (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true);
            void Verify()
            {
                if (!Current() || cloud && (session is null || account is null || _pageWorkspaceId != workspaceId))
                    throw new OperationCanceledException("The card move owner changed.");
            }
            var taskId = request.TaskId;
            var moveRequest = new MoveTaskRequestDto
            {
                Category = request.TargetColumn,
                BeforeTaskId = request.BeforeTaskId,
                AfterTaskId = request.AfterTaskId,
                ClientMoveId = Guid.NewGuid().ToString("N")
            };
            await _cardMovePersistenceGate.WaitAsync();
            try
            {
                Verify();
                SynchronizeCustomBoardOrderFromBoardColumns();
                var result = cloud
                    ? new RowOpResult<MoveTaskResultDto>(await session!.MoveOwnedTaskAsync(workspaceId, board.ID,
                        taskId, moveRequest, CancellationToken.None, account!)) { Success = true }
                    : await Task.Run(() =>
                    {
                        Verify();
                        return localTasks!.MoveTask(taskId, moveRequest);
                    });
                Verify();
                if (!result.Success)
                {
                    LoadErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? "Card move could not be saved."
                        : result.ErrorMessage;
                    return false;
                }

                void Apply() { Verify(); ApplyMoveResult(result.Entity); }
                if (cloud) commit!(Apply);
                else Apply();
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (Current()) LoadErrorMessage = $"Card move could not be saved. {ex.Message}";
                return false;
            }
            finally
            {
                _cardMovePersistenceGate.Release();
            }
        }

        private void ApplyMoveResult(MoveTaskResultDto result)
        {
            foreach (var changed in result.AffectedTasks)
            {
                var task = Board.Tasks.FirstOrDefault(item => item.ID == changed.Id);
                if (task == null)
                {
                    continue;
                }

                task.Category = NormalizeCategory(changed.Category);
                task.PositionKey = changed.PositionKey;
            }

            var movedTask = Board.Tasks.FirstOrDefault(item => item.ID == result.Task.Id);
            if (movedTask != null)
            {
                movedTask.Category = NormalizeCategory(result.Task.Category);
                movedTask.PositionKey = result.Task.PositionKey;
            }
        }

        public void SynchronizeCustomBoardOrderFromBoardColumns()
        {
            foreach (var column in BoardColumns)
            {
                for (var index = 0; index < column.Cards.Count; index++)
                {
                    var card = column.Cards[index];
                    if (!int.TryParse(card.Id, out var taskId))
                    {
                        continue;
                    }

                    var task = Board.Tasks.FirstOrDefault(candidate => candidate.ID == taskId);
                    if (task == null)
                    {
                        continue;
                    }

                    var normalizedColumnName = NormalizeCategory(column.Name);
                    task.Category = normalizedColumnName;
                    card.Category = normalizedColumnName;
                }
            }

            TaskDetails = new ObservableCollection<KanbanTaskCard>(
                BoardColumns.OrderBy(column => column.Position).SelectMany(column => column.Cards));
        }

        private void RefreshTaskDetails()
        {
            _ = ApplyTaskDetailsAsync(CardQueryApplyMode.Replace);
        }

        private void ApplyTaskDetails()
        {
            _ = ApplyTaskDetailsAsync(CardQueryApplyMode.Replace);
        }

        public void CancelPendingCardQuery()
        {
            _archiveLoadGeneration++;
            IsArchiveLoading = false;
            if (_usesTaskPages)
            {
                BoardTaskPages.CancelPendingReads();
                _isInitialized = false;
            }
            Interlocked.Increment(ref _taskDetailsVersion);
            Interlocked.Increment(ref _boardColumnsHydrationVersion);
            var previous = Interlocked.Exchange(ref _cardQueryCts, null);
            previous?.Cancel();
            IsFilteringCards = false;
            CardFilterStatusText = string.Empty;
        }

        private async Task<IReadOnlyList<KanbanTaskCard>> BuildTaskCardsAsync(CancellationToken cancellationToken)
        {
            var taskSnapshot = Board.Tasks.ToList();
            var searchQuery = SearchQuery;
            var showArchive = ShowArchive;
            var sortMode = SortMode;
            var buildTimer = Stopwatch.StartNew();
            var cards = await Task.Run(
                () => BuildTaskDetails(taskSnapshot, searchQuery, showArchive, sortMode),
                cancellationToken);
            buildTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Built {cards.Count} cards for '{Board.Name}' in {buildTimer.ElapsedMilliseconds} ms.");
            return cards;
        }

        private async Task ApplyTaskDetailsAsync(
            CardQueryApplyMode applyMode = CardQueryApplyMode.Replace,
            TimeSpan? delay = null,
            bool showFilteringStatus = false,
            Func<bool>? isOwnerCurrent = null)
        {
            var renderVersion = Interlocked.Increment(ref _taskDetailsVersion);
            var queryCts = new CancellationTokenSource();
            var previous = Interlocked.Exchange(ref _cardQueryCts, queryCts);
            previous?.Cancel();
            var cancellationToken = queryCts.Token;
            var timer = Stopwatch.StartNew();

            try
            {
                if (showFilteringStatus)
                {
                    CardFilterStatusText = "Updating cards...";
                    IsFilteringCards = true;
                }

                if (delay is { } queryDelay && queryDelay > TimeSpan.Zero)
                {
                    await Task.Delay(queryDelay, cancellationToken);
                }

                if (UsesTaskPages)
                {
                    await RefreshBoardTaskQueryAsync();
                    return;
                }

                var taskSnapshot = Board.Tasks.ToList();
                var searchQuery = SearchQuery;
                var showArchive = ShowArchive;
                var sortMode = SortMode;
                var buildTimer = Stopwatch.StartNew();
                var cards = await Task.Run(
                    () => BuildTaskDetails(taskSnapshot, searchQuery, showArchive, sortMode),
                    cancellationToken);
                buildTimer.Stop();

                if (renderVersion != Volatile.Read(ref _taskDetailsVersion) || isOwnerCurrent?.Invoke() == false)
                {
                    return;
                }

                var assignTimer = Stopwatch.StartNew();
                if (applyMode == CardQueryApplyMode.Replace)
                {
                    ReplaceTaskDetails(cards);
                }
                else
                {
                    ApplyTaskDetailsDiff(cards);
                }

                assignTimer.Stop();
                timer.Stop();
                Debug.WriteLine($"[BoardPerf] Card query {applyMode}: {cards.Count} cards. Build={buildTimer.ElapsedMilliseconds} ms, Apply={assignTimer.ElapsedMilliseconds} ms, Total={timer.ElapsedMilliseconds} ms.");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (renderVersion == Volatile.Read(ref _taskDetailsVersion) && isOwnerCurrent?.Invoke() != false)
                {
                    LoadErrorMessage = $"Board cards could not render. {ex.Message}";
                    ReplaceTaskDetails([]);
                }
            }
            finally
            {
                if (ReferenceEquals(_cardQueryCts, queryCts))
                {
                    if (isOwnerCurrent?.Invoke() != false)
                    {
                        IsFilteringCards = false;
                        CardFilterStatusText = string.Empty;
                    }
                    Interlocked.CompareExchange(ref _cardQueryCts, null, queryCts);
                }

                queryCts.Dispose();
            }
        }

        private void ReplaceTaskDetails(IReadOnlyList<KanbanTaskCard> cards)
        {
            ReplaceTaskDetailsCache(cards);
            TaskDetails = new ObservableCollection<KanbanTaskCard>(cards);
            ReplaceBoardColumns(cards);
        }

        private void ReplaceTaskDetailsCache(IReadOnlyList<KanbanTaskCard> cards)
        {
            _cardCache.Clear();
            foreach (var card in cards)
            {
                card.IsOpenInEditor = IsOpenEditorCard(card);
                _cardCache[card.Id] = card;
            }
        }

        private void ApplyTaskDetailsDiff(IReadOnlyList<KanbanTaskCard> desiredCards)
        {
            var liveTaskIds = Board.Tasks.Select(task => task.ID.ToString()).ToHashSet();
            foreach (var cachedId in _cardCache.Keys.Where(id => !liveTaskIds.Contains(id)).ToList())
            {
                _cardCache.Remove(cachedId);
            }

            var desired = desiredCards
                .Select(card =>
                {
                    if (_cardCache.TryGetValue(card.Id, out var cached))
                    {
                        cached.IsOpenInEditor = IsOpenEditorCard(cached);
                        return cached;
                    }

                    card.IsOpenInEditor = IsOpenEditorCard(card);
                    _cardCache[card.Id] = card;
                    return card;
                })
                .ToList();

            var desiredIds = desired.Select(card => card.Id).ToHashSet();
            for (var index = TaskDetails.Count - 1; index >= 0; index--)
            {
                if (!desiredIds.Contains(TaskDetails[index].Id))
                {
                    TaskDetails.RemoveAt(index);
                }
            }

            for (var desiredIndex = 0; desiredIndex < desired.Count; desiredIndex++)
            {
                var card = desired[desiredIndex];
                var currentIndex = IndexOfCard(card.Id);
                if (currentIndex < 0)
                {
                    TaskDetails.Insert(desiredIndex, card);
                }
                else if (currentIndex != desiredIndex)
                {
                    TaskDetails.RemoveAt(currentIndex);
                    if (desiredIndex >= TaskDetails.Count)
                    {
                        TaskDetails.Add(card);
                    }
                    else
                    {
                        TaskDetails.Insert(desiredIndex, card);
                    }
                }
            }

            ReplaceBoardColumns(TaskDetails.ToList());
        }

        private void ReplaceBoardColumns(IReadOnlyList<KanbanTaskCard> cards)
        {
            var (columns, cardsByColumn) = ReplaceBoardColumnShells(cards);
            foreach (var column in columns)
            {
                if (cardsByColumn.TryGetValue(column.Name, out var columnCards))
                {
                    foreach (var card in columnCards)
                    {
                        column.Cards.Add(card);
                    }
                }

                column.NotifyCountsChanged();
            }
        }

        private void SetOpenEditorTask(int? taskId)
        {
            if (_openEditorTaskId == taskId)
            {
                return;
            }

            _openEditorTaskId = taskId;
            foreach (var card in _cardCache.Values)
            {
                card.IsOpenInEditor = IsOpenEditorCard(card);
            }

            foreach (var card in TaskDetails)
            {
                card.IsOpenInEditor = IsOpenEditorCard(card);
            }
        }

        private bool IsOpenEditorCard(KanbanTaskCard card) =>
            _openEditorTaskId is { } taskId &&
            int.TryParse(card.Id, out var cardTaskId) &&
            cardTaskId == taskId;

        private async Task HydrateCustomBoardColumnsAsync(IReadOnlyList<KanbanTaskCard> cards, CancellationToken cancellationToken,
            Func<bool>? isOwnerCurrent = null)
        {
            var hydrationVersion = Interlocked.Increment(ref _boardColumnsHydrationVersion);
            var timer = Stopwatch.StartNew();
            var shellTimer = Stopwatch.StartNew();
            var (columns, cardsByColumn) = ReplaceBoardColumnShells(cards);
            shellTimer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Applied {columns.Count} column shells for '{Board.Name}' in {shellTimer.ElapsedMilliseconds} ms.");

            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (hydrationVersion != Volatile.Read(ref _boardColumnsHydrationVersion) || isOwnerCurrent?.Invoke() == false)
            {
                return;
            }

            var batchCount = 0;
            long maxBatchMs = 0;
            var addedCards = 0;
            foreach (var column in columns.OrderBy(column => column.Position))
            {
                if (!cardsByColumn.TryGetValue(column.Name, out var columnCards))
                {
                    continue;
                }

                for (var index = 0; index < columnCards.Count; index += CUSTOM_BOARD_CARD_BATCH_SIZE)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (hydrationVersion != Volatile.Read(ref _boardColumnsHydrationVersion) || isOwnerCurrent?.Invoke() == false)
                    {
                        Debug.WriteLine($"[BoardPerf:Custom] Canceled stale card hydration for '{Board.Name}' after {addedCards} cards.");
                        return;
                    }

                    var batchTimer = Stopwatch.StartNew();
                    foreach (var card in columnCards.Skip(index).Take(CUSTOM_BOARD_CARD_BATCH_SIZE))
                    {
                        column.Cards.Add(card);
                        addedCards++;
                    }

                    column.NotifyCountsChanged();
                    batchTimer.Stop();
                    batchCount++;
                    maxBatchMs = Math.Max(maxBatchMs, batchTimer.ElapsedMilliseconds);
                    await Task.Yield();
                }
            }

            timer.Stop();
            Debug.WriteLine($"[BoardPerf:Custom] Hydrated {addedCards} cards for '{Board.Name}' in {batchCount} batches. MaxBatch={maxBatchMs} ms, Total={timer.ElapsedMilliseconds} ms.");
        }

        private (ObservableCollection<KanbanBoardColumn> Columns, Dictionary<string, List<KanbanTaskCard>> CardsByColumn) ReplaceBoardColumnShells(IReadOnlyList<KanbanTaskCard> cards)
        {
            var collapsedStates = BoardColumns
                .Where(column => !string.IsNullOrWhiteSpace(column.Name))
                .GroupBy(column => NormalizeCategory(column.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().IsCollapsed,
                    StringComparer.OrdinalIgnoreCase);
            var cardsByColumn = cards
                .GroupBy(card => NormalizeCategory(card.Category), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

            var columns = new ObservableCollection<KanbanBoardColumn>();
            foreach (var presentationColumn in Columns.OrderBy(column => column.Position))
            {
                var column = new KanbanBoardColumn
                {
                    Id = presentationColumn.Id,
                    Name = NormalizeCategory(presentationColumn.ColumnName),
                    Position = presentationColumn.Position,
                    MaxTaskLimit = presentationColumn.MaxTaskLimit,
                    IsCollapsed = collapsedStates.TryGetValue(NormalizeCategory(presentationColumn.ColumnName), out var collapsed) && collapsed
                };

                column.NotifyCountsChanged();
                columns.Add(column);
            }

            foreach (var orphanedGroup in cardsByColumn
                         .Where(group => Columns.All(column =>
                             !NormalizeCategory(column.ColumnName).Equals(group.Key, StringComparison.OrdinalIgnoreCase)))
                         .OrderBy(group => group.Key))
            {
                var column = new KanbanBoardColumn
                {
                    Name = orphanedGroup.Key,
                    Position = int.MaxValue,
                    MaxTaskLimit = 0,
                    IsCollapsed = collapsedStates.TryGetValue(orphanedGroup.Key, out var collapsed) && collapsed
                };

                column.NotifyCountsChanged();
                columns.Add(column);
            }

            BoardColumns = columns;
            return (columns, cardsByColumn);
        }

        private int IndexOfCard(string cardId)
        {
            for (var index = 0; index < TaskDetails.Count; index++)
            {
                if (TaskDetails[index].Id == cardId)
                {
                    return index;
                }
            }

            return -1;
        }

        private void LoadTaskDetailsCollections()
        {
            ClearChildPages();
            ClearAttachmentUploadQueue();
            CurrentTaskSteps.Clear();
            CurrentTaskActivityEntries.Clear();
            CurrentTaskAttachments.Clear();
            AttachmentItems.Clear();
            CurrentTaskNoteVersions.Clear();
            ActivityDraftText = string.Empty;
            ActivityStatus = string.Empty;
            _editingActivityEntry = null;
            NoteText = CurrentTask.Description;
            AttachmentStatus = string.Empty;
            if (CurrentTask.ID <= 0)
            {
                OnPropertyChanged(nameof(HasTaskSteps));
                OnPropertyChanged(nameof(HasTaskActivity));
                OnPropertyChanged(nameof(CanPostActivity));
                OnPropertyChanged(nameof(CanSubmitActivity));
                OnPropertyChanged(nameof(IsEditingActivity));
                OnPropertyChanged(nameof(ActivitySubmitText));
                OnPropertyChanged(nameof(HasTaskAttachments));
                OnPropertyChanged(nameof(HasAttachmentUploads));
                return;
            }

            var steps = _taskServices.GetSteps(CurrentTask.ID).OrderBy(step => step.Position).ToList();
            CurrentTask.Steps = new ObservableCollection<TaskStepDto>(steps);
            foreach (var step in steps)
            {
                CurrentTaskSteps.Add(step);
            }

            foreach (var activity in _taskServices.GetActivity(CurrentTask.ID))
            {
                CurrentTaskActivityEntries.Add(activity);
            }

            UpdateRecentActivityContext(CurrentTask.ID);

            foreach (var attachment in OrderAttachmentsForDisplay(_taskServices.GetAttachments(CurrentTask.ID)))
            {
                AddAttachmentDisplayItem(attachment);
            }

            foreach (var note in _taskServices.GetNoteVersions(CurrentTask.ID))
            {
                CurrentTaskNoteVersions.Add(note);
            }

            OnPropertyChanged(nameof(HasTaskSteps));
            OnPropertyChanged(nameof(HasTaskActivity));
            OnPropertyChanged(nameof(CanPostActivity));
            OnPropertyChanged(nameof(CanSubmitActivity));
            OnPropertyChanged(nameof(IsEditingActivity));
            OnPropertyChanged(nameof(ActivitySubmitText));
            OnPropertyChanged(nameof(HasTaskAttachments));
            OnPropertyChanged(nameof(HasAttachmentUploads));
        }

        private async Task LoadTaskDetailsCollectionsAsync()
        {
            ClearChildPages();
            ClearAttachmentUploadQueue();
            CurrentTaskSteps.Clear();
            CurrentTaskActivityEntries.Clear();
            CurrentTaskAttachments.Clear();
            AttachmentItems.Clear();
            CurrentTaskNoteVersions.Clear();
            ActivityDraftText = string.Empty;
            ActivityStatus = string.Empty;
            _editingActivityEntry = null;
            NoteText = CurrentTask.Description;
            AttachmentStatus = string.Empty;
            if (CurrentTask.ID <= 0)
            {
                OnPropertyChanged(nameof(HasTaskSteps));
                OnPropertyChanged(nameof(HasTaskActivity));
                OnPropertyChanged(nameof(CanPostActivity));
                OnPropertyChanged(nameof(CanSubmitActivity));
                OnPropertyChanged(nameof(IsEditingActivity));
                OnPropertyChanged(nameof(ActivitySubmitText));
                OnPropertyChanged(nameof(HasTaskAttachments));
                OnPropertyChanged(nameof(HasAttachmentUploads));
                return;
            }

            var taskId = CurrentTask.ID;
            var editingTask = CurrentTask;
            var usePaging = UsesActivityPaging;
            var useNotePaging = UsesNotePaging;
            var detailOwner = CaptureFallbackTaskOwner(editor: true);
            var snapshot = _usesTaskPages ? await ReadPagedEditorChildrenAsync(taskId)
                : await ReadFallbackEditorChildrenAsync(taskId, detailOwner);

            if (!detailOwner.IsCurrent()) return;

            CurrentTask.Steps = new ObservableCollection<TaskStepDto>(snapshot.Steps);
            foreach (var step in snapshot.Steps)
            {
                CurrentTaskSteps.Add(step);
            }

            foreach (var activity in snapshot.ActivityEntries)
            {
                CurrentTaskActivityEntries.Add(activity);
            }

            if (usePaging) await LoadFirstActivityPageAsync(taskId);
            if (!detailOwner.IsCurrent()) return;

            UpdateRecentActivityContext(taskId);

            foreach (var attachment in snapshot.Attachments)
            {
                AddAttachmentDisplayItem(attachment);
            }

            foreach (var note in snapshot.NoteVersions)
            {
                CurrentTaskNoteVersions.Add(note);
            }

            if (useNotePaging) await LoadFirstNotePageAsync(taskId);
            if (!detailOwner.IsCurrent()) return;

            OnPropertyChanged(nameof(HasTaskSteps));
            OnPropertyChanged(nameof(HasTaskActivity));
            OnPropertyChanged(nameof(CanPostActivity));
            OnPropertyChanged(nameof(CanSubmitActivity));
            OnPropertyChanged(nameof(IsEditingActivity));
            OnPropertyChanged(nameof(ActivitySubmitText));
            OnPropertyChanged(nameof(HasTaskAttachments));
            OnPropertyChanged(nameof(HasAttachmentUploads));
        }

        private void ClearAttachmentUploadQueue()
        {
            foreach (var upload in AttachmentUploadQueue.ToList())
            {
                upload.Cancellation?.Cancel();
            }

            foreach (var row in AttachmentItems.Where(item => item.IsUpload).ToList())
            {
                row.DetachUploadNotifications();
                AttachmentItems.Remove(row);
            }

            AttachmentUploadQueue.Clear();
        }

        private static IEnumerable<TaskAttachmentDto> OrderAttachmentsForDisplay(IEnumerable<TaskAttachmentDto> attachments) =>
            attachments
                .OrderByDescending(attachment => attachment.CreatedAt)
                .ThenByDescending(attachment => attachment.Id);

        private sealed record TaskDetailsSnapshot(
            IReadOnlyList<TaskStepDto> Steps,
            IReadOnlyList<TaskActivityEntryDto> ActivityEntries,
            IReadOnlyList<TaskAttachmentDto> Attachments,
            IReadOnlyList<TaskNoteVersionDto> NoteVersions);

        private async Task SavePendingTaskDetailsAsync(Action? verifyOwner = null)
        {
            verifyOwner?.Invoke();
            if (CurrentTask.ID <= 0)
            {
                return;
            }

            var pendingSteps = CurrentTaskSteps.Where(step => step.Id == 0).ToList();
            foreach (var step in pendingSteps)
            {
                verifyOwner?.Invoke();
                step.TaskId = CurrentTask.ID;
                var result = await SaveStepCoreAsync(step).ConfigureAwait(true);
                verifyOwner?.Invoke();
                if (!result.Success)
                    throw new InvalidOperationException("A checklist step could not be saved. Review the remaining steps and try again.");
                var index = CurrentTaskSteps.IndexOf(step);
                CurrentTaskSteps[index] = result.Entity;
            }

            SynchronizeCurrentTaskSteps();

            var pendingAttachments = CurrentTaskAttachments.Where(attachment => attachment.Id == 0).ToList();
            foreach (var attachment in pendingAttachments)
            {
                verifyOwner?.Invoke();
                if (_dataModeService?.IsCloudMode == true && _apiClient != null && Board.WorkspaceId is { } workspaceId)
                {
                    CurrentTaskAttachments.Remove(attachment);
                    var row = AttachmentItems.FirstOrDefault(item => ReferenceEquals(item.Attachment, attachment));
                    if (row != null)
                    {
                        AttachmentItems.Remove(row);
                    }

                    if (!string.IsNullOrWhiteSpace(attachment.StoragePath) && File.Exists(attachment.StoragePath))
                    {
                        var sourceInfo = new FileInfo(attachment.StoragePath);
                        var upload = new AttachmentUploadItemViewModel(
                            CurrentTask.ID,
                            workspaceId,
                            string.IsNullOrWhiteSpace(attachment.ClientUploadId) ? Guid.NewGuid().ToString("N") : attachment.ClientUploadId,
                            string.IsNullOrWhiteSpace(attachment.OriginalFileName) ? sourceInfo.Name : attachment.OriginalFileName,
                            sourceInfo.FullName,
                            sourceInfo.Length,
                            string.IsNullOrWhiteSpace(attachment.ContentType) ? ResolveContentType(sourceInfo.Name) : attachment.ContentType);

                        AddUploadDisplayItem(upload);
                    }

                    continue;
                }

                var attachmentOwner = _pendingAttachmentOwners.GetValue(attachment, _ => CaptureAttachmentOwner());
                var sourcePath = attachment.StoragePath;
                var uploadId = string.IsNullOrWhiteSpace(attachment.ClientUploadId)
                    ? Guid.NewGuid().ToString("N") : attachment.ClientUploadId;
                attachment.ClientUploadId = uploadId;
                var saved = await Task.Run(() => SaveAttachmentFromSource(sourcePath, attachmentOwner, uploadId)).ConfigureAwait(true);
                verifyOwner?.Invoke();
                attachmentOwner.Verify();
                if (saved != null)
                {
                    ReplaceAttachmentDisplayItem(attachment, saved);
                }
            }

            OnPropertyChanged(nameof(HasTaskSteps));
            OnPropertyChanged(nameof(HasTaskAttachments));
            StartAttachmentUploadQueue();
        }

        private void UpdateRecentActivityContext(int taskId)
        {
            _recentTaskActivityContextStore?.ReplaceTaskEntries(
                taskId,
                CurrentTaskActivityEntries.Where(activity => activity.TaskId == taskId).ToList());
        }

        private static string FormatActivityFailureMessage(Exception ex)
        {
            if (ex is TimeoutException)
            {
                return "Activity took too long to refresh. Try again.";
            }

            if (ex is KanbanApiException apiException)
            {
                return string.IsNullOrWhiteSpace(apiException.Message)
                    ? "Could not refresh activity."
                    : apiException.Message;
            }

            return string.IsNullOrWhiteSpace(ex.Message)
                ? "Could not refresh activity."
                : ex.Message;
        }

        private static string FormatStepFailureMessage(Exception ex, string operation = "add")
        {
            if (ex is TimeoutException)
            {
                var action = operation switch { "add" => "Adding", "delete" => "Deleting", _ => "Updating" };
                return $"{action} the step took too long. Try again.";
            }

            if (ex is KanbanApiException apiException && !string.IsNullOrWhiteSpace(apiException.Message))
            {
                return apiException.Message;
            }

            return $"Could not {operation} the step. Try again.";
        }

        private void SynchronizeCurrentTaskSteps()
        {
            CurrentTask.Steps = new ObservableCollection<TaskStepDto>(
                CurrentTaskSteps.OrderBy(step => step.Position));
        }

        private async Task<RowOpResult<TaskStepDto>> SaveStepCoreAsync(TaskStepDto step)
        {
            if (_usesTaskPages)
            {
                var savedStep = await SavePagedEditorStepAsync(step);
                RequireTaskSession();
                return new RowOpResult<TaskStepDto>(savedStep) { Success = true };
            }
            if (_dataModeService?.IsCloudMode == true && _apiClient != null && Board.WorkspaceId is { } workspaceId)
            {
                if (_cloudPageReader is not IClientBoardTaskSession session || _pageAccount is null || !UsesActivityPaging)
                    throw new OperationCanceledException("Reopen the board before saving this cloud step.");
                var saved = step.Id == 0
                    ? await session.SaveOwnedStepAsync(workspaceId, step, CancellationToken.None, _pageAccount).ConfigureAwait(true)
                    : await session.SetOwnedStepCompletionAsync(workspaceId, step, CancellationToken.None, _pageAccount).ConfigureAwait(true);
                return new RowOpResult<TaskStepDto>(saved) { Success = true };
            }

            var localTasks = LocalTaskScope.Capture(_taskServices, Board.WorkspaceId);
            return await Task.Run(() => step.Id == 0 ? localTasks.SaveStep(step)
                : localTasks.SetStepCompletion(step.TaskId, step.Id, step.IsComplete)).ConfigureAwait(true);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup. The database row is already removed.
            }
        }

        private string WriteNoteDocument(PresentationTask task, string content)
        {
            var taskFolder = GetTaskFolder(task);
            var notesFolder = Path.Combine(taskFolder, "Notes");
            Directory.CreateDirectory(notesFolder);
            var path = Path.Combine(notesFolder, $"note-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.docx");
            using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(
                new Paragraph(new Run(new Text(task.Title))),
                new Paragraph(new Run(new Text(DateTimeOffset.Now.ToString("f")))),
                new Paragraph(new Run(new Text(content)))));
            mainPart.Document.Save();
            return path;
        }

        private string GetTaskFolder(PresentationTask task)
        {
            var safeTitle = string.Join("_", (task.Title.Length == 0 ? "Untitled" : task.Title).Split(Path.GetInvalidFileNameChars()));
            var root = _localDataPathService?.TasksRoot
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PackageDefaults.DataFolder, "Tasks");
            return Path.Combine(root, $"{task.ID}_{safeTitle}");
        }

        private static bool Contains(string value, string needle) => (value ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase);

    }
}
