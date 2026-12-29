using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Services.MicrosoftTodo;

public interface IMicrosoftTodoGraphClient
{
    Task<string?> GetSignedInAccountAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetListsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetTasksAsync(MicrosoftTodoListCacheDto list, CancellationToken cancellationToken = default);

    Task<MicrosoftTodoTaskCacheDto> GetTaskAsync(string listId, string taskId, string listName = "", CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MicrosoftTodoChecklistItemDto>> GetChecklistItemsAsync(string listId, string taskId, CancellationToken cancellationToken = default);

    Task<MicrosoftTodoTaskCacheDto> SetTaskCompletedAsync(MicrosoftTodoTaskCacheDto task, bool isCompleted, CancellationToken cancellationToken = default);
}
