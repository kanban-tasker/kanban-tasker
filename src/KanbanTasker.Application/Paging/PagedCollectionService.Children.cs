using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<TaskStepDto>> GetTaskStepsAsync(int accountId, int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, int? anchorStepId = null, int? beforeStepId = null)
    {
        RequireResourceId(taskId);
        if (anchorStepId.HasValue) RequireResourceId(anchorStepId.Value);
        if (beforeStepId.HasValue) RequireResourceId(beforeStepId.Value);
        if (anchorStepId.HasValue && beforeStepId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one checklist seek direction.");
        object query = beforeStepId.HasValue ? new { taskId, beforeStepId }
            : anchorStepId.HasValue ? new { taskId, anchorStepId } : new { taskId };
        var result = await ReadAsync(accountId, workspaceId, "task-steps", query, page,
            read => repository.ReadTaskStepsAsync(read, taskId, cancellationToken, anchorStepId, beforeStepId));
        return result with { IsAnchoredWindow = anchorStepId.HasValue || beforeStepId.HasValue };
    }

    public async Task<PageDto<TaskNoteVersionDto>> GetTaskNotesAsync(int accountId, int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, int? anchorNoteVersionId = null, int? beforeNoteVersionId = null)
    {
        RequireResourceId(taskId);
        if (anchorNoteVersionId.HasValue) RequireResourceId(anchorNoteVersionId.Value);
        if (beforeNoteVersionId.HasValue) RequireResourceId(beforeNoteVersionId.Value);
        if (anchorNoteVersionId.HasValue && beforeNoteVersionId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one note-version seek direction.");
        object query = beforeNoteVersionId.HasValue ? new { taskId, beforeNoteVersionId }
            : anchorNoteVersionId.HasValue ? new { taskId, anchorNoteVersionId } : new { taskId };
        var result = await ReadAsync(accountId, workspaceId, "task-notes", query, page,
            read => repository.ReadTaskNotesAsync(read, taskId, cancellationToken, anchorNoteVersionId, beforeNoteVersionId));
        return result with { IsAnchoredWindow = anchorNoteVersionId.HasValue || beforeNoteVersionId.HasValue };
    }

    public async Task<PageDto<TaskAttachmentDto>> GetTaskAttachmentsAsync(int accountId, int workspaceId, int taskId,
        PageRequest page, CancellationToken cancellationToken, int? anchorAttachmentId = null, int? beforeAttachmentId = null)
    {
        RequireResourceId(taskId);
        if (anchorAttachmentId.HasValue) RequireResourceId(anchorAttachmentId.Value);
        if (beforeAttachmentId.HasValue) RequireResourceId(beforeAttachmentId.Value);
        if (anchorAttachmentId.HasValue && beforeAttachmentId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one attachment seek direction.");
        object query = beforeAttachmentId.HasValue ? new { taskId, beforeAttachmentId }
            : anchorAttachmentId.HasValue ? new { taskId, anchorAttachmentId } : new { taskId };
        var result = await ReadAsync(accountId, workspaceId, "task-attachments", query, page,
            read => repository.ReadTaskAttachmentsAsync(read, taskId, cancellationToken, anchorAttachmentId, beforeAttachmentId));
        return result with { IsAnchoredWindow = anchorAttachmentId.HasValue || beforeAttachmentId.HasValue };
    }

    public async Task<PageDto<AiConversationActionDto>> GetActionsAsync(int accountId, int workspaceId, long conversationId,
        PageRequest page, AiActionPageFilters filters, CancellationToken cancellationToken)
    {
        RequireResourceId(conversationId);
        ValidateAiSeek(filters.AnchorActionId, filters.BeforeActionId);
        filters.Status = filters.Status?.Trim().ToLowerInvariant() ?? "recoverable";
        if (filters.Status is not ("recoverable" or "pending" or "executing" or "execution_unknown"))
            throw new CollectionPageException("paging_request_invalid", "The action status filter is invalid.");
        var result = await ReadAsync(accountId, workspaceId, "ai-pending-actions", new { conversationId, filters }, page,
            read => repository.ReadActionsAsync(read, conversationId, filters, cancellationToken));
        return result with { IsAnchoredWindow = filters.AnchorActionId.HasValue || filters.BeforeActionId.HasValue };
    }

    public async Task<PageDto<TaskListItemDto>> GetListItemsAsync(int accountId, int workspaceId, int listId, PageRequest page, TaskListItemSearchOptions filters, CancellationToken cancellationToken, int? anchorItemId = null, int? beforeItemId = null)
    {
        RequireResourceId(listId);
        if (anchorItemId.HasValue) RequireResourceId(anchorItemId.Value);
        if (beforeItemId.HasValue) RequireResourceId(beforeItemId.Value);
        if (anchorItemId.HasValue && beforeItemId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one list-item seek direction.");
        NormalizeListItemFilters(filters);
        object query = beforeItemId.HasValue ? new { listId, filters, beforeItemId }
            : anchorItemId.HasValue ? new { listId, filters, anchorItemId } : new { listId, filters };
        var result = await ReadAsync(accountId, workspaceId, "list-items", query, page,
            read => repository.ReadListItemsAsync(read, listId, filters, cancellationToken, anchorItemId, beforeItemId));
        return result with { IsAnchoredWindow = anchorItemId.HasValue || beforeItemId.HasValue };
    }

    private static void NormalizeListItemFilters(TaskListItemSearchOptions filters)
    {
        if (!Enum.IsDefined(filters.Order) || !Enum.IsDefined(filters.SearchScope) ||
            !Enum.IsDefined(filters.DuePresence) || (filters.Completion.HasValue && !Enum.IsDefined(filters.Completion.Value)) ||
            (filters.ExclusiveBefore.HasValue && (filters.To.HasValue || filters.From >= filters.ExclusiveBefore)) ||
            (filters.Query?.Length ?? 0) > 500 || (filters.From.HasValue && filters.To.HasValue && filters.From > filters.To) ||
            filters.DueTodayFrom.HasValue != filters.DueTodayTo.HasValue ||
            (filters.DueTodayFrom.HasValue && (filters.DueTodayTo <= filters.DueTodayFrom || filters.DueTodayTo - filters.DueTodayFrom > TimeSpan.FromHours(26))))
            throw new CollectionPageException("paging_request_invalid", "The item filters are invalid.");
        filters.Query = filters.Query?.Trim() ?? string.Empty;
        filters.From = filters.From?.ToUniversalTime();
        filters.To = filters.To?.ToUniversalTime();
        filters.ExclusiveBefore = filters.ExclusiveBefore?.ToUniversalTime();
        filters.DueTodayFrom = filters.DueTodayFrom?.ToUniversalTime();
        filters.DueTodayTo = filters.DueTodayTo?.ToUniversalTime();
    }

    public async Task<PageDto<TaskActivityEntryDto>> GetTaskActivityAsync(int accountId, int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, int? anchorActivityId = null, int? beforeActivityId = null)
    {
        RequireResourceId(taskId);
        if (anchorActivityId.HasValue) RequireResourceId(anchorActivityId.Value);
        if (beforeActivityId.HasValue) RequireResourceId(beforeActivityId.Value);
        if (anchorActivityId.HasValue && beforeActivityId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one activity seek direction.");
        object query = beforeActivityId.HasValue ? new { taskId, beforeActivityId }
            : anchorActivityId.HasValue ? new { taskId, anchorActivityId } : new { taskId };
        var result = await ReadAsync(accountId, workspaceId, "task-activity", query, page,
            read => repository.ReadTaskActivityAsync(read, taskId, cancellationToken, anchorActivityId, beforeActivityId));
        return result with { IsAnchoredWindow = anchorActivityId.HasValue || beforeActivityId.HasValue };
    }

    public async Task<PageDto<AiConversationMessageDto>> GetMessagesAsync(int accountId, int workspaceId, long conversationId,
        PageRequest page, CancellationToken cancellationToken, long? anchorMessageId = null, long? beforeMessageId = null)
    {
        RequireResourceId(conversationId);
        ValidateAiSeek(anchorMessageId, beforeMessageId);
        object query = beforeMessageId.HasValue ? new { conversationId, beforeMessageId }
            : anchorMessageId.HasValue ? new { conversationId, anchorMessageId } : new { conversationId };
        var result = await ReadAsync(accountId, workspaceId, "ai-messages", query, page,
            read => repository.ReadMessagesAsync(read, conversationId, cancellationToken, anchorMessageId, beforeMessageId));
        return result with { IsAnchoredWindow = anchorMessageId.HasValue || beforeMessageId.HasValue };
    }

    private static void ValidateAiSeek(long? anchorId, long? beforeId)
    {
        if (anchorId.HasValue) RequireResourceId(anchorId.Value);
        if (beforeId.HasValue) RequireResourceId(beforeId.Value);
        if (anchorId.HasValue && beforeId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one AI collection seek direction.");
    }

    private static void RequireResourceId(long resourceId)
    {
        if (resourceId <= 0)
            throw new CollectionPageException("paging_request_invalid", "The collection resource is invalid.");
    }
}
