using System.ComponentModel;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace KanbanTasker.Mcp.Tools;

[Authorize(Policy = McpToolPolicies.Read)]
public sealed class TaskReadTools(IDelegatedTaskQueries queries, IDelegatedExecutionContextAccessor contextAccessor,
    IMcpAppLinks links)
{
    [McpServerTool(Name = "get_task", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read one active task and its current revision in an explicitly granted workspace. Recurring tasks are readable but cannot be changed by this integration.")]
    public async Task<TaskResult> GetTaskAsync(
        [Description("The explicitly selected workspace identifier.")] int workspaceId,
        [Description("The task identifier within that workspace.")] int taskId,
        CancellationToken cancellationToken)
    {
        var task = await queries.GetAsync(contextAccessor.GetRequiredContext(), workspaceId, taskId, cancellationToken);

        return Map(task, workspaceId, includeDescription: true);
    }

    [McpServerTool(Name = "search_tasks", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search active task titles within one explicitly granted workspace using literal case-insensitive text. Results omit descriptions; get_task returns details. An empty query lists active tasks in identifier order.")]
    public async Task<TaskPageResult> SearchTasksAsync(
        [Description("The explicitly selected workspace identifier.")] int workspaceId,
        CancellationToken cancellationToken,
        [Description("Literal title text, at most 200 characters. Empty lists active tasks.")] string query = "",
        [Description("Number of tasks, from 1 to 100.")] int pageSize = 25,
        [Description("Opaque cursor from the same search, or null for the first page.")] string? cursor = null)
    {
        var page = await queries.SearchAsync(contextAccessor.GetRequiredContext(), workspaceId, query,
            pageSize, cursor, cancellationToken);

        return new TaskPageResult(page.Items.Select(task => Map(task, workspaceId, includeDescription: false)).ToArray(), page.NextCursor);
    }

    private TaskResult Map(DelegatedTask task, int workspaceId, bool includeDescription)
    {
        return new TaskResult(task.Id, workspaceId, task.BoardId, task.Title,
            includeDescription ? task.Description : null, task.Column, task.StartAt, task.DueAt,
            task.EndAt, task.FinishedAt, task.ReminderOffsetMinutes, task.IsRecurring, task.Version,
            links.Task(workspaceId, task.Id));
    }
}
