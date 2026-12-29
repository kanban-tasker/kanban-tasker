using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Lists;

public interface IWorkspaceListService
{
    Task<IReadOnlyList<TaskListDto>> GetListsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskListDto>> GetListsAsync(int workspaceId, CancellationToken cancellationToken = default);
    Task<TaskListDto?> GetListAsync(int listId, CancellationToken cancellationToken = default);
    Task<TaskListDto?> GetListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default);
    Task<TaskListDto> SaveListAsync(TaskListDto list, CancellationToken cancellationToken = default);
    Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list, CancellationToken cancellationToken = default);
    Task ArchiveListAsync(int listId, CancellationToken cancellationToken = default);
    Task ArchiveListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskListItemDto>> GetItemsAsync(int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskListItemDto>> GetItemsAsync(int workspaceId, int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken = default);
    Task<TaskListItemDto?> GetItemAsync(int listId, int itemId, CancellationToken cancellationToken = default);
    Task<TaskListItemDto?> GetItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> SaveItemAsync(int listId, TaskListItemDto item, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> SaveItemAsync(int workspaceId, int listId, TaskListItemDto item, CancellationToken cancellationToken = default);
    Task ArchiveItemAsync(int listId, int itemId, CancellationToken cancellationToken = default);
    Task ArchiveItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> ToggleItemAsync(int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> ToggleItemAsync(int workspaceId, int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default);
    Task ReorderItemsAsync(int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default);
    Task ReorderItemsAsync(int workspaceId, int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default);
    Task<TaskDto> ConvertItemToTaskAsync(int listId, int itemId, int boardId, string? columnName, CancellationToken cancellationToken = default);
    Task<TaskDto> ConvertItemToTaskAsync(int workspaceId, int listId, int itemId, int boardId, string? columnName, CancellationToken cancellationToken = default);
    Task<TaskDto> ConvertItemToTaskAsync(int listId, int itemId, ConvertListItemToTaskRequest request, CancellationToken cancellationToken = default);
    Task<TaskDto> ConvertItemToTaskAsync(int workspaceId, int listId, int itemId, ConvertListItemToTaskRequest request, CancellationToken cancellationToken = default);
    Task<ListItemConversionStatusDto> GetConversionStatusAsync(int workspaceId, int listId, int itemId, Guid operationId, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> ConvertTaskToItemAsync(int listId, int taskId, CancellationToken cancellationToken = default);
    Task<TaskListItemDto> ConvertTaskToItemAsync(int workspaceId, int listId, int taskId, CancellationToken cancellationToken = default);
}
