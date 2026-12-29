using KanbanTasker.Shared.Services;
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.Agenda;

public sealed partial class RemoteAgendaService(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext,
    ICloudSessionReconciliationService cloudSessionReconciliationService,
    IBackendSessionService? backendSession = null,
    IApiAccessTokenProvider? tokenProvider = null) : IAgendaService, IClientAgendaPageReader
{
    private const string CloudUnavailableMessage = "Kanban Tasker could not reach the cloud service. Check your connection and try again.";
    private const string CloudTimeoutMessage = "Kanban Tasker cloud did not respond in time. Check your connection and try again.";

    public Task<TodayAgendaDto> GetTodayAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        ExecuteCloudAgendaAsync(async () =>
            await apiClient.GetTodayAgendaAsync(await WithCurrentWorkspaceAsync(query), cancellationToken));

    public Task<MyPlateAgendaDto> GetMyPlateAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        ExecuteCloudAgendaAsync(async () =>
            await apiClient.GetMyPlateAgendaAsync(await WithCurrentWorkspaceAsync(query), cancellationToken));

    public Task<CalendarAgendaDto> GetCalendarAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        ExecuteCloudAgendaAsync(async () =>
            await apiClient.GetCalendarAgendaAsync(await WithCurrentWorkspaceAsync(query), cancellationToken));

    public Task<ScheduleAgendaDto> GetScheduleAsync(AgendaQuery query, CancellationToken cancellationToken = default) =>
        ExecuteCloudAgendaAsync(async () =>
            await apiClient.GetScheduleAgendaAsync(await WithCurrentWorkspaceAsync(query), cancellationToken));

    private async Task<AgendaQuery> WithCurrentWorkspaceAsync(AgendaQuery query, bool normalizeDatesToUtc = false)
    {
        if (query.Scope == AgendaScope.Current
            && query.WorkspaceId is null
            && workspaceContext.CurrentWorkspaceId is null)
        {
            var state = await cloudSessionReconciliationService.ReconcileAsync(force: true);
            ThrowIfWorkspaceIsUnavailable(state);
            if (workspaceContext.CurrentWorkspaceId is null)
            {
                throw new CloudWorkspaceAccessRequiredException(
                    "Create or select a cloud workspace before loading this view.");
            }
        }

        return new AgendaQuery
        {
            Scope = query.Scope,
            WorkspaceId = query.Scope == AgendaScope.Current && query.WorkspaceId is null
                ? workspaceContext.CurrentWorkspaceId
                : query.WorkspaceId,
            BoardId = query.BoardId,
            AnchorTaskId = query.AnchorTaskId,
            BeforeTaskId = query.BeforeTaskId,
            Date = NormalizeDate(query.Date, normalizeDatesToUtc),
            From = NormalizeDate(query.From, normalizeDatesToUtc),
            To = NormalizeDate(query.To, normalizeDatesToUtc),
            Query = query.Query,
            Priority = query.Priority,
            ColumnName = query.ColumnName,
            Tag = query.Tag,
            DisplayMode = query.DisplayMode,
            IncludeArchived = query.IncludeArchived,
            ExcludeCompleted = query.ExcludeCompleted,
            Order = query.Order,
            TodayMode = query.TodayMode,
            AsOf = query.AsOf,
            TimeZoneId = query.TimeZoneId,
            CollectionVersion = query.CollectionVersion
        };
    }

    private static void ThrowIfWorkspaceIsUnavailable(WorkspaceCatalogState state)
    {
        switch (state)
        {
            case WorkspaceCatalogState.Available:
                return;
            case WorkspaceCatalogState.SignInRequired:
                throw new CloudWorkspaceSignInRequiredException("Sign in to use your cloud workspace.");
            case WorkspaceCatalogState.AccessRequired:
                throw new CloudWorkspaceAccessRequiredException(
                    "Cloud workspace access is required. Refresh access from Settings and try again.");
            case WorkspaceCatalogState.EnvironmentAccessDenied:
                throw new CloudEnvironmentAccessDeniedException();
            default:
                throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage);
        }
    }

    private static DateTimeOffset? NormalizeDate(DateTimeOffset? value, bool normalizeDatesToUtc) =>
        normalizeDatesToUtc ? value?.ToUniversalTime() : value;

    private static async Task<T> ExecuteCloudAgendaAsync<T>(Func<Task<T>> load)
    {
        try
        {
            return await load();
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudWorkspaceSignInRequiredException(
                "Sign in to use your cloud workspace.",
                ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
    }
}
