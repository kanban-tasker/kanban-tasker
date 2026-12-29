using KanbanTasker.Services.MicrosoftTodo;
using KanbanTasker.Shared.Dto;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public sealed class MicrosoftTodoGraphService(IMicrosoftTodoGraphClient graphClient) : IMicrosoftTodoGraphService
{
    public Task<string?> GetSignedInAccountAsync() => graphClient.GetSignedInAccountAsync();

    public Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetListsAsync() => graphClient.GetListsAsync();

    public Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetTasksAsync(MicrosoftTodoListCacheDto list) =>
        graphClient.GetTasksAsync(list);

    public Task<IReadOnlyList<MicrosoftTodoChecklistItemDto>> GetChecklistItemsAsync(string listId, string taskId) =>
        graphClient.GetChecklistItemsAsync(listId, taskId);

    public Task<MicrosoftTodoTaskCacheDto> SetTaskCompletedAsync(MicrosoftTodoTaskCacheDto task, bool isCompleted) =>
        graphClient.SetTaskCompletedAsync(task, isCompleted);
}
