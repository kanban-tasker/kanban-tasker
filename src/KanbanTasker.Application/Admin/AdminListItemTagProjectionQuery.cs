using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public static class AdminListItemTagProjectionQuery
{
    public static AdminListItemTagProjectionFilter Normalize(AdminListItemTagProjectionFilter filter)
    {
        if (filter.PageSize is < 1 or > 100 || filter.ListId is <= 0 || filter.Cursor is { Length: > 2048 }
            || filter.Status is { Length: > 32 } || filter.Status?.Any(char.IsControl) == true)
            throw new ArgumentException("Invalid list item tag projection pagination or filter.");

        var status = string.IsNullOrWhiteSpace(filter.Status) ? null : filter.Status.Trim().ToLowerInvariant();
        if (status is not (null or "pending" or "ready" or "attention"))
            throw new ArgumentException("Invalid list item tag projection status.");

        return new AdminListItemTagProjectionFilter
        {
            Cursor = filter.Cursor,
            PageSize = filter.PageSize,
            ListId = filter.ListId,
            Status = status,
            AttentionOnly = filter.AttentionOnly
        };
    }
}
