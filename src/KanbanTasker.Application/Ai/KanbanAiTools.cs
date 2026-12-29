using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Ai;

public sealed class KanbanAiToolCatalog : IAiToolCatalog
{
    public IReadOnlyList<AiToolDefinition> GetTools()
    {
        return
        [
            Tool("list_boards", "Find boards in the current workspace. Results are limited to ten; narrow the query to find other boards.", AiToolParameterSchemas.ListBoards()),
            Tool("search_tasks", "Search tasks by text across the current workspace.", AiToolParameterSchemas.SearchTasks()),
            Tool("create_task", "Create a task on a board and column.", AiToolParameterSchemas.CreateTask()),
            Tool("move_task", "Move a task to a column and position.", AiToolParameterSchemas.MoveTask()),
            Tool("archive_task", "Archive a task.", AiToolParameterSchemas.TaskIdOnly("The task id to archive.")),
            Tool("add_step", "Add a checklist step to a task.", AiToolParameterSchemas.AddStep()),
            Tool("complete_step", "Mark a checklist step complete or incomplete.", AiToolParameterSchemas.CompleteStep()),
            Tool(
                "post_task_activity_update",
                "Post a task activity update as Kora (AI) when the user explicitly asks Kora to post an activity update. Requires taskId and body.",
                AiToolParameterSchemas.PostTaskActivityUpdate()),
            Tool(
                "delete_task_activity_update",
                "Delete a task activity update when the user explicitly asks Kora to remove that activity update. Requires taskId and activityId.",
                AiToolParameterSchemas.DeleteTaskActivityUpdate())
        ];
    }

    private static AiToolDefinition Tool(string name, string description, JsonElement parametersSchema) =>
        new(name, description, parametersSchema.Clone());
}

public sealed class KanbanAiToolExecutor(IWorkspaceKanbanService kanbanService, AiToolReadService reads) : IAiToolExecutor
{
    public async Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
    {
        try
        {
            return call.Name switch
            {
                "list_boards" => await ListBoards(call.Arguments, cancellationToken),
                "search_tasks" => await SearchTasks(call.Arguments, cancellationToken),
                "create_task" => await CreateTask(call.Arguments, cancellationToken),
                "move_task" => await MoveTask(call.Arguments, cancellationToken),
                "archive_task" => await ArchiveTask(call.Arguments, cancellationToken),
                "add_step" => await AddStep(call.Arguments, cancellationToken),
                "complete_step" => await CompleteStep(call.Arguments, cancellationToken),
                "post_task_activity_update" => await PostTaskActivityUpdate(call.Arguments, cancellationToken),
                "delete_task_activity_update" => await DeleteTaskActivityUpdate(call.Arguments, cancellationToken),
                _ => new AiToolResult(call.Name, false, $"Unknown tool '{call.Name}'.")
            };
        }
        catch (Exception ex)
        {
            return new AiToolResult(call.Name, false, ex.Message);
        }
    }

    private async Task<AiToolResult> ListBoards(JsonElement args, CancellationToken cancellationToken)
    {
        var workspaceId = TryGetWorkspaceId(args);
        var query = args.TryGetProperty("query", out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetString() : null;
        var page = await reads.ListBoardsAsync(workspaceId, query, cancellationToken);
        var boards = page.Items.Select(board => new BoardDto
        {
            Id = board.Id, WorkspaceId = board.WorkspaceId, Name = board.Name
        }).ToArray();
        return new AiToolResult("list_boards", true,
            AiReadResultFormatter.Boards(boards, page.TotalCount), page);
    }

    private async Task<AiToolResult> SearchTasks(JsonElement args, CancellationToken cancellationToken)
    {
        var text = args.TryGetProperty("query", out var query) ? query.GetString() : string.Empty;
        var workspaceId = TryGetWorkspaceId(args);
        var result = await reads.SearchTasksAsync(workspaceId, text ?? string.Empty, cancellationToken);
        var tasks = result.Page.Items.Select(task => new TaskDto
        {
            Id = task.Id, BoardId = task.BoardId, Title = task.Title, Category = task.Category
        }).ToArray();
        return new AiToolResult("search_tasks", true,
            AiReadResultFormatter.Tasks(tasks, result.Boards, result.WorkspaceId,
                result.Page.TotalCount), result.Page);
    }

    private async Task<AiToolResult> CreateTask(JsonElement args, CancellationToken cancellationToken)
    {
        var task = new TaskDto
        {
            BoardId = args.GetProperty("boardId").GetInt32(),
            Category = args.GetProperty("category").GetString() ?? "Open",
            Title = args.GetProperty("title").GetString() ?? "New task",
            Description = args.TryGetProperty("description", out var description) ? description.GetString() ?? string.Empty : string.Empty,
            ColorKey = "None",
            ReminderOffsetMinutes = -1
        };
        var workspaceId = TryGetWorkspaceId(args);
        var saved = workspaceId is { } scopedWorkspaceId
            ? await kanbanService.SaveTaskAsync(scopedWorkspaceId, task, cancellationToken)
            : await kanbanService.SaveTaskAsync(task, cancellationToken);
        return new AiToolResult("create_task", true, $"Created task '{saved.Title}'.", saved);
    }

    private async Task<AiToolResult> MoveTask(JsonElement args, CancellationToken cancellationToken)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var request = new MoveTaskRequestDto
        {
            Category = args.GetProperty("category").GetString() ?? "Open",
            BeforeTaskId = args.TryGetProperty("beforeTaskId", out var before) ? before.GetInt32() : null,
            AfterTaskId = args.TryGetProperty("afterTaskId", out var after) ? after.GetInt32() : null
        };
        var workspaceId = TryGetWorkspaceId(args);
        if (workspaceId is { } scopedWorkspaceId)
        {
            await kanbanService.MoveTaskAsync(scopedWorkspaceId, taskId, request, cancellationToken);
        }
        else
        {
            await kanbanService.MoveTaskAsync(taskId, request, cancellationToken);
        }

        return new AiToolResult("move_task", true, "Task moved.");
    }

