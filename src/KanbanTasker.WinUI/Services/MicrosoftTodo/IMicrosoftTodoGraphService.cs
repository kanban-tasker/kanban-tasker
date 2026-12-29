using KanbanTasker.Shared.Dto;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public interface IMicrosoftTodoGraphService
{
    Task<string?> GetSignedInAccountAsync();
    Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetListsAsync();
    Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetTasksAsync(MicrosoftTodoListCacheDto list);
    Task<IReadOnlyList<MicrosoftTodoChecklistItemDto>> GetChecklistItemsAsync(string listId, string taskId);
    Task<MicrosoftTodoTaskCacheDto> SetTaskCompletedAsync(MicrosoftTodoTaskCacheDto task, bool isCompleted);
}
