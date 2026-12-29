using KanbanTasker.WinUI.Services.Agenda;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareAgendaService(
    LocalAgendaService local,
    RemoteAgendaService cloud,
    IWorkspaceDataModeService dataMode) : IAgendaService, IClientAgendaPageReader, IClientLocalAgendaScopeFactory
{
    public IAgendaService CaptureLocalScope() => !dataMode.IsCloudMode ? local.CaptureScope()
        : throw new OperationCanceledException("The local agenda owner changed.");

    public bool UsesCloudAgendaPaging => dataMode.IsCloudMode;

    public Task<PageDto<AgendaTaskDto>> ReadTasksPageAsync(string section, AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        dataMode.IsCloudMode ? cloud.ReadTasksPageAsync(section, query, page, cancellationToken, account)
            : throw new OperationCanceledException("The workspace mode changed.");

    private IAgendaService Current => dataMode.IsCloudMode ? cloud : local;

    public Task<KanbanTasker.Api.Client.SchedulePageReadResult> ReadSchedulePageAsync(AgendaQuery query, PageRequest page,
        Guid? projectionId, CancellationToken cancellationToken, ClientBillingAccountContext account,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null) => dataMode.IsCloudMode
        ? cloud.ReadSchedulePageAsync(query, page, projectionId, cancellationToken, account, occurrenceSeek)
        : throw new OperationCanceledException("The workspace mode changed.");

    public Task<TodaySummaryDto> ReadTodaySummaryAsync(AgendaQuery query, CancellationToken cancellationToken,
        ClientBillingAccountContext account) => dataMode.IsCloudMode
        ? cloud.ReadTodaySummaryAsync(query, cancellationToken, account)
        : throw new OperationCanceledException("The workspace mode changed.");

    public Task<PageDto<AgendaBoardSummaryDto>> ReadBoardsPageAsync(AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account) => dataMode.IsCloudMode
        ? cloud.ReadBoardsPageAsync(query, page, cancellationToken, account)
        : throw new OperationCanceledException("The workspace mode changed.");

    public Task<PageDto<AgendaBoardSummaryDto>> ReadBoardChoicesPageAsync(AgendaBoardsQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account) => dataMode.IsCloudMode
        ? cloud.ReadBoardChoicesPageAsync(query, page, cancellationToken, account)
        : throw new OperationCanceledException("The workspace mode changed.");

    public Task<TodayAgendaDto> GetTodayAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        Current.GetTodayAsync(query, cancellationToken);

    public Task<MyPlateAgendaDto> GetMyPlateAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        Current.GetMyPlateAsync(query, cancellationToken);

    public Task<CalendarAgendaDto> GetCalendarAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        Current.GetCalendarAsync(query, cancellationToken);

    public Task<ScheduleAgendaDto> GetScheduleAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        Current.GetScheduleAsync(query, cancellationToken);
}
