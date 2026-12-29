using System.ComponentModel;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace KanbanTasker.Mcp.Tools;

[Authorize(Policy = McpToolPolicies.Recovery)]
public sealed class OperationStatusTools(DelegatedOperationRecovery recovery, IDelegatedExecutionContextAccessor contextAccessor,
    IMcpAppLinks links)
{
    [McpServerTool(Name = "get_operation_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Recover one operation's minimal outcome using its original key and write scope. Unknown or expired is not proof that nothing happened: reconcile the task state, never automatically retry with a new key. Returned version belongs to the original operation; reread before another edit.")]
    public async Task<OperationStatusResult> GetOperationStatusAsync(
        [Description("The original operation's explicitly granted workspace.")] int workspaceId,
        [Description("Original tool: create_task, update_task, complete_task or move_task.")] string operation,
        [Description("The original operation key.")] string operationKey,
        CancellationToken cancellationToken)
    {
        var result = await recovery.ReadAsync(contextAccessor.GetRequiredContext(), workspaceId, operation, operationKey, cancellationToken);

        return new OperationStatusResult(result.Status, result.TaskId, result.Version,
            result.TaskId is { } taskId ? links.Task(workspaceId, taskId) : null);
    }
}
