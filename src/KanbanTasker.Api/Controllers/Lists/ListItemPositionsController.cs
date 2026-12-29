using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class ListItemPositionsController(
    ListItemPositionService positions,
    IWorkspaceProvisioningService workspaces,
    IBillingFeatureGate billing) : ApiControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}/position")]
    public async Task<IActionResult> Move(int workspaceId, int listId, int itemId, MoveListItemRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var session = await EnsureWorkspaceAccessAsync(workspaceId, workspaces, billing, cancellationToken);
            return Ok(await positions.MoveAsync(session.UserProfileId, workspaceId, listId, itemId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (WorkspaceException)
        {
            return NotFound(new { code = "paging_resource_not_found", error = "The list item was not found." });
        }
        catch (CollectionPageException exception)
        {
            var status = exception.Code switch
            {
                "paging_collection_changed" => StatusCodes.Status409Conflict,
                "paging_resource_not_found" => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest
            };
            return StatusCode(status, new { code = exception.Code, error = exception.Message });
        }
    }
}
