using KanbanTasker.Application.Kanban;
using KanbanTasker.Services.MicrosoftTodo;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.MicrosoftTodo;

public sealed class MicrosoftTodoCloudService(
    IMicrosoftTodoGraphClient graphClient,
    IWorkspaceKanbanService kanbanService)
{
    public async Task<MicrosoftTodoStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var account = await graphClient.GetSignedInAccountAsync(cancellationToken);
            return new MicrosoftTodoStatusDto
            {
                AccountName = account ?? string.Empty,
                IsAvailable = !string.IsNullOrWhiteSpace(account),
                RequiresMicrosoftSignIn = string.IsNullOrWhiteSpace(account),
                IsConnected = !string.IsNullOrWhiteSpace(account),
                Message = string.IsNullOrWhiteSpace(account)
                    ? "Connect Microsoft To Do to import tasks."
                    : "Microsoft To Do is connected."
            };
        }
        catch (MicrosoftTodoConnectionRequiredException ex)
        {
            return new MicrosoftTodoStatusDto
            {
                IsAvailable = false,
                RequiresMicrosoftSignIn = true,
                IsConnected = false,
                Code = "microsoft_todo_connection_required",
                Message = ex.Message
            };
        }
    }

    public async Task<MicrosoftTodoSnapshotDto> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var account = await graphClient.GetSignedInAccountAsync(cancellationToken) ?? string.Empty;
        var lists = await graphClient.GetListsAsync(cancellationToken);
        var tasks = new List<MicrosoftTodoTaskCacheDto>();
        foreach (var list in lists)
        {
            tasks.AddRange(await graphClient.GetTasksAsync(list, cancellationToken));
        }

        foreach (var task in tasks)
        {
            task.AccountName = account;
        }

        return new MicrosoftTodoSnapshotDto
        {
            AccountName = account,
            Lists = lists,
            Tasks = tasks,
            Summary = new MicrosoftTodoSyncSummaryDto
            {
                AccountName = account,
                CachedTaskCount = tasks.Count,
                LastRefreshAt = tasks.Count == 0 ? DateTimeOffset.Now : tasks.Max(task => task.LastRefreshedAt)
            }
        };
    }

    public Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetListsAsync(CancellationToken cancellationToken = default) =>
        graphClient.GetListsAsync(cancellationToken);

    public async Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetTasksAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await RefreshAsync(cancellationToken);
        return snapshot.Tasks;
    }

    public async Task<MicrosoftTodoTaskCacheDto> SetCompletedAsync(string listId, string taskId, bool isCompleted, CancellationToken cancellationToken = default)
    {
        var listName = await ResolveListNameAsync(listId, cancellationToken);
        var task = await graphClient.GetTaskAsync(listId, taskId, listName, cancellationToken);
        var updated = await graphClient.SetTaskCompletedAsync(task, isCompleted, cancellationToken);
        updated.AccountName = await graphClient.GetSignedInAccountAsync(cancellationToken) ?? string.Empty;
        return updated;
    }

    public async Task<TaskDto> ImportAsync(string listId, string taskId, MicrosoftTodoAddOptions options, CancellationToken cancellationToken = default)
    {
        var sourceTask = await graphClient.GetTaskAsync(listId, taskId, await ResolveListNameAsync(listId, cancellationToken), cancellationToken);
        sourceTask.AccountName = await graphClient.GetSignedInAccountAsync(cancellationToken) ?? string.Empty;
        return await ImportAsync(sourceTask, options, cancellationToken);
    }

    public async Task<MicrosoftTodoBulkResultDto> ImportBulkAsync(MicrosoftTodoBulkImportRequestDto request, CancellationToken cancellationToken = default)
    {
        var result = new MicrosoftTodoBulkResultDto();
        foreach (var taskReference in request.Tasks)
        {
            try
            {
                await ImportAsync(taskReference.ListId, taskReference.TaskId, request.Options, cancellationToken);
                result.Succeeded++;
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Messages.Add($"{taskReference.TaskId}: {ex.Message}");
            }
        }

        return result;
    }

    private async Task<TaskDto> ImportAsync(MicrosoftTodoTaskCacheDto sourceTask, MicrosoftTodoAddOptions options, CancellationToken cancellationToken)
    {
        await ValidateDestinationAsync(options, cancellationToken);
        var task = BuildTask(sourceTask, options);
        var saved = await kanbanService.SaveTaskAsync(options.WorkspaceId, task, cancellationToken);

        var checklist = await graphClient.GetChecklistItemsAsync(sourceTask.ExternalListId, sourceTask.ExternalTaskId, cancellationToken);
        foreach (var item in checklist.Select((value, index) => (value, index)))
        {
            await kanbanService.SaveStepAsync(options.WorkspaceId, new TaskStepDto
            {
                TaskId = saved.Id,
                Title = item.value.Title,
                IsComplete = item.value.IsChecked,
                Position = item.index
            }, cancellationToken);
        }

        return await kanbanService.GetTaskAsync(options.WorkspaceId, saved.Id, cancellationToken) ?? saved;
    }

    private async Task ValidateDestinationAsync(MicrosoftTodoAddOptions options, CancellationToken cancellationToken)
    {
        if (options.WorkspaceId <= 0)
        {
            throw new InvalidOperationException("Choose a workspace before importing.");
        }

        if (options.BoardId <= 0)
        {
            throw new InvalidOperationException("Choose a board before importing.");
        }

        var board = await kanbanService.GetBoardAsync(options.WorkspaceId, options.BoardId, cancellationToken);
        if (board == null || board.ArchivedAt != null)
        {
            throw new InvalidOperationException("Choose an active board in the selected workspace before importing.");
        }

        var columns = await kanbanService.GetColumnsAsync(options.WorkspaceId, options.BoardId, cancellationToken);
        var columnName = string.IsNullOrWhiteSpace(options.ColumnName)
            ? columns.OrderBy(column => column.Position).FirstOrDefault()?.ColumnName
            : options.ColumnName.Trim();
        if (string.IsNullOrWhiteSpace(columnName))
        {
            throw new InvalidOperationException("Choose a destination column before importing.");
        }

        if (!columns.Any(column => column.ColumnName.Equals(columnName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Choose a column that belongs to the selected board.");
        }

        options.ColumnName = columnName;
    }

    private async Task<string> ResolveListNameAsync(string listId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(listId))
        {
            return string.Empty;
        }

        var lists = await graphClient.GetListsAsync(cancellationToken);
        return lists.FirstOrDefault(list => list.ExternalListId == listId)?.DisplayName ?? string.Empty;
    }

    private static TaskDto BuildTask(MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options) => new()
    {
        BoardId = options.BoardId,
        Category = string.IsNullOrWhiteSpace(options.ColumnName) ? "Open" : options.ColumnName,
        Title = todoTask.Title,
        Description = todoTask.Body,
        ColorKey = MapPriority(todoTask.Importance, options.Priority, options.MapImportantToHigh),
        Tags = todoTask.Categories,
        CreatedAt = DateTimeOffset.Now,
        StartAt = options.PreserveDates ? todoTask.StartAt : null,
        DueAt = options.PreserveDates ? todoTask.DueAt : null,
        DueDate = options.PreserveDates ? todoTask.DueAt?.ToString("d") ?? string.Empty : string.Empty,
        TimeDue = options.PreserveDates ? todoTask.DueAt?.ToString("HH:mm") ?? string.Empty : string.Empty,
        ReminderTime = options.PreserveDates && todoTask.ReminderAt != null ? "At Time of Due Date" : "None",
        ReminderOffsetMinutes = !options.PreserveDates || todoTask.ReminderAt == null || todoTask.DueAt == null
            ? -1
            : Math.Max(0, (int)Math.Round((todoTask.DueAt.Value - todoTask.ReminderAt.Value).TotalMinutes)),
        FinishedAt = todoTask.Status.Equals("completed", StringComparison.OrdinalIgnoreCase) ? DateTimeOffset.Now : null
    };

    private static string MapPriority(string importance, string fallbackPriority, bool mapImportantToHigh)
    {
        if (mapImportantToHigh && importance.Equals("high", StringComparison.OrdinalIgnoreCase))
        {
            return "High";
        }

        return string.IsNullOrWhiteSpace(fallbackPriority) ? "None" : fallbackPriority;
    }
}
