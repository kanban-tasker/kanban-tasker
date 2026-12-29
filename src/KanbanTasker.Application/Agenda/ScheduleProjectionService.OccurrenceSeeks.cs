using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Agenda;

public sealed partial class ScheduleProjectionService
{
    private static ScheduleOccurrenceSeekQuery NormalizeOccurrenceSeek(ScheduleOccurrenceSeekQuery? query, Guid? projectionId)
    {
        query ??= new();
        RequireOccurrenceSeekShape(query);
        var hasOrdinal = query.AnchorOccurrenceOrdinal.HasValue || query.BeforeOccurrenceOrdinal.HasValue;
        if (hasOrdinal && (!projectionId.HasValue || projectionId == Guid.Empty))
            throw Invalid("Occurrence seeks require one positive projection ordinal and its explicit projection scope.");
        return new()
        {
            AnchorOccurrenceOrdinal = query.AnchorOccurrenceOrdinal,
            BeforeOccurrenceOrdinal = query.BeforeOccurrenceOrdinal,
            CollectionVersion = query.CollectionVersion
        };
    }

    private static void RequireOccurrenceSeekShape(ScheduleOccurrenceSeekQuery query)
    {
        if (query.AnchorOccurrenceOrdinal is <= 0 || query.BeforeOccurrenceOrdinal is <= 0 || query.CollectionVersion?.Length > 2048)
            throw Invalid("The occurrence ordinal or source revision is invalid.");
        if (query.AnchorOccurrenceOrdinal.HasValue && query.BeforeOccurrenceOrdinal.HasValue)
            throw Invalid("Choose one occurrence seek direction.");
    }

    private static string OccurrenceSeekBinding(string legacyBinding, ScheduleOccurrenceSeekQuery seek) =>
        seek.AnchorOccurrenceOrdinal is null && seek.BeforeOccurrenceOrdinal is null && seek.CollectionVersion is null
            ? legacyBinding
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new { legacyBinding, seek, occurrenceSeekVersion = 1 }))));

    private static void RequireOccurrenceVersion(string version, ScheduleOccurrenceSeekQuery seek)
    {
        if (seek.CollectionVersion is not null && seek.CollectionVersion != version)
            throw new CollectionPageException("paging_collection_changed", "Calendar results changed. Refresh this view.");
    }
}
