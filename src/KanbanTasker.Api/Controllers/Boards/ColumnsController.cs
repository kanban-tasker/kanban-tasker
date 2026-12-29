using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class ColumnsController(
    IWorkspaceKanbanService kanbanService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/boards/{boardId:int}/columns")]
    public async Task<ActionResult<ColumnDto>> Save(int boardId, ColumnDto column, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            column.BoardId = boardId;
            return Ok(await kanbanService.SaveColumnAsync(column, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns")]
    public async Task<ActionResult<ColumnDto>> SaveForWorkspace(int workspaceId, int boardId, ColumnDto column, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            column.BoardId = boardId;
            return Ok(await kanbanService.SaveColumnAsync(workspaceId, column, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/boards/{boardId:int}/columns/reorder")]
    public async Task<IActionResult> Reorder(int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ReorderColumnsAsync(boardId, orderedColumnIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/reorder")]
    public async Task<IActionResult> ReorderForWorkspace(int workspaceId, int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.ReorderColumnsAsync(workspaceId, boardId, orderedColumnIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPatch("{columnId:int}")]
    public async Task<ActionResult<ColumnDto>> Update(int columnId, ColumnDto column, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            column.Id = columnId;
            return Ok(await kanbanService.SaveColumnAsync(column, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/{columnId:int}")]
    public async Task<ActionResult<ColumnDto>> UpdateForWorkspace(int workspaceId, int boardId, int columnId, ColumnDto column, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            column.Id = columnId;
            column.BoardId = boardId;
            return Ok(await kanbanService.SaveColumnAsync(workspaceId, column, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/boards/{boardId:int}/columns/{columnId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int boardId, int columnId, [FromQuery] bool deleteTasks, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteColumnAsync(boardId, columnId, deleteTasks, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/columns/{columnId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteForWorkspace(int workspaceId, int boardId, int columnId, [FromQuery] bool deleteTasks, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteColumnAsync(workspaceId, boardId, columnId, deleteTasks, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (KanbanOperationException ex)
        {
            return KanbanProblem(ex);
        }
    }
}
