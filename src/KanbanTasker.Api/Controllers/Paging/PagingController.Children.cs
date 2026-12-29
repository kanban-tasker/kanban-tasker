using KanbanTasker.Shared.Models;
using Microsoft.AspNetCore.Mvc;

namespace KanbanTasker.Api.Controllers;

public sealed partial class PagingController
{
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/steps")]
    public Task<IActionResult> TaskSteps(int workspaceId, int taskId, [FromQuery] PageRequest page,
        CancellationToken cancellationToken, [FromQuery] int? anchorStepId = null, [FromQuery] int? beforeStepId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetTaskStepsAsync(session.UserProfileId, workspaceId, taskId, page,
            cancellationToken, anchorStepId, beforeStepId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/notes")]
    public Task<IActionResult> TaskNotes(int workspaceId, int taskId, [FromQuery] PageRequest page,
        CancellationToken cancellationToken, [FromQuery] int? anchorNoteVersionId = null, [FromQuery] int? beforeNoteVersionId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetTaskNotesAsync(session.UserProfileId, workspaceId, taskId, page,
            cancellationToken, anchorNoteVersionId, beforeNoteVersionId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/attachments")]
    public Task<IActionResult> TaskAttachments(int workspaceId, int taskId, [FromQuery] PageRequest page,
        CancellationToken cancellationToken, [FromQuery] int? anchorAttachmentId = null, [FromQuery] int? beforeAttachmentId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetTaskAttachmentsAsync(
            session.UserProfileId, workspaceId, taskId, page, cancellationToken, anchorAttachmentId, beforeAttachmentId), cancellationToken);
    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/pending-actions")]
    public Task<IActionResult> PendingActions(int workspaceId, long conversationId, [FromQuery] PageRequest page,
        [FromQuery] AiActionPageFilters filters, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, async session =>
        {
            await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
            return await collections.GetActionsAsync(session.UserProfileId, workspaceId, conversationId, page, filters, cancellationToken);
        }, cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/summary")]
    public Task<IActionResult> ConversationSummary(int workspaceId, long conversationId, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, session => conversationReads.GetSummaryAsync(session, conversationId, cancellationToken), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/context")]
    public Task<IActionResult> ConversationContext(int workspaceId, long conversationId, CancellationToken cancellationToken) =>
        ForWorkspaceAsync(workspaceId, session => conversationReads.GetContextAsync(session, conversationId, cancellationToken), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/lists/{listId:int}/items")]
    public Task<IActionResult> ListItems(int workspaceId, int listId, [FromQuery] PageRequest page, [FromQuery] TaskListItemSearchOptions filters,
        CancellationToken cancellationToken, [FromQuery] int? anchorItemId = null, [FromQuery] int? beforeItemId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetListItemsAsync(session.UserProfileId, workspaceId, listId, page, filters,
            cancellationToken, anchorItemId, beforeItemId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/tasks/{taskId:int}/activity")]
    public Task<IActionResult> TaskActivity(int workspaceId, int taskId, [FromQuery] PageRequest page,
        CancellationToken cancellationToken, [FromQuery] int? anchorActivityId = null,
        [FromQuery] int? beforeActivityId = null) =>
        ForWorkspaceAsync(workspaceId, session => collections.GetTaskActivityAsync(session.UserProfileId, workspaceId, taskId,
            page, cancellationToken, anchorActivityId, beforeActivityId), cancellationToken);

    [HttpGet("/api/v{version:apiVersion}/workspaces/{workspaceId:int}/ai/conversations/{conversationId:long}/messages")]
    public Task<IActionResult> Messages(int workspaceId, long conversationId, [FromQuery] PageRequest page, CancellationToken cancellationToken,
        [FromQuery] AiMessagePageQuery? query = null) =>
        ForWorkspaceAsync(workspaceId, async session =>
        {
            await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
            return await collections.GetMessagesAsync(session.UserProfileId, workspaceId, conversationId, page, cancellationToken,
                query?.AnchorMessageId, query?.BeforeMessageId);
        }, cancellationToken);
}
