using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.ViewModels;

public sealed partial class TaskSchedulerViewModel
{
    private bool _cloudDetailsReady;
    private ScheduleOwner? _cloudEditorOwner;
    private int _cloudEditorWorkspace;

    private async Task<string> CloudEditorTokenAsync(ScheduleOwner owner, int version)
    {
        VerifyCloudEditor(owner, version);
        var token = _scheduleTokens is null ? null : await _scheduleTokens.GetAccessTokenAsync();
        VerifyCloudEditor(owner, version);
        return !string.IsNullOrWhiteSpace(token) ? token : throw new UnauthorizedAccessException("Sign in to edit calendar tasks.");
    }

    private void VerifyCloudEditor(ScheduleOwner owner, int version)
    {
        if (_scheduleApi is null || version != Volatile.Read(ref _openEditorVersion) || !ReferenceEquals(_cloudEditorOwner, owner))
            throw new OperationCanceledException("The selected calendar task changed.");
        CommitScheduleOwner(owner, () => { });
    }

    private int BeginCloudEditor(ScheduleOwner owner, int workspaceId)
    {
        var version = Interlocked.Increment(ref _openEditorVersion);
        _cloudEditorOwner = owner;
        _cloudEditorWorkspace = workspaceId;
        _cloudDetailsReady = false;
        _isOpeningEditor = true;
        LoadErrorMessage = string.Empty;
        CurrentTask = new();
        ColumnPicker.Clear();
        ColumnSearch = string.Empty;
        UsesColumnPaging = false;
        ColumnNames.Clear();
        SaveTaskCommand.NotifyCanExecuteChanged();
        EmptySlotCommand.NotifyCanExecuteChanged();
        return version;
    }

    private async Task OpenCloudOccurrenceAsync(ScheduleOccurrenceDto occurrence)
    {
        var owner = CaptureScheduleOwner();
        var version = BeginCloudEditor(owner, occurrence.WorkspaceId);
        try
        {
            var token = await CloudEditorTokenAsync(owner, version);
            var capabilities = await _scheduleApi!.GetPagingCapabilitiesAsync(accountAccessToken: token);
            VerifyCloudEditor(owner, version);
            TaskDto task;
            if (capabilities is null)
                task = await _scheduleApi.GetTaskAsync(occurrence.WorkspaceId, occurrence.TaskId, accountAccessToken: token)
                    ?? throw new InvalidDataException("The calendar task no longer exists.");
            else
            {
                if (capabilities.Version != 1 || !capabilities.Collections.Contains("task-metadata"))
                    throw new InvalidOperationException("This backend does not support complete task metadata.");
                var metadata = await _scheduleApi.GetTaskMetadataAsync(occurrence.WorkspaceId, occurrence.TaskId, accountAccessToken: token);
                if (metadata.Id != occurrence.TaskId) throw new InvalidDataException("The task details do not match.");
                task = EditableTaskMetadata.ToTask(metadata);
            }
            VerifyCloudEditor(owner, version);
            var columns = await ReadEditorColumnsAsync(occurrence.WorkspaceId, task.BoardId, task.Category, token, owner, version);
            VerifyCloudEditor(owner, version);
            CommitScheduleOwner(owner, () =>
            {
                CurrentTask = task;
                ReplaceCloudColumns(columns, task.Category);
                PaneTitle = "Edit Task";
                PaneSubtitle = task.Title;
                PaneContext = $"{occurrence.WorkspaceName} - {occurrence.BoardName}";
                _cloudDetailsReady = true;
                IsEditorOpen = true;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (version == _openEditorVersion && ScheduleOwnerCurrent(owner)) LoadErrorMessage = $"Task could not open. {ex.Message}"; }
        finally { CompleteCloudOpen(version); }
    }

    private async Task OpenCloudTaskAtSlotAsync(DateTimeOffset slot)
    {
        if (_isOpeningEditor) return;
        var owner = CaptureScheduleOwner();
        var version = BeginCloudEditor(owner, owner.SelectedWorkspace ?? 0);
        try
        {
            var boards = await ((IClientAgendaPageReader)_agendaService).ReadBoardsPageAsync(
                new() { Scope = AgendaScope.Current, WorkspaceId = owner.SelectedWorkspace }, new() { PageSize = 1 }, default, owner.Account);
            VerifyCloudEditor(owner, version);
            var board = boards.Items.FirstOrDefault() ?? throw new InvalidOperationException("Create a board before adding scheduled tasks.");
            var token = await CloudEditorTokenAsync(owner, version);
            var columns = await ReadEditorColumnsAsync(board.WorkspaceId, board.Id, null, token, owner, version);
            VerifyCloudEditor(owner, version);
            CommitScheduleOwner(owner, () =>
            {
                var names = columns.ToArray();
                var column = UsesColumnPaging ? ColumnPicker.SelectedName ?? "Open" : names.FirstOrDefault() ?? "Open";
                LoadColumns(names.Length == 0 ? [column] : names);
                CurrentTask = new()
                {
                    BoardId = board.Id, Category = column, ColorKey = "None", CreatedAt = DateTimeOffset.Now,
                    DueAt = slot, StartAt = slot, EndAt = slot.AddMinutes(30), ReminderTime = "None",
                    RecurrenceKind = "None", RecurrenceBehavior = "RegenerateOnComplete", RecurrenceInterval = 1
                };
                _cloudEditorWorkspace = board.WorkspaceId;
                PaneTitle = "New Task";
                PaneSubtitle = slot.ToString("f");
                PaneContext = board.Name;
                _cloudDetailsReady = true;
                IsEditorOpen = true;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (version == _openEditorVersion && ScheduleOwnerCurrent(owner)) LoadErrorMessage = $"Task draft could not open. {ex.Message}"; }
        finally { CompleteCloudOpen(version); }
    }

    private void CompleteCloudOpen(int version)
    {
        if (version != _openEditorVersion) return;
        _isOpeningEditor = false;
        EmptySlotCommand.NotifyCanExecuteChanged();
        SaveTaskCommand.NotifyCanExecuteChanged();
    }

    private async Task SaveCloudScheduledTaskAsync()
    {
        if (!CanSaveCurrentTask() || _cloudEditorOwner is not { } owner) return;
        var version = Volatile.Read(ref _openEditorVersion);
        var workspaceId = _cloudEditorWorkspace;
        IsSaving = true;
        LoadErrorMessage = string.Empty;
        try
        {
            ApplyEditorScheduleFields(CurrentTask);
            var task = EditableTaskMetadata.CloneScalars(CurrentTask);
            var columnProof = ColumnPicker.CaptureSelection(task.Category);
            var token = await CloudEditorTokenAsync(owner, version);
            if (!ColumnPicker.IsSelectionCurrent(columnProof)) return;
            await _scheduleApi!.SaveTaskAsync(workspaceId, task, accountAccessToken: token);
            VerifyCloudEditor(owner, version);
            CloseEditor();
            IsSaving = false;
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (version == _openEditorVersion && ScheduleOwnerCurrent(owner)) LoadErrorMessage = $"Task could not save. {ex.Message}"; }
        finally { if (version == _openEditorVersion) IsSaving = false; }
    }
}
