using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services;

public interface IListServices
{
    List<TaskListDto> GetLists(bool includeItems = true);
    TaskListDto? GetList(int listId, bool includeItems = true);
    RowOpResult<TaskListDto> SaveList(TaskListDto list);
    RowOpResult ArchiveList(int listId);
    List<TaskListItemDto> GetItems(int listId, TaskListItemSearchOptions? options = null);
    TaskListItemDto? GetItem(int listId, int itemId);
    RowOpResult<TaskListItemDto> SaveItem(TaskListItemDto item);
    RowOpResult ArchiveItem(int listId, int itemId);
    RowOpResult<TaskListItemDto> ToggleItem(int listId, int itemId, bool isCompleted);
    RowOpResult ReorderItems(int listId, IReadOnlyList<int> orderedItemIds);
    RowOpResult<TaskDto> ConvertItemToTask(int listId, int itemId, int boardId, string? columnName);
    RowOpResult<TaskListItemDto> ConvertTaskToItem(int listId, int taskId);
}
