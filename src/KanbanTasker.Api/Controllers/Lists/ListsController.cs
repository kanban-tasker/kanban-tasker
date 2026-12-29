using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Lists;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed class ListsController(
    IWorkspaceListService listService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : ApiControllerBase
{
    [HttpGet("{listId:int}")]
    public async Task<ActionResult<TaskListDto>> Get(int listId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var list = await listService.GetListAsync(listId, cancellationToken);
            return list == null ? NotFound() : Ok(list);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}")]
    public async Task<ActionResult<TaskListDto>> GetForWorkspace(int workspaceId, int listId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var list = await listService.GetListAsync(workspaceId, listId, cancellationToken);
            return list == null ? NotFound() : Ok(list);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost]
    public async Task<ActionResult<TaskListDto>> Save(TaskListDto list, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var saved = await listService.SaveListAsync(list, cancellationToken);
            return CreatedAtAction(nameof(Get), new { listId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ToListProblem(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists")]
    public async Task<ActionResult<TaskListDto>> SaveForWorkspace(int workspaceId, TaskListDto list, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            list.WorkspaceId = workspaceId;
            var saved = await listService.SaveListAsync(workspaceId, list, cancellationToken);
            return CreatedAtAction(nameof(GetForWorkspace), new { workspaceId, listId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ToListProblem(ex);
        }
    }

    [HttpPatch("{listId:int}")]
    public async Task<ActionResult<TaskListDto>> Update(int listId, TaskListDto list, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            list.Id = listId;
            return Ok(await listService.SaveListAsync(list, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ToListProblem(ex);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}")]
    public async Task<ActionResult<TaskListDto>> UpdateForWorkspace(int workspaceId, int listId, TaskListDto list, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            list.Id = listId;
            list.WorkspaceId = workspaceId;
            return Ok(await listService.SaveListAsync(workspaceId, list, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ToListProblem(ex);
        }
    }

    [HttpDelete("{listId:int}")]
    public async Task<IActionResult> Delete(int listId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ArchiveListAsync(listId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}")]
    public async Task<IActionResult> DeleteForWorkspace(int workspaceId, int listId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ArchiveListAsync(workspaceId, listId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("{listId:int}/items/{itemId:int}")]
    public async Task<ActionResult<TaskListItemDto>> GetItem(int listId, int itemId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var item = await listService.GetItemAsync(listId, itemId, cancellationToken);
            return item == null ? NotFound() : Ok(item);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}")]
    public async Task<ActionResult<TaskListItemDto>> GetItemForWorkspace(int workspaceId, int listId, int itemId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var item = await listService.GetItemAsync(workspaceId, listId, itemId, cancellationToken);
            return item == null ? NotFound() : Ok(item);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{listId:int}/items")]
    public async Task<ActionResult<TaskListItemDto>> SaveItem(int listId, TaskListItemDto item, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            var saved = await listService.SaveItemAsync(listId, item, cancellationToken);
            return CreatedAtAction(nameof(GetItem), new { listId, itemId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items")]
    public async Task<ActionResult<TaskListItemDto>> SaveItemForWorkspace(int workspaceId, int listId, TaskListItemDto item, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            item.ListId = listId;
            var saved = await listService.SaveItemAsync(workspaceId, listId, item, cancellationToken);
            return CreatedAtAction(nameof(GetItemForWorkspace), new { workspaceId, listId, itemId = saved.Id, version = "1" }, saved);
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPatch("{listId:int}/items/{itemId:int}")]
    public async Task<ActionResult<TaskListItemDto>> UpdateItem(int listId, int itemId, TaskListItemDto item, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            item.Id = itemId;
            return Ok(await listService.SaveItemAsync(listId, item, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPatch("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}")]
    public async Task<ActionResult<TaskListItemDto>> UpdateItemForWorkspace(int workspaceId, int listId, int itemId, TaskListItemDto item, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            item.Id = itemId;
            item.ListId = listId;
            return Ok(await listService.SaveItemAsync(workspaceId, listId, item, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("{listId:int}/items/{itemId:int}")]
    public async Task<IActionResult> DeleteItem(int listId, int itemId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ArchiveItemAsync(listId, itemId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpDelete("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}")]
    public async Task<IActionResult> DeleteItemForWorkspace(int workspaceId, int listId, int itemId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ArchiveItemAsync(workspaceId, listId, itemId, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{listId:int}/items/{itemId:int}/toggle")]
    public async Task<ActionResult<TaskListItemDto>> ToggleItem(int listId, int itemId, ToggleListItemRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ToggleItemAsync(listId, itemId, request.IsCompleted, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}/toggle")]
    public async Task<ActionResult<TaskListItemDto>> ToggleItemForWorkspace(int workspaceId, int listId, int itemId, ToggleListItemRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ToggleItemAsync(workspaceId, listId, itemId, request.IsCompleted, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{listId:int}/items/reorder")]
    public async Task<IActionResult> ReorderItems(int listId, ReorderListItemsRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ReorderItemsAsync(listId, request.OrderedItemIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/reorder")]
    public async Task<IActionResult> ReorderItemsForWorkspace(int workspaceId, int listId, ReorderListItemsRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            await listService.ReorderItemsAsync(workspaceId, listId, request.OrderedItemIds, cancellationToken);
            return NoContent();
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("{listId:int}/items/{itemId:int}/convert-to-task")]
    public async Task<ActionResult<TaskDto>> ConvertItemToTask(
        int listId,
        int itemId,
        ConvertListItemToTaskRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ConvertItemToTaskAsync(listId, itemId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ConversionProblem(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}/convert-to-task")]
    public async Task<ActionResult<TaskDto>> ConvertItemToTaskForWorkspace(
        int workspaceId,
        int listId,
        int itemId,
        ConvertListItemToTaskRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ConvertItemToTaskAsync(workspaceId, listId, itemId, request, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ConversionProblem(ex);
        }
    }

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/{itemId:int}/conversion-operations/{operationId:guid}")]
    public async Task<ActionResult<ListItemConversionStatusDto>> ConversionStatus(int workspaceId, int listId,
        int itemId, Guid operationId, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.GetConversionStatusAsync(workspaceId, listId, itemId, operationId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
        catch (WorkspaceListException ex)
        {
            return ConversionProblem(ex);
        }
    }

    private ObjectResult ConversionProblem(WorkspaceListException exception)
    {
        var status = exception.Code switch
        {
            WorkspaceListException.ConversionDestinationNotFound or WorkspaceListException.ConversionSourceNotFound => StatusCodes.Status404NotFound,
            WorkspaceListException.ConversionRequestConflict => StatusCodes.Status409Conflict,
            WorkspaceListException.ConversionReceiptExpired or WorkspaceListException.ConversionResultUnavailable => StatusCodes.Status410Gone,
            _ => StatusCodes.Status400BadRequest
        };
        return StatusCode(status, new { code = exception.Code, error = exception.Message });
    }

    [HttpPost("{listId:int}/items/from-task")]
    public async Task<ActionResult<TaskListItemDto>> ConvertTaskToItem(
        int listId,
        ConvertTaskToListItemRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ConvertTaskToItemAsync(listId, request.TaskId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    [HttpPost("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items/from-task")]
    public async Task<ActionResult<TaskListItemDto>> ConvertTaskToItemForWorkspace(
        int workspaceId,
        int listId,
        ConvertTaskToListItemRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureWorkspaceAccessAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
            return Ok(await listService.ConvertTaskToItemAsync(workspaceId, listId, request.TaskId, cancellationToken));
        }
        catch (BillingFeatureDeniedException ex)
        {
            return PaymentRequired(ex);
        }
    }

    private ObjectResult ToListProblem(WorkspaceListException exception)
    {
        var statusCode = exception.Code == WorkspaceListException.ListNameConflict
            ? StatusCodes.Status409Conflict
            : StatusCodes.Status400BadRequest;
        var title = exception.Code == WorkspaceListException.ListNameConflict
            ? "List name is already used."
            : "List could not be saved.";
        var problem = new ProblemDetails
        {
            Detail = exception.Message,
            Status = statusCode,
            Title = title,
            Type = $"https://httpstatuses.com/{statusCode}"
        };
        problem.Extensions["code"] = exception.Code;
        problem.Extensions["traceId"] = SafeTelemetry.TraceId(HttpContext);
        return StatusCode(statusCode, problem);
    }
}
