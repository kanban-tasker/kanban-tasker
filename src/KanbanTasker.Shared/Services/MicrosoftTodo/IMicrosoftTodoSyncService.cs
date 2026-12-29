using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services;

public sealed record MicrosoftTodoImportContext(bool IsCloudMode, ClientBillingAccountContext? Account);

public interface IMicrosoftTodoSyncService
{
    MicrosoftTodoImportContext CaptureImportContext();
    void CommitImportState(MicrosoftTodoImportContext context, Action action);
    bool UsesCloudConnection { get; }
    string? ConsumeConnectionStatusMessage();
    Task ConnectAsync();
    Task DisconnectAsync();
    Task<MicrosoftTodoStatusDto> GetConnectionStatusAsync();
    MicrosoftTodoSyncSummaryDto GetSyncSummary();
    Task RefreshAsync();
    Task<IReadOnlyList<WorkspaceDto>> GetImportWorkspacesAsync(MicrosoftTodoImportContext? context = null);
    Task<IReadOnlyList<BoardDto>> GetImportBoardsAsync(int workspaceId, MicrosoftTodoImportContext? context = null);
    Task<IReadOnlyList<string>> GetImportColumnsAsync(int workspaceId, int boardId, MicrosoftTodoImportContext? context = null);
    IReadOnlyList<MicrosoftTodoListCacheDto> GetCachedLists();
    IReadOnlyList<MicrosoftTodoTaskCacheDto> GetCachedTasks();
    Task<RowOpResult<MicrosoftTodoTaskCacheDto>> SetTodoCompletedAsync(MicrosoftTodoTaskCacheDto todoTask, bool isCompleted, MicrosoftTodoImportContext? context = null);
    Task<RowOpResult<TaskDto>> CopyToKanbanAsync(MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null);
    Task<MicrosoftTodoBulkResultDto> AddToKanbanAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> todoTasks, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null);
}
