using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    // An explicit complete-snapshot operation, not the incremental Scheduler UI transport.
    public async Task<ScheduleAgendaDto> GetScheduleAgendaAsync(AgendaQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (query.From is null || query.To is null || query.From >= query.To)
            throw new ArgumentException("A complete schedule requires an explicit date range.", nameof(query));

        Guid? projectionId = null;
        long? totalCount = null;
        HashSet<string> identities = new(StringComparer.Ordinal);
        var items = await ReadCompleteCollectionAsync(async page =>
        {
            var result = await GetSchedulePageAsync(query, page, projectionId, cancellationToken, accountAccessToken);
            if (result.Page is null)
                throw new InvalidOperationException("The schedule is not ready. Use incremental preparation and status reads.");
            var current = result.Page;
            if (current.Items is null || current.ProjectionId is not { } id || id == Guid.Empty || (projectionId is not null && projectionId != id)
                || current.Items.Any(item => string.IsNullOrWhiteSpace(item.Id) || !identities.Add(item.Id)))
                throw new InvalidDataException("The schedule collection identity is invalid or changed during loading.");
            if (page.Cursor is null) totalCount = current.TotalCount;
            projectionId = id;
            return current;
        }, cancellationToken);
        if (totalCount is null || totalCount < 0 || items.Count != totalCount)
            throw new InvalidDataException("The complete schedule count is inconsistent.");
        return new() { From = query.From.Value, To = query.To.Value, Occurrences = items };
    }
}
