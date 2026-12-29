using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public Task<AiWorkspaceContextDto> GetAiWorkspaceContextAsync(int accountId, int workspaceId,
        AiWorkspaceContextQuery query, CancellationToken cancellationToken)
    {
        if (accountId <= 0 || workspaceId <= 0 || query.BoardId is <= 0 || query.Profile is not ("web-v1" or "android-v1" or "winui-v1" or "ios-v1"))
            throw new CollectionPageException("paging_request_invalid", "The workspace context profile or scope is invalid.");

        var normalized = new AiWorkspaceContextQuery
        {
            Profile = query.Profile,
            BoardId = query.BoardId,
            TimeZoneId = NormalizeTimeZone(query.TimeZoneId, query.Profile == "web-v1")
        };
        return repository.ReadAiWorkspaceContextAsync(accountId, workspaceId, normalized, cancellationToken);
    }
}
