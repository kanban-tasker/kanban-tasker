using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/schedule/projections/{projectionId:guid}/facets/{kind}")]
    public Task<IActionResult> ScheduleFacets(Guid projectionId, string kind, [FromQuery] string? query,
        [FromQuery] PageRequest page, CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await schedule.FacetsAsync(accountId, projectionId, kind, query, page, cancellationToken);
        });
}
