using System.ComponentModel;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace KanbanTasker.Mcp.Tools;

public sealed class TaskWriteTools(DelegatedTaskWrites writes, IDelegatedExecutionContextAccessor contextAccessor,
    IMcpAppLinks links)
{
    [Authorize(Policy = McpToolPolicies.CreateTask)]
    [McpServerTool(Name = "create_task", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Create a non-recurring task in an existing board and column. Reuse the same operationKey and input after an uncertain response; never invent a new key to retry the same operation.")]
    public async Task<TaskWriteResult> CreateTaskAsync(CreateTaskRequest request, CancellationToken cancellationToken)
    {
        var result = await writes.SaveAsync(contextAccessor.GetRequiredContext(), request.WorkspaceId,
            new CreateDelegatedTask(request.OperationKey, request.BoardId, request.Column, request.Title,
                request.Description, request.StartAt, request.DueAt, request.EndAt, request.ReminderOffsetMinutes), cancellationToken);

        return Map(result, request.WorkspaceId);
    }

    [Authorize(Policy = McpToolPolicies.UpdateTask)]
    [McpServerTool(Name = "update_task", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Edit only supplied fields on a non-recurring task. Omitted fields stay unchanged. Supply the latest expectedVersion from get_task and reuse operationKey for retries. A conflict requires rereading and a newly considered change.")]
    public async Task<TaskWriteResult> UpdateTaskAsync(UpdateTaskRequest request, CancellationToken cancellationToken)
    {
        var changes = request.Changes ?? throw new DelegatedRequestException();
        var result = await writes.SaveAsync(contextAccessor.GetRequiredContext(), request.WorkspaceId,
            new UpdateDelegatedTask(request.OperationKey, request.TaskId, request.ExpectedVersion,
                new DelegatedTaskChanges(
                    new(changes.HasTitle, changes.Title),
                    new(changes.HasDescription, changes.Description),
                    new(changes.HasStartAt, changes.StartAt),
                    new(changes.HasDueAt, changes.DueAt),
                    new(changes.HasEndAt, changes.EndAt),
                    new(changes.HasReminderOffsetMinutes, changes.ReminderOffsetMinutes))), cancellationToken);

        return Map(result, request.WorkspaceId);
    }

    [Authorize(Policy = McpToolPolicies.UpdateTask)]
    [McpServerTool(Name = "complete_task", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Mark a non-recurring task completed without moving it or changing its checklist. Requires expectedVersion from get_task and a stable operationKey for retries.")]
    public async Task<TaskWriteResult> CompleteTaskAsync(CompleteTaskRequest request, CancellationToken cancellationToken)
    {
        var result = await writes.SaveAsync(contextAccessor.GetRequiredContext(), request.WorkspaceId,
            new CompleteDelegatedTask(request.OperationKey, request.TaskId, request.ExpectedVersion), cancellationToken);

        return Map(result, request.WorkspaceId);
    }

    [Authorize(Policy = McpToolPolicies.MoveTask)]
    [McpServerTool(Name = "move_task", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Move a non-recurring task to an existing board/column in the same granted workspace. Supply its current expectedVersion and a stable operationKey. Optional beforeTaskId/afterTaskId must be current destination neighbors; omit both to append. This does not complete the task.")]
    public async Task<TaskWriteResult> MoveTaskAsync(MoveTaskRequest request, CancellationToken cancellationToken)
    {
        var result = await writes.SaveAsync(contextAccessor.GetRequiredContext(), request.WorkspaceId,
            new MoveDelegatedTask(request.OperationKey, request.TaskId, request.ExpectedVersion,
                request.BoardId, request.Column, request.BeforeTaskId, request.AfterTaskId), cancellationToken);

        return Map(result, request.WorkspaceId);
    }

    private TaskWriteResult Map(DelegatedTaskWriteResult result, int workspaceId)
    {
        return new(result.TaskId, result.Version, result.Replayed, links.Task(workspaceId, result.TaskId));
    }
}
