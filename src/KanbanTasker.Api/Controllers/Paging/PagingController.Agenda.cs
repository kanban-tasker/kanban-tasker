using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/today/summary")]
    public Task<IActionResult> TodaySummary([FromQuery(Name = "")] AgendaQuery query, CancellationToken cancellationToken,
        [FromQuery] bool includeHomeBootstrap = false, [FromQuery] bool includeTaskBootstrap = false) => ExecuteAsync(async () =>
    {
        var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
        return await collections.GetTodaySummaryAsync(accountId, query, cancellationToken, includeHomeBootstrap, includeTaskBootstrap);
    });

    [HttpGet("/api/v{version:apiVersion}/agenda/{section}/tasks")]
    public Task<IActionResult> AgendaTasks(string section, [FromQuery(Name = "")] AgendaQuery query, [FromQuery] PageRequest page,
        [FromQuery] int? anchorItemId, [FromQuery] int? beforeItemId,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            if (anchorItemId is not null || beforeItemId is not null)
                throw new KanbanTasker.DataAccess.Repositories.Contracts.CollectionPageException("paging_request_invalid", "A task read cannot use list-item anchors.");
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaTasksAsync(accountId, section, query, page, cancellationToken);
        });
}
