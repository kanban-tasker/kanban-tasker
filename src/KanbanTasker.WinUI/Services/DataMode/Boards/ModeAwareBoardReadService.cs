using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class ModeAwareBoardReadService(
    LocalBoardReadService local,
    RemoteBoardReadService cloud,
    IWorkspaceDataModeService dataMode) : IBoardReadService, IClientBoardPageReader, IClientBoardTaskSession, IClientTaskHistoryPageReader, IClientBoardDestinationSession, IClientLocalBoardReadScopeFactory
{
    public IBoardReadService CaptureLocalWorkspace(int workspaceId) => !dataMode.IsCloudMode
        ? local.CaptureLocalWorkspace(workspaceId)
        : throw new System.OperationCanceledException("The workspace mode changed.");

    private IBoardReadService Current => dataMode.IsCloudMode ? cloud : local;

    public async Task<PageDto<BoardSummaryDto>> ReadBoardsPageAsync(int workspaceId, PageRequest page,
        DiscoveryPageFilters filters, CancellationToken cancellationToken, ClientBillingAccountContext account,
        int? anchorBoardId = null, int? beforeBoardId = null)
    {
        RequireCloud();
        var result = await cloud.ReadBoardsPageAsync(workspaceId, page, filters, cancellationToken, account, anchorBoardId, beforeBoardId);
        RequireCloud();
        return result;
    }

    public async Task<BoardMetadataDto> ReadBoardMetadataAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadBoardMetadataAsync(workspaceId, boardId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    private void RequireCloud()
    {
        if (!dataMode.IsCloudMode) throw new System.OperationCanceledException("The workspace mode changed.");
    }

    public async Task<PageDto<TaskActivityEntryDto>> ReadActivityPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorActivityId = null,
        int? beforeActivityId = null)
    {
        RequireCloud();
        var result = await cloud.ReadActivityPageAsync(workspaceId, taskId, page, cancellationToken, account, anchorActivityId, beforeActivityId);
        RequireCloud();
        return result;
    }

    public Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        ForMode(mode).GetBoardsAsync(cancellationToken, account, mode);

    private IBoardReadService ForMode(WorkspaceDataMode? mode)
    {
        var current = dataMode.CurrentMode;
        if (mode.HasValue && mode != current) throw new System.OperationCanceledException("The workspace mode changed.");
        return (mode ?? current) == WorkspaceDataMode.Cloud ? cloud : local;
    }

    public Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default) =>
        Current.GetColumnsAsync(boardId, cancellationToken);

    public Task<IReadOnlyList<TaskDto>> SearchTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default) =>
        Current.SearchTasksAsync(options, cancellationToken);

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        Current.GetTagsAsync(cancellationToken);
}
