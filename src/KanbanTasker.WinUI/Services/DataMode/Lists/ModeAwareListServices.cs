using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareListServices(
    EfListServices local,
    RemoteListServices cloud,
    IWorkspaceDataModeService dataMode) : IListServices, IClientLocalListScopeFactory
{
    public IListServices CaptureLocalWorkspace(int workspaceId)
    {
        if (dataMode.IsCloudMode) throw new OperationCanceledException("The workspace data mode changed.");
        return local.ForWorkspace(workspaceId);
    }

    private IListServices Current => dataMode.IsCloudMode ? cloud : local;

    public List<TaskListDto> GetLists(bool includeItems = true) => Current.GetLists(includeItems);
    public TaskListDto? GetList(int listId, bool includeItems = true) => Current.GetList(listId, includeItems);
    public RowOpResult<TaskListDto> SaveList(TaskListDto list) => Current.SaveList(list);
    public RowOpResult ArchiveList(int listId) => Current.ArchiveList(listId);
    public List<TaskListItemDto> GetItems(int listId, TaskListItemSearchOptions? options = null) => Current.GetItems(listId, options);
    public TaskListItemDto? GetItem(int listId, int itemId) => Current.GetItem(listId, itemId);
    public RowOpResult<TaskListItemDto> SaveItem(TaskListItemDto item) => Current.SaveItem(item);
    public RowOpResult ArchiveItem(int listId, int itemId) => Current.ArchiveItem(listId, itemId);
    public RowOpResult<TaskListItemDto> ToggleItem(int listId, int itemId, bool isCompleted) => Current.ToggleItem(listId, itemId, isCompleted);
    public RowOpResult ReorderItems(int listId, IReadOnlyList<int> orderedItemIds) => Current.ReorderItems(listId, orderedItemIds);
    public RowOpResult<TaskDto> ConvertItemToTask(int listId, int itemId, int boardId, string? columnName) => Current.ConvertItemToTask(listId, itemId, boardId, columnName);
    public RowOpResult<TaskListItemDto> ConvertTaskToItem(int listId, int taskId) => Current.ConvertTaskToItem(listId, taskId);
}
