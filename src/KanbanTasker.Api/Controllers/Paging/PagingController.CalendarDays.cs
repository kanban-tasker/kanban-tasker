using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/calendar/days")]
    public Task<IActionResult> CalendarDays([FromQuery(Name = "")] CalendarDaysQuery query, CancellationToken cancellationToken) =>
        ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetCalendarDaysAsync(accountId, query, cancellationToken);
        });

    [HttpGet("/api/v{version:apiVersion}/agenda/calendar/days/{date}/tasks")]
    public Task<IActionResult> CalendarDayTasks(DateOnly date, [FromQuery(Name = "")] CalendarDaysQuery query,
        [FromQuery] PageRequest page, CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetCalendarDayTasksAsync(accountId, query, date, page, cancellationToken);
        });
}
