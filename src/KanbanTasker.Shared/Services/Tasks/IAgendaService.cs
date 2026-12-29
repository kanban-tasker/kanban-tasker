using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public interface IAgendaService
{
    Task<TodayAgendaDto> GetTodayAsync(AgendaQuery query, CancellationToken cancellationToken = default);
    Task<MyPlateAgendaDto> GetMyPlateAsync(AgendaQuery query, CancellationToken cancellationToken = default);
    Task<CalendarAgendaDto> GetCalendarAsync(AgendaQuery query, CancellationToken cancellationToken = default);
    Task<ScheduleAgendaDto> GetScheduleAsync(AgendaQuery query, CancellationToken cancellationToken = default);
}
