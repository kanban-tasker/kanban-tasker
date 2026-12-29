using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/boards")]
    public Task<IActionResult> AgendaBoards([FromQuery(Name = "")] AgendaBoardsQuery query, [FromQuery] PageRequest page,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            if (query.Policy == KanbanTasker.Shared.Enums.AgendaGroupPolicy.Personal &&
                new[] { "anchorTaskId", "beforeTaskId", "anchorGroupKey", "beforeGroupKey", "anchorItemId", "beforeItemId" }.Any(Request.Query.ContainsKey))
                throw new KanbanTasker.DataAccess.Repositories.Contracts.CollectionPageException("paging_request_invalid", "The Personal resource anchor type is invalid.");
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaBoardChoicesAsync(accountId, query, page, cancellationToken);
        });
}
