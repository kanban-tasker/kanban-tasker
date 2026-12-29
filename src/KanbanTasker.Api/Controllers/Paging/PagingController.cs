using KanbanTasker.Application.Billing;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.Controllers;

[EnableRateLimiting(ApiRateLimitPolicies.CollectionRead)]
public sealed partial class PagingController(
    PagedCollectionService collections,
    AiConversationReadService conversationReads,
    KanbanTasker.Application.Agenda.ScheduleProjectionService schedule,
    IWorkspaceProvisioningService workspaces,
    IBillingFeatureGate billing) : ApiControllerBase
{
    [HttpGet("capabilities")]
    [EnableRateLimiting(ApiRateLimitPolicies.CapabilityRead)]
    public PagingCapabilitiesDto Capabilities() =>
        new(1, 50, 100,
        [
            "workspaces", "workspace-anchors", "workspace-before-anchors", "boards", "board-anchors", "board-before-anchors", "board-summary-column-counts", "board-columns", "board-column-anchor", "task-group-move", "lists", "list-anchors", "list-before-anchors", "list-append", "tasks", "list-items", "list-item-anchors", "list-item-position", "list-item-step",
            "atomic-column-rename", "column-mutations", "task-neighbor-position", "configured-columns", "configured-column-details", "configured-column-by-id", "configured-column-anchors", "task-effective-columns", "task-effective-column-move",
            "effective-board-columns", "effective-column-before-anchors", "tags", "tag-catalog-anchors", "task-metadata", "task-activity", "task-steps", "step-append", "task-notes", "task-attachments", "task-attachment-anchors",
            "task-step-anchors", "task-step-before-anchors", "task-step-counts", "task-step-field-mutations-v1", "task-step-position", "task-note-anchors", "task-note-before-anchors", "task-activity-anchors", "task-activity-before-anchors", "task-before-anchors",
            "task-attachment-before-anchors", "list-item-before-anchors",
            "ai-conversations", "ai-conversation-anchors", "ai-conversation-before-anchors",
            "ai-messages", "ai-message-anchors", "ai-message-before-anchors", "ai-pending-actions", "ai-pending-action-anchors", "ai-pending-action-before-anchors", "ai-exchanges", "ai-workspace-context", "ai-workspace-context-ios-v1",
            "schedule", "schedule-facets", "schedule-days", "schedule-occurrence-ordinals", "schedule-occurrence-anchors", "schedule-occurrence-before-anchors", "calendar-days", "calendar-day-anchors", "calendar-day-before-anchors", "calendar-day-effective-due", "calendar-day-raw-due-priority", "calendar-day-due-instant", "effective-column-first-id",
            "agenda-tasks", "agenda-task-anchors", "agenda-task-before-anchors", "agenda-due-priority-order", "agenda-widget-order", "agenda-scheduled-widget", "agenda-summary", "agenda-boards", "agenda-groups",
            "agenda-standard-windows",
            "today-home", "today-home-list-items", "today-home-before-anchors",
            "personal-group-policy", "personal-group-before-anchors", "personal-board-choice-anchors",
            "list-item-due-order", "list-item-title-tags-search", "list-item-completion-due-filters", "list-item-title-notes-search", "list-cards", "list-item-tag-groups",
            "list-item-exact-conversion", "list-item-conversion-recovery", "list-item-empty-board-conversion",
            "list-card-before-anchors", "list-tag-reversible-windows", "tag-display-metadata-v1"
        ]);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards/{boardId:int}/metadata")]
    public Task<IActionResult> BoardMetadata(int workspaceId, int boardId, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetBoardMetadataAsync(session.UserProfileId, workspaceId, boardId, cancellationToken), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/metadata")]
    public Task<IActionResult> ListMetadata(int workspaceId, int listId, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetListMetadataAsync(session.UserProfileId, workspaceId, listId, cancellationToken), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces")]
    [EnableRateLimiting(ApiRateLimitPolicies.WorkspaceDiscovery)]
    public Task<IActionResult> Workspaces([FromQuery] PageRequest page, [FromQuery] bool includeArchived, [FromQuery] DiscoveryPageFilters filters, CancellationToken cancellationToken, [FromQuery] int? anchorWorkspaceId = null, [FromQuery] int? beforeWorkspaceId = null) =>
        ExecuteAsync(async () =>
        {
            var accountId = await EnsureUserWorkspaceAccessAllowedAsync(workspaces, billing, cancellationToken);
            return await collections.GetWorkspacesAsync(accountId, page, includeArchived, cancellationToken, filters, anchorWorkspaceId, beforeWorkspaceId);
        });

    [HttpGet("/api/v{version:apiVersion}/workspace-exports/workspaces")]
    [EnableRateLimiting(ApiRateLimitPolicies.WorkspaceDiscovery)]
    public Task<IActionResult> ExportWorkspaces([FromQuery] PageRequest page, [FromQuery] DiscoveryPageFilters filters,
        CancellationToken cancellationToken, [FromQuery] int? anchorWorkspaceId = null, [FromQuery] int? beforeWorkspaceId = null) =>
        ExecuteAsync(async () =>
        {
            var accountId = await workspaces.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return await collections.GetWorkspacesAsync(accountId, page, includeArchived: true, cancellationToken,
                filters, anchorWorkspaceId, beforeWorkspaceId, ownerOnly: true);
        });

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/boards")]
    public Task<IActionResult> Boards(int workspaceId, [FromQuery] PageRequest page, [FromQuery] bool includeArchived, [FromQuery] DiscoveryPageFilters filters, CancellationToken cancellationToken, [FromQuery] int? anchorBoardId = null, [FromQuery] bool includeMetadata = false, [FromQuery] int? beforeBoardId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetBoardsAsync(session.UserProfileId, workspaceId, page, includeArchived, cancellationToken, filters, anchorBoardId, includeMetadata, beforeBoardId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists")]
    public Task<IActionResult> Lists(int workspaceId, [FromQuery] PageRequest page, [FromQuery] bool includeArchived, [FromQuery] DiscoveryPageFilters filters, CancellationToken cancellationToken, [FromQuery] int? anchorListId = null, [FromQuery] bool includeMetadata = false, [FromQuery] int? beforeListId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetListsAsync(session.UserProfileId, workspaceId, page, includeArchived, cancellationToken, filters, anchorListId, includeMetadata, beforeListId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks")]
    public Task<IActionResult> Tasks(int workspaceId, [FromQuery] PageRequest page, [FromQuery] TaskSearchOptions filters, CancellationToken cancellationToken, [FromQuery] bool includeMetadata = false) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetTasksAsync(session.UserProfileId, workspaceId, page, filters, cancellationToken, includeMetadata), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations")]
    public Task<IActionResult> Conversations(int workspaceId, [FromQuery] PageRequest page, CancellationToken cancellationToken,
        [FromQuery] AiConversationPageQuery? query = null) =>
        ForWorkspaceAsync(workspaceId, async session =>
        {
            await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
            return await collections.GetConversationsAsync(session.UserProfileId, workspaceId, page, cancellationToken,
                query?.AnchorConversationId, query?.BeforeConversationId);
        }, cancellationToken);

    private Task<IActionResult> ForWorkspaceAsync<T>(int workspaceId, Func<WorkspaceSession, Task<T>> action, CancellationToken cancellationToken) =>
        ExecuteAsync(async () =>
        {
            var session = await EnsureWorkspaceAccessAsync(workspaceId, workspaces, billing, cancellationToken);
            return await action(session);
        });

    private async Task<IActionResult> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (WorkspaceException)
        {
            return NotFound(new { code = "paging_resource_not_found", error = "The requested collection was not found." });
        }
        catch (CollectionPageException exception)
        {
            return PagingProblem(exception);
        }
    }

    private IActionResult PagingProblem(CollectionPageException exception)
    {
            var status = exception.Code switch
            {
                "paging_collection_changed" => StatusCodes.Status409Conflict,
                "paging_resource_not_found" => StatusCodes.Status404NotFound,
                "paging_revision_unavailable" => StatusCodes.Status503ServiceUnavailable,
                "paging_catalog_preparing" => StatusCodes.Status503ServiceUnavailable,
                "paging_catalog_attention" => StatusCodes.Status422UnprocessableEntity,
                "paging_projection_preparing" => StatusCodes.Status503ServiceUnavailable,
                "paging_projection_attention" => StatusCodes.Status422UnprocessableEntity,
                "paging_projection_capacity" => StatusCodes.Status503ServiceUnavailable,
                "paging_projection_limit" => StatusCodes.Status422UnprocessableEntity,
                "ai_context_scope_too_large" => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status400BadRequest
            };
            if (status == StatusCodes.Status503ServiceUnavailable)
            {
                SafeTelemetry.RecordHandledProblem(HttpContext, exception.Code);
                RequestFailureEvidence.CaptureCode(HttpContext, exception.Code);
                Response.Headers.RetryAfter = "5";
            }
            return StatusCode(status, new { code = exception.Code, error = exception.Message });
    }
}
