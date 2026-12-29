using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientAgendaPageReader
{
    bool UsesCloudAgendaPaging { get; }

    Task<PageDto<AgendaTaskDto>> ReadTasksPageAsync(string section, AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<TodaySummaryDto> ReadTodaySummaryAsync(AgendaQuery query, CancellationToken cancellationToken,
        ClientBillingAccountContext account);

    Task<PageDto<AgendaBoardSummaryDto>> ReadBoardsPageAsync(AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<PageDto<AgendaBoardSummaryDto>> ReadBoardChoicesPageAsync(AgendaBoardsQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<KanbanTasker.Api.Client.SchedulePageReadResult> ReadSchedulePageAsync(AgendaQuery query, PageRequest page,
        Guid? projectionId, CancellationToken cancellationToken, ClientBillingAccountContext account,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null);
}
