using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientTaskHistoryPageReader
{
    Task<PageDto<TaskNoteVersionDto>> ReadNoteHistoryPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorNoteVersionId = null,
        int? beforeNoteVersionId = null);
}
