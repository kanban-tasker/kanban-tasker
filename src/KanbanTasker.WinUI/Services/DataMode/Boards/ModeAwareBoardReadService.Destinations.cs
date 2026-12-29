using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class ModeAwareBoardReadService
{
    public async Task<System.Collections.Generic.IReadOnlyList<TaskListDto>> ReadLegacyCopyListsAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        var result = await cloud.ReadLegacyCopyListsAsync(workspaceId, account, cancellationToken);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<TaskListSummaryDto>> ReadCopyListsAsync(int workspaceId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorListId = null, int? beforeListId = null)
    {
        RequireCloud();
        var result = await cloud.ReadCopyListsAsync(workspaceId, query, page, account, cancellationToken, anchorListId, beforeListId);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<ConfiguredColumnDto>> ReadMoveColumnsAsync(int workspaceId, int boardId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null)
    {
        RequireCloud();
        var result = await cloud.ReadMoveColumnsAsync(workspaceId, boardId, query, page, account, cancellationToken, anchorColumnId, beforeColumnId);
        RequireCloud();
        return result;
    }

    public async Task<ConfiguredColumnSelectionDto> ReadEditorColumnSelectionAsync(int workspaceId, int boardId, string? name,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        var result = await cloud.ReadEditorColumnSelectionAsync(workspaceId, boardId, name, account, cancellationToken);
        RequireCloud();
        return result;
    }

    public async Task<ConfiguredColumnSelectionDto> ReadEditorColumnByIdAsync(int workspaceId, int boardId, int columnId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        var result = await cloud.ReadEditorColumnByIdAsync(workspaceId, boardId, columnId, account, cancellationToken);
        RequireCloud();
        return result;
    }

    public async Task<TaskListItemDto> CopyTaskToListAsync(int workspaceId, int taskId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        RequireCloud();
        var result = await cloud.CopyTaskToListAsync(workspaceId, taskId, listId, account, cancellationToken);
        RequireCloud();
        return result;
    }
}
