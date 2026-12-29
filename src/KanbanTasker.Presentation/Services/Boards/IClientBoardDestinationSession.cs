using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientBoardDestinationSession
{
    Task<System.Collections.Generic.IReadOnlyList<TaskListDto>> ReadLegacyCopyListsAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<PageDto<TaskListSummaryDto>> ReadCopyListsAsync(int workspaceId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorListId = null, int? beforeListId = null);

    Task<PageDto<ConfiguredColumnDto>> ReadMoveColumnsAsync(int workspaceId, int boardId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null);

    Task<ConfiguredColumnSelectionDto> ReadEditorColumnSelectionAsync(int workspaceId, int boardId, string? name,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<ConfiguredColumnSelectionDto> ReadEditorColumnByIdAsync(int workspaceId, int boardId, int columnId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<TaskListItemDto> CopyTaskToListAsync(int workspaceId, int taskId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
