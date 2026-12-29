using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<TodaySummaryDto> GetTodaySummaryAsync(AgendaQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<TodaySummaryDto>($"api/v1/agenda/today/summary{BuildAgendaQuery(query)}", cancellationToken,
            accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The dashboard summary response is empty.");

    public Task<PageDto<AgendaTaskDto>> GetAgendaTasksPageAsync(string section, AgendaQuery query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        if (section is not ("today-due" or "today-overdue" or "my-plate" or "calendar" or "today-attention" or "today-upcoming" or "today-high"))
            throw new ArgumentException("The agenda section is invalid.", nameof(section));
        if (section is "today-attention" or "today-upcoming" or "today-high" && query.TodayMode != KanbanTasker.Shared.Enums.AgendaTodayMode.Home)
            throw new ArgumentException("This section requires Home mode.", nameof(query));
        var paging = BuildQuery(new Dictionary<string, object?>
        {
            ["pageSize"] = page.PageSize, ["cursor"] = page.Cursor, ["anchorTaskId"] = query.AnchorTaskId,
            ["beforeTaskId"] = query.BeforeTaskId,
            ["order"] = query.Order switch
            {
                KanbanTasker.Shared.Enums.AgendaTaskOrder.Widget => "widget",
                KanbanTasker.Shared.Enums.AgendaTaskOrder.DuePriority => "duePriority",
                _ => null
            }
        });
        return ReadAgendaPageAsync($"api/v1/agenda/{section}/tasks{BuildAgendaQuery(query)}&{paging.TrimStart('?')}", cancellationToken, accountAccessToken);
    }

    private async Task<PageDto<AgendaTaskDto>> ReadAgendaPageAsync(string path, CancellationToken cancellationToken, string? accountAccessToken) =>
        TagDisplayHydration.Apply(await GetJsonAsync<PageDto<AgendaTaskDto>>(path, cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The agenda page response is empty."));
}
