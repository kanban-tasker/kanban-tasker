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
using KanbanTasker.WinUI.Services.Notifications;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareTaskServices(
    EfTaskServices local,
    RemoteTaskServices cloud,
    IWorkspaceDataModeService dataMode,
    ITaskMutationSignal taskMutationSignal) : ITaskServices, KanbanTasker.Presentation.Services.IClientLocalTaskScopeFactory
{
    private ITaskServices? CapturedLocal { get; init; }

    public ITaskServices CaptureLocalWorkspace(int workspaceId)
    {
        if (dataMode.IsCloudMode) throw new OperationCanceledException("The workspace data mode changed.");
        return new ModeAwareTaskServices(local, cloud, dataMode, taskMutationSignal)
        {
            CapturedLocal = local.ForWorkspace(workspaceId)
        };
    }

    private ITaskServices Current => CapturedLocal ?? (dataMode.IsCloudMode ? cloud : local);

    public RowOpResult<TaskDto> SaveTask(TaskDto task)
    {
        var result = Current.SaveTask(task);
        NotifyForSuccessfulLocalMutation(result.Success);
        return result;
    }

    public RowOpResult DeleteTask(int id)
    {
        var result = Current.DeleteTask(id);
        NotifyForSuccessfulLocalMutation(result.Success);
        return result;
    }
    public List<TaskDto> GetTasks() => Current.GetTasks();
    public List<TaskDto> SearchTasks(TaskSearchOptions options) => Current.SearchTasks(options);
    public TaskDto? GetTask(int id) => Current.GetTask(id);
    public RowOpResult ArchiveTask(int id)
    {
        var result = Current.ArchiveTask(id);
        NotifyForSuccessfulLocalMutation(result.Success);
        return result;
    }

    public RowOpResult RestoreTask(int id, string category)
    {
        var result = Current.RestoreTask(id, category);
        NotifyForSuccessfulLocalMutation(result.Success);
        return result;
    }
    public RowOpResult<MoveTaskResultDto> MoveTask(int id, MoveTaskRequestDto request) => Current.MoveTask(id, request);
    public RowOpResult MoveTaskToTop(int id) => Current.MoveTaskToTop(id);
    public RowOpResult<TaskAttachmentDto> AddAttachment(TaskAttachmentDto attachment) => Current.AddAttachment(attachment);
    public RowOpResult DeleteAttachment(int id) => Current.DeleteAttachment(id);
    public List<TaskAttachmentDto> GetAttachments(int taskId) => Current.GetAttachments(taskId);
    public RowOpResult<TaskStepDto> SaveStep(TaskStepDto step) => Current.SaveStep(step);
    public RowOpResult<TaskStepDto> SetStepCompletion(int taskId, int stepId, bool isComplete) =>
        Current.SetStepCompletion(taskId, stepId, isComplete);
    public RowOpResult DeleteStep(int id) => Current.DeleteStep(id);
    public List<TaskStepDto> GetSteps(int taskId) => Current.GetSteps(taskId);
    public RowOpResult<TaskActivityEntryDto> AddActivity(TaskActivityEntryDto entry) => Current.AddActivity(entry);
    public RowOpResult<TaskActivityEntryDto> UpdateActivity(TaskActivityEntryDto entry) => Current.UpdateActivity(entry);
    public RowOpResult DeleteActivity(TaskActivityEntryDto entry) => Current.DeleteActivity(entry);
    public List<TaskActivityEntryDto> GetActivity(int taskId) => Current.GetActivity(taskId);
    public RowOpResult<TaskNoteVersionDto> AddNoteVersion(TaskNoteVersionDto noteVersion) => Current.AddNoteVersion(noteVersion);
    public List<TaskNoteVersionDto> GetNoteVersions(int taskId) => Current.GetNoteVersions(taskId);
    public RowOpResult<TaskDependencyDto> AddDependency(TaskDependencyDto dependency) => Current.AddDependency(dependency);
    public RowOpResult DeleteDependency(int id) => Current.DeleteDependency(id);
    public List<TaskDependencyDto> GetDependencies(int taskId) => Current.GetDependencies(taskId);
    public RowOpResult<TaskDto> CreateNextRecurringTask(int completedTaskId)
    {
        var result = Current.CreateNextRecurringTask(completedTaskId);
        NotifyForSuccessfulLocalMutation(result.Success);
        return result;
    }
    public IReadOnlyList<string> GetTags() => Current.GetTags();
    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag) => Current.SaveTag(tag);
    public RowOpResult<TaskNotificationDto> MarkNotificationDelivered(int taskId, DateTimeOffset notifyAt) => Current.MarkNotificationDelivered(taskId, notifyAt);
    public void UpdatePositionKey(int id, long positionKey) => Current.UpdatePositionKey(id, positionKey);
    public void UpdateColumnData(TaskDto task) => Current.UpdateColumnData(task);
    public void UpdateColumnName(int iD, string newColName) => Current.UpdateColumnName(iD, newColName);
    public RowOpResult<TaskDto> ValidateTask(RowOpResult<TaskDto> result) => Current.ValidateTask(result);

    private void NotifyForSuccessfulLocalMutation(bool success)
    {
        if (success && (CapturedLocal is not null || !dataMode.IsCloudMode))
        {
            taskMutationSignal.Notify();
        }
    }
}


