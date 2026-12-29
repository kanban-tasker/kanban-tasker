using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/today/list-items")]
    public Task<IActionResult> TodayHomeListItems([FromQuery(Name = "")] TodayHomeListQuery query, [FromQuery] PageRequest page,
        [FromQuery] int? anchorTaskId, [FromQuery] int? beforeTaskId,
        [FromQuery] DateTimeOffset? date, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            if (anchorTaskId is not null || beforeTaskId is not null || date is not null || from is not null || to is not null)
                throw new CollectionPageException("paging_request_invalid", "A Home list-item read cannot use task anchors or legacy date windows.");
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetTodayHomeListItemsAsync(accountId, query, page, cancellationToken);
        });
}
