using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<PageDto<ScheduleFacetDto>> GetScheduleFacetsPageAsync(Guid projectionId, string kind, PageRequest page,
        string? query = null, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (projectionId == Guid.Empty || kind is not ("boards" or "columns" or "tags" or "priorities"))
            throw new ArgumentException("The calendar facet scope is invalid.");
        var suffix = BuildQuery(new Dictionary<string, object?> { ["query"] = query, ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor });
        return await GetJsonAsync<PageDto<ScheduleFacetDto>>($"api/v1/agenda/schedule/projections/{projectionId:D}/facets/{kind}{suffix}",
            cancellationToken, accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The calendar facet response is empty.");
    }
}
