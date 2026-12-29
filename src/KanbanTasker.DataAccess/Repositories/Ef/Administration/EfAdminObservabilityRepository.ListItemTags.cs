using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    public async Task<AdminReadPageDto<AdminListItemTagProjectionStateDto>> ListItemTagProjectionAsync(
        AdminListItemTagProjectionFilter filter, CancellationToken ct)
    {
        if (filter.PageSize is < 1 or > 100) throw new ArgumentException("Invalid list item tag projection page size.");
        var position = ReadListItemTagProjectionPosition(filter.Cursor);
        await using var db = await factory.CreateDbContextAsync(ct);
        db.Database.SetCommandTimeout(10);
        var query = db.ListItemTagProjectionStates.AsNoTracking();
        if (filter.ListId is { } listId) query = query.Where(row => row.ListId == listId);
        if (filter.Status is { } status) query = query.Where(row => row.Status == status);
        if (filter.AttentionOnly) query = query.Where(row => row.Status == "attention" || row.FailureCount > 0);
        var total = await query.CountAsync(ct);
        if (position is not null)
            query = query.Where(row => row.LastProcessedAt < position.LastProcessedAt
                || row.LastProcessedAt == position.LastProcessedAt && row.ListId < position.ListId);

        // UnixEpoch represents "not processed" in persistence. Keep that ordering key, but expose null.
        var rows = await query.OrderByDescending(row => row.LastProcessedAt).ThenByDescending(row => row.ListId)
            .Take(filter.PageSize + 1).ToListAsync(ct);
        var items = rows.Take(filter.PageSize).Select(MapListItemTagProjection).ToArray();
        var last = rows.Take(filter.PageSize).LastOrDefault();
        var next = rows.Count > filter.PageSize && last is not null
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new ListItemTagProjectionPosition(last.LastProcessedAt, last.ListId)))) : null;
        return new(items, next, total);
    }

    private static AdminListItemTagProjectionStateDto MapListItemTagProjection(ListItemTagProjectionStateEntity row) => new(
        row.ListId, row.Status is "pending" or "ready" or "attention" ? row.Status : "unknown",
        row.ItemCursor, row.CompletedVersion, row.WorkflowVersion,
        row.InvalidationVersion, row.FailureCount, SafeListItemTagProjectionFailure(row.FailureCode),
        OptionalListItemTagProjectionTime(row.NextAttemptAt), OptionalListItemTagProjectionTime(row.LastProcessedAt));

    private static DateTimeOffset? OptionalListItemTagProjectionTime(DateTime value) => value <= DateTime.UnixEpoch
        ? null : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string? SafeListItemTagProjectionFailure(string value) => value switch
    {
        "" => null,
        "list_item_tags_processing_failed" or "list_item_tags_source_exceeds_bound" or "list_item_tags_retry_age_exceeded" => value,
        _ => "list_item_tags_unknown_failure"
    };

    private static ListItemTagProjectionPosition? ReadListItemTagProjectionPosition(string? cursor)
    {
        if (cursor is null) return null;
        try
        {
            if (cursor.Length > 512) throw new FormatException();
            var position = JsonSerializer.Deserialize<ListItemTagProjectionPosition>(Convert.FromBase64String(cursor));
            if (position is null || position.ListId <= 0 || position.LastProcessedAt < DateTime.UnixEpoch)
                throw new FormatException();
            return position;
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new ArgumentException("Invalid list item tag projection cursor.");
        }
    }

    private sealed record ListItemTagProjectionPosition(DateTime LastProcessedAt, int ListId);
}
