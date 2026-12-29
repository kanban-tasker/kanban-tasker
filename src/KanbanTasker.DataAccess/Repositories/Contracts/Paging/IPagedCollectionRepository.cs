using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record PagePosition(long Id, string Text = "", long Order = 0, int ParentId = 0, DateTimeOffset? Time = null);

public sealed record CollectionPageRead(
    int AccountId,
    int WorkspaceId,
    int PageSize,
    string? ExpectedVersion,
    PagePosition? After);

public sealed record CollectionPageResult<T>(
    IReadOnlyList<T> Items,
    PagePosition? Next,
    string Version,
    long? TotalCount,
    PageCountsDto? Counts = null,
    ListItemPageCountsDto? ItemCounts = null,
    TaskStepPageCountsDto? StepCounts = null)
{
    public BoardColumnPageCountsDto? BoardColumnCounts { get; init; }
    public ListCardPageCountsDto? ListCardCounts { get; init; }
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; init; }
}

public sealed class CollectionPageException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public partial interface IPagedCollectionRepository
{
    Task<BoardMetadataDto> ReadBoardMetadataAsync(int accountId, int workspaceId, int boardId, CancellationToken cancellationToken);

    Task<TaskListMetadataDto> ReadListMetadataAsync(int accountId, int workspaceId, int listId, CancellationToken cancellationToken);

    Task<CollectionPageResult<WorkspaceDto>> ReadWorkspacesAsync(CollectionPageRead read, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null, bool ownerOnly = false);

    Task<CollectionPageResult<BoardSummaryDto>> ReadBoardsAsync(CollectionPageRead read, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorBoardId = null, bool includeMetadata = false, int? beforeBoardId = null);

    Task<CollectionPageResult<TaskListSummaryDto>> ReadListsAsync(CollectionPageRead read, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorListId = null, bool includeMetadata = false, int? beforeListId = null);

    Task<CollectionPageResult<TaskListSummaryDto>> ReadListCardsAsync(CollectionPageRead read,
        TaskListItemSearchOptions filters, CancellationToken cancellationToken,
        int? anchorListId = null, int? beforeListId = null);

    Task<CollectionPageResult<TaskSummaryDto>> ReadTasksAsync(CollectionPageRead read, TaskSearchOptions options, CancellationToken cancellationToken, bool includeMetadata = false);

    Task<CollectionPageResult<AiConversationSummaryDto>> ReadConversationsAsync(CollectionPageRead read, CancellationToken cancellationToken,
        long? anchorConversationId = null, long? beforeConversationId = null);

    Task<CollectionPageResult<TaskListItemDto>> ReadListItemsAsync(CollectionPageRead read, int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken, int? anchorItemId = null, int? beforeItemId = null);

    Task<CollectionPageResult<TaskActivityEntryDto>> ReadTaskActivityAsync(CollectionPageRead read, int taskId, CancellationToken cancellationToken, int? anchorActivityId = null, int? beforeActivityId = null);

    Task<CollectionPageResult<AiConversationMessageDto>> ReadMessagesAsync(CollectionPageRead read, long conversationId, CancellationToken cancellationToken,
        long? anchorMessageId = null, long? beforeMessageId = null);

    Task<CollectionPageResult<AiConversationActionDto>> ReadActionsAsync(CollectionPageRead read, long conversationId, AiActionPageFilters filters, CancellationToken cancellationToken);

    Task<CollectionPageResult<TaskStepDto>> ReadTaskStepsAsync(CollectionPageRead read, int taskId, CancellationToken cancellationToken, int? anchorStepId = null, int? beforeStepId = null);

    Task<CollectionPageResult<TaskNoteVersionDto>> ReadTaskNotesAsync(CollectionPageRead read, int taskId, CancellationToken cancellationToken,
        int? anchorNoteVersionId = null, int? beforeNoteVersionId = null);

    Task<CollectionPageResult<TaskAttachmentDto>> ReadTaskAttachmentsAsync(CollectionPageRead read, int taskId, CancellationToken cancellationToken, int? anchorAttachmentId = null, int? beforeAttachmentId = null);
}
