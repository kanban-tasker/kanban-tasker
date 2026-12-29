using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<CollectionPageResult<AgendaBoardSummaryDto>> ReadAgendaBoardsAsync(
        CollectionPageRead read, AgendaBoardsQuery query, CancellationToken cancellationToken);
}
