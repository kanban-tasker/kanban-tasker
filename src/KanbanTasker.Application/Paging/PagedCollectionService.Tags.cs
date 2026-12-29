using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<TaskTagDto>> GetTagsAsync(int accountId, int workspaceId, string? query, PageRequest page,
        CancellationToken cancellationToken, int? anchorTagId = null, int? beforeTagId = null)
    {
        if (query?.Length > 500 || anchorTagId is <= 0 || beforeTagId is <= 0 ||
            (anchorTagId.HasValue && beforeTagId.HasValue)) throw InvalidTagQuery();
        var search = query?.Trim() ?? string.Empty;
        object binding = beforeTagId.HasValue ? new { Query = search, beforeTagId } :
            anchorTagId.HasValue ? new { Query = search, anchorTagId } : new { Query = search };
        var result = await ReadAsync(accountId, workspaceId, "tags", binding, page,
            read => repository.ReadTagsAsync(read, search, cancellationToken, anchorTagId, beforeTagId));
        return result with { IsAnchoredWindow = anchorTagId.HasValue || beforeTagId.HasValue };
    }

    public async Task<TagSelectionDto> GetTagSelectionAsync(int accountId, int workspaceId, TagSelectionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.Tags is null || request.Tags.Length > 2000) throw InvalidTagQuery();
        var names = request.Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        var result = await repository.ReadTagSelectionAsync(new(accountId, workspaceId, 100, null, null), names, cancellationToken);
        return new(result.Version, result.Items);
    }

    private static CollectionPageException InvalidTagQuery() =>
        new("paging_request_invalid", "Tag search and selection must be bounded; use one positive tag anchor at a time.");
}
