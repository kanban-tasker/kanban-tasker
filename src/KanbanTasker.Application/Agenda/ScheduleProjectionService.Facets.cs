using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Agenda;

public sealed partial class ScheduleProjectionService
{
    public async Task<PageDto<ScheduleFacetDto>> FacetsAsync(int accountId, Guid projectionId, string kind, string? query,
        PageRequest page, CancellationToken cancellationToken)
    {
        query = query?.Trim() ?? string.Empty;
        if (accountId <= 0 || projectionId == Guid.Empty || kind is not ("boards" or "columns" or "tags" or "priorities") ||
            query.Length > 500 || page.PageSize is < 1 or > 100 || page.Cursor?.Length > 4096)
            throw Invalid("The calendar facet request is invalid.");
        var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { accountId, projectionId, kind, query, page.PageSize, collection = "schedule-facets", version = 1 }))));
        PagePosition? after = null;
        if (!string.IsNullOrEmpty(page.Cursor))
        {
            var cursor = cursors.Unprotect(page.Cursor);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cursor.Binding), Encoding.UTF8.GetBytes(binding)) ||
                cursor.Version != projectionId.ToString("N"))
                throw new CollectionPageException("paging_cursor_invalid", "The facet cursor does not match this request.");
            after = cursor.Position;
        }
        var result = await repository.ReadFacetsAsync(accountId, projectionId, kind, query, page.PageSize, after, cancellationToken);
        var next = result.Next is null ? null : cursors.Protect(new(binding, projectionId.ToString("N"), result.Next));
        return new(result.Items, next, result.Version, result.TotalCount);
    }
}
