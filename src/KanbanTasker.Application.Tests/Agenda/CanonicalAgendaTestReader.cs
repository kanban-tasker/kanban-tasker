using System.Text.Json;
using KanbanTasker.Application.Agenda;
using KanbanTasker.Application.Paging;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Tests.Agenda;

// Preserve existing feature assertions through the real bounded services, not the retired aggregate implementation.
internal sealed class CanonicalAgendaTestReader(IDbContextFactory<KanbanDbContext> factory, int accountId)
{
    private readonly PagedCollectionService _pages = new(new EfPagedCollectionRepository(factory), new TestCursorCodec());

    public async Task<TodayAgendaDto> GetTodayAsync(AgendaQuery query)
    {
        var summary = await _pages.GetTodaySummaryAsync(accountId, query, default);
        return new()
        {
            DueToday = await TasksAsync("today-due", query),
            Overdue = await TasksAsync("today-overdue", query),
            Upcoming = summary.Upcoming.ToList(),
            HighPriority = summary.HighPriority.ToList(),
            ListItemsDueToday = summary.ListItemsDueToday.ToList()
        };
    }

    public async Task<MyPlateAgendaDto> GetMyPlateAsync(AgendaQuery query) => new()
    {
        Tasks = await TasksAsync("my-plate", query)
    };

    public async Task<ScheduleAgendaDto> GetScheduleAsync(AgendaQuery query)
    {
        var repository = new EfScheduleProjectionRepository(factory);
        var options = Options.Create(new ScheduleProjectionOptions());
        var service = new ScheduleProjectionService(repository, new TestCursorCodec(), options);
        var first = await service.ReadAsync(accountId, query, new() { PageSize = 2 }, null, default);
        var id = first.Preparation!.ProjectionId;
        await new ScheduleProjectionProcessor(repository, options).ProcessAsync(id, default);
        var occurrences = new List<ScheduleOccurrenceDto>();
        string? cursor = null;
        do
        {
            var result = await service.ReadAsync(accountId, query, new() { PageSize = 2, Cursor = cursor }, id, default);
            occurrences.AddRange(result.Page!.Items);
            cursor = result.Page.NextCursor;
        } while (cursor is not null);
        return new() { From = query.From!.Value, To = query.To!.Value, Occurrences = occurrences };
    }

    private async Task<List<AgendaTaskDto>> TasksAsync(string section, AgendaQuery query)
    {
        var tasks = new List<AgendaTaskDto>();
        string? cursor = null;
        do
        {
            var page = await _pages.GetAgendaTasksAsync(accountId, section, query, new PageRequest { PageSize = 2, Cursor = cursor }, default);
            tasks.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null);
        return tasks;
    }

    // Fixture-only codec: transport authentication/tamper coverage lives in the HTTP suites.
    private sealed class TestCursorCodec : IPageCursorCodec
    {
        public string Protect(PageCursorState state) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state));
        public PageCursorState Unprotect(string cursor) => JsonSerializer.Deserialize<PageCursorState>(Convert.FromBase64String(cursor))!;
    }
}
