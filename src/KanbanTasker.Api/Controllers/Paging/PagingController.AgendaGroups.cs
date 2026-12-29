using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/my-plate/view")]
    public Task<IActionResult> AgendaGroupsView([FromQuery(Name = "")] AgendaGroupsQuery query,
        CancellationToken cancellationToken, [FromQuery] int pageSize = 8, [FromQuery] string? cursor = null) => ExecuteAsync(async () =>
        {
            ValidatePersonalGroupTransport(query);
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaGroupsViewAsync(accountId, query, new PageRequest { PageSize = pageSize, Cursor = cursor }, cancellationToken);
        });

    [HttpGet("/api/v{version:apiVersion}/agenda/my-plate/summary")]
    public Task<IActionResult> AgendaGroupsSummary([FromQuery(Name = "")] AgendaGroupsQuery query,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            ValidatePersonalGroupTransport(query);
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaGroupsSummaryAsync(accountId, query, cancellationToken);
        });

    [HttpGet("/api/v{version:apiVersion}/agenda/my-plate/groups")]
    public Task<IActionResult> AgendaGroups([FromQuery(Name = "")] AgendaGroupsQuery query, [FromQuery] PageRequest page,
        CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            ValidatePersonalGroupTransport(query);
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaGroupsAsync(accountId, query, page, cancellationToken);
        });

    [HttpGet("/api/v{version:apiVersion}/agenda/my-plate/group-tasks")]
    public Task<IActionResult> AgendaGroupTasks([FromQuery(Name = "")] AgendaGroupsQuery query,
        [FromQuery] string groupKey, [FromQuery] PageRequest page, CancellationToken cancellationToken) => ExecuteAsync(async () =>
        {
            ValidatePersonalGroupTransport(query);
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetAgendaGroupTasksAsync(accountId, query, groupKey, page, cancellationToken);
        });

    private void ValidatePersonalGroupTransport(AgendaGroupsQuery query)
    {
        if (query.Policy == KanbanTasker.Shared.Enums.AgendaGroupPolicy.Personal &&
            new[] { "anchorBoardId", "beforeBoardId", "anchorItemId", "beforeItemId" }.Any(Request.Query.ContainsKey))
            throw new KanbanTasker.DataAccess.Repositories.Contracts.CollectionPageException("paging_request_invalid", "The Personal resource anchor type is invalid.");
    }
}
