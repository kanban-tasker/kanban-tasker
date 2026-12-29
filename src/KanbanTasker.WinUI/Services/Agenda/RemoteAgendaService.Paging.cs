using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Agenda;

public sealed partial class RemoteAgendaService
{
    public bool UsesCloudAgendaPaging => true;

    public async Task<PageDto<AgendaTaskDto>> ReadTasksPageAsync(string section, AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var selectedWorkspace = workspaceContext.CurrentWorkspaceId;
        void Verify()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (backendSession is null || account.AccountId is not int accountId)
                throw new OperationCanceledException("The cloud account changed.");
            backendSession.CommitAccountState(accountId, account.AuthenticationGeneration, () =>
            {
                if (workspaceContext.CurrentWorkspaceId != selectedWorkspace)
                    throw new OperationCanceledException("The agenda workspace changed.");
            });
        }

        Verify();
        var token = tokenProvider is null ? null : await tokenProvider.GetAccessTokenAsync(cancellationToken);
        Verify();
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in to load your agenda.");
        var scopedQuery = await WithCurrentWorkspaceAsync(query);
        Verify();
        var capability = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify();
        if (capability is null || capability.Version != 1)
            throw new InvalidOperationException("This backend does not support agenda paging.");
        // The legacy calendar endpoint filters UTC instants, including floating midnight dates.
        // Use the server's calendar-day membership before it counts, orders and pages the rows.
        var day = section == "calendar" && capability.Collections.Contains("calendar-days")
            ? SelectedCalendarDay(scopedQuery) : null;
        if (day is null && !capability.Collections.Contains("agenda-tasks"))
            throw new InvalidOperationException("This backend does not support agenda paging.");
        if (scopedQuery.AnchorTaskId is not null && !capability.Collections.Contains(
            day is null ? "agenda-task-anchors" : "calendar-day-anchors"))
            throw new InvalidOperationException("This backend does not support agenda scroll recovery. Start from the beginning.");
        if (scopedQuery.BeforeTaskId is not null && !capability.Collections.Contains(
            day is null ? "agenda-task-before-anchors" : "calendar-day-before-anchors"))
            throw new InvalidOperationException("This backend does not support backward agenda paging.");
        var result = day is null
            ? await apiClient.GetAgendaTasksPageAsync(section, scopedQuery, page, cancellationToken, token)
            : await apiClient.GetCalendarDayTasksPageAsync(day, day.FromDate!.Value, page, cancellationToken, token);
        Verify();
        return result;
    }

    private static CalendarDaysQuery? SelectedCalendarDay(AgendaQuery query)
    {
        if (string.IsNullOrWhiteSpace(query.TimeZoneId) || query.From is not { } from || query.To is not { } to ||
            from.TimeOfDay != TimeSpan.Zero || to.TimeOfDay != TimeSpan.Zero || (to.Date - from.Date).Days != 1 ||
            from.Year < 2 || to.Year > 9997 || query.BoardId is not null || query.ExcludeCompleted ||
            query.IncludeArchived || query.Order != default || query.TodayMode != default ||
            !string.IsNullOrEmpty(query.Query) || !string.IsNullOrEmpty(query.Priority) ||
            !string.IsNullOrEmpty(query.ColumnName) || !string.IsNullOrEmpty(query.Tag)) return null;

        return new CalendarDaysQuery
        {
            Scope = query.Scope, WorkspaceId = query.WorkspaceId, TimeZoneId = query.TimeZoneId,
            FromDate = DateOnly.FromDateTime(from.Date), ToDate = DateOnly.FromDateTime(to.Date),
            AnchorTaskId = query.AnchorTaskId, BeforeTaskId = query.BeforeTaskId, CollectionVersion = query.CollectionVersion
        };
    }

    public Task<TodaySummaryDto> ReadTodaySummaryAsync(AgendaQuery query, CancellationToken cancellationToken,
        ClientBillingAccountContext account) => ReadOwnedAgendaAsync(query, "agenda-summary", cancellationToken, account,
        (ownedQuery, token) => apiClient.GetTodaySummaryAsync(ownedQuery, cancellationToken, token));

    public Task<KanbanTasker.Api.Client.SchedulePageReadResult> ReadSchedulePageAsync(AgendaQuery query, PageRequest page,
        Guid? projectionId, CancellationToken cancellationToken, ClientBillingAccountContext account,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null) =>
        ReadOwnedAgendaAsync(query, "schedule", cancellationToken, account,
            (ownedQuery, token) => apiClient.GetSchedulePageAsync(ownedQuery, page, projectionId, cancellationToken, token, occurrenceSeek),
            "schedule-occurrence-ordinals",
            occurrenceSeek?.AnchorOccurrenceOrdinal is not null ? "schedule-occurrence-anchors"
                : occurrenceSeek?.BeforeOccurrenceOrdinal is not null ? "schedule-occurrence-before-anchors" : null);

    public Task<PageDto<AgendaBoardSummaryDto>> ReadBoardsPageAsync(AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ReadOwnedAgendaAsync(query, "agenda-boards", cancellationToken, account,
            (ownedQuery, token) => apiClient.GetAgendaBoardsPageAsync(ownedQuery, page, cancellationToken, token));

    private async Task<T> ReadOwnedAgendaAsync<T>(AgendaQuery query, string capabilityName, CancellationToken cancellationToken,
        ClientBillingAccountContext account, Func<AgendaQuery, string, Task<T>> read, params string?[] additionalCapabilities)
    {
        var selectedWorkspace = workspaceContext.CurrentWorkspaceId;
        void Verify()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (backendSession is null || account.AccountId is not int accountId)
                throw new OperationCanceledException("The cloud account changed.");
            backendSession.CommitAccountState(accountId, account.AuthenticationGeneration, () =>
            {
                if (workspaceContext.CurrentWorkspaceId != selectedWorkspace)
                    throw new OperationCanceledException("The agenda workspace changed.");
            });
        }
        Verify();
        var token = tokenProvider is null ? null : await tokenProvider.GetAccessTokenAsync(cancellationToken);
        Verify();
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in to load your agenda.");
        var scoped = await WithCurrentWorkspaceAsync(query);
        Verify();
        var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify();
        if (capabilities is null || capabilities.Version != 1 || !capabilities.Collections.Contains(capabilityName))
            throw new InvalidOperationException("This backend does not support the required agenda capability.");
        if (additionalCapabilities.Any(required => required is not null && !capabilities.Collections.Contains(required)))
            throw new InvalidOperationException("This backend does not support reversible calendar windows.");
        var result = await read(scoped, token);
        Verify();
        return result;
    }

    public Task<PageDto<AgendaBoardSummaryDto>> ReadBoardChoicesPageAsync(AgendaBoardsQuery query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        ReadOwnedAgendaAsync(new() { Scope = query.Scope, WorkspaceId = query.WorkspaceId, Query = query.Query },
            "agenda-standard-windows", cancellationToken, account, async (owned, token) =>
            {
                var result = await apiClient.GetAgendaBoardChoicesPageAsync(new()
                {
                    Scope = owned.Scope, WorkspaceId = owned.WorkspaceId, Query = owned.Query,
                    CollectionVersion = query.CollectionVersion,
                    AnchorBoardId = query.AnchorBoardId, BeforeBoardId = query.BeforeBoardId
                }, page, cancellationToken, token);
                return result;
            });
}
