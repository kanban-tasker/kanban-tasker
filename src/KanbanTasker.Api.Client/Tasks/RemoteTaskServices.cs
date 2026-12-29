using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

public sealed class RemoteTaskServices(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext) : ITaskServices
{
    public RowOpResult<TaskDto> SaveTask(TaskDto task) =>
        RemoteCloudExceptionMapper.ExecuteMutation(() =>
            apiClient.SaveTaskAsync(WorkspaceId, task).GetAwaiter().GetResult());

    public RowOpResult DeleteTask(int id)
    {
        apiClient.DeleteTaskAsync(WorkspaceId, id).WaitCloud();
        return new RowOpResult { Success = true };
    }
    public List<TaskDto> GetTasks() => SearchTasks(new TaskSearchOptions());
    public List<TaskDto> SearchTasks(TaskSearchOptions options) =>
        apiClient.GetTasksAsync(WorkspaceId, options).GetCloudResult().ToList();
    public TaskDto? GetTask(int id) => apiClient.GetTaskAsync(WorkspaceId, id).GetCloudResult();

    public RowOpResult ArchiveTask(int id)
    {
        apiClient.ArchiveTaskAsync(WorkspaceId, id).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public RowOpResult RestoreTask(int id, string category) => UnsupportedMutation("Restore through remote adapter is not wired yet.");
    public RowOpResult<MoveTaskResultDto> MoveTask(int id, MoveTaskRequestDto request)
    {
        var result = apiClient.MoveTaskAsync(WorkspaceId, id, request).GetCloudResult();
        return new RowOpResult<MoveTaskResultDto>(result) { Success = true };
    }

    public RowOpResult MoveTaskToTop(int id)
    {
        var task = GetTask(id);
        if (task == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Task not found." };
        }

        var firstTask = SearchTasks(new TaskSearchOptions { BoardId = task.BoardId, Column = task.Category })
            .Where(item => !item.IsArchived && item.Id != id)
            .OrderBy(item => item.PositionKey)
            .ThenBy(item => item.Id)
            .FirstOrDefault();
        var result = MoveTask(id, new MoveTaskRequestDto { Category = task.Category, BeforeTaskId = firstTask?.Id });
        return new RowOpResult { Success = result.Success, ErrorMessage = result.ErrorMessage };
    }
    public RowOpResult<TaskAttachmentDto> AddAttachment(TaskAttachmentDto attachment)
    {
        if (string.IsNullOrWhiteSpace(attachment.StoragePath) || !File.Exists(attachment.StoragePath))
        {
            return UnsupportedEntity<TaskAttachmentDto>("Attachment source file was not found.");
        }

        using var stream = File.OpenRead(attachment.StoragePath);
        var saved = apiClient.UploadAttachmentAsync(
            WorkspaceId,
            attachment.TaskId,
            stream,
            string.IsNullOrWhiteSpace(attachment.OriginalFileName) ? attachment.FileName : attachment.OriginalFileName,
            attachment.ContentType,
            attachment.ClientUploadId).GetCloudResult();
        return new RowOpResult<TaskAttachmentDto>(saved) { Success = true };
    }

    public RowOpResult DeleteAttachment(int id)
    {
        apiClient.DeleteAttachmentAsync(WorkspaceId, id).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public List<TaskAttachmentDto> GetAttachments(int taskId) =>
        apiClient.GetAttachmentsAsync(WorkspaceId, taskId).GetCloudResult().ToList();
    public RowOpResult<TaskStepDto> SaveStep(TaskStepDto step) =>
        Success(apiClient.SaveStepAsync(WorkspaceId, step).GetCloudResult());

    public RowOpResult<TaskStepDto> SetStepCompletion(int taskId, int stepId, bool isComplete) =>
        Success(apiClient.SetStepCompletionAsync(WorkspaceId, taskId, stepId, isComplete).GetCloudResult());
    public RowOpResult DeleteStep(int id) => UnsupportedMutation("Remote step deletion is not implemented in v1 adapter.");
    public List<TaskStepDto> GetSteps(int taskId) =>
        apiClient.GetStepsAsync(WorkspaceId, taskId).GetCloudResult().ToList();
    public RowOpResult<TaskActivityEntryDto> AddActivity(TaskActivityEntryDto entry) =>
        Success(apiClient.AddActivityAsync(WorkspaceId, entry.TaskId, new CreateTaskActivityEntryRequestDto { Body = entry.Body }).GetCloudResult());
    public RowOpResult<TaskActivityEntryDto> UpdateActivity(TaskActivityEntryDto entry) =>
        Success(apiClient.UpdateActivityAsync(WorkspaceId, entry.TaskId, entry.Id, new UpdateTaskActivityEntryRequestDto { Body = entry.Body }).GetCloudResult());
    public RowOpResult DeleteActivity(TaskActivityEntryDto entry)
    {
        apiClient.DeleteActivityAsync(WorkspaceId, entry.TaskId, entry.Id).WaitCloud();

        return new RowOpResult { Success = true };
    }
    public List<TaskActivityEntryDto> GetActivity(int taskId) =>
        apiClient.GetActivityAsync(WorkspaceId, taskId).GetCloudResult().ToList();
    public RowOpResult<TaskNoteVersionDto> AddNoteVersion(TaskNoteVersionDto noteVersion) => UnsupportedEntity<TaskNoteVersionDto>("Remote notebook save is not implemented in v1 adapter.");
    public List<TaskNoteVersionDto> GetNoteVersions(int taskId) => [];
    public RowOpResult<TaskDependencyDto> AddDependency(TaskDependencyDto dependency) => UnsupportedEntity<TaskDependencyDto>("Remote dependencies are not implemented in v1 adapter.");
    public RowOpResult DeleteDependency(int id) => UnsupportedMutation("Remote dependencies are not implemented in v1 adapter.");
    public List<TaskDependencyDto> GetDependencies(int taskId) => [];
    public RowOpResult<TaskDto> CreateNextRecurringTask(int completedTaskId) => UnsupportedEntity<TaskDto>("Remote recurrence is not implemented in v1 adapter.");
    public IReadOnlyList<string> GetTags() =>
        apiClient.GetTagsAsync(WorkspaceId).GetCloudResult().Select(tag => tag.Name).ToList();
    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag) =>
        Success(apiClient.SaveTagAsync(WorkspaceId, tag).GetCloudResult());
    public RowOpResult<TaskNotificationDto> MarkNotificationDelivered(int taskId, DateTimeOffset notifyAt) => UnsupportedEntity<TaskNotificationDto>("Remote notification state is not implemented in v1 adapter.");
    public void UpdatePositionKey(int id, long positionKey) { }
    public void UpdateColumnData(TaskDto task) { }
    public void UpdateColumnName(int iD, string newColName) { }
    public RowOpResult<TaskDto> ValidateTask(RowOpResult<TaskDto> result) => result;

    private int WorkspaceId => RemoteWorkspaceGuard.RequireCurrentWorkspaceId(workspaceContext);
    private static RowOpResult<T> Success<T>(T entity) => new(entity) { Success = true };
    private static RowOpResult UnsupportedMutation(string message) => new() { Success = false, ErrorMessage = message };
    private static RowOpResult<T> UnsupportedEntity<T>(string message) => new(default!) { Success = false, ErrorMessage = message };
}
