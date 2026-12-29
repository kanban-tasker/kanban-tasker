using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

public sealed class RemoteListServices(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext) : IListServices
{
    public List<TaskListDto> GetLists(bool includeItems = true) =>
        apiClient.GetListsAsync(WorkspaceId).GetCloudResult().ToList();

    public TaskListDto? GetList(int listId, bool includeItems = true) =>
        apiClient.GetListAsync(WorkspaceId, listId).GetCloudResult();

    public RowOpResult<TaskListDto> SaveList(TaskListDto list)
        => RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.SaveListAsync(WorkspaceId, list).GetAwaiter().GetResult());

    public RowOpResult ArchiveList(int listId)
    {
        apiClient.DeleteListAsync(WorkspaceId, listId).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public List<TaskListItemDto> GetItems(int listId, TaskListItemSearchOptions? options = null) =>
        apiClient.GetListItemsAsync(WorkspaceId, listId, options ?? new TaskListItemSearchOptions()).GetCloudResult().ToList();

    public TaskListItemDto? GetItem(int listId, int itemId) =>
        apiClient.GetListItemAsync(WorkspaceId, listId, itemId).GetCloudResult();

    public RowOpResult<TaskListItemDto> SaveItem(TaskListItemDto item) =>
        RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.SaveListItemAsync(WorkspaceId, item.ListId, item).GetAwaiter().GetResult());

    public RowOpResult ArchiveItem(int listId, int itemId)
    {
        apiClient.DeleteListItemAsync(WorkspaceId, listId, itemId).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<TaskListItemDto> ToggleItem(int listId, int itemId, bool isCompleted) =>
        RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.ToggleListItemAsync(WorkspaceId, listId, itemId, isCompleted).GetAwaiter().GetResult());

    public RowOpResult ReorderItems(int listId, IReadOnlyList<int> orderedItemIds)
    {
        apiClient.ReorderListItemsAsync(WorkspaceId, listId, orderedItemIds).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<TaskDto> ConvertItemToTask(int listId, int itemId, int boardId, string? columnName) =>
        RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.ConvertListItemToTaskAsync(WorkspaceId, listId, itemId, boardId, columnName).GetAwaiter().GetResult());

    public RowOpResult<TaskListItemDto> ConvertTaskToItem(int listId, int taskId) =>
        RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.ConvertTaskToListItemAsync(WorkspaceId, listId, taskId).GetAwaiter().GetResult());

    private int WorkspaceId => RemoteWorkspaceGuard.RequireCurrentWorkspaceId(workspaceContext);
}
