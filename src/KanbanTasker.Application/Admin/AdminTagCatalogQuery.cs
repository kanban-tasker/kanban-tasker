using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public static class AdminTagCatalogQuery
{
    public static AdminTagCatalogFilter Normalize(AdminTagCatalogFilter filter)
    {
        if (filter.PageSize is < 1 or > 100 || filter.WorkspaceId is <= 0 || filter.Cursor is { Length: > 2048 }
            || filter.Status is { Length: > 32 } || filter.Status?.Any(char.IsControl) == true)
            throw new ArgumentException("Invalid tag catalog pagination or filter.");

        var status = string.IsNullOrWhiteSpace(filter.Status) ? null : filter.Status.Trim().ToLowerInvariant();
        if (status is not (null or "pending" or "ready" or "attention"))
            throw new ArgumentException("Invalid tag catalog status.");

        return new AdminTagCatalogFilter
        {
            Cursor = filter.Cursor,
            PageSize = filter.PageSize,
            WorkspaceId = filter.WorkspaceId,
            Status = status,
            AttentionOnly = filter.AttentionOnly
        };
    }
}
