using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class ColumnsController
{
    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/write")]
    [RequestSizeLimit(65536)]
    public Task<ActionResult<ColumnMutationResultDto>> WriteOwned(int workspaceId, int boardId,
        ColumnWriteRequestDto request, CancellationToken cancellationToken) => ExecuteColumnMutationAsync(workspaceId,
        () => kanbanService.WriteColumnAsync(workspaceId, boardId, request, cancellationToken), cancellationToken);

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/{columnId:int}/position")]
    [RequestSizeLimit(65536)]
    public Task<ActionResult<ColumnMutationResultDto>> PositionOwned(int workspaceId, int boardId, int columnId,
        ColumnPositionRequestDto request, CancellationToken cancellationToken) => ExecuteColumnMutationAsync(workspaceId,
        () => kanbanService.MoveColumnAsync(workspaceId, boardId, columnId, request, cancellationToken), cancellationToken);

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/{columnId:int}/remove")]
    [RequestSizeLimit(65536)]
    public Task<ActionResult<ColumnMutationResultDto>> RemoveOwned(int workspaceId, int boardId, int columnId,
        ColumnDeleteRequestDto request, CancellationToken cancellationToken) => ExecuteColumnMutationAsync(workspaceId,
        () => kanbanService.RemoveColumnAsync(workspaceId, boardId, columnId, request, cancellationToken), cancellationToken);

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/positions")]
    [RequestSizeLimit(65536)]
    public Task<ActionResult<ColumnMutationResultDto>> PositionsOwned(int workspaceId, int boardId,
        ColumnOrderRequestDto request, CancellationToken cancellationToken) => ExecuteColumnMutationAsync(workspaceId,
        () => kanbanService.ReorderColumnsIncrementalAsync(workspaceId, boardId, request, cancellationToken), cancellationToken);

    private async Task<ActionResult<ColumnMutationResultDto>> ExecuteColumnMutationAsync(int workspaceId,
        Func<Task<ColumnMutationResultDto>> mutation, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await mutation());
        }
        catch (BillingFeatureDeniedException ex) { return PaymentRequired(ex); }
        catch (KanbanOperationException ex) { return KanbanProblem(ex); }
        catch (CollectionPageException ex)
        {
            var status = ex.Code switch
            {
                "paging_collection_changed" => StatusCodes.Status409Conflict,
                "paging_unavailable" => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status400BadRequest
            };
            return StatusCode(status, new { code = ex.Code, error = ex.Message });
        }
    }
}
