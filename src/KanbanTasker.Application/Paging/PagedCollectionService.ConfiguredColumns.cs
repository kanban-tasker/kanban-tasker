using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<ConfiguredColumnDto>> GetConfiguredColumnsAsync(int accountId, int workspaceId, int boardId,
        string? query, PageRequest page, CancellationToken cancellationToken, int? anchorColumnId = null,
        int? beforeColumnId = null)
    {
        RequireResourceId(boardId);
        RequireColumnQuery(query);
        if (anchorColumnId.HasValue) RequireResourceId(anchorColumnId.Value);
        if (beforeColumnId.HasValue) RequireResourceId(beforeColumnId.Value);
        if (anchorColumnId.HasValue && beforeColumnId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one configured column seek direction.");
        var search = query?.Trim() ?? string.Empty;
        object binding = beforeColumnId.HasValue
            ? new { BoardId = boardId, Query = search, BeforeColumnId = beforeColumnId }
            : anchorColumnId.HasValue
                ? new { BoardId = boardId, Query = search, AnchorColumnId = anchorColumnId }
                : new { BoardId = boardId, Query = search };
        var result = await ReadAsync(accountId, workspaceId, "configured-columns", binding, page,
            read => repository.ReadConfiguredColumnsAsync(read, boardId, search, cancellationToken, anchorColumnId, beforeColumnId));
        return result with { IsAnchoredWindow = anchorColumnId.HasValue || beforeColumnId.HasValue };
    }

    public async Task<ConfiguredColumnSelectionDto> GetConfiguredColumnSelectionAsync(int accountId, int workspaceId,
        int boardId, string? name, CancellationToken cancellationToken, int? columnId = null)
    {
        RequireResourceId(boardId);
        RequireColumnQuery(name);
        if (columnId is <= 0 || columnId is not null && name is not null)
            throw new CollectionPageException("paging_request_invalid", "Choose either a positive column ID or a column name.");
        var result = await ReadAsync(accountId, workspaceId, "configured-column-selection", new { BoardId = boardId, Name = name, ColumnId = columnId },
            new PageRequest { PageSize = 1 }, read => repository.ReadConfiguredColumnSelectionAsync(read, boardId, name, cancellationToken, columnId));
        return result.Items.Single() with { CollectionVersion = result.CollectionVersion };
    }

    private static void RequireColumnQuery(string? value)
    {
        if (value?.Length > 500)
            throw new CollectionPageException("paging_request_invalid", "Column search must not exceed 500 characters.");
    }
}
