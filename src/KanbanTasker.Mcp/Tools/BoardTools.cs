using System.ComponentModel;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Authorization;
using KanbanTasker.Mcp.Contracts;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace KanbanTasker.Mcp.Tools;

[Authorize(Policy = McpToolPolicies.Read)]
public sealed class BoardTools(
    IDelegatedBoardQueries queries,
    IDelegatedExecutionContextAccessor contextAccessor)
{
    [McpServerTool(Name = "list_boards", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List a bounded page of active boards in one explicitly granted workspace. Use the returned cursor for the next page.")]
    public async Task<BoardPageResult> ListBoardsAsync(
        [Description("The explicitly selected workspace identifier.")] int workspaceId,
        CancellationToken cancellationToken,
        [Description("Number of boards, from 1 to 100.")] int pageSize = 25,
        [Description("Opaque cursor from the previous page, or null for the first page.")] string? cursor = null)
    {
        var result = await queries.ListAsync(
            contextAccessor.GetRequiredContext(),
            workspaceId,
            new PageRequest { PageSize = pageSize, Cursor = cursor },
            cancellationToken);

        return new BoardPageResult(result.Items.Select(board => new BoardResult(
            board.Id, workspaceId, board.Name, board.CreatedAt)).ToArray(), result.NextCursor);
    }

    [McpServerTool(Name = "get_board", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Read board identity and a bounded page of existing column names in one explicitly granted workspace. Use an exact returned name for create_task or move_task. This never creates columns or returns every task.")]
    public async Task<BoardDetailResult> GetBoardAsync(
        [Description("The explicitly selected workspace identifier.")] int workspaceId,
        [Description("The board identifier within that workspace.")] int boardId,
        CancellationToken cancellationToken,
        [Description("Number of columns, from 1 to 100.")] int pageSize = 25,
        [Description("Opaque cursor from this board's previous column page, or null for the first page.")] string? cursor = null)
    {
        var detail = await queries.GetAsync(
            contextAccessor.GetRequiredContext(), workspaceId, boardId,
            new PageRequest { PageSize = pageSize, Cursor = cursor }, cancellationToken);
        var board = detail.Board;

        return new BoardDetailResult(board.Id, workspaceId, board.Name, board.CreatedAt,
            detail.Columns.Select(column => new BoardColumnResult(column.Id, column.Name, column.Position)).ToArray(),
            detail.NextCursor);
    }
}
