using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/schedule/projections/{projectionId:guid}/days/{date}/occurrences")]
    public Task<IActionResult> ScheduleDayPage(Guid projectionId, DateOnly date, [FromQuery] ScheduleDaysQuery query,
        [FromQuery] PageRequest page, [FromQuery] ScheduleOccurrenceSeekQuery occurrenceSeek, CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            RequireScheduleOccurrenceAnchorResource();
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await schedule.DayPageAsync(accountId, projectionId, query, date, page, cancellationToken, occurrenceSeek);
        });

    [HttpGet("/api/v{version:apiVersion}/agenda/schedule/projections/{projectionId:guid}/days")]
    public Task<IActionResult> ScheduleDays(Guid projectionId, [FromQuery] ScheduleDaysQuery query,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await schedule.DaysAsync(accountId, projectionId, query, cancellationToken);
        });
}
