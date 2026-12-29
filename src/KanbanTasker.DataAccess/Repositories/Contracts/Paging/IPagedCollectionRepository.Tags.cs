using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<CollectionPageResult<TaskTagDto>> ReadTagsAsync(CollectionPageRead read, string query, CancellationToken cancellationToken,
        int? anchorTagId = null, int? beforeTagId = null);

    Task<CollectionPageResult<SelectedTagDto>> ReadTagSelectionAsync(CollectionPageRead read, IReadOnlyList<string> names,
        CancellationToken cancellationToken);
}
