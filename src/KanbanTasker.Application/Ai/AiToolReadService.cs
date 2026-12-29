using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Ai;

/// <summary>Read tools return one bounded page, never a complete workspace snapshot.</summary>
public sealed class AiToolReadService(PagedCollectionService collections, IWorkspaceProvisioningService workspaces)
{
    public async Task<PageDto<BoardSummaryDto>> ListBoardsAsync(int? workspaceId, string? query,
        CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(workspaceId, cancellationToken);
        return await collections.GetBoardsAsync(session.UserProfileId, session.WorkspaceId,
            new PageRequest { PageSize = 10 }, true, cancellationToken,
            new DiscoveryPageFilters { Query = query ?? string.Empty, Archive = "all" });
    }

    public async Task<AiTaskReadPage> SearchTasksAsync(int? workspaceId, string query,
        CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(workspaceId, cancellationToken);
        var page = await collections.GetTasksAsync(session.UserProfileId, session.WorkspaceId,
            new PageRequest { PageSize = 5 },
            new TaskSearchOptions { Query = query, IncludeArchived = true, Archive = "all" }, cancellationToken);
        var boards = new List<BoardDto>();
        foreach (var boardId in page.Items.Select(task => task.BoardId).Distinct())
        {
            var board = await collections.GetBoardMetadataAsync(session.UserProfileId, session.WorkspaceId,
                boardId, cancellationToken);
            boards.Add(new BoardDto { Id = board.Id, WorkspaceId = board.WorkspaceId, Name = board.Name });
        }
        return new(page, boards, session.WorkspaceId);
    }

    private Task<WorkspaceSession> GetSessionAsync(int? workspaceId, CancellationToken cancellationToken) =>
        workspaceId is { } id
            ? workspaces.GetWorkspaceAsync(id, cancellationToken)
            : workspaces.GetDefaultWorkspaceAsync(cancellationToken);
}

public sealed record AiTaskReadPage(PageDto<TaskSummaryDto> Page, IReadOnlyList<BoardDto> Boards, int WorkspaceId);
