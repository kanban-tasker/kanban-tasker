using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    public async Task<AdminReadPageDto<AdminTagCatalogStateDto>> TagCatalogAsync(
        AdminTagCatalogFilter filter, CancellationToken ct)
    {
        if (filter.PageSize is < 1 or > 100) throw new ArgumentException("Invalid tag catalog page size.");
        var position = ReadTagCatalogPosition(filter.Cursor);
        await using var db = await factory.CreateDbContextAsync(ct);
        db.Database.SetCommandTimeout(10);
        var query = db.TagCatalogStates.AsNoTracking();
        if (filter.WorkspaceId is { } workspaceId) query = query.Where(row => row.WorkspaceId == workspaceId);
        if (filter.Status is { } status) query = query.Where(row => row.Status == status);
        if (filter.AttentionOnly) query = query.Where(row => row.Status == "attention" || row.FailureCount > 0);
        var total = await query.CountAsync(ct);
        if (position is not null)
            query = query.Where(row => row.LastProcessedAt < position.LastProcessedAt
                || row.LastProcessedAt == position.LastProcessedAt && row.WorkspaceId < position.WorkspaceId);

        // UnixEpoch represents "not processed" in persistence. Keep that ordering key, but expose null.
        var rows = await query.OrderByDescending(row => row.LastProcessedAt).ThenByDescending(row => row.WorkspaceId)
            .Take(filter.PageSize + 1).ToListAsync(ct);
        var items = rows.Take(filter.PageSize).Select(MapTagCatalog).ToArray();
        var last = rows.Take(filter.PageSize).LastOrDefault();
        var next = rows.Count > filter.PageSize && last is not null
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new TagCatalogPosition(last.LastProcessedAt, last.WorkspaceId)))) : null;
        return new(items, next, total);
    }

    private static AdminTagCatalogStateDto MapTagCatalog(TagCatalogStateEntity row) => new(
        row.WorkspaceId, row.Status is "pending" or "ready" or "attention" ? row.Status : "unknown",
        row.TaskCursor, row.ItemCursor, row.TasksComplete, row.ItemsComplete, row.WorkflowVersion,
        row.InvalidationVersion, row.FailureCount, SafeTagCatalogFailure(row.FailureCode),
        OptionalTagCatalogTime(row.NextAttemptAt), OptionalTagCatalogTime(row.LastProcessedAt));

    private static DateTimeOffset? OptionalTagCatalogTime(DateTime value) => value <= DateTime.UnixEpoch
        ? null : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string? SafeTagCatalogFailure(string value) => value switch
    {
        "" => null,
        "tag_catalog_processing_failed" or "tag_catalog_source_exceeds_bound" or "tag_catalog_name_exceeds_storage" => value,
        _ => "tag_catalog_unknown_failure"
    };

    private static TagCatalogPosition? ReadTagCatalogPosition(string? cursor)
    {
        if (cursor is null) return null;
        try
        {
            if (cursor.Length > 512) throw new FormatException();
            var position = JsonSerializer.Deserialize<TagCatalogPosition>(Convert.FromBase64String(cursor));
            if (position is null || position.WorkspaceId <= 0 || position.LastProcessedAt < DateTime.UnixEpoch)
                throw new FormatException();
            return position;
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new ArgumentException("Invalid tag catalog cursor.");
        }
    }

    private sealed record TagCatalogPosition(DateTime LastProcessedAt, int WorkspaceId);
}
