using KanbanTasker.DataAccess.Services;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class LocalBoardReadService(
    EfBoardServices boardServices,
    EfTaskServices taskServices,
    EfTagServices tagServices,
    IWorkspaceContext workspaceContext) : IBoardReadService, IClientLocalBoardReadScopeFactory
{
    public IBoardReadService CaptureLocalWorkspace(int workspaceId)
    {
        if (workspaceId <= 0) throw new System.OperationCanceledException("Select a local workspace before loading boards.");
        return new LocalBoardReadService(boardServices, taskServices, tagServices, new CapturedWorkspace(workspaceId));
    }

    private sealed class CapturedWorkspace(int workspaceId) : IWorkspaceContext
    {
        public int? CurrentWorkspaceId => workspaceId;
    }

    private int WorkspaceId => workspaceContext.CurrentWorkspaceId is int id && id > 0 ? id
        : throw new System.OperationCanceledException("Select a local workspace before loading boards.");

    public Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        var local = boardServices.ForWorkspace(WorkspaceId);
        return Task.Run<IReadOnlyList<BoardDto>>(local.GetBoards, cancellationToken);
    }

    public Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default)
    {
        var local = boardServices.ForWorkspace(WorkspaceId);
        return Task.Run<IReadOnlyList<ColumnDto>>(() => local.GetColumns(boardId), cancellationToken);
    }

    public Task<IReadOnlyList<TaskDto>> SearchTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default)
    {
        var local = taskServices.ForWorkspace(WorkspaceId);
        return Task.Run<IReadOnlyList<TaskDto>>(() => local.SearchTasks(options), cancellationToken);
    }

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        var local = tagServices.ForWorkspace(WorkspaceId);
        return Task.Run<IReadOnlyList<TaskTagDto>>(() => local.GetTags().ToList(), cancellationToken);
    }
}
