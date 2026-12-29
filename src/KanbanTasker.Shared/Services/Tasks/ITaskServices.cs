using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services
{
    /// <summary>
    /// Interface for a service that interacts with tasks.
    /// </summary>
    public interface ITaskServices
    {
        RowOpResult<TaskDto> SaveTask(TaskDto task);
        RowOpResult DeleteTask(int id);
        List<TaskDto> GetTasks();
        List<TaskDto> SearchTasks(TaskSearchOptions options);
        TaskDto? GetTask(int id);
        RowOpResult ArchiveTask(int id);
        RowOpResult RestoreTask(int id, string category);
        RowOpResult<MoveTaskResultDto> MoveTask(int id, MoveTaskRequestDto request);
        RowOpResult MoveTaskToTop(int id);
        RowOpResult<TaskAttachmentDto> AddAttachment(TaskAttachmentDto attachment);
        RowOpResult DeleteAttachment(int id);
        List<TaskAttachmentDto> GetAttachments(int taskId);
        RowOpResult<TaskStepDto> SaveStep(TaskStepDto step);
        RowOpResult<TaskStepDto> SetStepCompletion(int taskId, int stepId, bool isComplete) =>
            throw new NotSupportedException("Safe checklist completion is unavailable.");
        RowOpResult DeleteStep(int id);
        List<TaskStepDto> GetSteps(int taskId);
        RowOpResult<TaskActivityEntryDto> AddActivity(TaskActivityEntryDto entry);
        RowOpResult<TaskActivityEntryDto> UpdateActivity(TaskActivityEntryDto entry);
        RowOpResult DeleteActivity(TaskActivityEntryDto entry);
        List<TaskActivityEntryDto> GetActivity(int taskId);
        RowOpResult<TaskNoteVersionDto> AddNoteVersion(TaskNoteVersionDto noteVersion);
        List<TaskNoteVersionDto> GetNoteVersions(int taskId);
        RowOpResult<TaskDependencyDto> AddDependency(TaskDependencyDto dependency);
        RowOpResult DeleteDependency(int id);
        List<TaskDependencyDto> GetDependencies(int taskId);
        RowOpResult<TaskDto> CreateNextRecurringTask(int completedTaskId);
        IReadOnlyList<string> GetTags();
        RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag);
        RowOpResult<TaskNotificationDto> MarkNotificationDelivered(int taskId, DateTimeOffset notifyAt);
        void UpdatePositionKey(int id, long positionKey);
        void UpdateColumnData(TaskDto task);
        void UpdateColumnName(int iD, string newColName);
        RowOpResult<TaskDto> ValidateTask(RowOpResult<TaskDto> result);
    }
}
