using System.Diagnostics;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate,
    ITaskReminderJobService taskReminderJobService,
    ILogger<WorkspaceKanbanService> logger,
    DelegatedAuthorizationService? delegatedAuthorization = null,
    IDelegatedWriteAdmission? delegatedWriteAdmission = null) : IWorkspaceKanbanService, IDelegatedTaskMutations
{
    private int? _activeWorkspaceId;

    private static readonly string[] DefaultTagColors =
    [
        "#0C66E4", "#22A06B", "#F5CD47", "#FEA362", "#F87168",
        "#9F8FEF", "#579DFF", "#60C6D2", "#94C748", "#E774BB"
    ];

    public Task<IReadOnlyList<BoardDto>> GetBoardsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetBoardsAsync(cancellationToken));

    public Task<BoardDto?> GetBoardAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetBoardAsync(boardId, cancellationToken));

    public Task<BoardDto> SaveBoardAsync(int workspaceId, BoardDto board, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveBoardAsync(board, cancellationToken));

    public Task DeleteBoardAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteBoardAsync(boardId, cancellationToken));

    public Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetColumnsAsync(boardId, cancellationToken));

    public Task<ColumnDto> SaveColumnAsync(int workspaceId, ColumnDto column, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveColumnAsync(column, cancellationToken));

    public Task ReorderColumnsAsync(int workspaceId, int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ReorderColumnsAsync(boardId, orderedColumnIds, cancellationToken));

    public Task DeleteColumnAsync(int workspaceId, int boardId, int columnId, bool deleteTasks, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteColumnAsync(boardId, columnId, deleteTasks, cancellationToken));

    public Task<IReadOnlyList<TaskDto>> GetTasksAsync(int workspaceId, TaskSearchOptions options, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetTasksAsync(options, cancellationToken));

    public Task<TaskDto?> GetTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetTaskAsync(taskId, cancellationToken));

    public Task<TaskDto> SaveTaskAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveTaskAsync(task, cancellationToken));

    public Task<MoveTaskResultDto> MoveTaskAsync(int workspaceId, int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => MoveTaskAsync(taskId, request, cancellationToken));

    public Task ArchiveTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ArchiveTaskAsync(taskId, cancellationToken));

    public Task DeleteTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteTaskAsync(taskId, cancellationToken));

    public Task<IReadOnlyList<TaskStepDto>> GetStepsAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetStepsAsync(taskId, cancellationToken));

    public Task<TaskStepDto> SaveStepAsync(int workspaceId, TaskStepDto step, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveStepAsync(step, cancellationToken));

    public Task ReorderStepsAsync(int workspaceId, int taskId, IReadOnlyList<int> orderedStepIds, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ReorderStepsAsync(taskId, orderedStepIds, cancellationToken));

    public Task DeleteStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteStepAsync(taskId, stepId, cancellationToken));

    public Task<IReadOnlyList<TaskActivityEntryDto>> GetActivityAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetActivityAsync(taskId, cancellationToken));

    public Task<TaskActivityEntryDto> AddActivityAsync(int workspaceId, int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => AddActivityAsync(taskId, request, cancellationToken));

    public Task<TaskActivityEntryDto> AddSystemActivityAsync(int workspaceId, int taskId, CreateTaskActivityEntryRequestDto request, string authorDisplayName, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => AddSystemActivityAsync(taskId, request, authorDisplayName, cancellationToken));

    public Task<TaskActivityEntryDto> UpdateActivityAsync(int workspaceId, int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => UpdateActivityAsync(taskId, activityId, request, cancellationToken));

    public Task DeleteActivityAsync(int workspaceId, int taskId, int activityId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteActivityAsync(taskId, activityId, cancellationToken));

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetTagsAsync(cancellationToken));

    public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveTagAsync(tag, cancellationToken));

    public Task DeleteTagAsync(int workspaceId, int tagId, bool removeFromTasks, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => DeleteTagAsync(tagId, removeFromTasks, cancellationToken));

    public async Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Boards.AsNoTracking()
            .Where(board => board.WorkspaceId == session.WorkspaceId)
            .OrderBy(board => board.Name)
            .Select(board => new BoardDto
            {
                Id = board.Id,
                WorkspaceId = board.WorkspaceId,
                Name = board.Name,
                Notes = board.Notes,
                CreatedAt = board.CreatedAt,
                ArchivedAt = board.ArchivedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<BoardDto?> GetBoardAsync(int boardId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var board = await db.Boards.AsNoTracking()
            .Include(item => item.Tasks)
            .SingleOrDefaultAsync(item => item.Id == boardId && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        return board == null
            ? null
            : new BoardDto
            {
                Id = board.Id,
                WorkspaceId = board.WorkspaceId,
                Name = board.Name,
                Notes = board.Notes,
                CreatedAt = board.CreatedAt,
                ArchivedAt = board.ArchivedAt,
                Tasks = board.Tasks.OrderBy(task => task.Category).ThenBy(task => task.PositionKey).ThenBy(task => task.Id).Select(ToDto).ToList()
            };
    }

    public async Task<BoardDto> SaveBoardAsync(BoardDto board, CancellationToken cancellationToken = default)
    {
        var input = BoardValidationException.Validate(board.Name, board.Notes);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        BoardEntity entity;
        var isNew = board.Id == 0;
        if (board.Id == 0)
        {
            if (board.ArchivedAt is null)
            {
                foreach (var profileId in transaction.ProfileIds)
                {
                    var currentBoardCount = await PlanUsageQueries.ActiveBoards(db, profileId).CountAsync(cancellationToken);
                    await billingFeatureGate.EnsureBoardCreationAllowedAsync(profileId.ToString(), currentBoardCount, cancellationToken);
                }
            }

            entity = new BoardEntity
            {
                WorkspaceId = session.WorkspaceId,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Boards.Add(entity);
        }
        else
        {
            entity = await db.Boards.SingleAsync(
                item => item.Id == board.Id && item.WorkspaceId == session.WorkspaceId,
                cancellationToken);
            if (entity.ArchivedAt is not null && board.ArchivedAt is null)
            {
                foreach (var profileId in transaction.ProfileIds)
                    await EnsureBoardRestorationAllowedAsync(db, profileId, entity.Id, cancellationToken);
                await RestoredTaskQueries.NormalizeAsync(RestoredTaskQueries.ForBoard(db, entity.Id), cancellationToken);
            }
        }

        entity.Name = input.Name;
        entity.Notes = input.Description;
        entity.ArchivedAt = board.ArchivedAt;
        await db.SaveChangesAsync(cancellationToken);

        if (isNew)
        {
            await EnsureDefaultColumnsAsync(db, entity.Id, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BoardDto { Id = entity.Id, WorkspaceId = entity.WorkspaceId, Name = entity.Name, Notes = entity.Notes, CreatedAt = entity.CreatedAt, ArchivedAt = entity.ArchivedAt };
    }

    private async Task EnsureBoardRestorationAllowedAsync(KanbanDbContext db, int profileId, int boardId, CancellationToken cancellationToken)
    {
        var boards = await PlanUsageQueries.ActiveBoards(db, profileId).CountAsync(cancellationToken);
        await billingFeatureGate.EnsureBoardCreationAllowedAsync(profileId.ToString(), boards, cancellationToken);
        var restoredTasks = await RestoredTaskQueries.ForBoard(db, boardId).CountAsync(cancellationToken);
        if (restoredTasks == 0) return;
        var tasks = await PlanUsageQueries.ActiveTasks(db, profileId).CountAsync(cancellationToken);
        // Checking the last incoming slot validates the entire restored set without one provider call per task.
        await billingFeatureGate.EnsureTaskCreationAllowedAsync(profileId.ToString(), checked(tasks + restoredTasks - 1), cancellationToken);
    }

    public async Task DeleteBoardAsync(int boardId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var board = await db.Boards.SingleOrDefaultAsync(item => item.Id == boardId && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        if (board != null)
        {
            db.Boards.Remove(board);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default)
    {
        await EnsureBoardAsync(boardId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureDefaultColumnsAsync(db, boardId, cancellationToken);
        return await db.Columns.AsNoTracking()
            .Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position)
            .Select(column => new ColumnDto
            {
                Id = column.Id,
                BoardId = column.BoardId,
                ColumnName = column.ColumnName,
                Position = column.Position,
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<ColumnDto> SaveColumnAsync(ColumnDto column, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        if (!await db.Boards.AnyAsync(board => board.Id == column.BoardId && board.WorkspaceId == session.WorkspaceId, cancellationToken))
            throw new UnauthorizedAccessException("The board was not found in the current workspace.");

        ColumnEntity entity;
        if (column.Id == 0)
        {
            var nextPosition = await db.Columns.Where(item => item.BoardId == column.BoardId).CountAsync(cancellationToken);
            entity = new ColumnEntity { BoardId = column.BoardId, Position = nextPosition };
            db.Columns.Add(entity);
        }
        else
        {
            entity = await db.Columns.SingleAsync(item => item.Id == column.Id && item.BoardId == column.BoardId, cancellationToken);
        }

        var previousName = entity.ColumnName;
        entity.ColumnName = column.ColumnName.Trim();
        entity.Position = column.Position;
        entity.MaxTaskLimit = Math.Max(0, column.MaxTaskLimit);
        entity.Width = column.Width <= 0 ? 260 : column.Width;
        entity.ColorHex = column.ColorHex ?? string.Empty;
        entity.IsArchive = column.IsArchive;
        entity.IsCompleted = column.IsCompleted;
        entity.IsFuture = column.IsFuture;
        await db.SaveChangesAsync(cancellationToken);
        if (column.Id != 0 && !string.Equals(previousName, entity.ColumnName, StringComparison.Ordinal))
            await ColumnRenameQueries.RenameTasksAsync(db, entity.BoardId, previousName, entity.ColumnName, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        column.Id = entity.Id;
        return column;
    }

    public async Task DeleteColumnAsync(int boardId, int columnId, bool deleteTasks, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        if (!await db.Boards.AnyAsync(row => row.Id == boardId && row.WorkspaceId == session.WorkspaceId, cancellationToken))
            throw new WorkspaceException(WorkspaceException.NotFound, "The board was not found.");
        var column = await db.Columns.SingleOrDefaultAsync(item => item.Id == columnId && item.BoardId == boardId, cancellationToken);
        if (column == null)
        {
            return;
        }

        var normalizedColumnName = column.ColumnName.ToUpper();
        if (deleteTasks)
        {
            db.Tasks.RemoveRange(db.Tasks.Where(
                task => task.BoardId == boardId && task.Category.ToUpper() == normalizedColumnName));
        }
        else if (await db.Tasks.AnyAsync(
            task => task.BoardId == boardId && task.Category.ToUpper() == normalizedColumnName,
            cancellationToken))
        {
            throw new KanbanOperationException(
                KanbanOperationException.ColumnNotEmpty,
                "Delete the tasks in this column or explicitly include them when deleting the column.");
        }

        db.Columns.Remove(column);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task ReorderColumnsAsync(int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        if (orderedColumnIds == null)
        {
            throw new ArgumentException(
                "Column order must include every column for the board exactly once.",
                nameof(orderedColumnIds));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        if (!await db.Boards.AnyAsync(row => row.Id == boardId && row.WorkspaceId == session.WorkspaceId, cancellationToken))
            throw new WorkspaceException(WorkspaceException.NotFound, "The board was not found.");
        var columns = await db.Columns
            .Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position)
            .ToListAsync(cancellationToken);

        var currentIds = columns.Select(column => column.Id).ToHashSet();
        var requestedIds = orderedColumnIds.ToHashSet();
        var hasDuplicates = orderedColumnIds.Count != requestedIds.Count;
        var hasMissingOrForeignIds = orderedColumnIds.Count != columns.Count || !currentIds.SetEquals(requestedIds);
        if (hasDuplicates || hasMissingOrForeignIds)
        {
            throw new ArgumentException(
                "Column order must include every column for the board exactly once.",
                nameof(orderedColumnIds));
        }

        var byId = columns.ToDictionary(column => column.Id);
        for (var index = 0; index < orderedColumnIds.Count; index++)
        {
            byId[orderedColumnIds[index]].Position = index;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TaskDto>> GetTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Tasks.AsNoTracking()
            .Include(task => task.Board)
            .Include(task => task.Steps)
            .Where(task => task.Board != null && task.Board.WorkspaceId == session.WorkspaceId);

        if (options.BoardId is > 0)
        {
            query = query.Where(task => task.BoardId == options.BoardId.Value);
        }

        if (!string.IsNullOrWhiteSpace(options.Query))
        {
            var search = options.Query.Trim();
            query = query.Where(task =>
                task.Title.Contains(search) ||
                task.Description.Contains(search) ||
                task.Tags.Contains(search));
        }

        var tasks = await query.OrderBy(task => task.BoardId).ThenBy(task => task.Category).ThenBy(task => task.PositionKey).ThenBy(task => task.Id)
            .ToListAsync(cancellationToken);
        return tasks.Select(ToDto).ToList();
    }

    public async Task<TaskDto?> GetTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var task = await db.Tasks.AsNoTracking()
            .Include(item => item.Board)
            .Include(item => item.Steps)
            .SingleOrDefaultAsync(item => item.Id == taskId && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId, cancellationToken);
        return task == null ? null : await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, ToDto(task), cancellationToken);
    }

    public async Task<TaskDto> SaveTaskAsync(TaskDto task, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var outcome = await PersistTaskAsync(db, session, transaction, task, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        LogTaskSave(session, outcome);

        return outcome.Task;
    }

    private async Task<PersistedTask> PersistTaskAsync(
        KanbanDbContext db,
        WorkspaceSession session,
        WorkspaceQuotaMutation transaction,
        TaskDto task,
        CancellationToken cancellationToken)
    {
        var existingTask = task.Id == 0 ? null : await db.Tasks.Include(item => item.Board).SingleOrDefaultAsync(
            item => item.Id == task.Id && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId,
            cancellationToken);
        var targetBoard = existingTask?.Board is { } currentBoard && currentBoard.Id == task.BoardId
            ? currentBoard : await db.Boards.SingleOrDefaultAsync(
            board => board.Id == task.BoardId && board.WorkspaceId == session.WorkspaceId,
            cancellationToken);
        if (targetBoard is null)
        {
            throw new KanbanOperationException(
                KanbanOperationException.TaskBoardNotFound,
                "Choose a board that belongs to the current workspace.");
        }

        var targetColumnName = await TaskColumnSaveQueries.FindNameAsync(
            db, session.WorkspaceId, task.BoardId, task.Category, cancellationToken)
            ?? throw new KanbanOperationException(
                KanbanOperationException.TaskColumnNotFound,
                "Choose a column that belongs to the destination board.");

        TaskEntity entity;
        if (task.Id == 0)
        {
            if (!task.IsArchived && targetBoard.ArchivedAt is null)
            {
                foreach (var profileId in transaction.ProfileIds)
                {
                    var currentTaskCount = await PlanUsageQueries.ActiveTasks(db, profileId).CountAsync(cancellationToken);
                    await billingFeatureGate.EnsureTaskCreationAllowedAsync(profileId.ToString(), currentTaskCount, cancellationToken);
                }
            }

            entity = new TaskEntity
            {
                BoardId = task.BoardId,
                CreatedAt = DateTimeOffset.UtcNow,
                PositionKey = await GetNextPositionKeyAsync(db, task.BoardId, targetColumnName, cancellationToken)
            };
            db.Tasks.Add(entity);
        }
        else
        {
            entity = existingTask
                ?? throw new UnauthorizedAccessException("The task was not found in the current workspace.");
            AssertTaskSaveLocationCurrent(task, entity, targetBoard.Id, targetColumnName);
            var wasCounted = !entity.IsArchived && entity.ArchivedAt is null && entity.Board!.ArchivedAt is null;
            var willBeCounted = !task.IsArchived && targetBoard.ArchivedAt is null;
            if (!wasCounted && willBeCounted)
            {
                foreach (var profileId in transaction.ProfileIds)
                {
                    var currentTaskCount = await PlanUsageQueries.ActiveTasks(db, profileId).CountAsync(cancellationToken);
                    await billingFeatureGate.EnsureTaskCreationAllowedAsync(profileId.ToString(), currentTaskCount, cancellationToken);
                }
            }
        }

        var boardChanged = task.Id != 0 && entity.BoardId != targetBoard.Id;
        var categoryChanged = task.Id != 0 &&
            !string.Equals(entity.Category, targetColumnName, StringComparison.OrdinalIgnoreCase);
        entity.Board = targetBoard;
        entity.BoardId = targetBoard.Id;
        entity.Title = task.Title.Trim();
        entity.Description = task.Description ?? string.Empty;
        entity.Category = targetColumnName;
        // Content edits must not undo a separately acknowledged reorder.
        // Existing tasks change position through the dedicated ordering workflow.
        entity.PositionKey = task.Id == 0
            ? entity.PositionKey
            : boardChanged || categoryChanged
                ? await GetNextPositionKeyAsync(db, task.BoardId, targetColumnName, cancellationToken)
                : entity.PositionKey;
        entity.ColorKey = string.IsNullOrWhiteSpace(task.ColorKey) ? "None" : task.ColorKey;
        entity.Tags = task.Tags ?? string.Empty;
        entity.StartAt = ToStorageUtc(task.StartAt);
        entity.DueAt = ToStorageUtc(task.DueAt);
        entity.EndAt = ToStorageUtc(task.EndAt);
        entity.FinishedAt = ToStorageUtc(task.FinishedAt);
        // Older clients restore by changing only IsArchived on a received DTO.
        // Normalize the persisted timestamp to that intent so display and quota counting agree.
        entity.ArchivedAt = task.IsArchived ? ToStorageUtc(task.ArchivedAt) ?? entity.ArchivedAt ?? DateTimeOffset.UtcNow : null;
        entity.IsArchived = task.IsArchived;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.ReminderOffsetMinutes = task.ReminderOffsetMinutes;
        entity.RecurrenceKind = task.RecurrenceKind;
        entity.RecurrenceBehavior = task.RecurrenceBehavior;
        entity.RecurrenceInterval = task.RecurrenceInterval;
        entity.RecurrenceTargetColumn = task.RecurrenceTargetColumn;
        var timing = Stopwatch.StartNew();
        await UpsertTagNamesAsync(db, session.WorkspaceId, SplitTags(task.Tags), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var taskSaveMs = timing.ElapsedMilliseconds;

        timing.Restart();
        await taskReminderJobService.RecalculateForTaskAsync(db, entity, session.UserProfileId, session.WorkspaceId, cancellationToken);
        var reminderRecalculateMs = timing.ElapsedMilliseconds;

        timing.Restart();
        await db.SaveChangesAsync(cancellationToken);
        var reminderSaveMs = timing.ElapsedMilliseconds;
        var saved = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, ToDto(entity), cancellationToken);

        return new PersistedTask(saved, taskSaveMs, reminderRecalculateMs, reminderSaveMs);
    }

    private void LogTaskSave(WorkspaceSession session, PersistedTask outcome)
    {
        logger.LogDebug(
            "Kanban task save phases completed. WorkspaceId={WorkspaceId}; BoardId={BoardId}; TaskId={TaskId}; TaskSaveMs={TaskSaveMs}; ReminderRecalculateMs={ReminderRecalculateMs}; ReminderSaveMs={ReminderSaveMs}",
            session.WorkspaceId,
            outcome.Task.BoardId,
            outcome.Task.Id,
            outcome.TaskSaveMilliseconds,
            outcome.ReminderRecalculateMilliseconds,
            outcome.ReminderSaveMilliseconds);
    }

    private sealed record PersistedTask(
        TaskDto Task,
        long TaskSaveMilliseconds,
        long ReminderRecalculateMilliseconds,
        long ReminderSaveMilliseconds);

    private static void AssertTaskSaveLocationCurrent(
        TaskDto submitted, TaskEntity current, int targetBoardId, string targetCategory)
    {
        var locationChanged = current.BoardId != targetBoardId ||
            !string.Equals(current.Category, targetCategory, StringComparison.OrdinalIgnoreCase);
        if (locationChanged && submitted.UpdatedAt is not null &&
            TaskVersionMicroseconds(submitted.UpdatedAt) != TaskVersionMicroseconds(current.UpdatedAt))
        {
            throw new KanbanOperationException(KanbanOperationException.TaskMoveConflict,
                "The task changed after this editor opened. Refresh it before changing its location.");
        }
    }

    // PostgreSQL persists timestamptz at microsecond precision; compare that storage version, not a time tolerance.
    private static long? TaskVersionMicroseconds(DateTimeOffset? timestamp) =>
        timestamp?.UtcTicks / TimeSpan.TicksPerMicrosecond;

    private static async Task EnsureDefaultColumnsAsync(
        KanbanDbContext db,
        int boardId,
        CancellationToken cancellationToken)
    {
        if (await db.Columns.AnyAsync(column => column.BoardId == boardId, cancellationToken))
        {
            return;
        }

        var columns = KanbanDatabaseInitializer.CreateDefaultColumns(boardId)
            .Select(column => new ColumnEntity
            {
                BoardId = column.BoardId,
                ColumnName = column.ColumnName,
                Position = column.Position,
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture
            })
            .ToList();
        db.Columns.AddRange(columns);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<MoveTaskResultDto> MoveTaskAsync(int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var task = await db.Tasks.Include(item => item.Board).SingleOrDefaultAsync(item => item.Id == taskId
            && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The task was not found in the current workspace.");
        var group = await TaskMoveGroupQueries.ResolveAsync(db, session.WorkspaceId, task.BoardId, request, cancellationToken);
        var targetCategory = group?.Category ?? (string.IsNullOrWhiteSpace(request.Category) ? task.Category : request.Category.Trim());
        if (group is null && !await db.Columns.AnyAsync(column => column.BoardId == task.BoardId
                && column.ColumnName == targetCategory, cancellationToken))
            throw new KanbanOperationException(KanbanOperationException.TaskColumnNotFound,
                "The destination column no longer exists. Refresh the board and try again.");

        var outcome = await PersistMoveAsync(db, session, task, targetCategory, request, group, cancellationToken);
        await mutation.CommitAsync(cancellationToken);

        return outcome;
    }

    private static async Task<MoveTaskResultDto> PersistMoveAsync(
        KanbanDbContext db,
        WorkspaceSession session,
        TaskEntity task,
        string targetCategory,
        MoveTaskRequestDto request,
        TaskMoveGroup? group,
        CancellationToken cancellationToken)
    {
        var requiresColumnRefresh = await MoveTaskByNeighborsAsync(
            db,
            task,
            targetCategory,
            request.BeforeTaskId,
            request.AfterTaskId,
            cancellationToken,
            group);
        task.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        // Triggers may advance more than once during rebalancing. Capture the actual
        // revision under the mutation lock, not a guessed increment or a post-commit read.
        var collectionVersion = group is null ? null : await TaskMoveGroupQueries.ReadCommittedRevisionAsync(
            db, session.WorkspaceId, cancellationToken);
        var moved = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, ToDto(task), cancellationToken);
        return new MoveTaskResultDto
        {
            Task = moved,
            AffectedTasks = [new() { Id = task.Id, Category = task.Category, PositionKey = task.PositionKey }],
            ClientMoveId = request.ClientMoveId,
            CollectionVersion = collectionVersion,
            RequiresColumnRefresh = requiresColumnRefresh
        };
    }

    private static async Task<bool> MoveTaskByNeighborsAsync(
        KanbanDbContext db,
        TaskEntity movedTask,
        string targetCategory,
        int? beforeTaskId,
        int? afterTaskId,
        CancellationToken cancellationToken,
        TaskMoveGroup? group = null)
    {
        if (beforeTaskId == movedTask.Id || afterTaskId == movedTask.Id)
        {
            throw new KanbanOperationException(KanbanOperationException.TaskMoveConflict,
                "A moved task cannot be used as its own neighbor.");
        }

        var neighbors = await TaskMoveNeighborQueries.ReadAsync(db, movedTask.BoardId,
            targetCategory, movedTask.Id, beforeTaskId, afterTaskId, cancellationToken, group);
        if (!neighbors.IsValid)
        {
            throw new KanbanOperationException(KanbanOperationException.TaskMoveConflict,
                "Move neighbors are no longer adjacent in the target board column. Refresh and try again.");
        }

        var positionKey = ResolvePositionKey(neighbors.After?.PositionKey, neighbors.Before?.PositionKey);
        var requiresColumnRefresh = positionKey is null;
        if (requiresColumnRefresh)
        {
            await TaskColumnRankRebalance.ExecuteAsync(db, movedTask.BoardId, targetCategory, movedTask.Id,
                cancellationToken, group);
            neighbors = await TaskMoveNeighborQueries.ReadAsync(db, movedTask.BoardId, targetCategory,
                movedTask.Id, beforeTaskId, afterTaskId, cancellationToken, group);
            positionKey = ResolvePositionKey(neighbors.After?.PositionKey, neighbors.Before?.PositionKey)
                ?? throw new InvalidOperationException("Unable to allocate task position.");
        }

        movedTask.Category = targetCategory;
        movedTask.PositionKey = positionKey ?? throw new InvalidOperationException("Unable to allocate task position.");
        return requiresColumnRefresh;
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
            return afterPositionKey.Value <= long.MaxValue - TaskOrdering.PositionKeyStep
                ? afterPositionKey.Value + TaskOrdering.PositionKeyStep : null;
        }

        var gap = beforePositionKey.Value - afterPositionKey.Value;
        return gap > 1 ? afterPositionKey.Value + (gap / 2) : null;
    }

    private static async Task<long> GetNextPositionKeyAsync(KanbanDbContext db, int boardId, string category, CancellationToken cancellationToken)
    {
        var lastPosition = await db.Tasks
            .Where(task => task.BoardId == boardId && task.Category == category && !task.IsArchived)
            .OrderByDescending(task => task.PositionKey)
            .Select(task => (long?)task.PositionKey)
            .FirstOrDefaultAsync(cancellationToken);
        return (lastPosition ?? 0L) + TaskOrdering.PositionKeyStep;
    }

    public async Task ArchiveTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        await using var task = await GetOwnedTaskForWriteAsync(taskId, cancellationToken);
        task.Entity.IsArchived = true;
        task.Entity.ArchivedAt = DateTimeOffset.UtcNow;
        task.Entity.UpdatedAt = DateTimeOffset.UtcNow;
        await taskReminderJobService.CancelForTaskAsync(task.Context, task.Entity.Id, cancellationToken);
        await task.Context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        await using var task = await GetOwnedTaskForWriteAsync(taskId, cancellationToken);
        await taskReminderJobService.CancelForTaskAsync(task.Context, task.Entity.Id, cancellationToken);
        task.Context.Tasks.Remove(task.Entity);
        await task.Context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TaskStepDto>> GetStepsAsync(int taskId, CancellationToken cancellationToken = default)
    {
        await EnsureTaskAsync(taskId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Steps.AsNoTracking()
            .Where(step => step.TaskId == taskId)
            .OrderBy(step => step.Position)
            .Select(step => new TaskStepDto
            {
                Id = step.Id,
                TaskId = step.TaskId,
                Title = step.Title,
                IsComplete = step.IsComplete,
                Position = step.Position,
                CompletedAt = step.CompletedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<TaskStepDto> SaveStepAsync(TaskStepDto step, CancellationToken cancellationToken = default)
    {
        await EnsureTaskAsync(step.TaskId, cancellationToken);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireStepTaskAsync(db, session.WorkspaceId, step.TaskId, cancellationToken);
        TaskStepEntity entity;
        if (step.Id == 0)
        {
            entity = new TaskStepEntity { TaskId = step.TaskId, Position = step.Position };
            db.Steps.Add(entity);
        }
        else
        {
            entity = await db.Steps.SingleAsync(item => item.Id == step.Id && item.TaskId == step.TaskId, cancellationToken);
        }

        entity.Title = step.Title.Trim();
        entity.IsComplete = step.IsComplete;
        // Content edits must not undo a separately acknowledged checklist move.
        // Existing entries are ordered only through the dedicated ordering operations.
        entity.CompletedAt = step.IsComplete ? step.CompletedAt ?? DateTimeOffset.UtcNow : null;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new TaskStepDto { Id = entity.Id, TaskId = entity.TaskId, Title = entity.Title, IsComplete = entity.IsComplete, Position = entity.Position, CompletedAt = entity.CompletedAt };
    }

    public async Task ReorderStepsAsync(
        int taskId,
        IReadOnlyList<int> orderedStepIds,
        CancellationToken cancellationToken = default)
    {
        await EnsureTaskAsync(taskId, cancellationToken);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireStepTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var steps = await db.Steps
            .Where(step => step.TaskId == taskId)
            .OrderBy(step => step.Position)
            .ThenBy(step => step.Id)
            .ToListAsync(cancellationToken);

        if (!IsCompleteStepOrder(steps, orderedStepIds))
        {
            throw new KanbanOperationException(
                KanbanOperationException.TaskStepOrderInvalid,
                "Checklist order must include every current checklist item exactly once.");
        }

        var stepsById = steps.ToDictionary(step => step.Id);
        for (var position = 0; position < orderedStepIds.Count; position++)
        {
            stepsById[orderedStepIds[position]].Position = position;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool IsCompleteStepOrder(
        IReadOnlyCollection<TaskStepEntity> steps,
        IReadOnlyList<int>? orderedStepIds)
    {
        if (orderedStepIds is null || orderedStepIds.Any(stepId => stepId <= 0))
        {
            return false;
        }

        var requestedIds = orderedStepIds.ToHashSet();
        return requestedIds.Count == orderedStepIds.Count
            && orderedStepIds.Count == steps.Count
            && requestedIds.SetEquals(steps.Select(step => step.Id));
    }

    public async Task DeleteStepAsync(int taskId, int stepId, CancellationToken cancellationToken = default)
    {
        await EnsureTaskAsync(taskId, cancellationToken);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireStepTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var step = await db.Steps.SingleOrDefaultAsync(item => item.Id == stepId && item.TaskId == taskId, cancellationToken);
        if (step == null)
        {
            return;
        }

        db.Steps.Remove(step);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TaskActivityEntryDto>> GetActivityAsync(int taskId, CancellationToken cancellationToken = default)
    {
        await EnsureTaskAsync(taskId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entries = await db.TaskActivityEntries.AsNoTracking()
            .Where(activity => activity.TaskId == taskId && activity.DeletedAt == null)
            .ToListAsync(cancellationToken);

        return entries
            .OrderByDescending(activity => activity.CreatedAt)
            .ThenByDescending(activity => activity.Id)
            .Select(ToActivityDto)
            .ToList();
    }

    public async Task<TaskActivityEntryDto> AddActivityAsync(int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureTaskAsync(taskId, cancellationToken);
        var body = NormalizeActivityBody(request.Body);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var author = await db.UserProfiles.AsNoTracking()
            .Where(user => user.Id == session.UserProfileId)
            .Select(user => new { user.DisplayName, user.Email })
            .SingleOrDefaultAsync(cancellationToken);
        var authorDisplayName = ResolveAuthorDisplayName(author?.DisplayName, author?.Email);
        return await AddActivityCoreAsync(session, taskId, body, session.UserProfileId, authorDisplayName, cancellationToken);
    }

    public async Task<TaskActivityEntryDto> AddSystemActivityAsync(int taskId, CreateTaskActivityEntryRequestDto request, string authorDisplayName, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureTaskAsync(taskId, cancellationToken);
        var body = NormalizeActivityBody(request.Body);
        return await AddActivityCoreAsync(session, taskId, body, null, ResolveAuthorDisplayName(authorDisplayName, null), cancellationToken);
    }

    private async Task<TaskActivityEntryDto> AddActivityCoreAsync(
        WorkspaceSession session,
        int taskId,
        string body,
        int? authorUserProfileId,
        string authorDisplayName,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireActivityTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var entity = new TaskActivityEntryEntity
        {
            TaskId = taskId,
            Body = body,
            AuthorUserProfileId = authorUserProfileId,
            AuthorDisplayName = authorDisplayName,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.TaskActivityEntries.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
        return ToActivityDto(entity);
    }

    public async Task<TaskActivityEntryDto> UpdateActivityAsync(int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureTaskAsync(taskId, cancellationToken);
        var body = NormalizeActivityBody(request.Body);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireActivityTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var entity = await db.TaskActivityEntries.SingleOrDefaultAsync(
            item => item.Id == activityId && item.TaskId == taskId && item.DeletedAt == null,
            cancellationToken);
        if (entity is null)
        {
            throw new ArgumentException("Activity entry not found.");
        }

        entity.Body = body;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
        return ToActivityDto(entity);
    }

    public async Task DeleteActivityAsync(int taskId, int activityId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureTaskAsync(taskId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireActivityTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var entity = await db.TaskActivityEntries.SingleOrDefaultAsync(
            item => item.Id == activityId && item.TaskId == taskId && item.DeletedAt == null,
            cancellationToken);
        if (entity == null)
        {
            return;
        }

        entity.Body = string.Empty;
        entity.DeletedAt = DateTimeOffset.UtcNow;
        entity.UpdatedAt = entity.DeletedAt;
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
    }

    private static async Task RequireActivityTaskAsync(KanbanDbContext db, int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        if (!await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board != null && task.Board.WorkspaceId == workspaceId, cancellationToken))
            throw new UnauthorizedAccessException("The task was not found in the current workspace.");
    }

    public async Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var taskTags = await db.Tasks.AsNoTracking()
            .Where(task => task.Board != null && task.Board.WorkspaceId == session.WorkspaceId)
            .Select(task => task.Tags)
            .ToListAsync(cancellationToken);
        var listItemTags = await db.ListItems.AsNoTracking()
            .Where(item => item.List != null && item.List.WorkspaceId == session.WorkspaceId)
            .Select(item => item.Tags)
            .ToListAsync(cancellationToken);
        await UpsertTagNamesAsync(
            db,
            session.WorkspaceId,
            taskTags.Concat(listItemTags).SelectMany(SplitTags), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);

        return await db.Tags.AsNoTracking()
            .Where(tag => tag.WorkspaceId == session.WorkspaceId)
            .OrderBy(tag => tag.Name)
            .Select(tag => new TaskTagDto
            {
                Id = tag.Id,
                WorkspaceId = tag.WorkspaceId,
                Name = tag.Name,
                NormalizedName = tag.NormalizedName,
                ColorHex = tag.ColorHex,
                CreatedAt = tag.CreatedAt,
                UpdatedAt = tag.UpdatedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<TaskTagDto> SaveTagAsync(TaskTagDto tag, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tag.Name))
        {
            throw new ArgumentException("Tag name is required.", nameof(tag));
        }

        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var name = tag.Name.Trim();
        if (name.Length > 120)
        {
            throw new ArgumentException("Tag names can contain at most 120 characters.", nameof(tag));
        }

        var normalizedName = NormalizeTagName(name);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var duplicateExists = await db.Tags.AnyAsync(
            item => item.WorkspaceId == session.WorkspaceId &&
                    item.NormalizedName == normalizedName &&
                    item.Id != tag.Id,
            cancellationToken);
        if (duplicateExists)
        {
            throw new ArgumentException("A tag with that name already exists.", nameof(tag));
        }

        var entity = tag.Id > 0
            ? await db.Tags.SingleOrDefaultAsync(item => item.Id == tag.Id && item.WorkspaceId == session.WorkspaceId, cancellationToken)
            : await db.Tags.SingleOrDefaultAsync(item => item.WorkspaceId == session.WorkspaceId && item.NormalizedName == normalizedName, cancellationToken);

        if (entity == null)
        {
            entity = new TaskTagEntity
            {
                WorkspaceId = session.WorkspaceId,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Tags.Add(entity);
        }

        var previousName = entity.Name;
        entity.Name = name;
        entity.NormalizedName = normalizedName;
        entity.ColorHex = NormalizeTagColor(tag.ColorHex, name);
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        if (!string.IsNullOrWhiteSpace(previousName) &&
            !previousName.Equals(name, StringComparison.Ordinal))
        {
            await RenameTagReferencesAsync(db, session.WorkspaceId, previousName, name, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
        return new TaskTagDto
        {
            Id = entity.Id,
            WorkspaceId = entity.WorkspaceId,
            Name = entity.Name,
            NormalizedName = entity.NormalizedName,
            ColorHex = entity.ColorHex,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    public async Task DeleteTagAsync(int tagId, bool removeFromTasks, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var tag = await db.Tags.SingleOrDefaultAsync(item => item.Id == tagId && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        if (tag == null)
        {
            return;
        }

        if (removeFromTasks)
        {
            await RemoveTagReferencesAsync(db, session.WorkspaceId, tag.Name, cancellationToken);
        }

        db.Tags.Remove(tag);
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
    }

    private async Task EnsureBoardAsync(int boardId, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await db.Boards.AnyAsync(item => item.Id == boardId && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        if (!exists)
        {
            throw new UnauthorizedAccessException("The board was not found in the current workspace.");
        }
    }

    private async Task EnsureTaskAsync(int taskId, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await db.Tasks.AnyAsync(item => item.Id == taskId && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId, cancellationToken);
        if (!exists)
        {
            throw new UnauthorizedAccessException("The task was not found in the current workspace.");
        }
    }

    private async Task<OwnedTask> GetOwnedTaskForWriteAsync(int taskId, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            var entity = await db.Tasks.Include(item => item.Board)
                .SingleOrDefaultAsync(item => item.Id == taskId && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId, cancellationToken)
                ?? throw new UnauthorizedAccessException("The task was not found in the current workspace.");
            return new OwnedTask(db, entity);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private Task<WorkspaceSession> GetSessionAsync(CancellationToken cancellationToken) =>
        _activeWorkspaceId is { } workspaceId
            ? workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken)
            : workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);

    private async Task<T> WithWorkspaceAsync<T>(int workspaceId, Func<Task<T>> action)
    {
        var previous = _activeWorkspaceId;
        _activeWorkspaceId = workspaceId;
        try
        {
            return await action();
        }
        finally
        {
            _activeWorkspaceId = previous;
        }
    }

    private async Task WithWorkspaceAsync(int workspaceId, Func<Task> action)
    {
        var previous = _activeWorkspaceId;
        _activeWorkspaceId = workspaceId;
        try
        {
            await action();
        }
        finally
        {
            _activeWorkspaceId = previous;
        }
    }

    private static TaskDto ToDto(TaskEntity entity) => new()
    {
        Id = entity.Id,
        BoardId = entity.BoardId,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        StartAt = entity.StartAt,
        DueAt = entity.DueAt,
        EndAt = entity.EndAt,
        FinishedAt = entity.FinishedAt,
        ArchivedAt = entity.ArchivedAt,
        ReminderOffsetMinutes = entity.ReminderOffsetMinutes,
        Title = entity.Title,
        Description = entity.Description,
        Category = entity.Category,
        PositionKey = entity.PositionKey,
        ColorKey = entity.ColorKey,
        Tags = entity.Tags,
        IsArchived = entity.IsArchived,
        IsTitleCollapsed = entity.IsTitleCollapsed,
        RecurrenceKind = entity.RecurrenceKind,
        RecurrenceBehavior = entity.RecurrenceBehavior,
        RecurrenceInterval = entity.RecurrenceInterval,
        RecurrenceTargetColumn = entity.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = entity.RecurrenceSourceTaskId,
        Board = entity.Board == null ? null : new BoardDto { Id = entity.Board.Id, WorkspaceId = entity.Board.WorkspaceId, Name = entity.Board.Name, Notes = entity.Board.Notes, CreatedAt = entity.Board.CreatedAt, ArchivedAt = entity.Board.ArchivedAt },
        Steps = entity.Steps.OrderBy(step => step.Position).Select(step => new TaskStepDto { Id = step.Id, TaskId = step.TaskId, Title = step.Title, IsComplete = step.IsComplete, Position = step.Position, CompletedAt = step.CompletedAt }).ToList(),
        ActivityEntries = entity.ActivityEntries
            .Where(activity => activity.DeletedAt == null)
            .OrderByDescending(activity => activity.CreatedAt)
            .ThenByDescending(activity => activity.Id)
            .Select(ToActivityDto)
            .ToList()
    };

    private static TaskActivityEntryDto ToActivityDto(TaskActivityEntryEntity entity) => new()
    {
        Id = entity.Id,
        TaskId = entity.TaskId,
        Body = entity.DeletedAt == null ? entity.Body : string.Empty,
        AuthorUserProfileId = entity.AuthorUserProfileId,
        AuthorDisplayName = entity.AuthorDisplayName,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        DeletedAt = entity.DeletedAt
    };

    private static string NormalizeActivityBody(string body)
    {
        var trimmed = body.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Activity body is required.", nameof(body));
        }

        if (trimmed.Length > 4000)
        {
            throw new ArgumentException("Activity body must be 4000 characters or fewer.", nameof(body));
        }

        return trimmed;
    }

    private static string ResolveAuthorDisplayName(string? displayName, string? email)
    {
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            return displayName.Trim();
        }

        return string.IsNullOrWhiteSpace(email) ? "You" : email.Trim();
    }

    private sealed record OwnedTask(KanbanDbContext Context, TaskEntity Entity) : IAsyncDisposable
    {
        public string Category { set => Entity.Category = value; }
        public DateTimeOffset UpdatedAt { set => Entity.UpdatedAt = value; }
        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private static async Task UpsertTagNamesAsync(KanbanDbContext db, int workspaceId,
        IEnumerable<string> tagNames, CancellationToken cancellationToken)
    {
        foreach (var batch in tagNames.Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Chunk(200))
        {
            var normalizedNames = batch.Select(NormalizeTagName).ToArray();
            var existing = (await db.Tags.Where(tag => tag.WorkspaceId == workspaceId && normalizedNames.Contains(tag.NormalizedName))
                .Select(tag => tag.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            existing.UnionWith(db.Tags.Local.Where(tag => tag.WorkspaceId == workspaceId).Select(tag => tag.NormalizedName));
            foreach (var name in batch)
            {
                var normalized = NormalizeTagName(name);
                if (!existing.Add(normalized)) continue;
                db.Tags.Add(new TaskTagEntity
                {
                    WorkspaceId = workspaceId,
                    Name = name.Trim(),
                    NormalizedName = normalized,
                    ColorHex = DefaultColorForTag(name),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }
        }
    }

    private static async Task RenameTagReferencesAsync(KanbanDbContext db, int workspaceId, string oldName, string newName, CancellationToken cancellationToken)
    {
        var tasks = await db.Tasks
            .Where(task => task.Board != null &&
                           task.Board.WorkspaceId == workspaceId &&
                           task.Tags != string.Empty)
            .ToListAsync(cancellationToken);
        foreach (var task in tasks)
        {
            task.Tags = JoinTags(SplitTags(task.Tags).Select(tag => tag.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : tag));
        }

        var listItems = await db.ListItems
            .Where(item => item.List != null &&
                           item.List.WorkspaceId == workspaceId &&
                           item.Tags != string.Empty)
            .ToListAsync(cancellationToken);
        foreach (var item in listItems)
        {
            item.Tags = JoinTags(SplitTags(item.Tags).Select(tag => tag.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : tag));
        }
    }

    private static async Task RemoveTagReferencesAsync(KanbanDbContext db, int workspaceId, string name, CancellationToken cancellationToken)
    {
        var tasks = await db.Tasks
            .Where(task => task.Board != null &&
                           task.Board.WorkspaceId == workspaceId &&
                           task.Tags != string.Empty)
            .ToListAsync(cancellationToken);
        foreach (var task in tasks)
        {
            task.Tags = JoinTags(SplitTags(task.Tags).Where(tag => !tag.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }

        var listItems = await db.ListItems
            .Where(item => item.List != null &&
                           item.List.WorkspaceId == workspaceId &&
                           item.Tags != string.Empty)
            .ToListAsync(cancellationToken);
        foreach (var item in listItems)
        {
            item.Tags = JoinTags(SplitTags(item.Tags).Where(tag => !tag.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static IEnumerable<string> SplitTags(string? tags) =>
        (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static string JoinTags(IEnumerable<string> tags) => string.Join(",", tags);

    private static string NormalizeTagName(string name) => name.Trim().ToUpperInvariant();

    private static string NormalizeTagColor(string? colorHex, string name) =>
        IsValidTagColor(colorHex) ? colorHex!.Trim() : DefaultColorForTag(name);

    private static bool IsValidTagColor(string? colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return false;
        }

        var color = colorHex.Trim();
        return color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
    }

    private static string DefaultColorForTag(string name)
    {
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(name.Trim());
        return DefaultTagColors[Math.Abs(hash % DefaultTagColors.Length)];
    }

    private static DateTimeOffset? ToStorageUtc(DateTimeOffset? value) => value?.ToUniversalTime();
}
