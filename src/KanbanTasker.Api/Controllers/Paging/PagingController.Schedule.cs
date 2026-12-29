using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/agenda/schedule")]
    public async Task<IActionResult> Schedule([FromQuery(Name = "")] AgendaQuery query, [FromQuery] PageRequest page,
        [FromQuery] Guid? projectionId, [FromQuery] ScheduleOccurrenceSeekQuery occurrenceSeek, CancellationToken cancellationToken)
    {
        try
        {
            RequireScheduleOccurrenceAnchorResource();
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            var result = await schedule.ReadAsync(accountId, query, page, projectionId, cancellationToken, occurrenceSeek);
            if (result.Page is not null) return Ok(result.Page);
            if (result.Preparation!.Status == "failed")
                return UnprocessableEntity(result.Preparation);
            Response.Headers.RetryAfter = "2";
            return Accepted(result.Preparation.StatusUrl, result.Preparation);
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (CollectionPageException exception)
        {
            return PagingProblem(exception);
        }
    }

    private void RequireScheduleOccurrenceAnchorResource()
    {
        string[] otherAnchors = ["anchorTaskId", "beforeTaskId", "anchorItemId", "beforeItemId", "anchorBoardId", "beforeBoardId", "anchorGroupKey", "beforeGroupKey"];
        if (otherAnchors.Any(Request.Query.ContainsKey))
            throw new CollectionPageException("paging_request_invalid", "Calendar occurrence reads require projection occurrence ordinals.");
    }

    [HttpGet("/api/v{version:apiVersion}/agenda/schedule/projections/{projectionId:guid}")]
    public Task<IActionResult> ScheduleStatus(Guid projectionId, CancellationToken cancellationToken) =>
        ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await schedule.StatusAsync(accountId, projectionId, cancellationToken)
                ?? throw new CollectionPageException("paging_resource_not_found", "Calendar preparation was not found.");
        });
}