    private async Task<AiToolResult> ArchiveTask(JsonElement args, CancellationToken cancellationToken)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var workspaceId = TryGetWorkspaceId(args);
        if (workspaceId is { } scopedWorkspaceId)
        {
            await kanbanService.ArchiveTaskAsync(scopedWorkspaceId, taskId, cancellationToken);
        }
        else
        {
            await kanbanService.ArchiveTaskAsync(taskId, cancellationToken);
        }

        return new AiToolResult("archive_task", true, "Task archived.");
    }

    private async Task<AiToolResult> AddStep(JsonElement args, CancellationToken cancellationToken)
    {
        var step = new TaskStepDto
        {
            TaskId = args.GetProperty("taskId").GetInt32(),
            Title = args.GetProperty("title").GetString() ?? "New step"
        };
        var workspaceId = TryGetWorkspaceId(args);
        var saved = workspaceId is { } scopedWorkspaceId
            ? await kanbanService.SaveStepAsync(scopedWorkspaceId, step, cancellationToken)
            : await kanbanService.SaveStepAsync(step, cancellationToken);
        return new AiToolResult("add_step", true, "Step added.", saved);
    }

    private async Task<AiToolResult> CompleteStep(JsonElement args, CancellationToken cancellationToken)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var stepId = args.GetProperty("stepId").GetInt32();
        var workspaceId = TryGetWorkspaceId(args);
        var request = new TaskStepCompletionRequestDto(args.TryGetProperty("isComplete", out var complete) && complete.GetBoolean());
        var saved = workspaceId is { } scopedWorkspaceIdForSave
            ? await kanbanService.SetStepCompletionAsync(scopedWorkspaceIdForSave, taskId, stepId, request, cancellationToken)
            : await kanbanService.SetStepCompletionAsync(taskId, stepId, request, cancellationToken);
        return new AiToolResult("complete_step", true, "Step updated.", saved);
    }

    private async Task<AiToolResult> PostTaskActivityUpdate(JsonElement args, CancellationToken cancellationToken)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var body = args.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() ?? string.Empty : string.Empty;
        var request = new CreateTaskActivityEntryRequestDto { Body = body };
        var workspaceId = TryGetWorkspaceId(args);
        var saved = workspaceId is { } scopedWorkspaceId
            ? await kanbanService.AddSystemActivityAsync(scopedWorkspaceId, taskId, request, "Kora (AI)", cancellationToken)
            : await kanbanService.AddSystemActivityAsync(taskId, request, "Kora (AI)", cancellationToken);
        return new AiToolResult("post_task_activity_update", true, "Activity update posted.", saved);
    }

    private async Task<AiToolResult> DeleteTaskActivityUpdate(JsonElement args, CancellationToken cancellationToken)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var activityId = args.GetProperty("activityId").GetInt32();
        var workspaceId = TryGetWorkspaceId(args);
        if (workspaceId is { } scopedWorkspaceId)
        {
            await kanbanService.DeleteActivityAsync(scopedWorkspaceId, taskId, activityId, cancellationToken);
        }
        else
        {
            await kanbanService.DeleteActivityAsync(taskId, activityId, cancellationToken);
        }

        return new AiToolResult("delete_task_activity_update", true, "Activity update deleted.");
    }

    private static int? TryGetWorkspaceId(JsonElement args)
    {
        return args.TryGetProperty("workspaceId", out var workspaceId) && workspaceId.TryGetInt32(out var value) && value > 0
            ? value
            : null;
    }
}
