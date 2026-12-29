using System.ComponentModel;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace KanbanTasker.Mcp.Tools;

[Authorize(Policy = McpToolPolicies.Read)]
public sealed class WorkspaceTools(IDelegatedWorkspaceQueries queries, IDelegatedExecutionContextAccessor contextAccessor)
{
    [McpServerTool(Name = "list_workspaces", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List only workspaces explicitly approved for this connection where you are currently an owner or member. Future or ungranted workspaces are never included.")]
    public async Task<WorkspacePageResult> ListWorkspacesAsync(CancellationToken cancellationToken,
        [Description("Number of workspaces, from 1 to 100.")] int pageSize = 25,
        [Description("Opaque cursor from the previous page, or null for the first page.")] string? cursor = null)
    {
        var page = await queries.ListAsync(contextAccessor.GetRequiredContext(), pageSize, cursor, cancellationToken);
        return new WorkspacePageResult(page.Items.Select(item => new WorkspaceResult(item.Id, item.Name)).ToArray(), page.NextCursor);
    }
}

