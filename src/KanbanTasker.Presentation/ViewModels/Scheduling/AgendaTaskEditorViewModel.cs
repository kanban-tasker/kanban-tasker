using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AgendaTaskEditorViewModel : Observable
{
    private readonly ITaskServices _taskServices;
    private readonly IBoardServices _boardServices;
    private readonly ITagServices _tagServices;
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly IBackendAvailabilityService _backendAvailabilityService;
    private readonly KanbanApiClient _apiClient;
    private readonly INavigationService _navigationService;
    private TaskDto _currentTask = new();
    private string _workspaceName = string.Empty;
    private string _boardName = string.Empty;
    private int? _workspaceId;
    private bool _isOpen;
    private bool _isLoading;
    private bool _isSaving;
    private string _statusText = string.Empty;
    private AgendaColumnOption? _selectedColumn;
    private int _loadVersion;

    public AgendaTaskEditorViewModel(
        ITaskServices taskServices,
        IBoardServices boardServices,
        ITagServices tagServices,
        IWorkspaceSelectionService workspaceSelectionService,
        IBackendAvailabilityService backendAvailabilityService,
        KanbanApiClient apiClient,
        INavigationService navigationService,
        IBackendSessionService? backendSession = null,
        IApiAccessTokenProvider? tokenProvider = null,
        AgendaChecklistCoordinator? agendaChecklists = null)
    {
        _taskServices = taskServices;
        _boardServices = boardServices;
        _tagServices = tagServices;
        _workspaceSelectionService = workspaceSelectionService;
        _backendAvailabilityService = backendAvailabilityService;
        _apiClient = apiClient;
        _navigationService = navigationService;
        _editorSession = backendSession;
        _editorTokens = tokenProvider;
        _agendaChecklists = agendaChecklists;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanEdit);
        ArchiveCommand = new AsyncRelayCommand(ArchiveAsync, () => CanEdit);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => CanEdit);
        CloseCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(Close);
        OpenBoardCommand = new AsyncRelayCommand(OpenBoardAsync, () => CurrentTask.Id > 0 && CurrentTask.BoardId > 0);
        InitializeColumnPaging();
    }

    public event EventHandler? TaskChanged;
    public event EventHandler? Closed;

    public ObservableCollection<string> ColumnNames { get; } = [];
    public ObservableCollection<AgendaColumnOption> ColumnOptions { get; } = [];
    public ObservableCollection<string> ColorKeys { get; } = ["None", "Low", "Medium", "High", "Critical"];
    public ObservableCollection<TaskTagDto> TagCatalog { get; } = [];
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand ArchiveCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public ICommand CloseCommand { get; }
    public IAsyncRelayCommand OpenBoardCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnBusyChanged();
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
                OnBusyChanged();
            }
        }
    }

    public bool CanEdit => _detailsLoaded && CurrentTask.Id > 0 && !IsLoading && !IsSaving
        && (!UsesColumnPaging || ColumnPicker.CanUseSelection(CurrentTask.Category));

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public TaskDto CurrentTask
    {
        get => _currentTask;
        private set
        {
            if (SetProperty(ref _currentTask, value))
            {
                OnPropertyChanged(nameof(SelectedColorKey));
                OnPropertyChanged(nameof(SelectedCategory));
                OnPropertyChanged(nameof(CurrentTaskTagChips));
                OnPropertyChanged(nameof(CanEdit));
                SaveCommand.NotifyCanExecuteChanged();
                ArchiveCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                OpenBoardCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string WorkspaceName
    {
        get => _workspaceName;
        private set => SetProperty(ref _workspaceName, value);
    }

    public string BoardName
    {
        get => _boardName;
        private set => SetProperty(ref _boardName, value);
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

    public string SelectedCategory
    {
        get => SelectedColumn?.Name ?? CurrentTask.Category ?? string.Empty;
        set
        {
            SelectColumn(value);
            if (UsesColumnPaging) { ColumnPicker.SelectedName = CurrentTask.Category; OnBusyChanged(); }
        }
    }

    public AgendaColumnOption? SelectedColumn
    {
        get => _selectedColumn;
        set
        {
            if (SetProperty(ref _selectedColumn, value))
            {
                CurrentTask.Category = value?.Name ?? string.Empty;
                OnPropertyChanged(nameof(SelectedCategory));
                OnPropertyChanged(nameof(CurrentTask));
            }
        }
    }

    public IReadOnlyList<KanbanTagChip> CurrentTaskTagChips =>
        SplitTags(CurrentTask.Tags).Select(ToTagChip).ToList();

    public int? WorkspaceId => _workspaceId;

    public async Task OpenAsync(TaskCalendarItem item)
    {
        ReleaseAgendaReceipts();
        var version = Interlocked.Increment(ref _loadVersion);
        ColumnPicker.Clear();
        ColumnSearch = string.Empty;
        UsesColumnPaging = false;
        _detailsLoaded = false;
        _editorOwner = CaptureEditorOwner();
        IsSaving = false;
        IsOpen = true;
        StatusText = string.Empty;
        WorkspaceName = item.WorkspaceName;
        BoardName = item.BoardName;
        _workspaceId = item.WorkspaceId;
        CurrentTask = CloneTask(item.Task);
        ObserveAgendaReceipts(item, version);
        var initialColumns = string.IsNullOrWhiteSpace(item.Column) ? [] : new[] { item.Column };
        var initialCategory = ResolveCategory(CurrentTask, item.Column, initialColumns);
        CurrentTask.Category = initialCategory;
        ReplaceColumns(initialColumns, initialCategory);

        IsLoading = true;
        try
        {
            var snapshot = await LoadSnapshotAsync(item, _editorOwner, version);
            var tags = await LoadEditorTagMetadataAsync(snapshot.Task, _editorOwner, version);
            if (version != _loadVersion)
            {
                return;
            }

            VerifyEditorOwner();
            ApplyAgendaReceipts(snapshot.Task);
            CurrentTask = snapshot.Task;
            var category = UsesColumnPaging ? string.IsNullOrWhiteSpace(CurrentTask.Category)
                ? ColumnPicker.SelectedName ?? string.Empty : CurrentTask.Category
                : ResolveCategory(CurrentTask, item.Column, snapshot.Columns);
            CurrentTask.Category = category;
            BoardName = string.IsNullOrWhiteSpace(snapshot.BoardName) ? BoardName : snapshot.BoardName;
            ReplaceColumns(snapshot.Columns, category);
            ReplaceTagCatalog(tags);
            _detailsLoaded = true;
            OnPropertyChanged(nameof(CurrentTask));
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) StatusText = $"Task details could not load. Close and reopen to retry. {ex.Message}";
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    private async Task<TaskEditorSnapshot> LoadSnapshotAsync(TaskCalendarItem item, EditorOwner owner, int version)
    {
        if (_backendAvailabilityService.IsCloudMode && item.WorkspaceId is { } workspaceId)
        {
            var token = await GetEditorTokenAsync(owner, version);
            var task = await ReadEditableTaskAsync(workspaceId, item.Task.Id, token, owner, version);
            VerifyEditorOwner(owner, version);
            var columns = await ReadEditorColumnsAsync(workspaceId, task, token, owner, version);
            VerifyEditorOwner(owner, version);
            return new TaskEditorSnapshot(task, columns, item.BoardName);
        }

        VerifyEditorOwner(owner, version);
        var localTasks = LocalTaskScope.Capture(_taskServices, owner.SelectedWorkspaceId);
        var localBoards = LocalTaskScope.CaptureBoards(_boardServices, owner.SelectedWorkspaceId);
        return await Task.Run(() =>
        {
            var task = localTasks.GetTask(item.Task.Id) ?? throw new InvalidOperationException("The task no longer exists.");
            var columns = localBoards.GetColumns(task.BoardId).OrderBy(column => column.Position).Select(column => column.ColumnName).ToList();
            var boardName = task.Board?.Name ?? item.BoardName;
            return new TaskEditorSnapshot(task, columns, boardName);
        });
    }

    private async Task SaveAsync()
    {
        if (!CanEdit)
        {
            return;
        }

        var owner = _editorOwner!;
        var version = _loadVersion;
        var task = CloneTask(CurrentTask);
        var columnProof = UsesColumnPaging ? ColumnPicker.CaptureSelection(task.Category) : null;
        IsSaving = true;
        StatusText = string.Empty;
        try
        {
            RowOpResult<TaskDto> result;
            if (_backendAvailabilityService.IsCloudMode && _workspaceId is { } workspaceId)
            {
                var token = await GetEditorTokenAsync(owner, version);
                if (UsesColumnPaging && !ColumnPicker.IsSelectionCurrent(columnProof)) return;
                result = new RowOpResult<TaskDto>(await _apiClient.SaveTaskAsync(workspaceId, task, accountAccessToken: token)) { Success = true };
                VerifyEditorOwner(owner, version);
            }
            else
            {
                VerifyEditorOwner(owner, version);
                var localTasks = LocalTaskScope.Capture(_taskServices, owner.SelectedWorkspaceId);
                result = await Task.Run(() => localTasks.SaveTask(task));
                VerifyEditorOwner(owner, version);
            }

            if (!result.Success)
            {
                StatusText = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Task could not be saved." : result.ErrorMessage;
                return;
            }

            var selectedCategory = SelectedColumn?.Name ?? CurrentTask.Category;
            var columnNames = ColumnOptions.Select(option => option.Name).ToList();
            var savedTask = result.Entity;
            var category = UsesColumnPaging ? string.IsNullOrWhiteSpace(savedTask.Category)
                ? ColumnPicker.SelectedName ?? selectedCategory ?? string.Empty : savedTask.Category
                : ResolveCategory(savedTask, selectedCategory, columnNames);
            savedTask.Category = category;
            ApplyAgendaReceipts(savedTask);
            CurrentTask = savedTask;
            ReplaceColumns(columnNames, category);
            TaskChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) StatusText = $"Task could not be saved. {ex.Message}";
        }
        finally
        {
            if (version == _loadVersion) IsSaving = false;
        }
    }

    private async Task ArchiveAsync()
    {
        if (!CanEdit)
        {
            return;
        }

        var owner = _editorOwner!;
        var version = _loadVersion;
        var taskId = CurrentTask.Id;
        IsSaving = true;
        StatusText = string.Empty;
        try
        {
            if (_backendAvailabilityService.IsCloudMode && _workspaceId is { } workspaceId)
            {
                var token = await GetEditorTokenAsync(owner, version);
                await _apiClient.ArchiveTaskAsync(workspaceId, taskId, accountAccessToken: token);
                VerifyEditorOwner(owner, version);
            }
            else
            {
                VerifyEditorOwner(owner, version);
                var localTasks = LocalTaskScope.Capture(_taskServices, owner.SelectedWorkspaceId);
                var result = await Task.Run(() => localTasks.ArchiveTask(taskId));
                VerifyEditorOwner(owner, version);
                if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Task could not be archived.");
            }

            ClosePane();
            TaskChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) StatusText = $"Task could not be archived. {ex.Message}";
        }
        finally
        {
            if (version == _loadVersion) IsSaving = false;
        }
    }

    private async Task DeleteAsync()
    {
        if (!CanEdit)
        {
            return;
        }

        var owner = _editorOwner!;
        var version = _loadVersion;
        var taskId = CurrentTask.Id;
        IsSaving = true;
        StatusText = string.Empty;
        try
        {
            if (_backendAvailabilityService.IsCloudMode && _workspaceId is { } workspaceId)
            {
                var token = await GetEditorTokenAsync(owner, version);
                await _apiClient.DeleteTaskAsync(workspaceId, taskId, accountAccessToken: token);
                VerifyEditorOwner(owner, version);
            }
            else
            {
                VerifyEditorOwner(owner, version);
                var localTasks = LocalTaskScope.Capture(_taskServices, owner.SelectedWorkspaceId);
                var result = await Task.Run(() => localTasks.DeleteTask(taskId));
                VerifyEditorOwner(owner, version);
                if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Task could not be deleted.");
            }

            ClosePane();
            TaskChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) StatusText = $"Task could not be deleted. {ex.Message}";
        }
        finally
        {
            if (version == _loadVersion) IsSaving = false;
        }
    }

    private async Task OpenBoardAsync()
    {
        if (_workspaceId is { } workspaceId)
        {
            await _workspaceSelectionService.InitializeAsync();
            var workspace = _workspaceSelectionService is IClientWorkspaceLookup lookup
                ? await lookup.FindWorkspaceAsync(workspaceId)
                : _workspaceSelectionService.Workspaces.FirstOrDefault(item => item.Id == workspaceId);
            if (workspace != null)
            {
                await _workspaceSelectionService.SelectWorkspaceAsync(workspace);
            }
        }

        _navigationService.NavigateTo(NavigationPageKeys.BoardsPage, new BoardNavigationRequest(_workspaceId, CurrentTask.BoardId, CurrentTask.Id));
    }

    private void Close()
    {
        ClosePane();
    }

    /// <summary>Hide denied cloud content and revoke pending mutations without overwriting the unsent draft.</summary>
    public void SuspendForAccessLoss()
    {
        ReleaseAgendaReceipts();
        ColumnPicker.Clear();
        Interlocked.Increment(ref _loadVersion);
        _detailsLoaded = false;
        IsLoading = false;
        IsSaving = false;
        IsOpen = false;
        _editorOwner = null;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void ClosePane()
    {
        ReleaseAgendaReceipts();
        ColumnPicker.Clear();
        Interlocked.Increment(ref _loadVersion);
        _detailsLoaded = false;
        IsLoading = false;
        IsSaving = false;
        IsOpen = false;
        StatusText = string.Empty;
        CurrentTask = new TaskDto();
        SelectedColumn = null;
        ColumnNames.Clear();
        ColumnOptions.Clear();
        _workspaceId = null;
        WorkspaceName = string.Empty;
        BoardName = string.Empty;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void ReplaceColumns(IReadOnlyList<string> columns, string? selectedCategory)
    {
        var columnNames = columns
            .Where(column => !string.IsNullOrWhiteSpace(column))
            .Select(column => UsesColumnPaging ? column : column.Trim())
            .Distinct(UsesColumnPaging ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .ToList();
        var category = UsesColumnPaging ? selectedCategory ?? string.Empty : NormalizeColumnName(selectedCategory);
        if (!string.IsNullOrWhiteSpace(category) &&
            !columnNames.Any(column => column.Equals(category, UsesColumnPaging ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
        {
            columnNames.Add(category);
        }

        ColumnNames.Clear();
        ColumnOptions.Clear();
        foreach (var column in columnNames)
        {
            ColumnNames.Add(column);
            ColumnOptions.Add(new AgendaColumnOption(column));
        }

        OnPropertyChanged(nameof(ColumnNames));
        OnPropertyChanged(nameof(ColumnOptions));
        SelectColumn(category);
    }

    private void SelectColumn(string? columnName)
    {
        var normalizedColumnName = UsesColumnPaging ? columnName ?? string.Empty : NormalizeColumnName(columnName);
        if (string.IsNullOrWhiteSpace(normalizedColumnName))
        {
            SelectedColumn = null;
            return;
        }

        var option = ColumnOptions.FirstOrDefault(item => item.Name.Equals(normalizedColumnName, UsesColumnPaging ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        if (option == null)
        {
            option = new AgendaColumnOption(normalizedColumnName);
            ColumnNames.Add(option.Name);
            ColumnOptions.Add(option);
        }

        SelectedColumn = option;
    }

    private static string ResolveCategory(TaskDto task, string? calendarCategory, IReadOnlyList<string> columns)
    {
        if (!string.IsNullOrWhiteSpace(task.Category))
        {
            return task.Category.Trim();
        }

        if (!string.IsNullOrWhiteSpace(calendarCategory))
        {
            return calendarCategory.Trim();
        }

        return columns.FirstOrDefault(column => !string.IsNullOrWhiteSpace(column))?.Trim() ?? string.Empty;
    }

    private static string NormalizeColumnName(string? columnName) => columnName?.Trim() ?? string.Empty;

    public void ApplyTags(IEnumerable<string> tags)
    {
        CurrentTask.Tags = string.Join(",",
            tags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(CurrentTaskTagChips));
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
            ApplyTags(SplitTags(CurrentTask.Tags).Select(name =>
                name.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? result.Entity.Name : name));
        }

        RefreshTagCatalog();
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
            ApplyTags(SplitTags(CurrentTask.Tags)
                .Where(name => !name.Equals(tag.Name, StringComparison.OrdinalIgnoreCase)));
        }

        RefreshTagCatalog();
        OnPropertyChanged(nameof(CurrentTaskTagChips));
    }

    public void RefreshTagCatalog()
    {
        ReplaceTagCatalog(_tagServices.GetTags().OrderBy(tag => tag.Name));
    }

    private void ReplaceTagCatalog(IEnumerable<TaskTagDto> tags)
    {
        TagCatalog.Clear();
        foreach (var tag in tags)
        {
            TagCatalog.Add(tag);
        }
    }

    private KanbanTagChip ToTagChip(string tagName)
    {
        var tag = TagCatalog.FirstOrDefault(item => item.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase));
        return new KanbanTagChip
        {
            Name = tagName,
            ColorHex = string.IsNullOrWhiteSpace(tag?.ColorHex) ? "#E7F0FF" : tag.ColorHex
        };
    }

    private static IReadOnlyList<string> SplitTags(string? tags) =>
        (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void OnBusyChanged()
    {
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
        ArchiveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OpenBoardCommand.NotifyCanExecuteChanged();
    }

    private static TaskDto CloneTask(TaskDto task) => new()
    {
        Id = task.Id,
        BoardId = task.BoardId,
        CreatedAt = task.CreatedAt,
        UpdatedAt = task.UpdatedAt,
        StartAt = task.StartAt,
        DueAt = task.DueAt,
        EndAt = task.EndAt,
        FinishedAt = task.FinishedAt,
        ArchivedAt = task.ArchivedAt,
        DateCreated = task.DateCreated,
        DueDate = task.DueDate,
        StartDate = task.StartDate,
        FinishDate = task.FinishDate,
        TimeDue = task.TimeDue,
        ReminderTime = task.ReminderTime,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        Title = task.Title,
        Description = task.Description,
        Category = task.Category,
        PositionKey = task.PositionKey,
        ColorKey = task.ColorKey,
        Tags = task.Tags,
        TagDisplay = task.TagDisplay,
        IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed,
        RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior,
        RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = task.RecurrenceSourceTaskId,
        Board = task.Board
    };

    private sealed record TaskEditorSnapshot(TaskDto Task, IReadOnlyList<string> Columns, string BoardName);
}
