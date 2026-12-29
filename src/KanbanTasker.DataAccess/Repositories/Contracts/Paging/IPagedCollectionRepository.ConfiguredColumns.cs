using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<CollectionPageResult<ConfiguredColumnDto>> ReadConfiguredColumnsAsync(CollectionPageRead read,
        int boardId, string query, CancellationToken cancellationToken, int? anchorColumnId = null,
        int? beforeColumnId = null);

    Task<CollectionPageResult<ConfiguredColumnSelectionDto>> ReadConfiguredColumnSelectionAsync(CollectionPageRead read,
        int boardId, string? name, CancellationToken cancellationToken, int? columnId = null);
}
