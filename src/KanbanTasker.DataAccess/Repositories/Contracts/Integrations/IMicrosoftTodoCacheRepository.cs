using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IMicrosoftTodoCacheRepository
{
    List<MicrosoftTodoListCacheDto> GetLists(string? accountName = null, int? userProfileId = null);
    List<MicrosoftTodoTaskCacheDto> GetTasks(string? accountName = null, int? userProfileId = null);
    void ReplaceLists(string accountName, IEnumerable<MicrosoftTodoListCacheDto> lists, int? userProfileId = null);
    void ReplaceTasks(string accountName, IEnumerable<MicrosoftTodoTaskCacheDto> tasks, int? userProfileId = null);
    void ReplaceTasksForList(string accountName, string externalListId, IEnumerable<MicrosoftTodoTaskCacheDto> tasks, int? userProfileId = null);
    MicrosoftTodoTaskCacheDto UpsertTask(string accountName, MicrosoftTodoTaskCacheDto task, int? userProfileId = null);
    void Clear(string? accountName = null, int? userProfileId = null);
}
