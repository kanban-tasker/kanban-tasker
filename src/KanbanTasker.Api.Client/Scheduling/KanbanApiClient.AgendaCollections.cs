using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    // Explicit complete-snapshot workflows, never the incremental agenda UI transport.
    public async Task<TodayAgendaDto> GetTodayAgendaAsync(AgendaQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (query.TodayMode != KanbanTasker.Shared.Enums.AgendaTodayMode.Legacy || query.Date is null || query.AnchorTaskId is not null || query.BeforeTaskId is not null)
            throw new ArgumentException("A complete Today read requires a stable date and no window anchor.", nameof(query));
        var summary = await GetTodaySummaryAsync(query, cancellationToken, accountAccessToken);
        if (string.IsNullOrWhiteSpace(summary.CollectionVersion) || summary.DueTodayCount < 0 || summary.OverdueCount < 0
            || summary.Upcoming is null || summary.HighPriority is null || summary.ListItemsDueToday is null
            || summary.Upcoming.Count > 8 || summary.HighPriority.Count > 8 || summary.ListItemsDueToday.Count > 8)
            throw new InvalidDataException("The Today summary is invalid.");
        var due = await ReadCompleteAgendaTasksAsync("today-due", query, cancellationToken, accountAccessToken,
            summary.CollectionVersion, summary.DueTodayCount);
        var overdue = await ReadCompleteAgendaTasksAsync("today-overdue", query, cancellationToken, accountAccessToken,
            summary.CollectionVersion, summary.OverdueCount);
        return new() { DueToday = due, Overdue = overdue, Upcoming = summary.Upcoming,
            HighPriority = summary.HighPriority, ListItemsDueToday = summary.ListItemsDueToday };
    }

    public async Task<CalendarAgendaDto> GetCalendarAgendaAsync(AgendaQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (query.From is null || query.To is null || query.From >= query.To || query.To - query.From > TimeSpan.FromDays(366))
            throw new ArgumentException("A complete Calendar read requires an explicit range of at most 366 days.", nameof(query));
        return new() { Tasks = await ReadCompleteAgendaTasksAsync("calendar", query, cancellationToken, accountAccessToken) };
    }

    public async Task<MyPlateAgendaDto> GetMyPlateAgendaAsync(AgendaQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var tasks = await ReadCompleteAgendaTasksAsync("my-plate", query, cancellationToken, accountAccessToken);
        // Board choices are independent of task filters and include active boards without matching tasks.
        var boardQuery = new AgendaQuery { Scope = query.Scope, WorkspaceId = query.WorkspaceId };
        var choices = await ReadCompleteAgendaCollectionAsync(
            page => GetAgendaBoardsPageAsync(boardQuery, page, cancellationToken, accountAccessToken),
            item => item.WorkspaceId > 0 ? item.Id : 0, cancellationToken);
        List<BoardDto> boards = [];
        foreach (var choice in choices)
        {
            var full = await GetBoardMetadataAsync(choice.WorkspaceId, choice.Id, cancellationToken, accountAccessToken);
            if (full.Id != choice.Id || full.WorkspaceId != choice.WorkspaceId || full.Name != choice.Name
                || full.CreatedAt != choice.CreatedAt || full.ArchivedAt != choice.ArchivedAt || full.Notes is null)
                throw new InvalidDataException("The agenda board metadata changed during the read.");
            boards.Add(new() { Id = full.Id, WorkspaceId = full.WorkspaceId, Name = full.Name, Notes = full.Notes,
                CreatedAt = full.CreatedAt, ArchivedAt = full.ArchivedAt });
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new() { Tasks = tasks, Boards = boards };
    }

    private Task<IReadOnlyList<AgendaTaskDto>> ReadCompleteAgendaTasksAsync(string section, AgendaQuery query,
        CancellationToken cancellationToken, string? accountAccessToken, string? expectedVersion = null, long? expectedCount = null)
    {
        if (query.AnchorTaskId is not null || query.BeforeTaskId is not null)
            throw new ArgumentException("A complete agenda cannot start from an anchored suffix.", nameof(query));
        return ReadCompleteAgendaCollectionAsync(
            page => GetAgendaTasksPageAsync(section, query, page, cancellationToken, accountAccessToken),
            item => item.BoardId > 0 && item.WorkspaceId > 0 ? item.Id : 0, cancellationToken, expectedVersion, expectedCount);
    }

    private static async Task<IReadOnlyList<T>> ReadCompleteAgendaCollectionAsync<T>(Func<PageRequest, Task<PageDto<T>>> read,
        Func<T, int> identity, CancellationToken cancellationToken, string? expectedVersion = null, long? expectedCount = null)
    {
        HashSet<int> identities = [];
        long? totalCount = null;
        var items = await ReadCompleteCollectionAsync(async request =>
        {
            var page = await read(request);
            if (page.Items is null || (expectedVersion is not null && page.CollectionVersion != expectedVersion)
                || page.Items.Any(item => identity(item) <= 0 || !identities.Add(identity(item))))
                throw new InvalidDataException("The agenda collection identity is invalid or changed during loading.");
            if (request.Cursor is null) totalCount = page.TotalCount;
            if (page.TotalCount is not null && page.TotalCount != totalCount)
                throw new InvalidDataException("The agenda collection count changed during loading.");
            return page;
        }, cancellationToken);
        if (totalCount is null || totalCount < 0 || items.Count != totalCount || (expectedCount is not null && totalCount != expectedCount))
            throw new InvalidDataException("The complete agenda count is inconsistent.");
        return items;
    }
}
