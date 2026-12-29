using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.DataAccess.Services;

public sealed class EfTaskServices(
    ITaskRepository taskRepository,
    IColumnRepository columnRepository,
    IAttachmentRepository attachmentRepository,
    IStepRepository stepRepository,
    ITaskActivityRepository taskActivityRepository,
    INoteRepository noteRepository,
    IDependencyRepository dependencyRepository,
    ITagRepository tagRepository,
    INotificationRepository notificationRepository,
    IWorkspaceContext workspaceContext) : ITaskServices
{
    public ITaskServices ForWorkspace(int workspaceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        var capturedWorkspace = new FixedWorkspaceContext(workspaceId);
        if (taskRepository is not Repositories.Ef.EfTaskRepository repository)
            throw new InvalidOperationException("The task repository does not support a captured local workspace.");

        return new EfTaskServices(repository.ForWorkspace(capturedWorkspace), columnRepository,
            attachmentRepository, stepRepository, taskActivityRepository, noteRepository,
            dependencyRepository, tagRepository, notificationRepository, capturedWorkspace);
    }

    public List<TaskDto> GetTasks() => taskRepository.GetAll(includeDetails: true);

    public TaskDto? GetTask(int id) => taskRepository.Get(id, includeDetails: true);

    public List<TaskDto> SearchTasks(TaskSearchOptions options)
    {
        return taskRepository.Search(options, includeDetails: true);
    }

    public RowOpResult<TaskDto> SaveTask(TaskDto task)
    {
        var result = ValidateTask(new RowOpResult<TaskDto>(task));
        if (!result.Success)
        {
            return result;
        }

        if (task.Id == 0)
        {
            task.CreatedAt ??= DateTimeOffset.Now;
            task.UpdatedAt = task.CreatedAt;
            task.PositionKey = taskRepository.GetNextPositionKey(task.BoardId, task.Category);
            result.Entity = taskRepository.Add(task);
        }
        else
        {
            var existing = taskRepository.Get(task.Id, includeDetails: false);
            if (existing == null)
            {
                result.Success = false;
                result.ErrorMessage = "Task not found.";
                return result;
            }

            var previousCategory = existing.Category;
            task.CreatedAt ??= existing.CreatedAt ?? DateTimeOffset.Now;
            task.UpdatedAt = DateTimeOffset.Now;
            ApplyAutomaticDates(task, previousCategory);
            if (!previousCategory.Equals(task.Category, StringComparison.OrdinalIgnoreCase))
            {
                task.PositionKey = taskRepository.GetNextPositionKey(task.BoardId, task.Category);
            }

            if (!taskRepository.Update(task))
            {
                result.Success = false;
                result.ErrorMessage = "Task not found.";
                return result;
            }
        }

        tagRepository.UpsertNames(SplitTags(task.Tags), workspaceContext.CurrentWorkspaceId);
        result.Success = true;
        return result;
    }

    public RowOpResult DeleteTask(int id)
    {
        var task = taskRepository.Get(id, includeDetails: false);
        if (task == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Task not found." };
        }

        taskRepository.Delete(id);
        return new RowOpResult { Success = true };
    }

    public RowOpResult ArchiveTask(int id)
    {
        var task = taskRepository.Get(id, includeDetails: false);
        if (task == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Task not found." };
        }

        var previousCategory = task.Category;
        task.IsArchived = true;
        task.ArchivedAt = DateTimeOffset.Now;
        taskRepository.Update(task);
        _ = previousCategory;
        return new RowOpResult { Success = true };
    }

    public RowOpResult RestoreTask(int id, string category)
    {
        var task = taskRepository.Get(id, includeDetails: false);
        if (task == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Task not found." };
        }

        task.IsArchived = false;
        task.ArchivedAt = null;
        task.Category = string.IsNullOrWhiteSpace(category) ? "Open" : category.Trim();
        task.PositionKey = taskRepository.GetNextPositionKey(task.BoardId, task.Category);
        taskRepository.Update(task);
        return new RowOpResult { Success = true };
    }

    public RowOpResult<MoveTaskResultDto> MoveTask(int id, MoveTaskRequestDto request)
    {
        var task = taskRepository.Get(id, includeDetails: true);
        if (task == null)
        {
            return new RowOpResult<MoveTaskResultDto>(new MoveTaskResultDto()) { Success = false, ErrorMessage = "Task not found." };
        }

        var oldCategory = task.Category;
        task.Category = string.IsNullOrWhiteSpace(request.Category) ? task.Category : request.Category.Trim();
        Dictionary<int, TaskOrderDto> affected;
        try
        {
            affected = MoveTaskByNeighbors(task, request.BeforeTaskId, request.AfterTaskId);
        }
        catch (InvalidOperationException ex)
        {
            return new RowOpResult<MoveTaskResultDto>(new MoveTaskResultDto()) { Success = false, ErrorMessage = ex.Message };
        }

        ApplyAutomaticDates(task, oldCategory);
        taskRepository.Update(task);

        if (IsCompletedCategory(task.Category) && IsRecurring(task))
        {
            CreateNextRecurringTask(task);
        }

        affected[task.Id] = new TaskOrderDto { Id = task.Id, Category = task.Category, PositionKey = task.PositionKey };
        return new RowOpResult<MoveTaskResultDto>(new MoveTaskResultDto
        {
            Task = task,
            AffectedTasks = affected.Values.OrderBy(item => item.Category).ThenBy(item => item.PositionKey).ThenBy(item => item.Id).ToList(),
            ClientMoveId = request.ClientMoveId
        }) { Success = true };
    }

    public RowOpResult MoveTaskToTop(int id)
    {
        var task = GetTask(id);
        if (task == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Task not found." };
        }

        var firstTask = taskRepository.GetAll(includeDetails: false)
            .Where(item => item.BoardId == task.BoardId && item.Category == task.Category && !item.IsArchived && item.Id != id)
            .OrderBy(item => item.PositionKey)
            .ThenBy(item => item.Id)
            .FirstOrDefault();
        var result = MoveTask(id, new MoveTaskRequestDto { Category = task.Category, BeforeTaskId = firstTask?.Id });
        return new RowOpResult { Success = result.Success, ErrorMessage = result.ErrorMessage };
    }

    public RowOpResult<TaskAttachmentDto> AddAttachment(TaskAttachmentDto attachment)
    {
        attachment.CreatedAt = attachment.CreatedAt == default ? DateTimeOffset.Now : attachment.CreatedAt;
        var saved = attachmentRepository.Add(attachment);
        return new RowOpResult<TaskAttachmentDto>(saved) { Success = true };
    }

    public RowOpResult DeleteAttachment(int id) =>
        attachmentRepository.Delete(id)
            ? new RowOpResult { Success = true }
            : new RowOpResult { Success = false, ErrorMessage = "Attachment not found." };

    public List<TaskAttachmentDto> GetAttachments(int taskId) => attachmentRepository.GetByTask(taskId);

    public RowOpResult<TaskStepDto> SaveStep(TaskStepDto step)
    {
        if (step.Id == 0)
        {
            step.Position = stepRepository.CountByTask(step.TaskId);
            var saved = stepRepository.Add(step);
            return new RowOpResult<TaskStepDto>(saved) { Success = true };
        }

        step.Title = step.Title.Trim();
        step.CompletedAt = step.IsComplete ? step.CompletedAt ?? DateTimeOffset.Now : null;
        return stepRepository.Update(step)
            ? new RowOpResult<TaskStepDto>(step) { Success = true }
            : new RowOpResult<TaskStepDto>(step) { Success = false, ErrorMessage = "Step not found." };
    }

    public RowOpResult<TaskStepDto> SetStepCompletion(int taskId, int stepId, bool isComplete)
    {
        var saved = stepRepository.SetCompletion(workspaceContext.CurrentWorkspaceId
            ?? throw new InvalidOperationException("Select a workspace before editing steps."), taskId, stepId, isComplete);
        return saved is null
            ? new RowOpResult<TaskStepDto>(new() { Id = stepId, TaskId = taskId }) { Success = false, ErrorMessage = "Step not found." }
            : new RowOpResult<TaskStepDto>(saved) { Success = true };
    }

    public RowOpResult DeleteStep(int id)
    {
        if (!stepRepository.Delete(id, out var taskId))
        {
            return new RowOpResult { Success = false, ErrorMessage = "Step not found." };
        }

        stepRepository.Reindex(taskId);
        return new RowOpResult { Success = true };
    }

    public List<TaskStepDto> GetSteps(int taskId) => stepRepository.GetByTask(taskId);

    public RowOpResult<TaskActivityEntryDto> AddActivity(TaskActivityEntryDto entry)
    {
        try
        {
            entry.AuthorDisplayName = string.IsNullOrWhiteSpace(entry.AuthorDisplayName) ? "You" : entry.AuthorDisplayName.Trim();
            entry.CreatedAt = entry.CreatedAt == default ? DateTimeOffset.Now : entry.CreatedAt;
            var saved = taskActivityRepository.Add(entry);
            return new RowOpResult<TaskActivityEntryDto>(saved) { Success = true };
        }
        catch (ArgumentException ex)
        {
            return new RowOpResult<TaskActivityEntryDto>(entry) { Success = false, ErrorMessage = ex.Message };
        }
    }

    public RowOpResult<TaskActivityEntryDto> UpdateActivity(TaskActivityEntryDto entry)
    {
        try
        {
            return taskActivityRepository.Update(entry)
                ? new RowOpResult<TaskActivityEntryDto>(entry) { Success = true }
                : new RowOpResult<TaskActivityEntryDto>(entry) { Success = false, ErrorMessage = "Activity entry not found." };
        }
        catch (ArgumentException ex)
        {
            return new RowOpResult<TaskActivityEntryDto>(entry) { Success = false, ErrorMessage = ex.Message };
        }
    }

    public RowOpResult DeleteActivity(TaskActivityEntryDto entry) =>
        taskActivityRepository.Delete(entry.Id)
            ? new RowOpResult { Success = true }
            : new RowOpResult { Success = false, ErrorMessage = "Activity entry not found." };

    public List<TaskActivityEntryDto> GetActivity(int taskId) => taskActivityRepository.GetByTask(taskId);

    public RowOpResult<TaskNoteVersionDto> AddNoteVersion(TaskNoteVersionDto noteVersion)
    {
        noteVersion.Version = noteRepository.GetNextVersion(noteVersion.TaskId);
        noteVersion.CreatedAt = DateTimeOffset.Now;
        var saved = noteRepository.Add(noteVersion);
        return new RowOpResult<TaskNoteVersionDto>(saved) { Success = true };
    }

    public List<TaskNoteVersionDto> GetNoteVersions(int taskId) => noteRepository.GetByTask(taskId);

    public RowOpResult<TaskDependencyDto> AddDependency(TaskDependencyDto dependency)
    {
        if (dependency.BlockingTaskId == dependency.BlockedTaskId)
        {
            return new RowOpResult<TaskDependencyDto>(dependency) { Success = false, ErrorMessage = "A task cannot block itself." };
        }

        if (dependencyRepository.Exists(dependency.BlockingTaskId, dependency.BlockedTaskId))
        {
            return new RowOpResult<TaskDependencyDto>(dependency) { Success = true };
        }

        var saved = dependencyRepository.Add(dependency);
        return new RowOpResult<TaskDependencyDto>(saved) { Success = true };
    }

    public RowOpResult DeleteDependency(int id) =>
        dependencyRepository.Delete(id)
            ? new RowOpResult { Success = true }
            : new RowOpResult { Success = false, ErrorMessage = "Dependency not found." };

    public List<TaskDependencyDto> GetDependencies(int taskId) => dependencyRepository.GetByTask(taskId);

    public RowOpResult<TaskDto> CreateNextRecurringTask(int completedTaskId)
    {
        var task = taskRepository.Get(completedTaskId, includeDetails: true);
        if (task == null || !IsRecurring(task))
        {
            return new RowOpResult<TaskDto>(task ?? new TaskDto()) { Success = false, ErrorMessage = "Recurring task not found." };
        }

        var next = CreateNextRecurringTask(task);
        return new RowOpResult<TaskDto>(next) { Success = true };
    }

    public IReadOnlyList<string> GetTags()
    {
        var normalized = tagRepository.GetAll(workspaceContext.CurrentWorkspaceId).Select(tag => tag.Name);
        var taskTags = taskRepository.GetAll(includeDetails: false).Select(task => task.Tags).SelectMany(SplitTags);
        return normalized.Concat(taskTags)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag)
            .ToList();
    }

    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag)
    {
        tag.Name = tag.Name.Trim();
        tag.ColorHex ??= string.Empty;
        tag.WorkspaceId = workspaceContext.CurrentWorkspaceId;
        var saved = tagRepository.Save(tag);
        return new RowOpResult<TaskTagDto>(saved) { Success = true };
    }

    public RowOpResult<TaskNotificationDto> MarkNotificationDelivered(int taskId, DateTimeOffset notifyAt)
    {
        var key = $"{taskId}:{notifyAt:O}";
        var existing = notificationRepository.GetByKey(key);
        if (existing != null)
        {
            return new RowOpResult<TaskNotificationDto>(existing) { Success = false, ErrorMessage = "Notification already delivered." };
        }

        var notification = new TaskNotificationDto
        {
            TaskId = taskId,
            NotifyAt = notifyAt,
            DeliveredAt = DateTimeOffset.Now,
            NotificationKey = key
        };
        var saved = notificationRepository.Add(notification);
        return new RowOpResult<TaskNotificationDto>(saved) { Success = true };
    }

    public void UpdateColumnData(TaskDto task) => taskRepository.UpdateColumnData(task.Id, task.Category, task.PositionKey);

    public void UpdatePositionKey(int id, long positionKey) => taskRepository.UpdatePositionKey(id, positionKey);

    public void UpdateColumnName(int iD, string newColName) => taskRepository.UpdateColumnName(iD, newColName);

    public RowOpResult<TaskDto> ValidateTask(RowOpResult<TaskDto> result)
    {
        if (result.Entity.BoardId <= 0)
        {
            result.Success = false;
            result.ErrorMessage = "Task must belong to a saved board.";
            return result;
        }

        if (string.IsNullOrWhiteSpace(result.Entity.Title))
        {
            result.Success = false;
            result.ErrorMessage = "Task title is required.";
            return result;
        }

        result.Entity.Title = result.Entity.Title.Trim();
        result.Entity.Description ??= string.Empty;
        result.Entity.Category = string.IsNullOrWhiteSpace(result.Entity.Category) ? "Open" : result.Entity.Category.Trim();
        result.Entity.ColorKey = string.IsNullOrWhiteSpace(result.Entity.ColorKey) ? "None" : result.Entity.ColorKey;
        result.Entity.Tags ??= string.Empty;
        result.Entity.DueAt = BuildDueAt(result.Entity);
        result.Entity.DueDate = result.Entity.DueAt?.ToString("d") ?? result.Entity.DueDate ?? string.Empty;
        result.Entity.StartDate = result.Entity.StartAt?.ToString("d") ?? result.Entity.StartDate ?? string.Empty;
        result.Entity.FinishDate = result.Entity.EndAt?.ToString("d") ?? result.Entity.FinishDate ?? string.Empty;
        result.Entity.TimeDue = result.Entity.DueAt?.ToString("HH:mm") ?? result.Entity.TimeDue ?? string.Empty;
        result.Entity.ReminderTime = string.IsNullOrWhiteSpace(result.Entity.ReminderTime) ? "None" : result.Entity.ReminderTime;
        result.Entity.ReminderOffsetMinutes = ToReminderOffset(result.Entity.ReminderTime, result.Entity.ReminderOffsetMinutes);
        result.Entity.CreatedAt ??= DateTimeOffset.Now;
        result.Entity.RecurrenceKind = string.IsNullOrWhiteSpace(result.Entity.RecurrenceKind) ? "None" : result.Entity.RecurrenceKind;
        result.Entity.RecurrenceBehavior = string.IsNullOrWhiteSpace(result.Entity.RecurrenceBehavior) ? "RegenerateOnComplete" : result.Entity.RecurrenceBehavior;
        result.Entity.RecurrenceTargetColumn ??= string.Empty;
        result.Entity.RecurrenceInterval = Math.Max(1, result.Entity.RecurrenceInterval);
        result.Success = true;
        return result;
    }

    private TaskDto CreateNextRecurringTask(TaskDto task)
    {
        var targetColumn = string.IsNullOrWhiteSpace(task.RecurrenceTargetColumn)
            ? columnRepository.FindFutureOrFirstColumn(task.BoardId) ?? "Open"
            : task.RecurrenceTargetColumn;
        var nextDue = GetNextDue(task);
        var next = new TaskDto
        {
            BoardId = task.BoardId,
            Title = task.Title,
            Description = task.Description,
            Category = targetColumn,
            PositionKey = taskRepository.GetNextPositionKey(task.BoardId, targetColumn),
            ColorKey = task.ColorKey,
            Tags = task.Tags,
            CreatedAt = DateTimeOffset.Now,
            DueAt = nextDue,
            DueDate = nextDue?.ToString("d") ?? string.Empty,
            TimeDue = nextDue?.ToString("HH:mm") ?? string.Empty,
            ReminderTime = task.ReminderTime,
            ReminderOffsetMinutes = task.ReminderOffsetMinutes,
            RecurrenceKind = task.RecurrenceKind,
            RecurrenceBehavior = task.RecurrenceBehavior,
            RecurrenceInterval = task.RecurrenceInterval,
            RecurrenceTargetColumn = task.RecurrenceTargetColumn,
            RecurrenceSourceTaskId = task.Id
        };

        next = taskRepository.Add(next);
        foreach (var step in task.Steps.OrderBy(step => step.Position))
        {
            stepRepository.Add(new TaskStepDto { TaskId = next.Id, Title = step.Title, Position = step.Position });
        }

        return next;
    }

    private Dictionary<int, TaskOrderDto> MoveTaskByNeighbors(TaskDto movedTask, int? beforeTaskId, int? afterTaskId)
    {
        if (beforeTaskId == movedTask.Id || afterTaskId == movedTask.Id)
        {
            throw new InvalidOperationException("A moved task cannot be used as its own neighbor.");
        }

        var targetColumnTasks = taskRepository.GetAll(includeDetails: false)
            .Where(task => task.BoardId == movedTask.BoardId
                && task.Category == movedTask.Category
                && !task.IsArchived
                && task.Id != movedTask.Id)
            .OrderBy(task => task.PositionKey)
            .ThenBy(task => task.Id)
            .ToList();
        var beforeTask = beforeTaskId is null ? null : targetColumnTasks.SingleOrDefault(task => task.Id == beforeTaskId.Value);
        var afterTask = afterTaskId is null ? null : targetColumnTasks.SingleOrDefault(task => task.Id == afterTaskId.Value);
        if (beforeTaskId is not null && beforeTask is null || afterTaskId is not null && afterTask is null)
        {
            throw new InvalidOperationException("Move neighbors must belong to the target board column.");
        }

        if (beforeTask is null && afterTask is null && targetColumnTasks.Count > 0)
        {
            afterTask = targetColumnTasks[^1];
        }

        if (beforeTask is not null && afterTask is not null && afterTask.PositionKey >= beforeTask.PositionKey)
        {
            throw new InvalidOperationException("Move neighbors are no longer in the expected order.");
        }

        var affected = new Dictionary<int, TaskOrderDto>();
        var positionKey = ResolvePositionKey(afterTask?.PositionKey, beforeTask?.PositionKey);
        if (positionKey is null)
        {
            RebalanceColumn(targetColumnTasks, affected);
            beforeTask = beforeTaskId is null ? null : targetColumnTasks.Single(task => task.Id == beforeTaskId.Value);
            afterTask = afterTaskId is null ? null : targetColumnTasks.Single(task => task.Id == afterTaskId.Value);
            positionKey = ResolvePositionKey(afterTask?.PositionKey, beforeTask?.PositionKey)
                ?? throw new InvalidOperationException("Unable to allocate task position.");
        }

        movedTask.PositionKey = positionKey.Value;
        return affected;
    }

    private void RebalanceColumn(IReadOnlyList<TaskDto> tasks, Dictionary<int, TaskOrderDto> affected)
    {
        for (var i = 0; i < tasks.Count; i++)
        {
            var positionKey = (i + 1L) * TaskOrdering.PositionKeyStep;
            if (tasks[i].PositionKey == positionKey)
            {
                continue;
            }

            tasks[i].PositionKey = positionKey;
            taskRepository.UpdatePositionKey(tasks[i].Id, positionKey);
            affected[tasks[i].Id] = new TaskOrderDto { Id = tasks[i].Id, Category = tasks[i].Category, PositionKey = positionKey };
        }
    }

    private static long? ResolvePositionKey(long? afterPositionKey, long? beforePositionKey)
    {
        if (afterPositionKey is null && beforePositionKey is null)
        {
            return TaskOrdering.PositionKeyStep;
        }

        if (afterPositionKey is null)
        {
            return beforePositionKey > 1 ? beforePositionKey.Value / 2 : null;
        }

        if (beforePositionKey is null)
        {
            return afterPositionKey.Value + TaskOrdering.PositionKeyStep;
        }

        var gap = beforePositionKey.Value - afterPositionKey.Value;
        return gap > 1 ? afterPositionKey.Value + (gap / 2) : null;
    }

    private static void ApplyAutomaticDates(TaskDto task, string previousCategory)
    {
        if (task.Category.Equals(previousCategory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (task.StartAt == null && task.Category.Contains("Progress", StringComparison.OrdinalIgnoreCase))
        {
            task.StartAt = DateTimeOffset.Now;
            task.StartDate = task.StartAt.Value.ToString("d");
        }

        if (task.FinishedAt == null && IsCompletedCategory(task.Category))
        {
            task.FinishedAt = DateTimeOffset.Now;
        }
    }

    private static DateTimeOffset? GetNextDue(TaskDto task)
    {
        if (task.DueAt == null)
        {
            return null;
        }

        var interval = Math.Max(1, task.RecurrenceInterval);
        return task.RecurrenceKind switch
        {
            "Daily" => task.DueAt.Value.AddDays(interval),
            "Weekly" => task.DueAt.Value.AddDays(7 * interval),
            "Monthly" => task.DueAt.Value.AddMonths(interval),
            _ => task.DueAt
        };
    }

    private static IEnumerable<string> SplitTags(string tags) =>
        (tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase);

    private static DateTimeOffset? BuildDueAt(TaskDto task)
    {
        if (task.DueAt != null)
        {
            var dueAt = task.DueAt.Value;
            if (TimeSpan.TryParse(task.TimeDue, out var selectedTime))
            {
                return new DateTimeOffset(dueAt.Year, dueAt.Month, dueAt.Day, selectedTime.Hours, selectedTime.Minutes, selectedTime.Seconds, dueAt.Offset);
            }

            return dueAt;
        }

        return null;
    }

    private static int ToReminderOffset(string reminderTime, int existingOffset) =>
        reminderTime switch
        {
            "None" or "" => -1,
            "At Time of Due Date" => 0,
            "5 Minutes Before" => 5,
            "10 Minutes Before" => 10,
            "15 Minutes Before" => 15,
            "1 Hour Before" => 60,
            "2 Hours Before" => 120,
            "1 Day Before" => 1440,
            "2 Days Before" => 2880,
            _ => existingOffset
        };

    private static bool IsRecurring(TaskDto task) => !task.RecurrenceKind.Equals("None", StringComparison.OrdinalIgnoreCase);

    private static bool IsCompletedCategory(string category) =>
        category.Contains("Closed", StringComparison.OrdinalIgnoreCase) ||
        category.Contains("Done", StringComparison.OrdinalIgnoreCase) ||
        category.Contains("Complete", StringComparison.OrdinalIgnoreCase);
}
