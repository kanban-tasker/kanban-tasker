using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed class LocalKanbanAiToolExecutor(
    IBoardServices boardServices,
    ITaskServices taskServices) : IAiToolExecutor
{
    public IAiToolExecutor CaptureWorkspace(int workspaceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        var localBoards = LocalTaskScope.CaptureBoards(boardServices, workspaceId);
        var localTasks = LocalTaskScope.Capture(taskServices, workspaceId);
        return new CapturedExecutor(new LocalKanbanAiToolExecutor(localBoards, localTasks), workspaceId);
    }

    public Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.Arguments.ValueKind != JsonValueKind.Object ||
            !call.Arguments.TryGetProperty("workspaceId", out var workspace) ||
            workspace.ValueKind != JsonValueKind.Number ||
            !workspace.TryGetInt32(out var workspaceId) || workspaceId <= 0)
            return Task.FromResult(new AiToolResult(call.Name, false, "The local workspace is unavailable. Reopen this conversation."));
        return CaptureWorkspace(workspaceId).ExecuteAsync(call, cancellationToken);
    }

    private Task<AiToolResult> ExecuteCapturedAsync(AiToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(call.Name switch
            {
                "list_boards" => ListBoards(),
                "search_tasks" => SearchTasks(call.Arguments),
                "create_task" => CreateTask(call.Arguments),
                "move_task" => MoveTask(call.Arguments),
                "archive_task" => ArchiveTask(call.Arguments),
                "add_step" => AddStep(call.Arguments),
                "complete_step" => CompleteStep(call.Arguments),
                "post_task_activity_update" => PostTaskActivityUpdate(call.Arguments),
                "delete_task_activity_update" => DeleteTaskActivityUpdate(call.Arguments),
                _ => new AiToolResult(call.Name, false, $"Unknown tool '{call.Name}'.")
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new AiToolResult(call.Name, false, ex.Message));
        }
    }

    private AiToolResult ListBoards()
    {
        var boards = boardServices.GetBoards();
        return new AiToolResult("list_boards", true, KanbanTasker.Application.Ai.AiReadResultFormatter.Boards(boards), boards);
    }

    private AiToolResult SearchTasks(JsonElement args)
    {
        var query = args.TryGetProperty("query", out var queryElement) ? queryElement.GetString() ?? string.Empty : string.Empty;
        var tasks = taskServices.SearchTasks(new KanbanTasker.Shared.Models.TaskSearchOptions { Query = query });
        var content = KanbanTasker.Application.Ai.AiReadResultFormatter.Tasks(
            tasks, boardServices.GetBoards(), workspaceId: null);
        return new AiToolResult("search_tasks", true, content, tasks);
    }

    private AiToolResult CreateTask(JsonElement args)
    {
        var task = new KanbanTasker.Shared.Dto.TaskDto
        {
            BoardId = args.GetProperty("boardId").GetInt32(),
            Category = args.TryGetProperty("category", out var category) ? category.GetString() ?? "Open" : "Open",
            Title = args.TryGetProperty("title", out var title) ? title.GetString() ?? "New task" : "New task",
            Description = args.TryGetProperty("description", out var description) ? description.GetString() ?? string.Empty : string.Empty,
            ColorKey = "None",
            ReminderOffsetMinutes = -1
        };
        var result = taskServices.SaveTask(task);
        return new AiToolResult("create_task", result.Success, result.Success ? $"Created task '{result.Entity.Title}'." : result.ErrorMessage ?? "Create failed.", result.Entity);
    }

    private AiToolResult MoveTask(JsonElement args)
    {
        var result = taskServices.MoveTask(
            args.GetProperty("taskId").GetInt32(),
            new MoveTaskRequestDto
            {
                Category = args.TryGetProperty("category", out var category) ? category.GetString() ?? "Open" : "Open",
                BeforeTaskId = args.TryGetProperty("beforeTaskId", out var before) ? before.GetInt32() : null,
                AfterTaskId = args.TryGetProperty("afterTaskId", out var after) ? after.GetInt32() : null
            });
        return new AiToolResult("move_task", result.Success, result.Success ? "Task moved." : result.ErrorMessage ?? "Move failed.");
    }

    private AiToolResult ArchiveTask(JsonElement args)
    {
        var result = taskServices.ArchiveTask(args.GetProperty("taskId").GetInt32());
        return new AiToolResult("archive_task", result.Success, result.Success ? "Task archived." : result.ErrorMessage ?? "Archive failed.");
    }

    private AiToolResult AddStep(JsonElement args)
    {
        var result = taskServices.SaveStep(new KanbanTasker.Shared.Dto.TaskStepDto
        {
            TaskId = args.GetProperty("taskId").GetInt32(),
            Title = args.TryGetProperty("title", out var title) ? title.GetString() ?? "New step" : "New step"
        });
        return new AiToolResult("add_step", result.Success, result.Success ? "Step added." : result.ErrorMessage ?? "Step add failed.", result.Entity);
    }

    private AiToolResult CompleteStep(JsonElement args)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var stepId = args.GetProperty("stepId").GetInt32();
        var complete = args.TryGetProperty("isComplete", out var isComplete) && isComplete.GetBoolean();
        var result = taskServices.SetStepCompletion(taskId, stepId, complete);
        return new AiToolResult("complete_step", result.Success, result.Success ? "Step updated." : result.ErrorMessage ?? "Step update failed.", result.Entity);
    }

    private AiToolResult PostTaskActivityUpdate(JsonElement args)
    {
        var body = args.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() ?? string.Empty : string.Empty;
        var result = taskServices.AddActivity(new TaskActivityEntryDto
        {
            TaskId = args.GetProperty("taskId").GetInt32(),
            Body = body,
            AuthorDisplayName = "Kora (AI)"
        });

        return new AiToolResult(
            "post_task_activity_update",
            result.Success,
            result.Success ? "Activity update posted." : result.ErrorMessage ?? "Activity update failed.",
            result.Entity);
    }

    private AiToolResult DeleteTaskActivityUpdate(JsonElement args)
    {
        var taskId = args.GetProperty("taskId").GetInt32();
        var activityId = args.GetProperty("activityId").GetInt32();
        var existing = taskServices.GetActivity(taskId).FirstOrDefault(item => item.Id == activityId);
        if (existing is null)
        {
            return new AiToolResult("delete_task_activity_update", false, "Activity update not found.");
        }

        var result = taskServices.DeleteActivity(existing);
        return new AiToolResult(
            "delete_task_activity_update",
            result.Success,
            result.Success ? "Activity update deleted." : result.ErrorMessage ?? "Activity delete failed.");
    }

    private sealed class CapturedExecutor(LocalKanbanAiToolExecutor executor, int workspaceId) : IAiToolExecutor
    {
        public Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default) =>
            executor.ExecuteCapturedAsync(AiToolCallWorkspaceScope.Apply(call, workspaceId), cancellationToken);
    }
}
