using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Shared.Services;

public interface IBoardReadService
{
    Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);
    Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskDto>> SearchTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default);
}
