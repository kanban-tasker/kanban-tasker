using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class BoardsController(
    IWorkspaceKanbanService kanbanService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpGet("{boardId:int}")]
    public async Task<ActionResult<BoardDto>> Get(int boardId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var board = await kanbanService.GetBoardAsync(boardId, cancellationToken);
            return board == null ? NotFound() : Ok(board);
        }
        catch (WorkspaceException)
        {
            return NotFound();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}")]
    public async Task<ActionResult<BoardDto>> GetForWorkspace(int workspaceId, int boardId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var board = await kanbanService.GetBoardAsync(workspaceId, boardId, cancellationToken);
            return board == null ? NotFound() : Ok(board);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    public async Task<ActionResult<BoardDto>> Save(BoardDto board, CancellationToken cancellationToken)
    {
        BoardDto saved;
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            saved = await kanbanService.SaveBoardAsync(board, cancellationToken);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (BoardValidationException ex)
        {
            return InvalidBoard(ex);
        }

        return CreatedAtAction(nameof(Get), new { boardId = saved.Id, version = "1" }, saved);
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards")]
    public async Task<ActionResult<BoardDto>> SaveForWorkspace(int workspaceId, BoardDto board, CancellationToken cancellationToken)
    {
        BoardDto saved;
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            board.WorkspaceId = workspaceId;
            saved = await kanbanService.SaveBoardAsync(workspaceId, board, cancellationToken);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (BoardValidationException ex)
        {
            return InvalidBoard(ex);
        }
        catch (WorkspaceException)
        {
            return NotFound();
        }

        return CreatedAtAction(nameof(GetForWorkspace), new { workspaceId, boardId = saved.Id, version = "1" }, saved);
    }

    [HttpPatch("{boardId:int}")]
    public async Task<ActionResult<BoardDto>> Update(int boardId, BoardDto board, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            board.Id = boardId;
            return Ok(await kanbanService.SaveBoardAsync(board, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (BoardValidationException ex)
        {
            return InvalidBoard(ex);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}")]
    public async Task<ActionResult<BoardDto>> UpdateForWorkspace(int workspaceId, int boardId, BoardDto board, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            board.Id = boardId;
            board.WorkspaceId = workspaceId;
            return Ok(await kanbanService.SaveBoardAsync(workspaceId, board, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (BoardValidationException ex)
        {
            return InvalidBoard(ex);
        }
        catch (WorkspaceException)
        {
            return NotFound();
        }
    }

    [HttpDelete("{boardId:int}")]
    public async Task<IActionResult> Delete(int boardId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteBoardAsync(boardId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}")]
    public async Task<IActionResult> DeleteForWorkspace(int workspaceId, int boardId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await kanbanService.DeleteBoardAsync(workspaceId, boardId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceException)
        {
            return NotFound();
        }
    }

    private BadRequestObjectResult InvalidBoard(BoardValidationException exception)
    {
        var details = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Board could not be saved.",
            Detail = exception.Message
        };
        details.Extensions["code"] = exception.Code;
        details.Extensions["traceId"] = SafeTelemetry.TraceId(HttpContext);
        return BadRequest(details);
    }
}
