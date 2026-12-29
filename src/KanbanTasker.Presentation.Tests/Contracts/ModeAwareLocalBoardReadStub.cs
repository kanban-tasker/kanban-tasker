using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

// The linked cloud decorator is exercised without EF; any local call is a test failure.
public sealed class LocalBoardReadService : IBoardReadService, IClientLocalBoardReadScopeFactory
{
    public IBoardReadService CaptureLocalWorkspace(int workspaceId) => throw new NotSupportedException();

    public Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) => throw new NotSupportedException();

    public Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TaskDto>> SearchTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
